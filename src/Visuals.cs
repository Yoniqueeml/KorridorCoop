using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.VFX;

namespace KorridorCoop
{
    /// <summary>
    /// Teammate visuals.
    ///  * Pose: 20x per second every transform of the local player rig (skeleton, legs, gun, barrels, IK'd hands,
    ///    side cannons) is sampled after the game's own animation/procedural/IK passes and sent compressed.
    ///    Teammates are drawn as a clone of the local rig with all game scripts removed, driven only by that pose.
    ///  * Shots: every bullet a cannon fires is sent (offset, direction, speed, size); receivers draw a visual-only
    ///    copy of the game's bullet and play the muzzle flash of the matching cannon. Damage is synced separately.
    ///  * State flags: bloodlust (gun material) and holy.
    /// </summary>
    internal static class Visuals
    {
        private const int EntriesPerPacket = 60;     // 16 bytes each -> packets stay < 1200 bytes (Steam unreliable limit)
        private const float KeyframeInterval = 1f;   // full pose resend; in between only changed parts are sent
        private const int MaxParts = 600;

        // ================= local rig (what we send) =================
        private sealed class LocalRig
        {
            public Transform Root;
            public Transform[] Parts;
            public string[] Paths;
            public short[] Parents;
            public string[] Segments;
            public Quaternion[] SentRot;
            public Vector3[] SentPos;
            public bool[] SentActive;
            public float NextKeyframe;
            public Dictionary<IntPtr, int> IndexByPtr = new();
            public int Version;
            // bloodlust material swap info: renderer part index -> (regular, bloodlust)
            public List<(int part, Material regular, Material blood)> GunMaterials = new();
        }

        private static LocalRig _rig;
        private static int _rigVersionCounter;
        private static int _lastPeerCount = -1;
        private static float _nextPose;
        private static byte[] _shotBuf = new byte[1100];
        private static readonly List<ShotData> _pendingShots = new();

        private struct ShotData
        {
            public short Part;
            public Vector3 Offset, Dir;
            public float Speed, Scale;
            public byte Flags;
        }

        // ================= remote ghosts (what we draw) =================
        private sealed class Ghost
        {
            public Peer Peer;
            public GameObject Go;
            public Transform Root;
            public Dictionary<string, Transform> ByPath = new();
            public Transform[] Map = Array.Empty<Transform>();      // sender part index -> our ghost transform
            public Quaternion[] Target = Array.Empty<Quaternion>();
            public Vector3[] TargetPos = Array.Empty<Vector3>();
            public bool[] HasTarget = Array.Empty<bool>();
            public bool[] Active = Array.Empty<bool>();
            public int SkeletonVersion = -1;
            public float RootX, RootTargetX;
            public Quaternion RootRot = Quaternion.identity;
            public bool PoseSeen;
            public byte Flags, AppliedFlags = 255;
            public Animator Animator;
            public Dictionary<int, VisualEffect[]> MuzzleCache = new();
            public List<(int part, Material regular, Material blood)> GunMaterials; // from local rig, remapped by path
            public List<Transform> GhostParts;
        }

        private static readonly Dictionary<ulong, Ghost> _ghosts = new();
        private static IntPtr _rigRootPtr;
        private static GameObject _holder;

        // ================= visual bullets =================
        private sealed class VBullet { public GameObject Go; public Vector3 Vel; public float Life; }
        private static readonly List<VBullet> _bullets = new();
        private static readonly Stack<GameObject> _bulletPool = new();
        private static GameObject _bulletTemplate;

        // =====================================================================
        public static void Clear()
        {
            foreach (var g in _ghosts.Values) if (g.Go != null) UnityEngine.Object.Destroy(g.Go);
            _ghosts.Clear();
            foreach (var b in _bullets) if (b.Go != null) UnityEngine.Object.Destroy(b.Go);
            _bullets.Clear();
            while (_bulletPool.Count > 0) { var go = _bulletPool.Pop(); if (go != null) UnityEngine.Object.Destroy(go); }
            if (_bulletTemplate != null) UnityEngine.Object.Destroy(_bulletTemplate);
            _bulletTemplate = null;
            _rig = null;
            _rigRootPtr = IntPtr.Zero;
            _pendingShots.Clear();
        }

