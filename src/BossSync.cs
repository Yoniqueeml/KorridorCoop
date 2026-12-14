using System.Collections.Generic;
using UnityEngine;

namespace KorridorCoop
{
    /// <summary>
    /// Bosses are host-authoritative on clients: a client's boss can't die / end the fight on its own
    /// (its HP is held at >= 1) - it dies when the host's boss dies, and "victory" only comes from the host.
    /// </summary>
    internal static class BossSync
    {
        private static float _allowUntil = -1f;
        private static float _hostKilledAt = -1f;
        private static bool _calledLocally, _demoShownLocally;
        private static byte _hostKind;

        public static bool ClientLocked => Net.Active && !Net.IsHost && Plugin.HostSpawns.Value;
        public static bool Allowed => Coop.ApplyingRemote || Time.unscaledTime < _allowUntil;

        public static bool IsBoss(OpponentBehavior b)
        {
            try
            {
                if (b == null) return false;
                if (b.TryCast<OpponentBehavior_Boss>() != null) return true;
                var mm = MainManager.I;
                if (mm != null && mm.currentBoss != null && mm.currentBoss.Pointer == b.Pointer) return true;
                var cfg = b.pool != null ? b.pool.config : null;
                return Spawns.IsBoss(cfg);
            }
            catch { return false; }
        }

        /// <summary>A boss has reached us and is killing the player (its "clap") - in solo that ends the run.</summary>
        public static bool BossIsKilling()
        {
            try
            {
                foreach (var b in Bosses())
                {
                    var bb = b.TryCast<OpponentBehavior_Boss>();
                    if (bb != null && bb.killingPlayer) return true;
                }
            }
            catch { }
            return false;
        }

        // ---- test: skip to the level's boss (leader's button, everyone at once) ----
        public static bool CanSkipToBoss
        {
            get { try { return Net.Active && Net.IsHost && Coop.InRun && LevelManager.I != null && !LevelManager.I.spawnedBoss && MainManager.I.currentBoss == null; } catch { return false; } }
        }

        public static bool TestMode;
        public const float TestDamage = 250f;
        public const float TestPlayerHp = 5000f;

        public static void SkipToBoss(bool broadcast)
        {
            TestMode = true;
            Ui.Toast($"TEST MODE: {TestDamage:0}+ damage per hit, {TestPlayerHp:0} HP", 5f);
            try { var s = Coop.Save; if (s != null && !Coop.Downed) s.hp = TestPlayerHp; } catch { }
            if (broadcast) { Net.Begin(Msg.DebugBoss).Write(true); Net.SendAll(true); }
            try
            {
                var lm = LevelManager.I;
                if (lm == null) return;
                if (lm.spawnedBoss) { Plugin.Log.LogInfo("[Boss] test: boss already spawned"); return; }
                Plugin.Log.LogInfo("[Boss] test: spawning the level's boss in front of the player");
                lm.SpawnBossInFrontOfPlayer();
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("[Boss] test spawn failed: " + e.Message); }
        }

        // ---- patches ----
        public static bool DieAllowed(OpponentBehavior b)
        {
            if (!ClientLocked || Allowed || !IsBoss(b)) return true;
            Plugin.LogOnce("bossdie", "[Boss] client boss death held until the host's boss dies");
            return false;
        }

        public static bool OnBossKilled_Prefix()
        {
            if (!Net.Active) return true;
            if (Net.IsHost) { SendKind(1); return true; }
            if (!ClientLocked || Allowed) { _calledLocally = true; return true; }
            Plugin.LogOnce("bosswin", "[Boss] client victory held until the host wins");
            return false;
        }

        public static bool EndSequence_Prefix() => !ClientLocked || Allowed || !Coop.InRun;

        /// <summary>The demo's "Victory!" screen: on a client only after the host got it.</summary>
        public static bool DemoVictory_Prefix()
        {
            if (!Net.Active) return true;
            if (Net.IsHost) { SendKind(2); return true; }
            if (!ClientLocked || Allowed) { _demoShownLocally = true; return true; }
            Plugin.Log.LogInfo("[Boss] client demo victory held until the host wins");
            return false;
        }

        private static void SendKind(byte kind)
        {
            Net.Begin(Msg.BossKilled).Write(kind);
            Net.SendAll(true);
            Plugin.Log.LogInfo("[Boss] host " + (kind == 2 ? "demo victory" : "boss killed") + " -> lobby");
        }

