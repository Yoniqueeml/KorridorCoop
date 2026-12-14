using UnityEngine;

namespace KorridorCoop
{
    /// <summary>Sync counters, written to the log every 5 s while in a lobby (for debugging test sessions).</summary>
    internal static class Stats
    {
        public static int ClientKillsSent, SplitHits, TeamHitsRecv, StaleRemoved;
        public static int DamageSent, DamageRecv, DamageApplied, DamageNoTarget;
        public static int KillsSent, KillsRecv, KillsNoTarget;
        public static int SpawnsSent, SpawnsRecv, SpawnsMade, SpawnsFailed;
        public static int PoseChangedSent, PoseEntriesRecv, ZombiesKilled, PosEntriesRecv, PosErrN;
        public static float PosErrSum;
        private static float _next;

        public static void Update()
        {
            if (!Net.Active || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 5f;
            if (!Coop.InRun) return;
            var om = OpponentsManager.I;
            int enemies = om != null && om.activeOpponents != null ? om.activeOpponents.Count : -1;
            var root = Visuals.RigRoot();
            var pm = PlayerMovement.I;
            string pos = root != null ? $"rig({root.position.x:0.00},{root.position.z:0.00})" : "rig(-)";
            if (pm != null) pos += $" pm({pm.transform.position.x:0.00},{pm.transform.position.z:0.00})";
            Plugin.Log.LogInfo($"[Stats] host={Net.IsHost} enemies={enemies} dmg sent/recv/applied/miss={DamageSent}/{DamageRecv}/{DamageApplied}/{DamageNoTarget} clientKills={ClientKillsSent} splitHits={SplitHits} teamHitsRecv={TeamHitsRecv} staleRemoved={StaleRemoved} " +
                               $"kills sent/recv/miss={KillsSent}/{KillsRecv}/{KillsNoTarget} spawns sent/recv/made/fail={SpawnsSent}/{SpawnsRecv}/{SpawnsMade}/{SpawnsFailed} " +
                               $"pose changed-sent/recv={PoseChangedSent}/{PoseEntriesRecv} zombies={ZombiesKilled} {pos}");
            if (!Net.IsHost)
            {
                Plugin.Log.LogInfo($"[Stats] enemy sync: host-controlled={Spawns.ClientControlled} pos entries recv={PosEntriesRecv} " +
                                   $"avg gap to host={(PosErrN > 0 ? PosErrSum / PosErrN : 0f):0.00}m");
                PosErrSum = 0f; PosErrN = 0;
            }
            var d = Visuals.DiagLine();
            if (d != null) Plugin.Log.LogInfo("[Stats] " + d);
        }
    }
}