        /// <summary>Called from Update: capture + send local state, simulate visual bullets.</summary>
        public static void Update()
        {
            if (!Net.Active) return;
            var pm = PlayerMovement.I;
            if (pm == null || !Coop.InRun) { UpdateBullets(Time.deltaTime); return; }

            var rigRoot = RigRoot();
            if (rigRoot == null) return;
            if (_rig == null || _rigRootPtr != rigRoot.Pointer) BuildLocalRig(rigRoot);

            if (Net.Peers.Count != _lastPeerCount) { _lastPeerCount = Net.Peers.Count; SendSkeleton(); }

            float now = Time.unscaledTime;
            if (now >= _nextPose) { SendPose(); _nextPose = now + 0.05f; }
            FlushShots();
            UpdateBullets(Time.deltaTime);
        }

        /// <summary>Called from LateUpdate: place and pose ghosts after the game has animated everything.</summary>
        public static void LateUpdate()
        {
            if (!Net.Active || !Plugin.ShowGhosts.Value) return;
            var pm = PlayerMovement.I;
            if (pm == null || !Coop.InRun) return;
            var localRoot = _rig != null ? _rig.Root : null;
            if (localRoot == null) return;
            DropGhostsOfLeftPlayers();
            float k = 1f - Mathf.Exp(-25f * Time.deltaTime);

            foreach (var peer in Net.Peers.Values)
            {
                var g = GetGhost(peer, localRoot);
                if (g == null || g.Go == null) continue;

                bool visible = peer.InRun && SameLevel(peer);
                Blink.Set(g.Go, peer.Downed, true);
                if (g.Go.activeSelf != visible) g.Go.SetActive(visible);
                if (!visible) continue;

                g.RootX = Mathf.Lerp(g.RootX, g.RootTargetX, 1f - Mathf.Exp(-15f * Time.deltaTime));
                var lp = localRoot.position;
                g.Root.SetPositionAndRotation(new Vector3(g.RootX, lp.y, lp.z),
                    g.PoseSeen ? Quaternion.Slerp(g.Root.rotation, g.RootRot, k) : localRoot.rotation);

                if (!g.PoseSeen) continue;
                g.Root.localScale = localRoot.lossyScale;
                for (int i = 1; i < g.Map.Length; i++) // 0 = root, placed above
                {
                    var t = g.Map[i];
                    if (t == null) continue;
                    if (i > 0 && g.Active.Length > i && t.gameObject.activeSelf != g.Active[i]) t.gameObject.SetActive(g.Active[i]);
                    if (g.HasTarget[i])
                    {
                        t.localRotation = Quaternion.Slerp(t.localRotation, g.Target[i], k);
                        t.localPosition = Vector3.Lerp(t.localPosition, g.TargetPos[i], k);
                    }
                }
                if (g.Flags != g.AppliedFlags) ApplyFlags(g);
            }
        }

        /// <summary>
        /// The object that actually holds the visible, animated gunner AND its gun: the lowest common ancestor of the
        /// player's Animator and PlayerWeapon (PlayerMovement alone can be a separate, static controller object).
        /// </summary>
        public static Transform RigRoot()
        {
            var anim = PlayerAnimation.I != null && PlayerAnimation.I.animator != null ? PlayerAnimation.I.animator.transform : null;
            var weapon = PlayerWeapon.I != null ? PlayerWeapon.I.transform : null;
            var fallback = PlayerMovement.I != null ? PlayerMovement.I.transform : null;
            if (anim == null) return fallback;
            if (weapon == null) return anim;
            for (var t = anim; t != null; t = t.parent)
                if (weapon == t || weapon.IsChildOf(t)) return t;
            return anim;
        }

        private static string PathOf(Transform t)
        {
            string s = "";
            for (int i = 0; t != null && i < 12; t = t.parent, i++) s = "/" + t.name + s;
            return s;
        }

        // ---- diagnostics: are bones really moving? ----
        private static Quaternion[] _diagLocal, _diagGhost;
        private static float _diagNext;

