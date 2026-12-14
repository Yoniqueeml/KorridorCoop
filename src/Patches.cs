using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace KorridorCoop
{
    internal static class Patches
    {
        [ThreadStatic] private static int _dieDepth;

        public static void Apply(Harmony h)
        {
            // --- shared seed: identical levels for everyone ---
            Patch(h, typeof(LevelManager), "Setup", prefix: nameof(LevelSetup_Prefix));
            // (shared-seed level generation removed in 0.6.2: the host spawns all enemies, reseeding only disturbed the game)

            // --- difficulty scaling ---
            Patch(h, typeof(OpponentsManager), "SpawnAllOpponentsFromConfig", prefix: nameof(SpawnAll_Prefix), postfix: nameof(SpawnAll_Postfix));
            Patch(h, typeof(OpponentHealth), "SetMaxHP", prefix: nameof(SetMaxHP_Prefix), postfix: nameof(SetMaxHP_Postfix));
            Patch(h, typeof(OpponentHealth_Joan), "SetMaxHP", prefix: nameof(SetMaxHP_Prefix), postfix: nameof(SetMaxHP_Postfix));

            // --- damage sync (base + every override) ---
            foreach (var t in new[] { typeof(OpponentHealth), typeof(OpponentHealth_MaxDamage), typeof(OpponentHealth_Pot),
                                      typeof(OpponentHealth_Priest_Shadow), typeof(OpponentHealth_Priest_Teleport),
                                      typeof(OpponentHealth_Shield), typeof(OpponentHealth_Stacks) })
                Patch(h, t, "TakeDamage", prefix: nameof(EnemyTakeDamage_Prefix), postfix: nameof(EnemyTakeDamage_Postfix));

            // --- host-authoritative kills ---
            foreach (var t in new[] { typeof(OpponentBehavior), typeof(OpponentBehavior_Boss), typeof(OpponentBehavior_Boss_Split),
                                      typeof(OpponentBehavior_Gargoyle), typeof(OpponentBehavior_Priest), typeof(OpponentBehavior_Splitter) })
                Patch(h, t, "Die", prefix: nameof(EnemyDie_Prefix), postfix: nameof(EnemyDie_Postfix));
            Patch(h, typeof(OpponentsManager), "SpawnOpponentDirectly", prefix: nameof(SpawnDirectly_Prefix), postfix: nameof(SpawnDirectly_Postfix));
            Patch(h, typeof(OpponentBehavior), "HandlePlayerCollision", prefix: nameof(DownedNoContact_Prefix), postfix: nameof(ContactDone_Postfix));
            Patch(h, typeof(OpponentBehavior_Boss_Split), "HandlePlayerCollision", prefix: nameof(DownedNoContact_Prefix), postfix: nameof(ContactDone_Postfix));
            Patch(h, typeof(OpponentBehavior), "HandleNonBulletDamage", prefix: nameof(DownedNoHit_Prefix));
            // --- host-authoritative spawning: clients don't spawn on their own ---
            foreach (var m in new[] { "SpawnSegmentOpponents", "SpawnEpiphanyMobs", "SpawnFromOperation", "SpawnTeleportImps",
                                      "TrySpawnOpponentInFrontOfSlot", "SpreadImp" })
                Patch(h, typeof(OpponentsManager), m, prefix: nameof(ClientSpawnBlock_Prefix));
            Patch(h, typeof(OpponentsManager), "SpawnOpponent", prefix: nameof(SpawnOpponent_Prefix));
            // --- pause for everyone ---
            Patch(h, typeof(MainManager), "Pause", prefix: nameof(Pause_Prefix));


            // --- only the lobby leader starts levels; others follow automatically ---
            Patch(h, typeof(MenuManager), "ClickPlay", prefix: nameof(LobbyDoor_Prefix));
            // --- rune choice after a boss: wait for everyone ---
            Patch(h, typeof(PermanentRuneChoiceManager), "ClickPicker", prefix: nameof(RunePick_Prefix), postfix: nameof(RunePick_Postfix));
            // --- bosses: the host decides when the fight is won ---
            Patch(h, typeof(MainManager), "OnBossKilled", prefix: nameof(BossKilled_Prefix));
            Patch(h, typeof(MainManager), "IncreaseBossKillCount", prefix: nameof(BossStack_Prefix), postfix: nameof(BossStack_Postfix));
            Patch(h, typeof(MainManager), "StartEndGameSequence", prefix: nameof(EndSequence_Prefix));
            Patch(h, typeof(EndGameUI), "DisplayDemoVictory", prefix: nameof(DemoVictory_Prefix));
            Patch(h, typeof(MenuManager), "ClickDescend", prefix: nameof(Gate_MenuDescend));
            Patch(h, typeof(MenuManager), "StartNewGame", prefix: nameof(Gate_MenuNewGame));
            Patch(h, typeof(CatacombsManager), "NextLevel", prefix: nameof(CatacombsDoor_Prefix));
            Patch(h, typeof(CatacombsDoor), "Click", prefix: nameof(CatacombsRoomDoor_Prefix));
            // (scene changes are mirrored by polling in HostFlow.Update - patching scene loading crashed on restart)

            // --- teammate visuals: every shot ---
            Patch(h, typeof(PlayerCannon), "Fire", prefix: nameof(CannonFire_Prefix), postfix: nameof(CannonFire_Postfix));

            // --- team phases (Epiphany / Forgiveness) ---
            Patch(h, typeof(MainManager), "StartEpiphany", prefix: nameof(EpiphanyStart_Prefix));
            Patch(h, typeof(MainManager), "StopEpiphany", prefix: nameof(EpiphanyStop_Prefix));
            Patch(h, typeof(MainManager), "StartForgiveness", prefix: nameof(Forgiveness_Prefix));

            // --- shared gold & shared items/buffs ---
            Patch(h, typeof(Player), "GainGold", prefix: nameof(GainGold_Prefix), postfix: nameof(GainGold_Postfix));
            Patch(h, typeof(Player), "SpendMoney", prefix: nameof(SpendMoney_Prefix));
            Patch(h, typeof(Player), "GetItem", postfix: nameof(GetItem_Postfix));

            // --- player death -> downed / respawn ---
            Patch(h, typeof(Player), "Die", prefix: nameof(PlayerDie_Prefix));
            Patch(h, typeof(Player), "MaxHP", postfix: nameof(TestMaxHp_Postfix));
            Patch(h, typeof(Player), "TakeDamage", prefix: nameof(PlayerTakeDamage_Prefix));
            Patch(h, typeof(MainManager), "Defeat", prefix: nameof(Defeat_Prefix));

            // --- game bug: stats code reads bonus totals before a run has filled them (spams errors in menus) ---
            Patch(h, typeof(Player), "HolyCooldown", prefix: nameof(HolyCooldown_Prefix));
        }

        private static void Patch(Harmony h, Type type, string method, string prefix = null, string postfix = null)
        {
            try
            {
                var target = AccessTools.Method(type, method);
                if (target == null) { Plugin.Log.LogWarning($"[Patch] {type.Name}.{method} not found"); return; }
                var self = typeof(Patches);
                h.Patch(target,
                    prefix: prefix == null ? null : new HarmonyMethod(self.GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic)),
                    postfix: postfix == null ? null : new HarmonyMethod(self.GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic)));
            }
            catch (Exception e) { Plugin.Log.LogError($"[Patch] {type.Name}.{method}: {e}"); }
        }

        // ================= seed =================
        private static void LevelSetup_Prefix()
        {
            Coop.OnLevelSetup();

        }

        private static void GenerateInitial_Prefix()
        {
            if (Net.Active) UnityEngine.Random.InitState(Coop.LevelSeed(0));
        }

        private static void GenerateNext_Prefix(LevelManager __instance)
        {
            if (Net.Active) UnityEngine.Random.InitState(Coop.LevelSeed(__instance.segmentCount + 1));
        }

        // ================= difficulty =================
        private static void SpawnAll_Prefix(OpponentSpawnParameters __0, out Vector2 __state)
        {
            __state = __0 != null ? __0.amounts : default;
            if (__0 == null || !Net.Active || !Net.IsHost || Coop.LevelPlayers <= 1 || TeamSettings.CountPer <= 0f) return;
            // only scale real head-counts (e.g. 3..6); curve-driven / fractional parameters are left untouched
            if (__0.SpawnsByCurve() || __state.x < 1f || __state.y < 1f) return;
            float m = Coop.CountMultiplier(Coop.LevelPlayers);
            __0.amounts = new Vector2(Mathf.Ceil(__state.x * m), Mathf.Ceil(__state.y * m));
        }

        private static void SpawnAll_Postfix(OpponentSpawnParameters __0, Vector2 __state)
        {
            if (__0 != null) __0.amounts = __state; // config asset is shared - always restore
        }

        private static void SetMaxHP_Prefix(OpponentHealth __instance, out float __state)
        {
            __state = __instance.hp;
        }

        private static void SetMaxHP_Postfix(OpponentHealth __instance, float __state)
        {
            if (!Net.Active || Coop.LevelPlayers <= 1) return;
            // bosses keep their own HP (their stage logic depends on it) - they take less damage instead
            if (BossSync.IsBoss(__instance.behavior)) { Plugin.LogOnce("bossnoscale", "[Boss] boss HP not scaled - boss damage reduction used instead"); return; }
            float mult = Coop.HpMultiplier(Coop.LevelPlayers);
            bool wasFull = __instance.hp >= __instance.maxHp - 0.01f || __state <= 0f;
            __instance.maxHp *= mult;
            if (wasFull) __instance.hp = __instance.maxHp;
            __instance.displayedHP = __instance.hp;
        }

        // ================= damage sync =================
        // a downed player deals no damage at all (melee contact, auras, bats...) - teammates' synced hits still apply
        private static bool EnemyTakeDamage_Prefix(OpponentHealth __instance, ref float __0, ref float __result)
        {
            // test mode (skip-to-boss): every hit does at least TestDamage (outermost call only, not remote hits)
            if (BossSync.TestMode && Coop.DamageDepth == 0 && !Coop.ApplyingRemote && __0 > 0f && __0 < BossSync.TestDamage)
                __0 = BossSync.TestDamage;
            if (Net.Active && Coop.DamageDepth == 0 && !Coop.ApplyingRemote && __0 > 0f && Coop.LevelPlayers > 1)
            {
                try { if (BossSync.IsBoss(__instance.behavior)) __0 *= TeamSettings.BossDamageFactor(Coop.LevelPlayers); } catch { }
            }
            Coop.DamageDepth++;
            if (Net.Active && Coop.Downed && !Coop.ApplyingRemote) { __result = 0f; return false; }
            return true;
        }

        private static void EnemyTakeDamage_Postfix(OpponentHealth __instance, float __0, bool __1, float __result)
        {
            if (--Coop.DamageDepth > 0) return;          // inner base call of an override
            Coop.DamageDepth = 0;
            if (!Net.Active || Coop.ApplyingRemote || Coop.Downed || __0 <= 0f) return;
            var b = __instance.behavior;
            if (b == null) return;
            if (BossSync.IsBoss(b)) { BossSync.DiagHits++; BossSync.DiagDmg += __result; BossSync.SendDamage(b, __instance, __result > 0f ? __result : __0); return; }
            Coop.SendDamage(b, __0, __1);
        }

        public static int EnemyDeathDepth => _dieDepth;

        private static bool EnemyDie_Prefix(OpponentBehavior __instance)
        {
            if (_dieDepth > 0) { _dieDepth++; return true; }
            if (!BossSync.DieAllowed(__instance)) { _dieDepth++; return false; }
            _dieDepth++;
            if (!Net.Active || __instance == null || __instance.dead) return true;
            if (Net.IsHost) { if (BossSync.IsBoss(__instance)) BossSync.SendDie(__instance); else Coop.SendKill(__instance); }
            // a client killed a host-controlled monster (melee, contact...): tell the host so it dies everywhere
            else if (!Coop.ApplyingRemote && Spawns.TryGetId(__instance, out _)) { Coop.SendKill(__instance); Stats.ClientKillsSent++; }
            return true;
        }

        private static void EnemyDie_Postfix() { if (_dieDepth > 0) _dieDepth--; }

        // a monster's contact hit goes to the nearest player(s) on the lane; players side by side split the damage
        private static bool DownedNoContact_Prefix(OpponentBehavior __instance)
        {
            if (!Net.Active) return true;
            return !(Coop.Downed && !Net.IsHost);   // host keeps colliding while down: its hits go to the teammates
        }

        private static void ContactDone_Postfix() => Coop.ContactDamageScale = 1f;
        private static bool DownedNoHit_Prefix() => !(Net.Active && Coop.Downed && !Coop.ApplyingRemote);

        private static bool ClientSpawnBlock_Prefix() => !Spawns.ClientBlocked;

        private static bool SpawnOpponent_Prefix(OpponentConfig __0) => !Spawns.ClientBlocked || Spawns.IsBoss(__0);

        private static bool SpawnDirectly_Prefix(OpponentConfig __0, ref OpponentBehavior __result)
        {
            if (!Spawns.ClientBlocked || Spawns.IsBoss(__0)) return true;
            __result = null;
            return false;
        }

        // co-op: the pause menu never stops the game (for anyone). Leave via F6 -> "Exit to main menu".
        // co-op: losing window focus (alt-tab, screenshots) never pauses
        private static bool Pause_Prefix()
        {
            if (Net.Active && !PauseSync.Remote && !Application.isFocused) return false; // teammate pauses always apply
            return true;
        }

        // co-op: anyone opening the pause menu pauses the whole lobby, resuming resumes everyone


        private static void SpawnDirectly_Postfix(OpponentBehavior __result)
        {
            if (__result != null) Coop.OnEnemySpawned(__result);
        }

        // ================= host-only level start =================
        private static bool Gate_MenuPlay() => HostFlow.Gate(HostFlow.Action.MenuPlay);
        private static bool LobbyDoor_Prefix() => LobbyRoom.ClickPlay_Prefix();
        private static void RunePick_Prefix(PermanentRuneChoiceManager __instance, out bool __state) => ChoiceSync.ClickPicker_Prefix(__instance, out __state);
        private static void RunePick_Postfix(PermanentRuneChoiceManager __instance, int __0, bool __state) => ChoiceSync.ClickPicker_Postfix(__instance, __0, __state);
        private static bool CatacombsDoor_Prefix() => LobbyRoom.NextLevel_Prefix();
        private static bool CatacombsRoomDoor_Prefix(CatacombsDoor __instance) => CatacombsVote.Click_Prefix(__instance);
        private static bool BossKilled_Prefix() => BossSync.OnBossKilled_Prefix();
        private static bool BossStack_Prefix() => BossSync.IncreaseKillCount_Prefix();
        private static void BossStack_Postfix() => BossSync.IncreaseKillCount_Postfix();
        private static bool EndSequence_Prefix() => BossSync.EndSequence_Prefix();
        private static bool DemoVictory_Prefix() => BossSync.DemoVictory_Prefix();
        private static bool Gate_MenuDescend() => HostFlow.Gate(HostFlow.Action.MenuDescend);
        private static bool Gate_MenuNewGame() => HostFlow.Gate(HostFlow.Action.MenuNewGame);
        private static bool Gate_CatacombsNextLevel() => HostFlow.Gate(HostFlow.Action.CatacombsNextLevel);
        private static bool Gate_Restart() => HostFlow.Gate(HostFlow.Action.Restart);
        private static bool Gate_RestartFromEnd() => HostFlow.Gate(HostFlow.Action.RestartFromEnd);
        private static bool Gate_RestartFromPause() => HostFlow.Gate(HostFlow.Action.RestartFromPause);
        private static bool Gate_GoToCatacombs() => HostFlow.Gate(HostFlow.Action.GoToCatacombs);
        private static void SceneRequested_Prefix(string __0)
        {
            try { HostFlow.OnSceneRequested(__0); } catch (Exception e) { Plugin.Log.LogWarning("scene sync: " + e.Message); }
        }

        // ================= shots =================
        private static void CannonFire_Prefix(out int __state)
        {
            __state = 0;
            try { var bm = BulletManager.I; if (bm != null && bm.activeBullets != null) __state = bm.activeBullets.Count; } catch { }
        }

        private static void CannonFire_Postfix(PlayerCannon __instance, int __state)
        {
            try { Visuals.OnLocalCannonFired(__instance, __state); } catch (Exception e) { Plugin.Log.LogWarning("shot sync: " + e.Message); }
        }

        // ================= phases =================
        private static bool EpiphanyStart_Prefix() => Phases.Gate(Phases.Kind.EpiphanyStart);
        private static bool EpiphanyStop_Prefix() => Phases.Gate(Phases.Kind.EpiphanyStop);
        private static bool Forgiveness_Prefix() => Phases.Gate(Phases.Kind.ForgivenessStart);

        // ================= economy =================
        private static bool GainGold_Prefix(float __0, ref float __result, out bool __state)
        {
            __state = Economy.ShouldForwardGain(__0, out bool runOriginal);
            if (!runOriginal) __result = 0f;
            return runOriginal;
        }
        private static void GainGold_Postfix(float __0, bool __state) { if (__state) Economy.ForwardDelta(__0); }
        private static void SpendMoney_Prefix(float __0) => Economy.OnLocalSpend(__0);
        private static void GetItem_Postfix(string __0) => Economy.OnLocalItem(__0);

        // ================= player death =================
        private static void TestMaxHp_Postfix(ref float __result)
        {
            if (BossSync.TestMode && __result < BossSync.TestPlayerHp) __result = BossSync.TestPlayerHp;
        }

        private static bool PlayerDie_Prefix()
        {
            if (!Net.Active || Coop.AllowDefeat) return true;
            if (Coop.BossBeaten) return false;
            if (BossSync.BossIsKilling()) { Plugin.Log.LogInfo("[Boss] the boss reached the team - run over"); Coop.TeamWipe(true); return false; }
            if (Coop.Downed) return false;
            if (!Coop.AnyTeammateAlive())
            {
                Coop.TeamWipe(true);      // calls Player.Die again with AllowDefeat = true
                return false;
            }
            Coop.GoDown();
            return false;
        }

        // co-op: a lethal hit never kills - it leaves the player at 1 HP and "down" (gray, no damage dealt/taken)
        private static bool PlayerTakeDamage_Prefix(ref float __0, ref float __result, OpponentBehavior __2)
        {
            if (!Net.Active || Coop.AllowDefeat) return true;
            if (BossSync.BossIsKilling()) { Plugin.Log.LogInfo("[Boss] the boss reached the team - run over"); Coop.TeamWipe(true); __result = 0f; return false; }
            if (Coop.BossBeaten) { __result = 0f; return false; }   // boss already beaten: leftovers can't hurt / end the run
            if (__2 != null && __0 > 0f && !Coop.ApplyingTeamHit && Spawns.TryGetId(__2, out _))
            {
                if (Net.IsHost)
                {
                    // host decides who a monster's hit lands on: nearest player(s), split evenly
                    var peers = new List<(ulong id, float share)>();
                    float share = Coop.HostShares(__2, peers);
                    foreach (var p in peers) Coop.SendTeamHit(p.id, __0 * p.share);
                    if (peers.Count > 0) { Stats.SplitHits++; Plugin.LogOnce("split", $"[Coop] contact hit shared: host x{share:0.##}, teammates {peers.Count}"); }
                    if (share <= 0f) { __result = 0f; return false; }
                    __0 *= share;
                    Coop.ContactHandled = true;
                }
                else if (Mathf.Abs(__2.transform.position.z - (PlayerMovement.I != null ? PlayerMovement.I.transform.position.z : 0f)) <= 3f)
                {
                    // client hit by a monster right here: if the leader stands with us, the leader's game shares
                    // this hit (it arrives as a team hit) - otherwise it's ours, take it like in the normal game
                    if (Coop.LeaderOverlaps()) { __result = 0f; return false; }
                    // other (non-leader) players right next to us get hit by the same monster in their own games:
                    // only one of the group (lowest id) takes the hit and splits it with the rest
                    foreach (var id in Coop.OverlappingTeammates())
                        if (id < Net.Me) { __result = 0f; return false; }
                }
            }
            if (Coop.Downed) { __result = 0f; return false; }
            if (__0 > 0f && !Coop.ApplyingTeamHit && !Coop.ContactHandled)
            {
                // overlapping hitboxes: ANY damage (shots, traps, zones...) is split evenly between us
                var group = Coop.OverlappingTeammates();
                if (group.Count > 0)
                {
                    float part = __0 / (group.Count + 1);
                    foreach (var id in group) Coop.SendTeamHit(id, part);
                    __0 = part;
                    Stats.SplitHits++;
                    Plugin.LogOnce("splitany", $"[Coop] overlapping teammates: damage split {group.Count + 1} ways");
                }
            }
            Coop.ContactHandled = false;
            var s = Coop.Save;
            if (s != null && __0 > 0f && s.hp - __0 <= 0f)
            {
                if (!Coop.AnyTeammateAlive()) return true;   // last one standing: real damage, real death -> run over
                s.hp = 1f;
                Coop.GoDown();
                __result = 0f;
                return false;
            }
            return true;
        }

        private static bool HolyCooldown_Prefix(ref float __result)
        {
            try
            {
                var list = Player.bonusTypeAmounts;
                if (list == null || list.Count == 0) { __result = 0f; return false; }
            }
            catch { }
            return true;
        }

        private static bool Defeat_Prefix()
        {
            if (!Net.Active || Coop.AllowDefeat) return true;
            if (Coop.BossBeaten) { Plugin.LogOnce("nodefeatwin", "[Coop] defeat ignored - the boss is already beaten"); return false; }
            if (BossSync.BossIsKilling()) { Plugin.Log.LogInfo("[Boss] the boss reached the team - run over"); Coop.TeamWipe(true); return false; }
            if (!Coop.AnyTeammateAlive()) return true;
            if (!Coop.Downed) Coop.GoDown(); // the game tried to end the run some other way: we're just down
            return false;
        }
    }
}
