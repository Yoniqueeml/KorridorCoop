using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace KorridorCoop
{
    /// <summary>
    /// Co-op game logic. Model:
    ///  * Every player runs their own gunner with their own HP, runes and stats (the game's normal single-player state).
    ///  * Levels are generated from a shared seed, so every client spawns the same horde. Each enemy has a stable
    ///    identity (segment, increment, slot).
    ///  * Damage anyone deals is broadcast and applied to everyone's copy of that enemy. The host sends
    ///    authoritative enemy HP once a second and kill events, which clean up any drift.
    ///  * A player who dies while a teammate is alive is "down" for N seconds, then respawns. Everyone down = run over.
    ///  * Enemy HP and enemy count scale with the number of players in the lobby (any number).
    /// </summary>
    internal static class Coop
    {
        // ---- local player state ----
        public static bool Downed;
        public static float RespawnLeft;
        private static float _graceLeft;
        public static bool AllowDefeat;
        public static int LevelPlayers = 1;           // player count locked at level start (keeps all clients identical)

        // ---- sync guards ----
        [ThreadStatic] public static int DamageDepth;
        public static bool ApplyingRemote;

        // enemies that got damage/kill messages before they spawned locally (we're behind the host)
        private static readonly Dictionary<long, float> _pendingDamage = new();
        private static readonly HashSet<long> _pendingKill = new();
        private static readonly Dictionary<long, OpponentBehavior> _enemyIndex = new();
        private static int _indexFrame = -1;

        private static float _nextStateSend, _nextHpSync, _levelStartTime;
        private static IntPtr _sceneMarker;

        // ---------------- helpers ----------------
        public static bool InRun
        {
            get
            {
                var mm = MainManager.I;
                if (mm == null) return false;
                var s = mm.gameState;
                return s == GameState.play || s == GameState.boss || s == GameState.pause || s == GameState.cinematic
                       || s == GameState.choosePermanentRune || s == GameState.forgive;
            }
        }

        public static GameSave Save => Data.saveFile?.currentGameSave;

        public static long Key(OpponentBehavior b) => Key(b.segmentID, b.incrementID, b.slotID);
        public static long Key(int seg, int inc, int slot) =>
            ((long)seg << 32) | ((long)(inc & 0xFFFF) << 16) | (long)(slot & 0xFFFF);

        public static float HpMultiplier(int players) => 1f + TeamSettings.HpPer * (players - 1);
        public static float CountMultiplier(int players) => 1f + TeamSettings.CountPer * (players - 1);

        private static OpponentBehavior FindEnemy(long key)
        {
            if (_indexFrame != Time.frameCount)
            {
                _enemyIndex.Clear();
                var om = OpponentsManager.I;
                if (om != null && om.activeOpponents != null)
                {
                    var list = om.activeOpponents;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var b = list[i];
                        if (b == null || b.dead) continue;
                        _enemyIndex[Key(b)] = b;
                    }
                }
                _indexFrame = Time.frameCount;
            }
            return _enemyIndex.TryGetValue(key, out var e) ? e : null;
        }

        public static int LevelSeed(int segmentIndex)
        {
            var s = Save;
            int level = s != null ? s.currentLevel : 0, stage = s != null ? s.currentStage : 0;
            unchecked { return Net.Seed ^ (level * 7919) ^ (stage * 104729) ^ (segmentIndex * 15485863); }
        }

        // ---------------- lifecycle ----------------
        public static void OnLevelSetup()
        {
            LevelPlayers = Net.PlayerCount;
            Downed = false; RespawnLeft = 0; _graceLeft = 0;
            AllowDefeat = false;
            _pendingDamage.Clear(); _pendingKill.Clear();
            Spawns.Reset();
            _levelStartTime = Time.unscaledTime;
            SetLocalGray(false);
            if (Net.Active)
                Plugin.Log.LogInfo($"[Coop] Level start with {LevelPlayers} players: enemy HP x{HpMultiplier(LevelPlayers):0.##}, count x{CountMultiplier(LevelPlayers):0.##}");
        }

        public static void Update()
        {
            float now = Time.unscaledTime;
            Net.Update(now);

            // scene changed -> old ghost objects are gone
            var mm = MainManager.I;
            IntPtr marker = mm == null ? IntPtr.Zero : mm.Pointer;
            if (marker != _sceneMarker) { _sceneMarker = marker; Visuals.Clear(); }

            if (!Net.Active) { Downed = false; return; }
            if (!Application.runInBackground) Application.runInBackground = true; // alt-tab must not freeze co-op
            HostFlow.Update();
            PauseSync.Update();
            Stats.Update();
            Economy.Update();
            Spawns.HostUpdate();
            Spawns.ClientUpdate();
            if (InRun) { ZeroHpGuard(); ZombieSweep(); BossSync.Update(); }
            LobbyRoom.Update();
            if (BossSync.TestMode && LobbyRoom.InMenu) { BossSync.TestMode = false; Plugin.Log.LogInfo("[Boss] test mode off (back in the menu)"); }
            if (Downed && LobbyRoom.InMenu) { Downed = false; RespawnLeft = 0; SetLocalGray(false); Plugin.Log.LogInfo("[Coop] back in the menu - no longer down"); }
            ChoiceSync.Update();
            TeamSettings.Update();
            CatacombsVote.Update();

            if (InRun && !PauseSync.LobbyPaused) DownedUpdate(Time.deltaTime);

            if (now >= _nextStateSend) { SendState(); _nextStateSend = now + 0.1f; }
            if (Net.IsHost && InRun && now >= _nextHpSync) { SendEnemyHp(); _nextHpSync = now + 1f; }

            Visuals.Update();
        }

        // ---------------- downed / respawn ----------------
        /// <summary>The level's boss is dead / dying / we're on the win screen: nobody can lose the run any more.</summary>
        public static bool BossBeaten
        {
            get
            {
                try
                {
                    var mm = MainManager.I;
                    if (mm == null) return false;
                    return mm.gameState == GameState.win || mm.bossDying;
                }
                catch { return false; }
            }
        }

        public static bool AnyTeammateAlive()
        {
            foreach (var p in Net.Peers.Values)
                if (p.InRun && !p.Downed) return true;
            return false;
        }

        /// <summary>
        /// Share of this monster's contact hit that this player takes (0 = not mine). The closest standing players
        /// on the lane (within ~0.35) all take it and split the damage evenly; every machine applies the same rule.
        /// </summary>
        public static float ContactShare(OpponentBehavior e)
        {
            var pm = PlayerMovement.I;
            if (e == null || pm == null) return 1f;
            if (!Spawns.TryGetId(e, out _)) return 1f;                 // bosses etc.: full hit for everyone
            if (Mathf.Abs(e.transform.position.z - pm.transform.position.z) > 3f) return 1f; // shot from afar
            float ex = e.transform.position.x;
            float mine = Mathf.Abs(pm.transform.position.x - ex);
            float best = mine;
            var others = new List<float>();
            foreach (var p in Net.Peers.Values)
                if (p.InRun && !p.Downed && SameLevelAs(p)) { float d = Mathf.Abs(p.X - ex); others.Add(d); best = Mathf.Min(best, d); }
            if (mine > best + 0.35f) return 0f;
            int sharing = 1;
            foreach (var d in others) if (d <= best + 0.35f) sharing++;
            return 1f / sharing;
        }

        /// <summary>
        /// Host: who takes a monster's contact hit. The closest standing players (within 0.35 on the lane) split it evenly.
        /// Returns the host's own share; teammates' shares are filled into <paramref name="peers"/>.
        /// </summary>
        public static float HostShares(OpponentBehavior e, List<(ulong id, float share)> peers)
        {
            var pm = PlayerMovement.I;
            if (e == null || pm == null) return 1f;
            if (Mathf.Abs(e.transform.position.z - pm.transform.position.z) > 3f) return 1f; // shot from afar
            float ex = e.transform.position.x;
            var cand = new List<(ulong id, float d)>();
            if (!Downed) cand.Add((0UL, Mathf.Abs(pm.transform.position.x - ex)));
            foreach (var kv in Net.Peers)
            {
                var p = kv.Value;
                if (p.InRun && !p.Downed && SameLevelAs(p)) cand.Add((kv.Key, Mathf.Abs(p.X - ex)));
            }
            // only players actually standing where the monster hit (a downed host's hits don't fly across the corridor)
            cand.RemoveAll(c => c.d > 0.6f + Plugin.ShareDistance.Value);
            if (cand.Count == 0) return 0f;
            float best = float.MaxValue;
            foreach (var c in cand) best = Mathf.Min(best, c.d);
            int n = 0;
            foreach (var c in cand) if (c.d <= best + Plugin.ShareDistance.Value) n++;
            float mine = 0f;
            foreach (var c in cand)
            {
                if (c.d > best + Plugin.ShareDistance.Value) continue;
                if (c.id == 0UL) mine = 1f / n; else peers.Add((c.id, 1f / n));
            }
            return mine;
        }

        /// <summary>Standing teammates whose hitbox overlaps ours (same level, close across the corridor).</summary>
        public static List<ulong> OverlappingTeammates()
        {
            var res = new List<ulong>();
            var pm = PlayerMovement.I;
            if (pm == null || Downed) return res;
            float x = pm.transform.position.x;
            foreach (var kv in Net.Peers)
            {
                var p = kv.Value;
                if (p.InRun && !p.Downed && SameLevelAs(p) && Mathf.Abs(p.X - x) <= Plugin.ShareDistance.Value) res.Add(kv.Key);
            }
            return res;
        }

        /// <summary>Client: is the lobby leader standing (not downed) right next to us?</summary>
        public static bool LeaderOverlaps()
        {
            try
            {
                var pm = PlayerMovement.I;
                ulong owner = SteamApi.LobbyOwner(Net.Lobby);
                if (pm == null || !Net.Peers.TryGetValue(owner, out var h)) return false;
                return h.InRun && !h.Downed && SameLevelAs(h) && Mathf.Abs(h.X - pm.transform.position.x) <= Plugin.ShareDistance.Value;
            }
            catch { return false; }
        }

        public static void SendTeamHit(ulong id, float amount)
        {
            Net.Begin(Msg.TeamHit).Write(amount);
            Net.SendTo(id, true);
        }

        public static bool ApplyingTeamHit;
        public static bool ContactHandled;

        /// <summary>Damage multiplier while a split contact hit is being applied to the local player.</summary>
        public static float ContactDamageScale = 1f;

        private static bool SameLevelAs(Peer p)
        {
            var s = Save;
            return s == null || (p.Level == s.currentLevel && p.Stage == s.currentStage);
        }

        /// <summary>Called instead of the game's death when a teammate can still carry the run.</summary>
        public static void GoDown()
        {
            if (Downed) return;
            Downed = true;
            RespawnLeft = TeamSettings.RespawnSeconds;
            KeepAlive();
            if (PlayerWeapon.I != null) PlayerWeapon.I.preventShooting = true;
            if (Save != null) Save.hp = 1f;       // never 0: the game must not learn that we "died"
            SetLocalGray(true);
            Plugin.Log.LogInfo($"[Coop] Down! Respawn in {RespawnLeft:0}s");
        }

        // enemies whose HP reached 0 through synced damage but that the game never killed
        private static float _nextSweep;
        private static readonly Dictionary<IntPtr, float> _zeroSince = new();
        private static void ZombieSweep()
        {
            if (Time.unscaledTime < _nextSweep) return;
            _nextSweep = Time.unscaledTime + 0.2f;
            var om = OpponentsManager.I;
            if (om == null || om.activeOpponents == null) return;
            var list = om.activeOpponents;
            var zombies = new List<OpponentBehavior>();
            var seen = new HashSet<IntPtr>();
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                if (b == null || b.dead || b.deathSequencePlaying || b.health == null) continue;
                if (b.health.hp > 0f) continue;
                if (BossSync.IsBoss(b)) continue;   // bosses sit at 0 HP while switching stages - never "sweep" them
                seen.Add(b.Pointer);
                if (!_zeroSince.TryGetValue(b.Pointer, out var t0)) { _zeroSince[b.Pointer] = Time.unscaledTime; continue; }
                if (Time.unscaledTime - t0 > 0.25f) zombies.Add(b);
            }
            foreach (var k in new List<IntPtr>(_zeroSince.Keys)) if (!seen.Contains(k)) _zeroSince.Remove(k);
            foreach (var z in zombies)
            {
                _zeroSince.Remove(z.Pointer);
                ApplyingRemote = !Net.IsHost; // host kills are broadcast by the Die patch; clients just clean up
                try { if (!z.CheckDeath() && !z.dead) z.Die(); Stats.ZombiesKilled++; }
                catch (Exception e) { Plugin.Log.LogWarning("zombie: " + e.Message); }
                finally { ApplyingRemote = false; }
            }
        }

        /// <summary>Some game paths end the run without Player.Die - in co-op 0 HP always means "down".</summary>
        private static void ZeroHpGuard()
        {
            if (Downed || AllowDefeat || Time.unscaledTime - _levelStartTime < 3f) return;
            var mm = MainManager.I;
            if (mm == null || (mm.gameState != GameState.play && mm.gameState != GameState.boss)) return;
            var s = Save;
            if (s == null || s.hp > 0f) return;
            s.hp = 1f;
            if (AnyTeammateAlive()) GoDown(); else TeamWipe(true);
        }

        // downed look: the model blinks (the game's shaders ignore color tints)
        private static GameObject _blinkRoot;
        public static void SetLocalGray(bool down)
        {
            try
            {
                if (down) { var root = Visuals.RigRoot(); _blinkRoot = root != null ? root.gameObject : null; }
                if (_blinkRoot != null) Blink.Set(_blinkRoot, down);
                if (!down) _blinkRoot = null;
            }
            catch (Exception e) { Plugin.Log.LogWarning("blink: " + e.Message); }
        }

        // (legacy) hide / show our own gunner
        private static readonly List<Renderer> _hidden = new();
        private static bool _localHidden;
        public static void SetLocalVisible(bool visible)
        {
            try
            {
                if (!visible)
                {
                    if (_localHidden) return; // already hidden - don't overwrite the list with nothing
                    _localHidden = true;
                    var pm = PlayerMovement.I;
                    if (pm == null) return;
                    _hidden.Clear();
                    foreach (var r in pm.GetComponentsInChildren<Renderer>(true))
                        if (r != null && r.enabled) { r.enabled = false; _hidden.Add(r); }
                }
                else
                {
                    foreach (var r in _hidden) if (r != null) r.enabled = true;
                    _hidden.Clear();
                    _localHidden = false;
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("visibility: " + e.Message); }
        }

        private static void DownedUpdate(float dt)
        {
            if (_graceLeft > 0f)
            {
                _graceLeft -= dt;
                if (_graceLeft <= 0f) Player.invincible = false;
            }
            if (!Downed) return;

            if (PlayerWeapon.I != null) PlayerWeapon.I.preventShooting = true;
            if (Save != null && Save.hp < 1f) Save.hp = 1f;
            KeepAlive();

            if (!AnyTeammateAlive())
            {
                TeamWipe(true);
                return;
            }

            RespawnLeft -= dt;
            if (RespawnLeft <= 0f) Respawn();
        }

        /// <summary>Undo the game's own "player died" state (flag, defeat/cinematic state, frozen time).</summary>
        private static void KeepAlive()
        {
            if (Player.dead) Player.dead = false;
            var mm = MainManager.I;
            if (mm != null && (mm.gameState == GameState.defeat || mm.gameState == GameState.cinematic) && !AllowDefeat)
            {
                mm.gameState = mm.currentBoss != null ? GameState.boss : GameState.play;
                if (Time.timeScale < 0.99f) Time.timeScale = 1f;
            }
        }

        public static void RespawnNowIfDown()
        {
            if (Downed) { RespawnLeft = 0f; Respawn(); }
        }

        private static void Respawn()
        {
            Downed = false;
            KeepAlive();
            SetLocalGray(false);
            if (Save != null) Save.hp = Mathf.Max(1f, Player.MaxHP() * TeamSettings.RespawnHp);
            if (PlayerWeapon.I != null) PlayerWeapon.I.preventShooting = false;
            _graceLeft = 2f; // short invulnerability after respawn
            Player.invincible = true;
            KeepAlive();
            Plugin.Log.LogInfo("[Coop] Respawned");
        }

        public static void TeamWipe(bool broadcast)
        {
            if (AllowDefeat) return;
            Plugin.Log.LogInfo("[Coop] Everyone is down - run over");
            if (broadcast) { Net.Begin(Msg.GameOver); Net.SendAll(true); }
            AllowDefeat = true;
            Downed = false;
            Player.invincible = false;
            if (Save != null) Save.hp = 0f;
            try { Player.Die(); } catch (Exception e) { Plugin.Log.LogWarning("Die failed: " + e.Message); MainManager.I?.Defeat(); }
        }

        // ---------------- outgoing ----------------
        private static void SendState()
        {
            var w = Net.Begin(Msg.PlayerState);
            var pm = PlayerMovement.I;
            var s = Save;
            bool inRun = InRun;
            w.Write(pm != null ? pm.transform.position.x : 0f);
            w.Write(s != null ? s.hp : 0f);
            w.Write(inRun ? SafeMaxHp() : 1f);
            w.Write(Downed);
            w.Write(RespawnLeft);
            w.Write(MainManager.I != null ? MainManager.I.distanceTraveled : 0f);
            w.Write(s != null ? s.currentLevel : 0);
            w.Write(s != null ? s.currentStage : 0);
            w.Write((inRun || BossBeaten) && !AllowDefeat);   // on the victory screen we still count as alive
            w.Write((byte)Plugin.PlayerColor.Value);
            w.Write(LobbyRoom.LocalReady);
            w.Write(LobbyRoom.LocalRoom);
            w.Write((byte)(ChoiceSync.LocalChoosing ? 1 : 0));
            w.Write(CatacombsVote.LocalVote ?? "");
            Net.SendAll(false);
        }

        private static float SafeMaxHp()
        {
            try { return Player.MaxHP(); } catch { return 1f; }
        }

        public static void SendDamage(OpponentBehavior b, float amount, bool contact)
        {
            var w = Net.Begin(Msg.Damage);
            WriteRef(w, b);
            w.Write(amount); w.Write(contact);
            Net.SendAll(true);
            Stats.DamageSent++;
        }

        public static void SendKill(OpponentBehavior b)
        {
            Stats.KillsSent++;
            var w = Net.Begin(Msg.Kill);
            WriteRef(w, b);
            Net.SendAll(true);
        }

        private static void SendEnemyHp()
        {
            var om = OpponentsManager.I;
            if (om == null || om.activeOpponents == null) return;
            var list = om.activeOpponents;
            var w = Net.Begin(Msg.EnemyHp);
            var items = new List<OpponentBehavior>();
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                if (b != null && !b.dead && b.health != null && !BossSync.IsBoss(b)) items.Add(b);
            }
            w.Write((ushort)Math.Min(items.Count, 2000));
            for (int i = 0; i < items.Count && i < 2000; i++)
            {
                var b = items[i];
                WriteRef(w, b);
                w.Write(b.health.hp);
            }
            Net.SendAll(true);
        }

        // ---------------- enemy references ----------------
        // Enemies are addressed by the host-assigned network id when they have one (unique, identical on every
        // machine); bosses and anything without an id fall back to segment/increment/slot.
        private const long IdKeyFlag = 1L << 62;

        private static void WriteRef(BinaryWriter w, OpponentBehavior b)
        {
            if (Spawns.TryGetId(b, out ushort id)) { w.Write((byte)1); w.Write(id); }
            else { w.Write((byte)0); w.Write(b.segmentID); w.Write(b.incrementID); w.Write(b.slotID); }
        }

        private static OpponentBehavior ReadRef(BinaryReader r, out long pendingKey)
        {
            if (r.ReadByte() == 1)
            {
                ushort id = r.ReadUInt16();
                pendingKey = IdKeyFlag | id;
                var b = Spawns.ById(id);
                return b != null && !b.dead ? b : null;
            }
            pendingKey = Key(r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
            return FindEnemy(pendingKey);
        }

        // ---------------- incoming ----------------
        public static void OnMessage(ulong from, Msg type, BinaryReader r)
        {
            Net.Peers.TryGetValue(from, out var peer);
            switch (type)
            {
                case Msg.PlayerState:
                    if (peer == null) return;
                    peer.X = r.ReadSingle(); peer.Hp = r.ReadSingle(); peer.MaxHp = r.ReadSingle();
                    peer.Downed = r.ReadBoolean(); peer.RespawnLeft = r.ReadSingle();
                    peer.Distance = r.ReadSingle(); peer.Level = r.ReadInt32(); peer.Stage = r.ReadInt32();
                    peer.InRun = r.ReadBoolean();
                    peer.Color = r.ReadByte();
                    peer.Ready = r.ReadBoolean();
                    peer.Room = r.ReadString();
                    peer.Picks = r.ReadByte();
                    peer.Vote = r.ReadString();
                    if (Plugin.SyncDistance.Value && !Net.IsHost && from == SteamApi.LobbyOwner(Net.Lobby)) FollowHostDistance(peer);
                    break;

                case Msg.Damage:
                {
                    var e = ReadRef(r, out long key);
                    float amount = r.ReadSingle();
                    bool contact = r.ReadBoolean();
                    if (!InRun || PauseSync.LobbyPaused) return;
                    Stats.DamageRecv++;
                    if (e == null) { Stats.DamageNoTarget++; _pendingDamage[key] = (_pendingDamage.TryGetValue(key, out var d) ? d : 0f) + amount; return; }
                    Stats.DamageApplied++;
                    ApplyRemoteDamage(e, amount, contact);
                    break;
                }

                case Msg.Kill:
                {
                    var e = ReadRef(r, out long key);
                    if (!InRun) return;
                    Stats.KillsRecv++;
                    if (e == null) { Stats.KillsNoTarget++; _pendingKill.Add(key); return; }
                    ForceKill(e);
                    break;
                }

                case Msg.EnemyHp:
                {
                    int n = r.ReadUInt16();
                    if (!InRun) return;
                    for (int i = 0; i < n; i++)
                    {
                        var e = ReadRef(r, out _);
                        float hostHp = r.ReadSingle();
                        if (e == null || e.health == null) continue;
                        // host is authoritative, but never heal an enemy we hit a moment ago
                        if (e.health.hp > hostHp + 0.5f)
                        {
                            e.health.hp = hostHp;
                            try { e.health.RefreshHealthAmountDisplay(); } catch { }
                            if (hostHp <= 0f) ForceKill(e);
                        }
                    }
                    break;
                }

                case Msg.GameOver:
                    if (InRun && !BossBeaten) TeamWipe(false);
                    break;

                case Msg.Phase:
                    Phases.OnPhase(from, r);
                    break;

                case Msg.PhaseRequest:
                    Phases.OnRequest(r);
                    break;

                case Msg.Gold:
                    Economy.OnGold(from, r);
                    break;

                case Msg.Item:
                    Economy.OnItem(from, r);
                    break;

                case Msg.BossKilled:
                    BossSync.OnHostBossKilled(r.ReadByte());
                    break;

                case Msg.BossHp: BossSync.OnBossHp(r); break;
                case Msg.BossDamage: BossSync.OnBossDamage(r); break;
                case Msg.BossDie: BossSync.OnBossDie(r); break;

                case Msg.Settings: TeamSettings.OnMessage(from, r); break;
                case Msg.BossStack: BossSync.OnStack(r); break;
                case Msg.RoomMove: CatacombsVote.OnRoomMove(r); break;
                case Msg.RoomSync: CatacombsVote.OnRoomSync(r); break;
                case Msg.DebugBoss: r.ReadBoolean(); if (!Net.IsHost && InRun) BossSync.SkipToBoss(false); break;

                case Msg.TeamHit:
                {
                    float amount = r.ReadSingle();
                    if (!InRun || Downed || PauseSync.LobbyPaused) return;
                    Stats.TeamHitsRecv++;
                    ApplyingTeamHit = true;
                    try { Player.TakeDamage(amount, false, null); }
                    catch (Exception ex) { Plugin.Log.LogWarning("team hit: " + ex.Message); }
                    finally { ApplyingTeamHit = false; }
                    break;
                }

                case Msg.Pause:
                    PauseSync.OnMessage(r.ReadBoolean());
                    break;

                case Msg.Spawn:
                    if (!Net.IsHost) Spawns.OnMessage(r);
                    break;

                case Msg.EnemyPos:
                    if (!Net.IsHost) Spawns.OnPositions(r);
                    break;

                case Msg.HostAction:
                    HostFlow.OnMessage(from, r);
                    break;

                case Msg.Skeleton:
                case Msg.Pose:
                case Msg.Shots:
                    Visuals.OnMessage(from, type, r);
                    break;
            }
        }

        private static void FollowHostDistance(Peer host)
        {
            var mm = MainManager.I;
            var s = Save;
            if (mm == null || s == null || !InRun || !host.InRun) return;
            if (host.Level != s.currentLevel || host.Stage != s.currentStage) return;
            float diff = host.Distance - mm.distanceTraveled;
            if (Mathf.Abs(diff) < 0.3f) return;
            // big gap (loaded later) -> jump; small drift -> ease in
            mm.distanceTraveled += Mathf.Abs(diff) > 5f ? diff : diff * 0.25f;
        }

        public static void ApplyRemoteDamage(OpponentBehavior e, float amount, bool contact)
        {
            if (e == null || e.dead || e.health == null) return;
            ApplyingRemote = true;
            try
            {
                var h = e.health;
                float before = h.hp;
                // the game's full non-bullet hit: armor/shields, HP, hit numbers, death check
                e.HandleNonBulletDamage(contact ? DamageType.melee : DamageType.bullet, amount, false);
                if (!e.dead && h.hp >= before - 0.001f)
                {
                    // that path didn't take HP off (some enemy types) - do it ourselves
                    h.hp = Mathf.Max(0f, before - amount);
                    try { e.DamageFeedback(amount, DamageType.bullet, e.transform.position); } catch { }
                    h.RefreshHealthAmountDisplay();
                    e.CheckDeath();
                }
                else h.RefreshHealthAmountDisplay();
                if (!e.dead && h.hp <= 0f && !e.deathSequencePlaying && !BossSync.IsBoss(e)) { if (!e.CheckDeath() && !e.dead) e.Die(); }
            }
            catch (Exception ex) { Plugin.Log.LogWarning("remote damage: " + ex.Message); }
            finally { ApplyingRemote = false; }
        }

        public static void ForceKillPublic(OpponentBehavior e) => ForceKill(e);

        private static void ForceKill(OpponentBehavior e)
        {
            if (e == null || e.dead || e.health == null) return;
            ApplyingRemote = true;
            try
            {
                e.health.hp = 0f;
                if (!e.CheckDeath()) e.Die();
            }
            catch (Exception ex) { Plugin.Log.LogWarning("force kill: " + ex.Message); }
            finally { ApplyingRemote = false; }
        }

        /// <summary>An enemy just spawned locally - apply anything the others already did to it.</summary>
        public static void OnEnemySpawned(OpponentBehavior b)
        {
            if (!Net.Active || b == null) return;
            foreach (long key in new[] { Key(b), Spawns.TryGetId(b, out ushort id) ? (IdKeyFlag | id) : long.MinValue })
            {
                if (key == long.MinValue) continue;
                if (_pendingKill.Remove(key)) { _pendingDamage.Remove(key); ForceKill(b); return; }
                if (_pendingDamage.TryGetValue(key, out var dmg)) { _pendingDamage.Remove(key); ApplyRemoteDamage(b, dmg, false); }
            }
        }
    }
}