        private static int Moved(Transform[] parts, ref Quaternion[] last)
        {
            if (parts == null) return -1;
            if (last == null || last.Length != parts.Length) { last = new Quaternion[parts.Length]; for (int i = 0; i < parts.Length; i++) if (parts[i] != null) last[i] = parts[i].localRotation; return 0; }
            int moved = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                var t = parts[i];
                if (t == null) continue;
                if (Quaternion.Angle(t.localRotation, last[i]) > 2f) moved++;
                last[i] = t.localRotation;
            }
            return moved;
        }

        public static string DiagLine()
        {
            if (Time.unscaledTime < _diagNext) return null;
            _diagNext = Time.unscaledTime + 4.9f;
            int local = Moved(_rig?.Parts, ref _diagLocal);
            int ghost = -1;
            foreach (var g in _ghosts.Values) { ghost = Moved(g.Map, ref _diagGhost); break; }
            int anim = 0;
            foreach (var g in _ghosts.Values) if (g.Go != null) foreach (var an in g.Go.GetComponentsInChildren<Animator>(true)) if (an != null && an.enabled) anim++;
            return $"bones moved(>2deg in 5s) local={local} teammate-copy={ghost}, enabled animators on copy={anim}";
        }

        private static readonly List<ulong> _gone = new();
        private static void DropGhostsOfLeftPlayers()
        {
            _gone.Clear();
            foreach (var id in _ghosts.Keys) if (!Net.Peers.ContainsKey(id)) _gone.Add(id);
            foreach (var id in _gone)
            {
                if (_ghosts[id].Go != null) { Blink.Forget(_ghosts[id].Go); UnityEngine.Object.Destroy(_ghosts[id].Go); }
                _ghosts.Remove(id);
            }
        }

        private static bool SameLevel(Peer p)
        {
            var s = Coop.Save;
            return s == null || (p.Level == s.currentLevel && p.Stage == s.currentStage);
        }

