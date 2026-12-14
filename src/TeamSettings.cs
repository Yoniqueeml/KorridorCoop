using System.IO;
using UnityEngine;

namespace KorridorCoop
{
    /// <summary>
    /// Difficulty / respawn settings for the lobby. The leader edits them in the co-op menu (saved to its config);
    /// everyone else uses the leader's values (sent on change and every 2 s), so enemy HP etc. match on all machines.
    /// </summary>
    internal static class TeamSettings
    {
        private static bool _haveHost;
        private static float _hHp, _hCount, _hResp, _hRespHp, _hBoss;
        private static float _nextSend;

        private static bool UseHost => Net.Active && !Net.IsHost && _haveHost;

        public static float HpPer => UseHost ? _hHp : Plugin.HpPerExtraPlayer.Value;
        public static float CountPer => UseHost ? _hCount : Plugin.CountPerExtraPlayer.Value;
        public static float RespawnSeconds => UseHost ? _hResp : Plugin.RespawnSeconds.Value;
        public static float RespawnHp => UseHost ? _hRespHp : Plugin.RespawnHpFraction.Value;
        public static float BossPer => UseHost ? _hBoss : Plugin.BossToughPerPlayer.Value;
        public static float BossDamageFactor(int players) => 1f / (1f + Mathf.Max(0f, BossPer) * Mathf.Max(0, players - 1));

        public static bool CanEdit => !Net.Active || Net.IsHost;

        public static void Set(int which, float v)
        {
            if (!CanEdit) return;
            switch (which)
            {
                case 0: Plugin.HpPerExtraPlayer.Value = Mathf.Clamp(v, 0f, 3f); break;
                case 1: Plugin.CountPerExtraPlayer.Value = Mathf.Clamp(v, 0f, 2f); break;
                case 2: Plugin.RespawnSeconds.Value = Mathf.Clamp(v, 5f, 120f); break;
                case 3: Plugin.RespawnHpFraction.Value = Mathf.Clamp(v, 0.1f, 1f); break;
                case 4: Plugin.BossToughPerPlayer.Value = Mathf.Clamp(v, 0f, 3f); break;
            }
            _nextSend = 0f;   // send right away
        }

        public static void Update()
        {
            if (!Net.Active) { _haveHost = false; return; }
            if (!Net.IsHost || Time.unscaledTime < _nextSend) return;
            _nextSend = Time.unscaledTime + 2f;
            var w = Net.Begin(Msg.Settings);
            w.Write(Plugin.HpPerExtraPlayer.Value);
            w.Write(Plugin.CountPerExtraPlayer.Value);
            w.Write(Plugin.RespawnSeconds.Value);
            w.Write(Plugin.RespawnHpFraction.Value);
            w.Write(Plugin.BossToughPerPlayer.Value);
            Net.SendAll(true);
        }

        public static void OnMessage(ulong from, BinaryReader r)
        {
            float a = r.ReadSingle(), b = r.ReadSingle(), c = r.ReadSingle(), d = r.ReadSingle(), e = r.ReadSingle();
            if (Net.IsHost || from != SteamApi.LobbyOwner(Net.Lobby)) return;
            bool changed = !_haveHost || a != _hHp || b != _hCount || c != _hResp || d != _hRespHp || e != _hBoss;
            _hHp = a; _hCount = b; _hResp = c; _hRespHp = d; _hBoss = e; _haveHost = true;
            if (changed) Plugin.Log.LogInfo($"[Settings] from leader: enemy HP +{a:P0}/player, count +{b:P0}/player, respawn {c:0}s at {d:P0} HP");
        }
    }
}
