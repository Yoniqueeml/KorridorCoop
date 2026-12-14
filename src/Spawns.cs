using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace KorridorCoop
{
    /// <summary>
    /// Host-authoritative enemy spawning.
    ///  * Host: every frame, any enemy that newly appeared in OpponentsManager.activeOpponents (whatever spawned it)
    ///    is sent: config name, world position, segment / increment / slot identity.
    ///  * Clients: their own enemy spawning is switched off (bosses excepted - those are scripted per level),
    ///    and every host spawn is recreated through the game's own SpawnOpponentDirectly, then placed exactly
    ///    where the host's is and given the host's identity, so damage/HP sync addresses the same enemy.
    /// </summary>
    internal static class Spawns
    {
        public static bool FromHost;                              // client: currently creating a host-sent enemy
        private static readonly HashSet<IntPtr> _known = new();   // host: enemies already announced
        private static IntPtr _knownManager;
        private static readonly List<OpponentBehavior> _fresh = new();
        private static readonly Dictionary<string, OpponentConfig> _configs = new();

        private struct Pending { public string Name; public ushort Id; public Vector3 Pos; public int Seg, Inc, Slot; public bool Insert; public float Hp; public float Time; }
        private static readonly Dictionary<ushort, OpponentBehavior> _clientById = new();
        private static readonly Dictionary<ushort, Vector2> _targets = new();   // x, relative z
        private static readonly List<Pending> _pending = new();

        /// <summary>True when this client must not spawn enemies on its own.</summary>
        public static bool ClientBlocked => Net.Active && !Net.IsHost && !FromHost && Plugin.HostSpawns.Value;

        public static bool IsBoss(OpponentConfig c) => c != null && c.type == OpponentType.boss;

        // ---------------- host ----------------
        private static ushort _nextNetId = 1;
        private static readonly Dictionary<IntPtr, ushort> _hostIds = new();
        private static readonly Dictionary<ulong, bool> _peerInRun = new();
        private static float _nextPosSend;

        public static void HostUpdate()
        {
            if (!Net.Active || !Net.IsHost || !Plugin.HostSpawns.Value || !Coop.InRun) return;
            var om = OpponentsManager.I;
            if (om == null || om.activeOpponents == null) return;
            if (om.Pointer != _knownManager) { _known.Clear(); _hostIds.Clear(); _knownManager = om.Pointer; }

            // a teammate (re)entered the level -> send them everything that is alive right now
            bool snapshot = false;
            foreach (var p in Net.Peers.Values)
            {
                bool was = _peerInRun.TryGetValue(p.Id, out var v) && v;
                if (p.InRun && !was) snapshot = true;
                _peerInRun[p.Id] = p.InRun;
            }

            _fresh.Clear();
            var list = om.activeOpponents;
            ForgetGone(list);
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                if (b == null || b.dead) continue;
                bool isNew = _known.Add(b.Pointer);
                if (isNew && _hostIds.TryGetValue(b.Pointer, out var oldId)) { _hostIds.Remove(b.Pointer); _hostById.Remove(oldId); }
                if (isNew || snapshot) _fresh.Add(b);
            }
            if (_known.Count > 4000) { _known.Clear(); for (int i = 0; i < list.Count; i++) if (list[i] != null) _known.Add(list[i].Pointer); }
            if (snapshot) Plugin.Log.LogInfo($"[Spawns] Snapshot of {_fresh.Count} enemies for a teammate entering the level");
            if (_fresh.Count > 0) Announce(_fresh);

            if (Time.unscaledTime >= _nextPosSend) { _nextPosSend = Time.unscaledTime + 0.1f; SendPositions(list); }
        }

        private static readonly Dictionary<ushort, OpponentBehavior> _hostById = new();
        private static readonly Dictionary<IntPtr, ushort> _clientIdByPtr = new();

        private static readonly HashSet<IntPtr> _alive = new();
        private static void ForgetGone(Il2CppSystem.Collections.Generic.List<OpponentBehavior> list)
        {
            _alive.Clear();
            for (int i = 0; i < list.Count; i++) { var b = list[i]; if (b != null && !b.dead) _alive.Add(b.Pointer); }
            _known.RemoveWhere(p => !_alive.Contains(p));
        }

        private static ushort IdOf(OpponentBehavior b)
        {
            if (!_hostIds.TryGetValue(b.Pointer, out var id))
            {
                id = _nextNetId++;
                if (_nextNetId == 0) _nextNetId = 1;
                _hostIds[b.Pointer] = id;
                _hostById[id] = b;
            }
            return id;
        }

        /// <summary>Network id of an enemy that exists on every machine (host-spawned, non-boss).</summary>
        public static bool TryGetId(OpponentBehavior b, out ushort id)
        {
            id = 0;
            if (b == null || !Net.Active || !Plugin.HostSpawns.Value) return false;
            if (Net.IsHost)
            {
                var cfg = b.pool != null ? b.pool.config : null;
                if (cfg == null || IsBoss(cfg)) return false;
                id = IdOf(b);
                return true;
            }
            return _clientIdByPtr.TryGetValue(b.Pointer, out id);
        }

        public static int ClientControlled => _clientById.Count;

        public static OpponentBehavior ById(ushort id)
        {
            if (Net.IsHost) return _hostById.TryGetValue(id, out var h) ? h : null;
            return _clientById.TryGetValue(id, out var c) ? c : null;
        }

        private static void Announce(List<OpponentBehavior> fresh)
        {
            float refZ = RefZ();
            const int perPacket = 30;
            for (int s = 0; s < fresh.Count; s += perPacket)
            {
                var items = new List<(OpponentConfig cfg, OpponentBehavior b)>();
                for (int i = s; i < Math.Min(fresh.Count, s + perPacket); i++)
                {
                    var b = fresh[i];
                    var cfg = b.pool != null ? b.pool.config : null;
                    if (cfg == null || IsBoss(cfg)) continue;
                    items.Add((cfg, b));
                }
                if (items.Count == 0) continue;
                var w = Net.Begin(Msg.Spawn);
                w.Write((byte)items.Count);
                foreach (var (cfg, b) in items)
                {
                    var p = b.transform.position;
                    w.Write(cfg.opponentName);
                    w.Write(IdOf(b));
                    w.Write(p.x); w.Write(p.y); w.Write(p.z - refZ); // depth relative to the host player
                    w.Write(b.segmentID); w.Write(b.incrementID); w.Write(b.slotID);
                    w.Write(b.inserted);
                    w.Write(b.health != null ? b.health.hp : -1f);
                    Stats.SpawnsSent++;
                }
                Net.SendAll(true);
            }
        }

        private static void SendPositions(Il2CppSystem.Collections.Generic.List<OpponentBehavior> list)
        {
            // every alive host enemy, in chunks of up to 180 per packet (receivers also use this as the "still alive" list)
            int start = 0;
            while (start < list.Count) start = SendPositionChunk(list, start);
        }

        private static int SendPositionChunk(Il2CppSystem.Collections.Generic.List<OpponentBehavior> list, int start)
        {
            float refZ = RefZ();
            var w = Net.Begin(Msg.EnemyPos);
            long countPos = w.BaseStream.Position;
            w.Write((byte)0);
            int n = 0;
            int i = start;
            for (; i < list.Count && n < 180; i++)
            {
                var b = list[i];
                if (b == null || b.dead || !_hostIds.TryGetValue(b.Pointer, out var id)) continue;
                var p = b.transform.position;
                w.Write(id);
                w.Write((short)Mathf.Clamp(Mathf.RoundToInt(p.x * 100f), -32767, 32767));
                w.Write((short)Mathf.Clamp(Mathf.RoundToInt((p.z - refZ) * 50f), -32767, 32767));
                n++;
            }
            if (n == 0) return i;
            w.Flush();
            var bs = w.BaseStream;
            long end = bs.Position;
            bs.Position = countPos; w.Write((byte)n); w.Flush(); bs.Position = end;
            Net.SendAll(false);
            return i;
        }

        // ---------------- client ----------------
        public static void OnMessage(BinaryReader r)
        {
            int n = r.ReadByte();
            for (int i = 0; i < n; i++)
            {
                var e = new Pending
                {
                    Name = r.ReadString(),
                    Id = r.ReadUInt16(),
                    Pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), // z is relative
                    Seg = r.ReadInt32(), Inc = r.ReadInt32(), Slot = r.ReadInt32(),
                    Insert = r.ReadBoolean(),
                    Hp = r.ReadSingle(),
                    Time = UnityEngine.Time.unscaledTime,
                };
                _pending.Add(e);
                Stats.SpawnsRecv++;
            }
            ClientFlush();
        }

        private static readonly Dictionary<ushort, float> _lastSeen = new();
        private static float _nextStaleCheck;

        public static void ClientUpdate()
        {
            if (_pending.Count > 0) ClientFlush();
            if (Net.Active && !Net.IsHost && Coop.InRun && Time.unscaledTime >= _nextStaleCheck) DespawnStale();
            if (Net.Active && !Net.IsHost && Coop.InRun) ReportDying();
        }

        private static readonly HashSet<ushort> _reported = new();

        /// <summary>
        /// Client: the moment one of our copies is finished off here (HP at 0, finisher / death animation started),
        /// tell the host right away instead of waiting for the end of the death animation.
        /// </summary>
        private static void ReportDying()
        {
            foreach (var kv in _clientById)
            {
                var b = kv.Value;
                if (b == null) continue;
                bool dying;
                try { dying = b.dead || b.deathSequencePlaying || (b.health != null && b.health.hp <= 0f); }
                catch { continue; }
                if (!dying) { if (_reported.Count > 0) _reported.Remove(kv.Key); continue; }
                if (!_reported.Add(kv.Key)) continue;
                Coop.SendKill(b);
                Stats.ClientKillsSent++;
            }
            if (_reported.Count > 2000) _reported.Clear();
        }

        /// <summary>
        /// Client: an enemy the host no longer has (missing from the host's position stream for over a second)
        /// is removed here too - otherwise it lives on, takes hits the host can't find, and never dies.
        /// </summary>
        private static void DespawnStale()
        {
            float now = Time.unscaledTime;
            _nextStaleCheck = now + 0.25f;
            if (PauseSync.LobbyPaused) { foreach (var k in new List<ushort>(_lastSeen.Keys)) _lastSeen[k] = now; return; }
            List<ushort> stale = null;
            foreach (var kv in _clientById)
            {
                if (kv.Value == null || kv.Value.dead) continue;
                if (!_lastSeen.TryGetValue(kv.Key, out var t)) { _lastSeen[kv.Key] = now; continue; }
                if (now - t > 1.2f) (stale ??= new List<ushort>()).Add(kv.Key);
            }
            if (stale == null) return;
            foreach (var id in stale)
            {
                Coop.ForceKillPublic(_clientById[id]);
                _lastSeen.Remove(id);
                Stats.StaleRemoved++;
            }
            Plugin.LogOnce("stale", $"[Spawns] removed enemies the host no longer has (first batch: {stale.Count})");
        }

        private static void ClientFlush()
        {
            if (!Net.Active || Net.IsHost) { _pending.Clear(); return; }
            var om = OpponentsManager.I;
            if (om == null || !Coop.InRun)
            {
                // still loading: keep spawns a few seconds, then give up on stale ones
                _pending.RemoveAll(p => UnityEngine.Time.unscaledTime - p.Time > 8f);
                return;
            }
            float refZ = RefZ();
            foreach (var e in _pending) { var x = e; x.Pos.z += refZ; SpawnOne(om, x); }
            _pending.Clear();
        }

        private static void SpawnOne(OpponentsManager om, Pending e)
        {
            if (_clientById.TryGetValue(e.Id, out var existing) && existing != null && !existing.dead) return; // already have it
            var cfg = Config(e.Name);
            if (cfg == null) { Plugin.Log.LogWarning("[Spawns] unknown enemy " + e.Name); return; }
            FromHost = true;
            try
            {
                var b = om.SpawnOpponentDirectly(cfg, e.Pos.x, e.Pos.z, e.Seg, 0f, e.Inc, e.Slot, e.Insert);
                if (b == null) { Stats.SpawnsFailed++; return; }
                Stats.SpawnsMade++;
                b.segmentID = e.Seg; b.incrementID = e.Inc; b.slotID = e.Slot;
                b.transform.position = e.Pos;
                if (e.Hp > 0f && b.health != null) { b.health.hp = Mathf.Min(e.Hp, b.health.maxHp); try { b.health.RefreshHealthAmountDisplay(); } catch { } }
                // pooled enemy objects get reused: drop whatever id this object had before
                if (_clientIdByPtr.TryGetValue(b.Pointer, out var oldId)) { _clientById.Remove(oldId); _targets.Remove(oldId); }
                _clientById[e.Id] = b;
                _clientIdByPtr[b.Pointer] = e.Id;
                Coop.OnEnemySpawned(b);
            }
            catch (Exception ex) { Plugin.Log.LogWarning($"[Spawns] {e.Name}: {ex.Message}"); }
            finally { FromHost = false; }
        }

        private static OpponentConfig Config(string name)
        {
            if (_configs.TryGetValue(name, out var c) && c != null) return c;
            _configs.Clear();
            foreach (var oc in Resources.FindObjectsOfTypeAll<OpponentConfig>())
                if (oc != null && !string.IsNullOrEmpty(oc.opponentName)) _configs[oc.opponentName] = oc;
            return _configs.TryGetValue(name, out c) ? c : null;
        }

        /// <summary>Depth reference: the local player's z (corridor positions differ between machines).</summary>
        public static float RefZ()
        {
            var pm = PlayerMovement.I;
            return pm != null ? pm.transform.position.z : 0f;
        }

        // ---------------- client: follow host positions ----------------
        public static void OnPositions(BinaryReader r)
        {
            int n = r.ReadByte();
            for (int i = 0; i < n; i++)
            {
                ushort id = r.ReadUInt16();
                float x = r.ReadInt16() / 100f, z = r.ReadInt16() / 50f;
                _targets[id] = new Vector2(x, z);
                _lastSeen[id] = Time.unscaledTime;
                Stats.PosEntriesRecv++;
            }
        }

        /// <summary>LateUpdate on clients: keep every host-spawned enemy where the host has it.</summary>
        public static void ClientLateUpdate()
        {
            if (!Net.Active || Net.IsHost || !Coop.InRun || _targets.Count == 0) return;
            float refZ = RefZ();
            float k = 1f - Mathf.Exp(-20f * Time.deltaTime);
            List<ushort> dead = null;
            foreach (var kv in _clientById)
            {
                var b = kv.Value;
                if (b == null || b.dead) { (dead ??= new List<ushort>()).Add(kv.Key); continue; }
                if (!_targets.TryGetValue(kv.Key, out var t)) continue;
                var cur = b.transform.position;
                var target = new Vector3(t.x, cur.y, refZ + t.y);
                Stats.PosErrSum += (target - cur).magnitude; Stats.PosErrN++;
                b.transform.position = (target - cur).sqrMagnitude > 9f ? target : Vector3.Lerp(cur, target, k);
            }
            if (dead != null) foreach (var id in dead)
            {
                if (_clientById.TryGetValue(id, out var db) && db != null) _clientIdByPtr.Remove(db.Pointer);
                _clientById.Remove(id); _targets.Remove(id);
            }
        }

        public static void Reset()
        {
            _clientById.Clear();
            _clientIdByPtr.Clear();
            _hostById.Clear();
            _targets.Clear();
            _hostIds.Clear();
            _peerInRun.Clear();
            _known.Clear();
            _knownManager = IntPtr.Zero;
            _pending.Clear();
        }
    }
}