        // =====================================================================
        // local rig capture
        // =====================================================================
        private static void BuildLocalRig(Transform root)
        {
            var rig = new LocalRig { Root = root, Version = ++_rigVersionCounter };
            var parts = new List<Transform>();
            var paths = new List<string>();
            var parents = new List<short>();
            var segs = new List<string>();
            Walk(root, "", -1, "", parts, paths, parents, segs, true);
            rig.Parts = parts.ToArray();
            rig.Paths = paths.ToArray();
            rig.Parents = parents.ToArray();
            rig.Segments = segs.ToArray();
            rig.SentRot = new Quaternion[rig.Parts.Length];
            rig.SentPos = new Vector3[rig.Parts.Length];
            rig.SentActive = new bool[rig.Parts.Length];
            for (int i = 0; i < rig.Parts.Length; i++) rig.IndexByPtr[rig.Parts[i].Pointer] = i;

            try
            {
                var w = PlayerWeapon.I;
                if (w != null)
                {
                    var cannons = new List<PlayerCannon>();
                    if (w.mainCannon != null) cannons.Add(w.mainCannon);
                    if (w.cannons != null) for (int i = 0; i < w.cannons.Count; i++) if (w.cannons[i] != null) cannons.Add(w.cannons[i]);
                    foreach (var c in cannons)
                    {
                        if (c.mrs_guns == null) continue;
                        foreach (var mr in c.mrs_guns)
                            if (mr != null && rig.IndexByPtr.TryGetValue(mr.transform.Pointer, out int idx))
                                rig.GunMaterials.Add((idx, c.material_gun_regular, c.material_gun_bloodlust));
                    }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("gun materials: " + e.Message); }

            _rig = rig;
            _rigRootPtr = root.Pointer;
            foreach (var g in _ghosts.Values) if (g.Go != null) UnityEngine.Object.Destroy(g.Go);
            _ghosts.Clear();
            Plugin.Log.LogInfo($"[Visuals] Local rig '{PathOf(root)}': {rig.Parts.Length} parts, {rig.GunMaterials.Count} gun renderers; " +
                $"PlayerMovement '{PathOf(PlayerMovement.I != null ? PlayerMovement.I.transform : null)}'");
            SendSkeleton();
        }

        private static void Walk(Transform t, string path, int parent, string seg, List<Transform> parts, List<string> paths,
                                 List<short> parents, List<string> segs, bool isRoot)
        {
            if (parts.Count >= MaxParts) return;
            if (!isRoot && (t.GetComponent<Camera>() != null || t.GetComponent<Canvas>() != null)) return;
            int me = parts.Count;
            parts.Add(t);
            paths.Add(path);
            parents?.Add((short)parent);
            segs?.Add(seg);
            for (int i = 0; i < t.childCount; i++)
            {
                var c = t.GetChild(i);
                string cs = c.name + "#" + SiblingNameIndex(t, i);
                Walk(c, path + "/" + cs, me, cs, parts, paths, parents, segs, false);
            }
        }

        // disambiguates siblings with equal names
        private static int SiblingNameIndex(Transform parent, int childIdx)
        {
            string n = parent.GetChild(childIdx).name;
            int k = 0;
            for (int i = 0; i < childIdx; i++) if (parent.GetChild(i).name == n) k++;
            return k;
        }

        private static void SendSkeleton()
        {
            if (_rig == null || !Net.Active) return;
            var w = Net.Begin(Msg.Skeleton);
            w.Write(_rig.Version);
            w.Write((ushort)_rig.Parts.Length);
            for (int i = 0; i < _rig.Parts.Length; i++) { w.Write(_rig.Parents[i]); w.Write(_rig.Segments[i]); }
            Net.SendAll(true);
            _rig.NextKeyframe = 0f; // follow with a full pose
            Plugin.Log.LogInfo($"[Visuals] Sent skeleton ({_rig.Parts.Length} parts)");
        }

        private static readonly List<int> _dirty = new();

        private static void SendPose()
        {
            var rig = _rig;
            if (rig == null) return;
            int n = rig.Parts.Length;
            byte flags = 0;
            try { if (Player.BloodlustOn()) flags |= 1; } catch { }
            try { if (Player.HolyEffectOn()) flags |= 2; } catch { }

            float now = Time.unscaledTime;
            bool key = now >= rig.NextKeyframe;
            if (key) rig.NextKeyframe = now + KeyframeInterval;

            _dirty.Clear();
            for (int i = 1; i < n; i++)
            {
                var t = rig.Parts[i];
                if (t == null) continue;
                var q = t.localRotation;
                var p = t.localPosition;
                bool a = t.gameObject.activeSelf;
                if (key || a != rig.SentActive[i] || Quaternion.Angle(q, rig.SentRot[i]) > 0.25f || (p - rig.SentPos[i]).sqrMagnitude > 0.000004f)
                {
                    rig.SentRot[i] = q; rig.SentPos[i] = p; rig.SentActive[i] = a;
                    _dirty.Add(i);
                    if (!key) Stats.PoseChangedSent++;
                }
            }

            int sent = 0;
            do
            {
                int count = Math.Min(EntriesPerPacket, _dirty.Count - sent);
                var w = Net.Begin(Msg.Pose);
                w.Write(rig.Version);
                w.Write(rig.Root.position.x);
                WriteQuat(w, rig.Root.rotation);
                w.Write(flags);
                w.Write((byte)count);
                for (int j = 0; j < count; j++)
                {
                    int i = _dirty[sent + j];
                    w.Write((ushort)((i & 0x7FFF) | (rig.SentActive[i] ? 0x8000 : 0)));
                    WriteQuat(w, rig.SentRot[i]);
                    var p = rig.SentPos[i];
                    w.Write((Half)p.x); w.Write((Half)p.y); w.Write((Half)p.z);
                }
                Net.SendAll(false);
                sent += count;
            } while (sent < _dirty.Count);
        }

        private static void WriteQuat(BinaryWriter w, Quaternion q)
        {
            if (q.w < 0) { q.x = -q.x; q.y = -q.y; q.z = -q.z; q.w = -q.w; }
            w.Write((short)Mathf.Clamp(Mathf.RoundToInt(q.x * 32767f), -32767, 32767));
            w.Write((short)Mathf.Clamp(Mathf.RoundToInt(q.y * 32767f), -32767, 32767));
            w.Write((short)Mathf.Clamp(Mathf.RoundToInt(q.z * 32767f), -32767, 32767));
            w.Write((short)Mathf.Clamp(Mathf.RoundToInt(q.w * 32767f), -32767, 32767));
        }

        private static Quaternion ReadQuat(BinaryReader r)
        {
            var q = new Quaternion(r.ReadInt16() / 32767f, r.ReadInt16() / 32767f, r.ReadInt16() / 32767f, r.ReadInt16() / 32767f);
            float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (m < 1e-4f) return Quaternion.identity;
            return new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m);
        }