        // ---- network ----
        public static void OnHostBossKilled(byte kind)
        {
            if (Net.IsHost || !Coop.InRun) return;
            Plugin.Log.LogInfo("[Boss] host: " + (kind == 2 ? "demo victory" : "boss killed"));
            _allowUntil = Time.unscaledTime + 30f;
            _hostKilledAt = Time.unscaledTime;
            _hostKind = kind;
            _calledLocally = false; _demoShownLocally = false;
            foreach (var b in Bosses()) Coop.ForceKillPublic(b);
        }

        /// <summary>Client, every frame in a run.</summary>
        // ---- team boss stacks: the leader's game counts them, every teammate gets the same stack ----
        public static bool ApplyingStack;

        public static bool IncreaseKillCount_Prefix()
        {
            if (!Net.Active || Net.IsHost || ApplyingStack || !Plugin.HostSpawns.Value) return true;
            Plugin.LogOnce("stackheld", "[Boss] boss stacks come from the leader's game");
            return false;   // a teammate's own game doesn't count stacks - the leader's count is the team's
        }

        public static void IncreaseKillCount_Postfix()
        {
            if (!Net.Active || !Net.IsHost) return;
            int n = 0; try { n = MainManager.I.bossKillCount; } catch { }
            Net.Begin(Msg.BossStack).Write(n); Net.SendAll(true);
            Plugin.Log.LogInfo($"[Boss] team stack -> lobby (count {n})");
        }

        public static void OnStack(System.IO.BinaryReader r)
        {
            int hostCount = r.ReadInt32();
            if (Net.IsHost || !Coop.InRun) return;
            var mm = MainManager.I;
            if (mm == null) return;
            ApplyingStack = true;
            try
            {
                int guard = 0;
                // catch up to the leader's count (normally exactly one step)
                do { mm.IncreaseBossKillCount(); } while (mm.bossKillCount < hostCount && ++guard < 10);
                Plugin.Log.LogInfo($"[Boss] team stack from the leader (count {mm.bossKillCount})");
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("[Boss] stack: " + e.Message); }
            finally { ApplyingStack = false; }
        }

        // ---- diagnostics: what the boss is doing, every 2 s while one is alive ----
        public static int DiagHits; public static float DiagDmg;
        private static float _nextDiag;

        private static void Diag()
        {
            if (Time.unscaledTime < _nextDiag) return;
            _nextDiag = Time.unscaledTime + 2f;
            foreach (var b in Bosses())
            {
                try
                {
                    var h = b.health;
                    var bb = b.TryCast<OpponentBehavior_Boss>();
                    var mm = MainManager.I;
                    string sp = "";
                    try
                    {
                        if (bb != null && bb.impSpawner != null)
                        {
                            var s = bb.impSpawner;
                            int alive = 0;
                            if (s.currentOpponents != null) for (int i = 0; i < s.currentOpponents.Count; i++) { var o = s.currentOpponents[i]; if (o != null && !o.dead) alive++; }
                            sp = $" spawner(phase {s.phaseCount}, t {s.t:0.0}, imps alive {alive}/{(s.currentOpponents != null ? s.currentOpponents.Count : 0)})";
                        }
                    }
                    catch { }
                    Plugin.Log.LogInfo($"[BossDiag] {(Net.IsHost ? "host" : "client")} {NameOf(b)} hp {h.hp:0}/{h.maxHp:0} shown {h.displayedHP:0}"
                        + $" untargetable {b.untargetable} blocksDmg {b.blocksDamage} blocksBullets {b.blocksBullets} stunT {b.stunT:0.0}"
                        + (bb != null ? $" animPhase {bb.animationPhase} cower {bb.coweringStage} killing {bb.killingPlayer}" : "")
                        + (mm != null ? $" bossT {mm.bossT:0.0} kills {mm.bossKillCount} dying {mm.bossDying}" : "")
                        + sp + $" | hits {DiagHits} dmg {DiagDmg:0} (2s)");
                }
                catch (System.Exception e) { Plugin.LogOnce("bossdiagfail", "[BossDiag] " + e.Message); }
            }
            DiagHits = 0; DiagDmg = 0f;
        }

        // ---- the boss dies / changes stage by its *shown* HP: never let that number get stuck above the real HP ----
        private static float _nextDeathCheck;

