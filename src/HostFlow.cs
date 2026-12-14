using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KorridorCoop
{
    /// <summary>
    /// The lobby leader drives every scene change; everyone else follows.
    ///  * Client buttons that would start/leave a level are blocked with a hint.
    ///  * Whenever the host's game loads a scene (menu, catacombs, level - via any GoToSceneCoroutine),
    ///    the scene name + host level/stage + "new run" flag is broadcast.
    ///  * Clients load that scene directly (after aligning their run save to the host's), regardless of
    ///    which screen they are on. Clients that join while the host is already in a level are pulled in too.
    /// </summary>
    internal static class HostFlow
    {
        public enum Action : byte
        {
            MenuPlay = 1, MenuDescend = 2, MenuNewGame = 3,
            CatacombsNextLevel = 4,
            Restart = 5, RestartFromEnd = 6, RestartFromPause = 7,
            GoToCatacombs = 8,
        }

        // host side
        private static bool _newRunPending;
        private static readonly HashSet<ulong> _syncedPeers = new();

        // client side
        private static bool _following;
        private static float _ignoreGatesUntil;

        // ---------------- buttons ----------------
        /// <summary>Prefix gate for level start/leave buttons. Returns false to block the original.</summary>
        public static bool Gate(Action a)
        {
            if (!Net.Active || _following || Time.unscaledTime < _ignoreGatesUntil) return true;
            if (Net.IsHost)
            {
                if (a == Action.MenuNewGame || a == Action.Restart || a == Action.RestartFromEnd || a == Action.RestartFromPause)
                    _newRunPending = true;
                return true;
            }
            Ui.Toast("Only the lobby leader can do that - the game follows the leader");
            return false;
        }

        // ---------------- host: scene state broadcast (polling, no hooks on scene loading) ----------------
        private static int _runId = 1;
        private static IntPtr _lastMain;
        private static float _nextBroadcast;
        private static string _lastSentScene = "";

        public static void OnSceneRequested(string scene) { } // kept for compatibility, no longer hooked

        public static void Update()
        {
            if (!Net.Active || !Net.IsHost) return;
            string scene = SceneManager.GetActiveScene().name;
            var mm = MainManager.I;
            var s = Coop.Save;
            if (scene == "Main" && mm != null && mm.Pointer != _lastMain)
            {
                _lastMain = mm.Pointer;
                bool fresh = _newRunPending || (s != null && s.currentLevel == 0 && s.totalDistance < 1f);
                if (fresh) _runId++;
                _newRunPending = false;
            }
            bool changed = scene != _lastSentScene;
            foreach (var id in Net.Peers.Keys) if (!_syncedPeers.Contains(id)) changed = true;
            if (!changed && Time.unscaledTime < _nextBroadcast) return;
            _nextBroadcast = Time.unscaledTime + 2f;
            _lastSentScene = scene;
            _syncedPeers.Clear();
            foreach (var id in Net.Peers.Keys) _syncedPeers.Add(id);
            if (scene == "Init") return;
            var w = Net.Begin(Msg.HostAction);
            w.Write(scene);
            w.Write(s != null ? s.currentLevel : 0);
            w.Write(s != null ? s.currentStage : 0);
            w.Write(_runId);
            Net.SendAll(true);
        }

        // ---------------- client: follow ----------------
        private static int _followedRun = -1;

        public static void OnMessage(ulong from, BinaryReader r)
        {
            string scene = r.ReadString();
            int level = r.ReadInt32(), stage = r.ReadInt32(), runId = r.ReadInt32();
            if (Net.IsHost || from != SteamApi.LobbyOwner(Net.Lobby)) return;

            var s = Coop.Save;
            string current = SceneManager.GetActiveScene().name;
            if (current == "Init") return;
            bool sameScene = current == scene;
            bool sameLevel = s != null && s.currentLevel == level && s.currentStage == stage;
            if (_followedRun < 0 && sameScene && (scene != "Main" || sameLevel)) { _followedRun = runId; return; } // joined in place
            bool newRun = _followedRun >= 0 && runId != _followedRun && scene == "Main";
            if (sameScene && (scene != "Main" || (sameLevel && !newRun))) return;

            Plugin.Log.LogInfo($"[HostFlow] Following leader to '{scene}' (level {level}, stage {stage}, new run {newRun})");
            Ui.Toast("Following the leader...");
            _following = true;
            try
            {
                if (newRun)
                {
                    try { Data.ResetGameSave(); } catch (Exception e) { Plugin.Log.LogWarning("ResetGameSave: " + e.Message); }
                    try { Player.StartNewGame(); } catch (Exception e) { Plugin.Log.LogWarning("StartNewGame: " + e.Message); }
                }
                s = Coop.Save;
                if (s != null)
                {
                    s.currentLevel = level;
                    s.currentStage = stage;
                    if (IsGameplayScene(scene)) s.started = true;
                }
                var sf = Data.saveFile;
                if (sf != null) { sf.playedTutorial = true; sf.playedOnce = true; }
                _followedRun = runId;
                _ignoreGatesUntil = Time.unscaledTime + 3f;
                SceneManager.LoadScene(scene);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[HostFlow] follow failed: " + e); }
            finally { _following = false; }
        }

        // build scenes: Init, Menu, Main (the corridor run), Catacombs (between levels)
        private static bool IsGameplayScene(string scene) => scene == "Main";
    }
}