        // ---------- shots (called from the PlayerCannon.Fire patch) ----------
        public static void OnLocalCannonFired(PlayerCannon cannon, int bulletsBefore)
        {
            if (!Net.Active || _rig == null || cannon == null) return;
            var bm = BulletManager.I;
            if (bm == null || bm.activeBullets == null) return;
            short part = -1;
            if (_rig.IndexByPtr.TryGetValue(cannon.transform.Pointer, out int idx)) part = (short)idx;
            var rootPos = _rig.Root.position;
            var list = bm.activeBullets;
            for (int i = Math.Max(0, bulletsBefore); i < list.Count; i++)
            {
                var b = list[i];
                if (b == null) continue;
                float speed = 0f;
                try { speed = b.CurrentSpeed(); } catch { speed = b.speed; }
                byte f = 0; if (b.holy) f |= 1; if (b.silver) f |= 2; if (b.fromSide) f |= 4;
                _pendingShots.Add(new ShotData
                {
                    Part = part,
                    Offset = b.transform.position - rootPos,
                    Dir = b.transform.forward,
                    Speed = speed,
                    Scale = b.transform.lossyScale.x,
                    Flags = f,
                });
            }
            if (list.Count <= bulletsBefore) // fired without a pooled bullet (laser etc.) - still flash the muzzle
                _pendingShots.Add(new ShotData { Part = part, Speed = 0f });
        }

        private static void FlushShots()
        {
            if (_pendingShots.Count == 0) return;
            const int perPacket = 28;
            for (int s = 0; s < _pendingShots.Count; s += perPacket)
            {
                int n = Math.Min(perPacket, _pendingShots.Count - s);
                var w = Net.Begin(Msg.Shots);
                w.Write((byte)n);
                for (int i = 0; i < n; i++)
                {
                    var d = _pendingShots[s + i];
                    w.Write(d.Part);
                    w.Write(d.Offset.x); w.Write(d.Offset.y); w.Write(d.Offset.z);
                    w.Write(d.Dir.x); w.Write(d.Dir.y); w.Write(d.Dir.z);
                    w.Write(d.Speed); w.Write(d.Scale); w.Write(d.Flags);
                }
                Net.SendAll(false);
            }
            _pendingShots.Clear();
        }

