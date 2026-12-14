using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace KorridorCoop
{
    [BepInPlugin(Guid, "KORRIDOR Co-op", Version)]
    public class Plugin : BasePlugin
    {
        private static readonly System.Collections.Generic.HashSet<string> _onceKeys = new();
        public static void LogOnce(string key, string msg) { if (_onceKeys.Add(key)) Log.LogInfo(msg); }

        public const string Guid = "mark.korridor.coop";
        public const string Version = "0.21.0";

        internal static new ManualLogSource Log;
        internal static ConfigEntry<float> RespawnSeconds, RespawnHpFraction, HpPerExtraPlayer, CountPerExtraPlayer;
        internal static ConfigEntry<bool> ShowGhosts, SyncDistance, HostSpawns, NoPauseInCoop, SharedEconomy, SharedItems;
        internal static ConfigEntry<float> NameTagHeight;
        internal static ConfigEntry<float> ShareDistance;
        internal static ConfigEntry<string> PlayerName;
        internal static ConfigEntry<string> UiFont;
        internal static ConfigEntry<bool> OwnHighlight;
        internal static ConfigEntry<float> BossToughPerPlayer;
        internal static ConfigEntry<int> PlayerColor;
        internal static ConfigEntry<bool> ShowOwnMarker;

        public override void Load()
        {
            Log = base.Log;

            RespawnSeconds = Config.Bind("Co-op", "RespawnSeconds", 25f,
                "Seconds a dead player waits before respawning (teammates must survive meanwhile).");
            RespawnHpFraction = Config.Bind("Co-op", "RespawnHpFraction", 0.5f,
                "Fraction of max HP a player respawns with.");
            HpPerExtraPlayer = Config.Bind("Difficulty", "EnemyHpScalePerExtraPlayer", 0.5f,
                "Enemy HP bonus per extra player. 0.5 => 2p x1.5, 3p x2, 4p x2.5");
            CountPerExtraPlayer = Config.Bind("Difficulty", "EnemyCountBonusPerExtraPlayer", 0f,
                "Extra enemies per extra player (0 = same horde as single player). 0.25 => 2p x1.25");
            ShowGhosts = Config.Bind("Visual", "ShowTeammates", true, "Show the other players' gunners in your corridor.");
            HostSpawns = Config.Bind("Co-op", "HostSpawnsEnemies", true,
                "Enemies are spawned by the lobby leader and copied to everyone (identical hordes).");
            NoPauseInCoop = Config.Bind("Co-op", "NoPauseOnFocusLoss", true, "Alt-tab / screenshots never pause co-op (the pause menu pauses the whole lobby).");
            SharedEconomy = Config.Bind("Co-op", "SharedGold", true, "Same gold income for everyone (kills pay every player), but each player spends their own gold.");
            SharedItems = Config.Bind("Co-op", "SharedItems", false,
                "Every pickup/rune/shop item goes to the whole team (off = everyone keeps their own buffs).");
            PlayerColor = Config.Bind("Visual", "PlayerColor", 0, "Your highlight color (0-5), chosen in the F6 menu.");
            ShowOwnMarker = Config.Bind("Visual", "ShowOwnMarker", true, "Marker in your color above your own gunner.");
            PlayerName = Config.Bind("Visual", "PlayerName", "", "Your name in co-op (empty = Steam name). Can be changed in the co-op menu.");
            BossToughPerPlayer = Config.Bind("Difficulty", "BossToughnessPerExtraPlayer", 1f, "Bosses keep their HP; each extra player makes them take less damage: damage x 1/(1 + this*(players-1)).");
            OwnHighlight = Config.Bind("Visual", "OwnHighlight", true, "Colored ring + glow around your own character (only you see it).");
            UiFont = Config.Bind("Visual", "UiFont", "", "Force a game font for the co-op menu by (part of) its name; empty = pick automatically.");
            ShareDistance = Config.Bind("Coop", "DamageShareDistance", 0.4f, "Players closer than this (across the corridor) overlap: any damage one of them takes is split evenly between them.");
            NameTagHeight = Config.Bind("Visual", "NameTagHeight", 2.6f, "Height of teammate name tags above their gunner.");
            SyncDistance = Config.Bind("Co-op", "FollowHostDistance", true,
                "Gently pull your corridor progress toward the host's. Turn on if players drift apart.");

            ClassInjector.RegisterTypeInIl2Cpp<CoopBehaviour>();
            AddComponent<CoopBehaviour>();

            Net.OnMessage += Coop.OnMessage;
            Patches.Apply(new Harmony(Guid));

            Log.LogInfo($"KORRIDOR Co-op {Version} loaded. Press F6 for the co-op menu.");
        }
    }

    public class CoopBehaviour : MonoBehaviour
    {
        public CoopBehaviour(IntPtr ptr) : base(ptr) { }

        private void Update()
        {
            try
            {
                if (Hotkey())
                {
                    Ui.MenuOpen = !Ui.MenuOpen;
                    Plugin.Log.LogInfo("Co-op menu " + (Ui.MenuOpen ? "opened" : "closed"));
                }
                Ui.HandleTyping();
                Coop.DamageDepth = 0;
                Coop.Update();
            }
            catch (Exception e) { LogOnce("Update", e); }
        }

        private void LateUpdate()
        {
            try { Blink.Update(); } catch (Exception e) { LogOnce("Blink", e); }
            // separate blocks: a visuals problem must never stop enemy position sync
            try { Spawns.ClientLateUpdate(); }
            catch (Exception e) { LogOnce("EnemySync", e); }
            try { Visuals.LateUpdate(); }
            catch (Exception e) { LogOnce("Visuals", e); }
            try { OwnHalo.LateUpdate(); } catch (Exception e) { LogOnce("halo", e); }
        }

        private void OnGUI()
        {
            try { Ui.Draw(); }
            catch (Exception e) { LogOnce("OnGUI", e); }
        }

        // the same exception every frame would flood the log - report each distinct one once
        private static readonly System.Collections.Generic.HashSet<string> _logged = new();
        private static void LogOnce(string where, Exception e)
        {
            string key = where + ":" + e.GetType().Name + ":" + e.Message + ":" + (e.StackTrace ?? "").Length;
            if (_logged.Add(key)) Plugin.Log.LogError($"[{where}] {e}");
        }

        private void OnApplicationQuit() => Net.Leave();

        private static bool Hotkey()
        {
            try
            {
                var kb = UnityEngine.InputSystem.Keyboard.current;
                if (kb != null) return kb.f6Key.wasPressedThisFrame;
            }
            catch { }
            try { return Input.GetKeyDown(KeyCode.F6); } catch { return false; }
        }
    }
}
