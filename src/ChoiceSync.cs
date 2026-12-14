using UnityEngine;

namespace KorridorCoop
{
    /// <summary>
    /// After a boss everyone picks a permanent rune (each their own). Nobody runs on until everyone has picked:
    /// each player counts their picks this run; whoever is ahead of a teammate waits frozen (timeScale 0)
    /// with a banner, until all counts match. Safety timeout 120 s.
    /// </summary>
    internal static class ChoiceSync
    {
        public static int Picks;               // runes picked this run (sent to teammates)
        public static bool Waiting { get; private set; }
        private static bool _froze;
        private static float _prevScale = 1f;
        private static float _waitStart;
        private static int _runStamp = -1;

        public static void OnRunStart()
        {
            Picks = 0;
            Release();
        }

        // PermanentRuneChoiceManager.ClickPicker prefix/postfix
        public static void ClickPicker_Prefix(PermanentRuneChoiceManager __instance, out bool __state)
        {
            __state = false;
            try { __state = __instance != null && __instance.picked; } catch { }
        }

        public static void ClickPicker_Postfix(PermanentRuneChoiceManager __instance, int __0, bool __state)
        {
            bool now = false;
            try { now = __instance != null && __instance.picked; } catch { }
            if (__state || !now) return;   // click ignored by the game
            Picks++;
            _waitStart = Time.unscaledTime;
            Plugin.Log.LogInfo($"[Choice] picked rune #{__0} (picks this run: {Picks})");
        }

        /// <summary>Are we in a post-boss choice right now (rune pick or forgiveness)? Sent to teammates.</summary>
        public static bool LocalChoosing
        {
            get
            {
                try
                {
                    var mm = MainManager.I;
                    if (mm == null) return false;
                    var st = mm.gameState;
                    return st == GameState.choosePermanentRune || st == GameState.forgive;
                }
                catch { return false; }
            }
        }

        private static bool _wasChoosing;
        private static float _leftChoiceAt = -999f;

        public static int Behind
        {
            get
            {
                int n = 0;
                foreach (var p in Net.Peers.Values) if (p.InRun && p.Picks > 0) n++;   // Picks = "is choosing now" flag
                return n;
            }
        }

        public static void Update()
        {
            if (!Net.Active || !Coop.InRun) { Release(); _wasChoosing = false; return; }
            bool choosing = LocalChoosing;
            if (_wasChoosing && !choosing) _leftChoiceAt = Time.unscaledTime;   // we just made our choice
            _wasChoosing = choosing;

            // we're done choosing, a teammate is still choosing: wait for them (max 2 minutes)
            bool wait = !choosing && Behind > 0 && Time.unscaledTime - _leftChoiceAt < 120f;
            if (wait && !Waiting)
            {
                Waiting = true;
                Plugin.Log.LogInfo("[Choice] waiting for teammates to finish choosing");
            }
            if (wait)
            {
                if (!_froze) { _prevScale = Time.timeScale > 0f ? Time.timeScale : 1f; _froze = true; }
                Time.timeScale = 0f;
            }
            else if (Waiting) { Release(); Ui.Toast("Everyone has chosen - go!"); }
        }

        private static void Release()
        {
            if (_froze) { Time.timeScale = _prevScale; _froze = false; }
            if (Waiting) Plugin.Log.LogInfo("[Choice] everyone picked");
            Waiting = false;
        }

        public static void Draw(GUIStyle big, GUIStyle tag)
        {
            if (!Waiting) return;
            float sc = Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f);
            int total = Net.PlayerCount, done = total - Behind;
            big.fontSize = Mathf.RoundToInt(34 * sc);
            Ui.Shadowed(new Rect(Screen.width / 2f - 400 * sc, Screen.height * 0.18f, 800 * sc, 48 * sc),
                $"WAITING FOR THE TEAM  {done}/{total}", big, new Color(1f, 0.85f, 0.45f));
            tag.fontSize = Mathf.RoundToInt(16 * sc);
            Ui.Shadowed(new Rect(Screen.width / 2f - 400 * sc, Screen.height * 0.18f + 46 * sc, 800 * sc, 24 * sc),
                "teammates are still choosing (rune / forgiveness)", tag, new Color(1, 1, 1, 0.8f));
        }
    }
}