        // =====================================================================
        // incoming
        // =====================================================================
        public static void OnMessage(ulong from, Msg type, BinaryReader r)
        {
            if (!Net.Peers.TryGetValue(from, out var peer)) return;
            var pm = PlayerMovement.I;
            var g = pm != null && Coop.InRun && _rig != null && _rig.Root != null ? GetGhost(peer, _rig.Root) : null;

            switch (type)
            {
                case Msg.Skeleton:
                {
                    int version = r.ReadInt32();
                    int n = r.ReadUInt16();
                    var paths = new string[n];
                    for (int i = 0; i < n; i++)
                    {
                        int parent = r.ReadInt16();
                        string seg = r.ReadString();
                        paths[i] = parent < 0 || parent >= i ? "" : paths[parent] + "/" + seg;
                    }
                    peer.SkeletonVersion = version;
                    peer.SkeletonPaths = paths;
                    Plugin.Log.LogInfo($"[Visuals] Skeleton from {peer.Name}: {n} parts");
                    if (g != null) ApplySkeleton(g);
                    break;
                }
                case Msg.Pose:
                {
                    int version = r.ReadInt32();
                    float rootX = r.ReadSingle();
                    var rootRot = ReadQuat(r);
                    byte flags = r.ReadByte();
                    int count = r.ReadByte();
                    if (g == null) return;
                    if (g.SkeletonVersion != version) { if (peer.SkeletonVersion == version) ApplySkeleton(g); else return; }
                    g.RootTargetX = rootX;
                    if (!g.PoseSeen) g.RootX = rootX;
                    g.RootRot = rootRot;
                    g.Flags = flags;
                    for (int j = 0; j < count; j++)
                    {
                        int packed = r.ReadUInt16();
                        int i = packed & 0x7FFF;
                        var q = ReadQuat(r);
                        var p = new Vector3((float)r.ReadHalf(), (float)r.ReadHalf(), (float)r.ReadHalf());
                        if (i >= g.Target.Length) continue;
                        g.Target[i] = q;
                        g.TargetPos[i] = p;
                        g.Active[i] = (packed & 0x8000) != 0;
                        if (!g.HasTarget[i] && g.Map[i] != null) { g.Map[i].localRotation = q; g.Map[i].localPosition = p; }
                        Stats.PoseEntriesRecv++;
                        g.HasTarget[i] = true;
                    }
                    if (!g.PoseSeen)
                    {
                        g.PoseSeen = true;
                        // pose comes from the network now: no animation component may fight it
                        int off = 0;
                        foreach (var an in g.Go.GetComponentsInChildren<Animator>(true)) if (an != null && an.enabled) { an.enabled = false; off++; }
                        Plugin.Log.LogInfo($"[Visuals] {peer.Name}: disabled {off} animation components on the copy");
                        Plugin.Log.LogInfo($"[Visuals] Receiving pose from {peer.Name}");
                    }
                    break;
                }
                case Msg.Shots:
                {
                    int n = r.ReadByte();
                    for (int i = 0; i < n; i++)
                    {
                        short part = r.ReadInt16();
                        var off = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        var dir = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        float speed = r.ReadSingle(), scale = r.ReadSingle();
                        byte f = r.ReadByte();
                        if (g == null || g.Go == null || !g.Go.activeSelf) continue;
                        PlayMuzzle(g, part);
                        if (speed > 0f) SpawnBullet(g.Root.position + off, dir, speed, scale, f);
                    }
                    break;
                }
            }
        }

        // =====================================================================
        // ghosts
        // =====================================================================
        private static Ghost GetGhost(Peer peer, Transform localRoot)
        {
            if (_ghosts.TryGetValue(peer.Id, out var g) && g.Go != null) return g;
            if (_rig == null) return null;
            g = new Ghost { Peer = peer };
            g.Go = CloneRig(localRoot.gameObject, peer.Name);
            if (g.Go == null) return null;
            g.Root = g.Go.transform;
            g.RootX = g.RootTargetX = localRoot.position.x;
            g.Animator = g.Go.GetComponentInChildren<Animator>(true);

            // index our ghost by path (same naming scheme as the sender)
            var parts = new List<Transform>(); var paths = new List<string>();
            Walk(g.Root, "", -1, "", parts, paths, null, null, true);
            for (int i = 0; i < parts.Count; i++) g.ByPath[paths[i]] = parts[i];

            // gun materials of our own rig, remapped onto the ghost
            g.GunMaterials = new List<(int, Material, Material)>();
            foreach (var gm in _rig.GunMaterials)
                if (g.ByPath.TryGetValue(_rig.Paths[gm.part], out var t))
                    g.GunMaterials.Add((parts.IndexOf(t), gm.regular, gm.blood));
            g.GhostParts = parts;

            _ghosts[peer.Id] = g;
            if (peer.SkeletonPaths != null) ApplySkeleton(g);
            Plugin.Log.LogInfo($"[Visuals] Ghost for {peer.Name}: {parts.Count} parts");
            return g;
        }

        private static void ApplySkeleton(Ghost g)
        {
            var paths = g.Peer.SkeletonPaths;
            if (paths == null) return;
            int n = paths.Length, matched = 0;
            g.Map = new Transform[n];
            g.Target = new Quaternion[n];
            g.TargetPos = new Vector3[n];
            g.HasTarget = new bool[n];
            g.Active = new bool[n];
            for (int i = 0; i < n; i++)
            {
                if (g.ByPath.TryGetValue(paths[i], out var t)) { g.Map[i] = t; matched++; }
                g.Active[i] = true;
            }
            g.SkeletonVersion = g.Peer.SkeletonVersion;
            g.MuzzleCache.Clear();
            g.PoseSeen = false;
            Plugin.Log.LogInfo($"[Visuals] {g.Peer.Name}: matched {matched}/{n} rig parts");
        }