        private static void KeepShownHp()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            foreach (var b in Bosses())
            {
                foreach (var h in Healths(b))
                {
                    if (h == null) continue;
                    float diff = h.displayedHP - h.hp;
                    if (diff > 0.5f)
                    {
                        float step = Mathf.Max(3000f, diff * 3f) * dt;
                        h.displayedHP = Mathf.Max(h.hp, h.displayedHP - step);
                        try { h.RefreshHealthAmountDisplay(); } catch { }
                    }
                    else if (diff < -0.5f && h.hp >= h.maxHp - 0.5f) h.displayedHP = h.hp;   // refilled for the next stage
                }
                // shown HP reached 0 on the leader's game: let the game run its own check - while the boss timer runs that's
                // a stack (X) + HP refill (sent to the whole team, see IncreaseBossKillCount), after the timer it's the death
                if (!Net.IsHost || b.dead || Time.unscaledTime < _nextDeathCheck) continue;
                var mh = b.health;
                if (mh != null && mh.hp <= 0f && mh.displayedHP < 1f)
                {
                    _nextDeathCheck = Time.unscaledTime + 0.3f;
                    try { b.CheckDeath(); } catch (System.Exception e) { Plugin.LogOnce("bosscd", "[Boss] check: " + e.Message); }
                    Plugin.LogOnce("bossstage_" + Time.frameCount / 600, $"[Boss] shown HP reached 0 - game death/stage check (kills {MainManager.I?.bossKillCount})");
                }
            }
        }

        public static void Update()
        {
            if (Coop.InRun) { Diag(); KeepShownHp(); }
            if (Net.Active && Net.IsHost && Coop.InRun && Time.unscaledTime >= _nextHpSend) SendHp();
            if (!ClientLocked || !Coop.InRun) { _hostKilledAt = -1f; return; }
            // (no HP clamping: a client's boss HP simply mirrors the host's, see OnBossHp)
            // host won but the local game never reached its own victory: trigger it
            if (_hostKilledAt > 0f && Time.unscaledTime - _hostKilledAt > 2.5f)
            {
                _hostKilledAt = -1f;
                try
                {
                    if (_hostKind == 2) { if (!_demoShownLocally) EndGameUI.I?.DisplayDemoVictory(); }
                    else if (!_calledLocally) MainManager.I?.OnBossKilled();
                }
                catch (System.Exception e) { Plugin.Log.LogWarning("boss victory: " + e.Message); }
            }
        }

        // ================= boss identity / HP / damage =================
        // bosses are spawned by each game itself (no host net id): matched by config name + order
        private static string NameOf(OpponentBehavior b)
        {
            try { var c = b.pool != null ? b.pool.config : null; if (c != null) return c.name; } catch { }
            return b.name;
        }

        private static void WriteBoss(System.IO.BinaryWriter w, OpponentBehavior b)
        {
            string n = NameOf(b);
            int idx = 0;
            foreach (var o in Bosses()) { if (o.Pointer == b.Pointer) break; if (NameOf(o) == n) idx++; }
            w.Write(n); w.Write((byte)idx);
        }

        private static OpponentBehavior ReadBoss(System.IO.BinaryReader r)
        {
            string n = r.ReadString(); int idx = r.ReadByte();
            var list = Bosses();
            int want = idx;
            foreach (var o in list) if (NameOf(o) == n && want-- == 0) return o;
            // names can differ between the two games (config vs object name): with a single boss, it's that one
            if (list.Count == 1)
            {
                Plugin.LogOnce("bossname_" + n, $"[Boss] matched teammate's boss '{n}' to ours '{NameOf(list[0])}'");
                return list[0];
            }
            if (list.Count > 1 && idx < list.Count) return list[idx];
            return null;
        }

        /// <summary>
        /// The boss's health bars, in a fixed order on every machine: its main health (the game keeps it in
        /// behavior.health - not necessarily on a child object), the right half of a split boss, then any others.
        /// </summary>
        private static OpponentHealth[] Healths(OpponentBehavior b)
        {
            var res = new List<OpponentHealth>();
            void Add(OpponentHealth h)
            {
                if (h == null) return;
                foreach (var o in res) if (o.Pointer == h.Pointer) return;
                res.Add(h);
            }
            try { Add(b.health); } catch { }
            try { var sp = b.TryCast<OpponentBehavior_Boss_Split>(); if (sp != null) Add(sp.rightHealth); } catch { }
            try { foreach (var h in b.GetComponentsInChildren<OpponentHealth>(true)) Add(h); } catch { }
            if (res.Count == 0) Plugin.LogOnce("bossnohp_" + NameOf(b), "[Boss] no health found on " + NameOf(b));
            else Plugin.LogOnce("bosshp_n_" + NameOf(b), $"[Boss] {NameOf(b)}: {res.Count} health bar(s), main {res[0].hp:0}/{res[0].maxHp:0}");
            return res.ToArray();
        }

