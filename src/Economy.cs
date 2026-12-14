using System;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KorridorCoop
{
    /// <summary>
    /// Gold: same income, separate wallets.
    ///  * In a run every kill's gold is earned by everyone: the host forwards each gold gain (base amount) and every
    ///    client earns it through the game's own GainGold - so each player's own gold bonuses still apply.
    ///    Clients don't earn run gold on their own (the same kills would count twice).
    ///  * Spending is personal: what you buy in the shop comes out of your own gold only.
    ///  * Outside a run (catacombs treasure etc.) everyone earns for themselves.
    ///  * Items: individual unless SharedItems is on.
    /// </summary>
    internal static class Economy
    {
        private static bool _remote;          // applying the host's income - don't suppress it

        private static bool Active => Net.Active && Plugin.SharedEconomy.Value;
        private static bool SceneSettled => Time.timeSinceLevelLoad > 3f; // ignore save-restore at scene load
        private static bool InMain => SceneManager.GetActiveScene().name == "Main";

        // ---------------- gold ----------------
        public static void Update() { }

        /// <returns>true if this gain should be sent to the teammates after it runs (host, in a run).</returns>
        public static bool ShouldForwardGain(float amount, out bool runOriginal)
        {
            runOriginal = true;
            if (!Active || _remote || !InMain || amount <= 0f) return false;
            if (Net.IsHost) return true;
            runOriginal = false;   // client: run gold comes from the host's kills (same kills, no double income)
            return false;
        }

        public static void ForwardDelta(float amount)
        {
            if (!Active || !Net.IsHost || amount <= 0f) return;
            var w = Net.Begin(Msg.Gold);
            w.Write((byte)2);          // 2 = income: earn this (base amount) too
            w.Write(amount);
            Net.SendAll(true);
        }

        public static void OnLocalSpend(float amount) { }   // personal wallet: nothing to sync

        public static void OnGold(ulong from, BinaryReader r)
        {
            byte kind = r.ReadByte();
            float v = r.ReadSingle();
            if (!Active || Net.IsHost || kind != 2 || from != SteamApi.LobbyOwner(Net.Lobby)) return;
            if (!Coop.InRun || v <= 0f) return;
            _remote = true;
            try { Player.GainGold(v); }
            catch (Exception e) { Plugin.Log.LogWarning("[Economy] income: " + e.Message); }
            finally { _remote = false; }
        }

        // ---------------- items ----------------
        public static void OnLocalItem(string itemID)
        {
            if (!Active || !Plugin.SharedItems.Value || _remote || string.IsNullOrEmpty(itemID) || !SceneSettled) return;
            var w = Net.Begin(Msg.Item);
            w.Write(itemID);
            Net.SendAll(true);
            Plugin.Log.LogInfo("[Economy] Shared item " + itemID);
        }

        public static void OnItem(ulong from, BinaryReader r)
        {
            string itemID = r.ReadString();
            if (!Active || !Plugin.SharedItems.Value) return;
            Net.Peers.TryGetValue(from, out var p);
            _remote = true;
            try
            {
                Player.GetItem(itemID);
                Ui.Toast($"{p?.Name ?? "Teammate"} picked up: {itemID}", 2.5f);
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[Economy] item {itemID}: {e.Message}"); }
            finally { _remote = false; }
        }
    }
}