        private static void ApplyFlags(Ghost g)
        {
            g.AppliedFlags = g.Flags;
            bool blood = (g.Flags & 1) != 0;
            if (g.GunMaterials == null || g.GhostParts == null) return;
            foreach (var gm in g.GunMaterials)
            {
                if (gm.part < 0 || gm.part >= g.GhostParts.Count) continue;
                var mr = g.GhostParts[gm.part].GetComponent<MeshRenderer>();
                var mat = blood ? gm.blood : gm.regular;
                if (mr != null && mat != null) mr.sharedMaterial = mat;
            }
        }

        private static void PlayMuzzle(Ghost g, short part)
        {
            if (part < 0 || part >= g.Map.Length) return;
            if (!g.MuzzleCache.TryGetValue(part, out var fx))
            {
                var t = g.Map[part];
                if (t != null)
                {
                    var arr = t.GetComponentsInChildren<VisualEffect>(true);
                    fx = new VisualEffect[arr.Length];
                    for (int a = 0; a < arr.Length; a++) fx[a] = arr[a];
                }
                else fx = Array.Empty<VisualEffect>();
                g.MuzzleCache[part] = fx;
            }
            foreach (var v in fx)
            {
                if (v == null) continue;
                try { if (!v.enabled) v.enabled = true; v.Play(); } catch { }
            }
        }

