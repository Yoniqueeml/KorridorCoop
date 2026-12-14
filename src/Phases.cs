using System;
using System.IO;
using UnityEngine;

namespace KorridorCoop
{
    /// <summary>
    /// Team-wide special phases (Epiphany, Forgiveness): the whole lobby enters and leaves them together.
    /// The host starts/stops them for everyone; a client that would trigger one asks the host instead.
    /// Entering a phase respawns everyone who is down.
    /// </summary>
    internal static class Phases
    {
        public enum Kind : byte { EpiphanyStart = 1, EpiphanyStop = 2, ForgivenessStart = 3 }

        private static bool _applying;

        /// <summary>Prefix gate. Returns false to block the local call.</summary>
        public static bool Gate(Kind k)
        {
            if (!Net.Active || _applying) return true;
            if (Net.IsHost)
            {
                Send(k);
                if (k != Kind.EpiphanyStop) Coop.RespawnNowIfDown();
                return true;
            }
            if (k == Kind.EpiphanyStop) return true; // timers end it on their own as well
            var w = Net.Begin(Msg.PhaseRequest);
            w.Write((byte)k);
            Net.SendAll(true);
            Plugin.Log.LogInfo($"[Phases] Asking the leader to start {k}");
            return false;
        }

        private static void Send(Kind k)
        {
            Net.Begin(Msg.Phase).Write((byte)k);
            Net.SendAll(true);
            Plugin.Log.LogInfo($"[Phases] Host: {k}");
        }

        public static void OnPhase(ulong from, BinaryReader r)
        {
            var k = (Kind)r.ReadByte();
            if (Net.IsHost || from != SteamApi.LobbyOwner(Net.Lobby)) return;
            Apply(k);
        }

        public static void OnRequest(BinaryReader r)
        {
            var k = (Kind)r.ReadByte();
            if (!Net.IsHost) return;
            Plugin.Log.LogInfo($"[Phases] Teammate triggered {k}");
            var mm = MainManager.I;
            if (mm == null || !Coop.InRun) return;
            try
            {
                if (k == Kind.EpiphanyStart) mm.StartEpiphany();      // runs our gate -> broadcast + respawns
                else if (k == Kind.ForgivenessStart) mm.StartForgiveness();
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Phases] " + e.Message); }
        }

        private static void Apply(Kind k)
        {
            var mm = MainManager.I;
            if (mm == null || !Coop.InRun) return;
            _applying = true;
            try
            {
                if (k != Kind.EpiphanyStop) Coop.RespawnNowIfDown();
                switch (k)
                {
                    case Kind.EpiphanyStart: mm.StartEpiphany(); break;
                    case Kind.EpiphanyStop: mm.StopEpiphany(); break;
                    case Kind.ForgivenessStart: mm.StartForgiveness(); break;
                }
                Plugin.Log.LogInfo($"[Phases] Following leader: {k}");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[Phases] {k}: {e.Message}"); }
            finally { _applying = false; }
        }
    }
}
