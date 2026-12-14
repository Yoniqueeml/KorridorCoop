using UnityEngine;

namespace KorridorCoop
{
    /// <summary>
    /// Lobby-wide pause, host-authoritative.
    /// Anyone's pause menu opens/closes -> request -> host applies (2 s cooldown) and broadcasts the
    /// state to everyone; host also re-broadcasts the state every second so nobody stays out of sync.
    /// Uses the game's own pause (MainManager.Pause + PauseUI) - no timeScale hacks, so the menu can animate in.
    /// </summary>
    internal static class PauseSync
    {
        public const float Cooldown = 2f;

        public static bool Remote;            // applying a lobby pause/resume right now
        private static bool _state;           // lobby pause state as we know it
        private static float _lastChange = -99f;
        private static float _lastRequest = -99f;
        private static float _nextBroadcast;

        public static bool LobbyPaused => _state;

        public static bool MenuOpen
        {
            get { try { var ui = PauseUI.I; return ui != null && ui.displayed; } catch { return false; } }
        }

        public static void Update()
        {
            if (!Net.Active || !Coop.InRun) { _state = false; _lastChange = -99f; return; }
            float now = Time.unscaledTime;
            bool open = MenuOpen;

            if (open != _state)
            {
                float wait = Cooldown - (now - _lastChange);
                if (wait > 0f)
                {
                    // too soon after the last pause/resume: undo the local press
                    Apply(_state);
                    Ui.Toast($"Pause cooldown: {wait:0.0}s");
                }
                else
                {
                    _state = open;
                    _lastChange = now;
                    if (Net.IsHost) Broadcast();
                    else { _lastRequest = now; Send(open); }
                    Plugin.Log.LogInfo("[Pause] local " + (open ? "pause" : "resume"));
                }
            }

            if (Net.IsHost && now >= _nextBroadcast) Broadcast();
        }

        private static void Broadcast()
        {
            _nextBroadcast = Time.unscaledTime + 1f;
            Send(_state);
        }

        private static void Send(bool pause)
        {
            Net.Begin(Msg.Pause).Write(pause);
            Net.SendAll(true);
        }

        public static void OnMessage(bool pause)
        {
            if (!Coop.InRun || MainManager.I == null) return;
            float now = Time.unscaledTime;

            if (Net.IsHost)
            {
                // a client's request
                if (pause == _state) return;
                if (now - _lastChange < Cooldown) { Broadcast(); return; } // rejected: tell everyone the real state
                _state = pause;
                _lastChange = now;
                Apply(pause);
                Broadcast();
                Ui.Toast(pause ? "Paused by a teammate" : "Resumed by a teammate");
                return;
            }

            // client: host state is the truth (ignore echoes right after our own request is in flight)
            if (pause != _state && now - _lastRequest < 0.6f) return;
            bool changed = pause != _state;
            _state = pause;
            if (changed) _lastChange = now;
            if (MenuOpen != pause || changed)
            {
                Apply(pause);
                if (changed) Ui.Toast(pause ? "Game paused" : "Game resumed");
            }
        }

        private static void Apply(bool pause)
        {
            var mm = MainManager.I;
            if (mm == null) return;
            Remote = true;
            try
            {
                var ui = PauseUI.I;
                if (pause)
                {
                    if (mm.gameState != GameState.pause) mm.Pause(true);
                    if (ui != null && !ui.displayed) ui.Display();
                }
                else
                {
                    if (ui != null && ui.displayed) ui.Hide();
                    if (mm.gameState == GameState.pause) mm.Resume();
                }
                if (Time.timeScale == 0f && !pause) Time.timeScale = 1f;
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("pause sync: " + e.Message); }
            finally { Remote = false; }
        }
    }
}