        /// <summary>Is this one of the local player's gun meshes (cannons' mrs_guns)?</summary>
        public static bool IsGunRenderer(Renderer r)
        {
            try
            {
                var w = PlayerWeapon.I;
                if (w == null || r == null) return false;
                var cannons = new List<PlayerCannon>();
                if (w.mainCannon != null) cannons.Add(w.mainCannon);
                if (w.cannons != null) for (int i = 0; i < w.cannons.Count; i++) if (w.cannons[i] != null) cannons.Add(w.cannons[i]);
                foreach (var c in cannons)
                {
                    if (c.mrs_guns == null) continue;
                    foreach (var mr in c.mrs_guns) if (mr != null && mr.Pointer == r.Pointer) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>Clone a game object without ever running its scripts (clone under an inactive holder, strip, then release).</summary>
        public static GameObject CloneRig(GameObject source, string name)
        {
            try
            {
                if (_holder == null)
                {
                    _holder = new GameObject("KorridorCoop_Holder");
                    _holder.SetActive(false);
                    UnityEngine.Object.DontDestroyOnLoad(_holder);
                }
                var go = UnityEngine.Object.Instantiate(source, _holder.transform);
                go.name = "KorridorCoop_Teammate_" + name;
                Strip(go);
                go.transform.SetParent(null, false);
                return go;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Teammate clone failed: " + e);
                return null;
            }
        }

        private static void Strip(GameObject go)
        {
            // cameras/listeners/UI first (they would render or listen twice), then every game script
            foreach (var c in go.GetComponentsInChildren<Camera>(true)) UnityEngine.Object.DestroyImmediate(c.gameObject);
            foreach (var c in go.GetComponentsInChildren<Canvas>(true)) if (c != null) UnityEngine.Object.DestroyImmediate(c.gameObject);
            foreach (var c in go.GetComponentsInChildren<AudioListener>(true)) UnityEngine.Object.DestroyImmediate(c);
            // colliders off: a teammate's copy walking through a gate / pickup must not trigger it in our game
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) if (c != null) c.enabled = false;
            foreach (var rb in go.GetComponentsInChildren<Rigidbody>(true)) if (rb != null) { rb.isKinematic = true; rb.detectCollisions = false; }
            var mbs = go.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = mbs.Length - 1; i >= 0; i--)
                if (mbs[i] != null) { try { UnityEngine.Object.DestroyImmediate(mbs[i]); } catch { } }
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.DestroyImmediate(c);
            foreach (var c in go.GetComponentsInChildren<Rigidbody>(true)) UnityEngine.Object.DestroyImmediate(c);
            foreach (var c in go.GetComponentsInChildren<AudioSource>(true)) UnityEngine.Object.DestroyImmediate(c);
            foreach (var c in go.GetComponentsInChildren<Light>(true)) c.enabled = false;
            foreach (var v in go.GetComponentsInChildren<VisualEffect>(true)) { try { v.Stop(); } catch { } }
        }

        // =====================================================================
        // visual bullets
        // =====================================================================
        private static void SpawnBullet(Vector3 pos, Vector3 dir, float speed, float scale, byte flags)
        {
            var go = GetBulletObject();
            if (go == null) return;
            go.transform.position = pos;
            if (dir.sqrMagnitude > 1e-6f) go.transform.rotation = Quaternion.LookRotation(dir.normalized);
            if (scale > 0f) go.transform.localScale = Vector3.one * scale;
            go.SetActive(true);
            float life = Mathf.Clamp(45f / Mathf.Max(speed, 1f), 0.1f, 1.2f);
            _bullets.Add(new VBullet { Go = go, Vel = dir.normalized * speed, Life = life });
        }

        private static GameObject GetBulletObject()
        {
            while (_bulletPool.Count > 0)
            {
                var go = _bulletPool.Pop();
                if (go != null) return go;
            }
            if (_bulletTemplate == null)
            {
                BulletBehavior src = null;
                var bm = BulletManager.I;
                if (bm != null && bm.activeBullets != null && bm.activeBullets.Count > 0) src = bm.activeBullets[0];
                if (src == null)
                {
                    foreach (var b in Resources.FindObjectsOfTypeAll<BulletBehavior>())
                        if (b != null && b.gameObject.scene.IsValid()) { src = b; break; }
                }
                if (src == null) return null;
                _bulletTemplate = CloneRig(src.gameObject, "BulletTemplate");
                if (_bulletTemplate == null) return null;
                _bulletTemplate.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(_bulletTemplate);
            }
            var inst = UnityEngine.Object.Instantiate(_bulletTemplate);
            UnityEngine.Object.DontDestroyOnLoad(inst);
            return inst;
        }

        private static readonly List<Vector3> _enemyPos = new();

        private static void UpdateBullets(float dt)
        {
            _enemyPos.Clear();
            if (_bullets.Count > 0)
            {
                var om = OpponentsManager.I;
                if (om != null && om.activeOpponents != null)
                {
                    var list = om.activeOpponents;
                    for (int k = 0; k < list.Count; k++)
                    {
                        var e = list[k];
                        if (e != null && !e.dead) _enemyPos.Add(e.transform.position);
                    }
                }
            }
            for (int i = _bullets.Count - 1; i >= 0; i--)
            {
                var b = _bullets[i];
                b.Life -= dt;
                if (b.Go == null) { _bullets.RemoveAt(i); continue; }
                if (b.Life <= 0f || !Coop.InRun)
                {
                    b.Go.SetActive(false);
                    _bulletPool.Push(b.Go);
                    _bullets.RemoveAt(i);
                    continue;
                }
                b.Go.transform.position += b.Vel * dt;
                var bp = b.Go.transform.position;
                foreach (var ep in _enemyPos)
                {
                    float dx = bp.x - ep.x, dz = bp.z - ep.z;
                    if (dx * dx + dz * dz < 0.5f) { b.Life = 0f; break; }   // hit a monster: stop here
                }
            }
        }

        // =====================================================================
        // name tags (called from OnGUI)
        // =====================================================================
        public static void DrawNameTags(GUIStyle style)
        {
            if (!Net.Active || !Coop.InRun) return;
            var cam = Camera.main;
            if (cam == null) return;
            foreach (var g in _ghosts.Values)
            {
                if (g.Go == null || !g.Go.activeSelf) continue;
                var sp = cam.WorldToScreenPoint(g.Root.position + Vector3.up * Plugin.NameTagHeight.Value);
                if (sp.z <= 0f) continue;
                var rect = new Rect(sp.x - 100f, Screen.height - sp.y - 14f, 200f, 28f);
                string hp = g.Peer.Downed ? "  DOWN" : g.Peer.MaxHp > 0 ? $"  {Mathf.CeilToInt(g.Peer.Hp)}/{Mathf.CeilToInt(g.Peer.MaxHp)}" : "";
                style.fontSize = Mathf.RoundToInt(16 * Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f));
                Ui.Shadowed(rect, g.Peer.Name + hp, style, Ui.ColorOf(g.Peer.Color));
            }
        }
    }
}