        private static float _nextHpSend;
        private static void SendHp()
        {
            _nextHpSend = Time.unscaledTime + 0.2f;
            var list = Bosses();
            if (list.Count == 0) return;
            Plugin.LogOnce("bosshp_" + NameOf(list[0]), $"[Boss] syncing HP of {NameOf(list[0])} ({list.Count} boss object(s))");
            var w = Net.Begin(Msg.BossHp);
            w.Write((byte)list.Count);
            foreach (var b in list)
            {
                WriteBoss(w, b);
                var hs = Healths(b);
                w.Write((byte)hs.Length);
                foreach (var h in hs) w.Write(h != null ? h.hp : 0f);
            }
            Net.SendAll(false);
        }

        public static void OnBossHp(System.IO.BinaryReader r)
        {
            int n = r.ReadByte();
            for (int i = 0; i < n; i++)
            {
                var b = ReadBoss(r);
                int hc = r.ReadByte();
                var hs = b != null && !b.dead ? Healths(b) : null;
                for (int k = 0; k < hc; k++)
                {
                    float hp = r.ReadSingle();
                    if (Net.IsHost || hs == null || k >= hs.Length || hs[k] == null) continue;
                    if (Mathf.Abs(hs[k].hp - hp) > 0.01f)
                    {
                        hs[k].hp = hp;        // host is the truth, both up and down
                        try { hs[k].RefreshHealthAmountDisplay(); } catch { }
                    }
                }
                if (b == null) Plugin.LogOnce("bossmiss", "[Boss] host boss not found here (yet)");
            }
        }

        public static void SendDamage(OpponentBehavior b, OpponentHealth h, float amount)
        {
            if (amount <= 0f) return;
            var hs = Healths(b);
            int hi = System.Array.IndexOf(hs, h);
            if (hi < 0) for (int k = 0; k < hs.Length; k++) if (hs[k] != null && hs[k].Pointer == h.Pointer) { hi = k; break; }
            var w = Net.Begin(Msg.BossDamage);
            WriteBoss(w, b);
            w.Write((byte)Mathf.Max(0, hi));
            w.Write(amount);
            Net.SendAll(true);
        }

        public static void OnBossDamage(System.IO.BinaryReader r)
        {
            var b = ReadBoss(r);
            int hi = r.ReadByte();
            float amount = r.ReadSingle();
            if (b == null || b.dead || !Coop.InRun || PauseSync.LobbyPaused) return;
            var hs = Healths(b);
            if (hi >= hs.Length || hs[hi] == null) return;
            var h = hs[hi];
            h.hp = Mathf.Max(0f, h.hp - amount);
            try { h.RefreshHealthAmountDisplay(); } catch { }
            if (Net.IsHost && h.hp <= 0f)
            {
                // let the game decide: for a boss with stages this starts the next stage instead of dying
                try { b.CheckDeath(); } catch (System.Exception e) { Plugin.Log.LogWarning("boss death check: " + e.Message); }
            }
        }

        public static void SendDie(OpponentBehavior b)
        {
            var w = Net.Begin(Msg.BossDie);
            WriteBoss(w, b);
            Net.SendAll(true);
            Plugin.Log.LogInfo("[Boss] host boss Die -> lobby (" + NameOf(b) + ")");
        }

        public static void OnBossDie(System.IO.BinaryReader r)
        {
            var b = ReadBoss(r);
            if (Net.IsHost || b == null) return;
            Plugin.Log.LogInfo("[Boss] host boss died -> killing ours (" + NameOf(b) + ")");
            Coop.ForceKillPublic(b);
        }

        private static List<OpponentBehavior> Bosses()
        {
            var res = new List<OpponentBehavior>();
            // some bosses are not in the opponents list at all - the game keeps them in MainManager.currentBoss
            try
            {
                var cb = MainManager.I != null ? MainManager.I.currentBoss : null;
                if (cb != null && !cb.dead) res.Add(cb);
            }
            catch { }
            var om = OpponentsManager.I;
            if (om == null || om.activeOpponents == null) return res;
            var list = om.activeOpponents;
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                if (b == null || b.dead || !IsBoss(b)) continue;
                bool dup = false;
                foreach (var o in res) if (o.Pointer == b.Pointer) { dup = true; break; }
                if (!dup) res.Add(b);
            }
            return res;
        }
    }
}
