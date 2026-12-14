using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace KorridorCoop
{
    /// <summary>
    /// IMGUI overlay: lobby menu (F6), team health bars, downed timer.
    /// The game's build has GUI.DrawTexture stripped, so filled rectangles are drawn with GUI.Box and a
    /// white-background style; the join code is typed through our own keyboard polling instead of GUI.TextField.
    /// </summary>
    internal static class Ui
    {
        public static bool MenuOpen;

        public static readonly Color[] Palette =
        {
            new(1f, 0.78f, 0.2f),    // gold
            new(0.3f, 0.85f, 1f),    // cyan
            new(0.55f, 1f, 0.35f),   // lime
            new(1f, 0.42f, 0.9f),    // magenta
            new(1f, 0.5f, 0.15f),    // orange
            new(0.95f, 0.95f, 0.95f) // white
        };
        public static readonly string[] PaletteNames = { "Gold", "Cyan", "Lime", "Magenta", "Orange", "White" };
        public static Color ColorOf(int i) => Palette[Mathf.Clamp(i, 0, Palette.Length - 1)];
        private static float S => Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f);
        private static string _toast;
        private static float _toastUntil;

        public static void Toast(string text, float seconds = 3f)
        {
            _toast = text;
            _toastUntil = Time.unscaledTime + seconds;
        }

        private static void DrawToast()
        {
            if (_toast == null || Time.unscaledTime > _toastUntil) return;
            var r = new Rect(Screen.width / 2f - 300, Screen.height * 0.18f, 600, 44);
            Fill(r, new Color(0f, 0f, 0f, 0.75f));
            GUI.Label(r, _toast, _toastStyle);
        }
        private static string _codeInput = "";
        private static GUIStyle _label, _big, _title, _sub, _fill, _codeBox, _tag, _toastStyle, _frameName, _small, _door;

        private static readonly Key[] Letters =
        {
            Key.A, Key.B, Key.C, Key.D, Key.E, Key.F, Key.G, Key.H, Key.I, Key.J, Key.K, Key.L, Key.M,
            Key.N, Key.O, Key.P, Key.Q, Key.R, Key.S, Key.T, Key.U, Key.V, Key.W, Key.X, Key.Y, Key.Z,
        };
        private static readonly Key[] Digits =
            { Key.Digit0, Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4, Key.Digit5, Key.Digit6, Key.Digit7, Key.Digit8, Key.Digit9 };
        private static readonly Key[] NumpadDigits =
            { Key.Numpad0, Key.Numpad1, Key.Numpad2, Key.Numpad3, Key.Numpad4, Key.Numpad5, Key.Numpad6, Key.Numpad7, Key.Numpad8, Key.Numpad9 };

        private enum Focus { None, Code, Name }
        private static Focus _focus = Focus.None;
        private static string _nameInput;

        private static bool CanJoin => _panelShown && !Net.Active && Net.Status != Net.State.Creating
                                       && Net.Status != Net.State.Searching && Net.Status != Net.State.Joining;
        private static bool CanType => CanJoin && _focus == Focus.Code;

        // ---------------- input (called from Update) ----------------
        public static void HandleTyping()
        {
            if (!CanType) return;
            var kb = Keyboard.current;
            if (kb == null) return;

            bool ctrl = kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed;
            if (ctrl && kb.vKey.wasPressedThisFrame)
            {
                string clip = "";
                try { clip = GUIUtility.systemCopyBuffer ?? ""; } catch { }
                _codeInput = "";
                foreach (char c in clip.ToUpperInvariant())
                    if (char.IsLetterOrDigit(c) && _codeInput.Length < 8) _codeInput += c;
                return;
            }
            if (kb.backspaceKey.wasPressedThisFrame && _codeInput.Length > 0)
                _codeInput = _codeInput.Substring(0, _codeInput.Length - 1);
            if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)
            {
                if (_codeInput.Length > 0) Net.JoinByCode(_codeInput);
                return;
            }
            if (ctrl || _codeInput.Length >= 8) return;

            for (int i = 0; i < Letters.Length; i++)
                if (kb[Letters[i]].wasPressedThisFrame) _codeInput += (char)('A' + i);
            for (int i = 0; i < 10; i++)
                if (kb[Digits[i]].wasPressedThisFrame || kb[NumpadDigits[i]].wasPressedThisFrame) _codeInput += (char)('0' + i);
            if (_codeInput.Length > 8) _codeInput = _codeInput.Substring(0, 8);
        }

        // ---------------- styles ----------------
        public static void ResetStyles() { _label = null; _m = null; }

        private static void EnsureStyles()
        {
            Theme.EnsureTextures();
            if (_label != null) return;
            _label = MakeStyle(15, FontStyle.Normal, TextAnchor.UpperLeft);
            _title = MakeStyle(17, FontStyle.Bold, TextAnchor.UpperLeft);
            _big = MakeStyle(34, FontStyle.Bold, TextAnchor.MiddleCenter);
            _sub = MakeStyle(20, FontStyle.Bold, TextAnchor.MiddleCenter);
            _tag = MakeStyle(16, FontStyle.Bold, TextAnchor.MiddleCenter);
            _toastStyle = MakeStyle(19, FontStyle.Bold, TextAnchor.MiddleCenter);
            _frameName = MakeStyle(17, FontStyle.Bold, TextAnchor.MiddleLeft);
            _door = MakeStyle(40, FontStyle.Bold, TextAnchor.MiddleCenter);
            _small = MakeStyle(13, FontStyle.Bold, TextAnchor.MiddleLeft);
            _codeBox = MakeStyle(22, FontStyle.Bold, TextAnchor.MiddleLeft);
            _fill = new GUIStyle();
            _fill.normal.background = Texture2D.whiteTexture;
        }

        private static GUIStyle MakeStyle(int size, FontStyle fs, TextAnchor anchor)
        {
            var st = new GUIStyle();
            if (Theme.GameFont != null) st.font = Theme.GameFont;
            st.fontSize = size;
            st.fontStyle = fs;
            st.alignment = anchor;
            st.wordWrap = false;
            st.richText = true;
            st.normal.textColor = Color.white;
            return st;
        }

        /// <summary>Solid rectangle without GUI.DrawTexture (stripped in this game).</summary>
        private static void Fill(Rect r, Color c)
        {
            var prev = GUI.backgroundColor;
            GUI.backgroundColor = c;
            GUI.Box(r, GUIContent.none, _fill);
            GUI.backgroundColor = prev;
        }

        // ---------------- drawing (called from OnGUI) ----------------
        public static void Draw()
        {
            EnsureStyles();
            // co-op panel: F6 any time; always shown while in the lobby (main menu) and while paused
            Theme.TryFindFont();
            _panelShown = MenuOpen || LobbyRoom.InMenu || (Net.Active && PauseSync.MenuOpen);
            HandleNameEvents();
            if (Net.Active) { LobbyRoom.Draw(_tag, _door); ChoiceSync.Draw(_door, _tag); CatacombsVote.Draw(_tag); }
            if (_panelShown) DrawMenu();
            if (Net.Active) { DrawOwnMarker(); DrawTeam(); }
            if (Net.Active && Coop.Downed && Coop.InRun) DrawDowned();
            DrawToast();
        }

        private static bool _panelShown;
        private const float PanelTop = 20f, PanelH = 370f;

        // ---------------- co-op menu (game styled) ----------------
        private class MenuStyles
        {
            public GUIStyle Panel, Title, Label, Dim, Code, Field, FieldFocus, FieldText, Btn, BtnBig, Row, Hint;
        }
        private static MenuStyles _m;

        private static MenuStyles M
        {
            get
            {
                if (_m != null) return _m;
                float sc = S;
                _m = new MenuStyles
                {
                    Panel = Theme.Box(Theme.Panel, 12),
                    Title = Theme.Text(Mathf.RoundToInt(24 * sc), FontStyle.Bold, TextAnchor.MiddleCenter, Theme.Gold),
                    Label = Theme.Text(Mathf.RoundToInt(14 * sc), FontStyle.Normal, TextAnchor.MiddleLeft, Theme.Parchment),
                    Dim = Theme.Text(Mathf.RoundToInt(12 * sc), FontStyle.Normal, TextAnchor.MiddleLeft, Theme.Dim),
                    Code = Theme.Text(Mathf.RoundToInt(28 * sc), FontStyle.Bold, TextAnchor.MiddleCenter, Theme.Gold),
                    Field = Theme.Box(Theme.Field, 4),
                    FieldFocus = Theme.Box(Theme.FieldFocus, 4),
                    FieldText = Theme.Text(Mathf.RoundToInt(15 * sc), FontStyle.Bold, TextAnchor.MiddleLeft, Theme.Parchment),
                    Btn = Theme.ButtonStyle(Mathf.RoundToInt(13 * sc)),
                    BtnBig = Theme.ButtonStyle(Mathf.RoundToInt(16 * sc)),
                    Row = Theme.Text(Mathf.RoundToInt(14 * sc), FontStyle.Bold, TextAnchor.MiddleLeft, Theme.Parchment),
                    Hint = Theme.Text(Mathf.RoundToInt(11 * sc), FontStyle.Italic, TextAnchor.MiddleCenter, Theme.Dim),
                };
                return _m;
            }
        }

        private static int _lastScreenH;
        private static float _lastMenuH;

        private static void DrawMenu()
        {
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
            if (Screen.height != _lastScreenH) { _lastScreenH = Screen.height; _m = null; }
            var m = M;
            float sc = S;
            float pw = 330 * sc, pad = 14 * sc, rowH = 28 * sc;
            float px = Screen.width - pw - 16 * sc, py = 16 * sc;
            float x = px + pad, w = pw - pad * 2, y = py + pad * 0.8f;

            // measure height first (two passes would be costly; use a fixed layout per state)
            int players = Net.Active ? Net.PlayerCount : 0;
            float ph = pad * 2 + 50 * sc /*title*/ + 16 * sc + rowH * 1.3f /*name*/ + 12 * sc + rowH /*colors*/ + 18 * sc
                       + (Net.Active ? (rowH * 2.4f + players * 30 * sc + rowH * 1.3f + 30 * sc + (Coop.InRun ? rowH * 1.3f : 0))
                                     : (CanJoin ? rowH * 1.4f + 24 * sc + rowH * 1.3f : rowH))
                       + 40 * sc + rowH * 5 /*settings*/ + rowH /*highlight*/
                       + (BossSync.CanSkipToBoss ? rowH * 1.15f : 0)
                       + 26 * sc /*status*/ + (MenuOpen || LobbyRoom.InMenu ? 0 : 0);
            if (_lastMenuH > 0f) ph = _lastMenuH;
            GUI.Box(new Rect(px, py, pw, ph), GUIContent.none, m.Panel);

            // title
            GUI.Label(new Rect(px, y, pw, 30 * sc), "CO-OP", m.Title); y += 32 * sc;
            Fill(new Rect(x + w * 0.2f, y, w * 0.6f, 2 * sc), new Color(0.62f, 0.46f, 0.22f, 0.9f)); y += 10 * sc;

            // name
            GUI.Label(new Rect(x, y, 52 * sc, rowH), "Name", m.Label);
            var nameBox = new Rect(x + 52 * sc, y, w - 52 * sc, rowH);
            bool nf = _focus == Focus.Name;
            GUI.Box(nameBox, GUIContent.none, nf ? m.FieldFocus : m.Field);
            string shown = nf ? (_nameInput ?? "") + (Caret ? "|" : " ") : Net.MyName;
            GUI.Label(new Rect(nameBox.x + 10 * sc, nameBox.y, nameBox.width - 20 * sc, nameBox.height), shown, m.FieldText);
            if (GUI.Button(nameBox, GUIContent.none, GUIStyle.none))
            {
                if (!nf) { _focus = Focus.Name; _nameInput = Net.MyName; } else CommitName();
            }
            y += rowH + 4 * sc;
            GUI.Label(new Rect(x, y, w, 14 * sc), nf ? "Enter - save, Esc - cancel" : "click your name to change it", m.Hint);
            y += 16 * sc;

            // color
            GUI.Label(new Rect(x, y, 52 * sc, rowH), "Color", m.Label);
            float sw = (w - 52 * sc) / Palette.Length;
            for (int i = 0; i < Palette.Length; i++)
            {
                var cr = new Rect(x + 52 * sc + i * sw + 3 * sc, y + 5 * sc, sw - 6 * sc, rowH - 10 * sc);
                if (Plugin.PlayerColor.Value == i) Fill(new Rect(cr.x - 3 * sc, cr.y - 3 * sc, cr.width + 6 * sc, cr.height + 6 * sc), Theme.Gold);
                Fill(new Rect(cr.x - 1, cr.y - 1, cr.width + 2, cr.height + 2), Color.black);
                Fill(cr, Palette[i]);
                if (GUI.Button(cr, GUIContent.none, GUIStyle.none)) Plugin.PlayerColor.Value = i;
            }
            y += rowH + 6 * sc;
            if (GUI.Button(new Rect(x, y, w, rowH * 0.9f), Plugin.OwnHighlight.Value ? "Highlight me: ON" : "Highlight me: OFF", m.Btn))
                Plugin.OwnHighlight.Value = !Plugin.OwnHighlight.Value;
            y += rowH + 12 * sc;

            // difficulty / respawn (leader edits, everyone uses the leader's values)
            DrawSettings(x, ref y, w, rowH, sc, m);

            if (CanJoin)
            {
                if (GUI.Button(new Rect(x, y, w, rowH * 1.3f), "Create lobby", m.BtnBig)) { _focus = Focus.None; Net.CreateLobby(); }
                y += rowH * 1.4f + 6 * sc;
                GUI.Label(new Rect(x, y, w, 14 * sc), "or join a friend by code (Ctrl+V to paste)", m.Hint);
                y += 17 * sc;
                var box = new Rect(x, y, w * 0.6f, rowH * 1.2f);
                bool cf = _focus == Focus.Code;
                GUI.Box(box, GUIContent.none, cf ? m.FieldFocus : m.Field);
                string code = _codeInput.Length == 0 && !cf ? "<color=#8a7a60>CODE</color>" : _codeInput + (cf && Caret ? "|" : "");
                GUI.Label(new Rect(box.x + 12 * sc, box.y, box.width - 20 * sc, box.height), code, m.FieldText);
                if (GUI.Button(box, GUIContent.none, GUIStyle.none)) { if (_focus == Focus.Name) CommitName(); _focus = Focus.Code; }
                if (GUI.Button(new Rect(x + w * 0.6f + 10 * sc, y, w * 0.4f - 10 * sc, rowH * 1.2f), "Join", m.BtnBig) && _codeInput.Length > 0)
                    Net.JoinByCode(_codeInput);
                y += rowH * 1.3f;
            }
            else if (Net.Active)
            {
                GUI.Label(new Rect(x, y, w, 16 * sc), Net.IsHost ? "You are the leader - lobby code:" : "In lobby - code:", m.Dim);
                y += 17 * sc;
                GUI.Label(new Rect(x, y, w * 0.62f, rowH * 1.3f), Net.Code, m.Code);
                if (GUI.Button(new Rect(x + w * 0.62f + 8 * sc, y + 6 * sc, w * 0.38f - 8 * sc, rowH), "Copy", m.Btn))
                { GUIUtility.systemCopyBuffer = Net.Code; Toast("Code copied"); }
                y += rowH * 1.4f;

                // players
                GUI.Label(new Rect(x, y, w, 16 * sc), $"Players {Net.PlayerCount}   ·   enemy HP ×{Coop.HpMultiplier(Net.PlayerCount):0.##}", m.Dim);
                y += 18 * sc;
                PlayerRow(x, ref y, w, Net.MyName, Plugin.PlayerColor.Value, Net.IsHost, true, sc, m);
                ulong owner = 0; try { owner = SteamApi.LobbyOwner(Net.Lobby); } catch { }
                foreach (var kv in Net.Peers) PlayerRow(x, ref y, w, kv.Value.Name, kv.Value.Color, kv.Key == owner, false, sc, m);
                y += 6 * sc;

                if (Coop.InRun)
                {
                    if (GUI.Button(new Rect(x, y, w, rowH * 1.1f), "Exit to main menu", m.Btn))
                    {
                        MenuOpen = false;
                        if (!Net.IsHost) Net.Leave(); // otherwise the leader's scene sync pulls us straight back
                        try { MainManager.I?.BackToMenu(); } catch (Exception e) { Plugin.Log.LogWarning("exit: " + e.Message); }
                    }
                    y += rowH * 1.3f;
                }
                if (GUI.Button(new Rect(x, y, w, rowH * 1.1f), "Leave lobby", m.Btn)) Net.Leave();
                y += rowH * 1.3f;
            }
            else
            {
                GUI.Label(new Rect(x, y, w, rowH), "Connecting…", m.Label);
                y += rowH;
            }

            if (BossSync.CanSkipToBoss)
            {
                if (GUI.Button(new Rect(x, y, w, rowH * 1.0f), "TEST: skip to boss (whole party)", m.Btn))
                { BossSync.SkipToBoss(true); Toast("Boss incoming!"); MenuOpen = false; }
                y += rowH * 1.15f;
            }

            string status = Net.StatusText;
            _lastMenuH = (y + 2 * sc + 16 * sc + pad * 0.7f) - py;
            GUI.Label(new Rect(x, y + 2 * sc, w, 16 * sc),
                !string.IsNullOrEmpty(status) ? status : (LobbyRoom.InMenu ? "F6 - show/hide in a run" : "F6 - close"), m.Hint);
        }

        private static void DrawSettings(float x, ref float y, float w, float rowH, float sc, MenuStyles m)
        {
            bool edit = TeamSettings.CanEdit;
            GUI.Label(new Rect(x, y, w, 16 * sc), edit ? "Difficulty (leader sets it)" : "Difficulty (set by the leader)", m.Dim);
            y += 18 * sc;
            SettingRow(x, ref y, w, rowH, sc, m, edit, "Enemy HP per player", $"+{TeamSettings.HpPer * 100f:0}%", 0, TeamSettings.HpPer, 0.1f);
            SettingRow(x, ref y, w, rowH, sc, m, edit, "Enemies per player", $"+{TeamSettings.CountPer * 100f:0}%", 1, TeamSettings.CountPer, 0.1f);
            SettingRow(x, ref y, w, rowH, sc, m, edit, "Respawn after", $"{TeamSettings.RespawnSeconds:0} s", 2, TeamSettings.RespawnSeconds, 5f);
            SettingRow(x, ref y, w, rowH, sc, m, edit, "Boss toughness per player", $"+{TeamSettings.BossPer * 100f:0}%", 4, TeamSettings.BossPer, 0.1f);
            SettingRow(x, ref y, w, rowH, sc, m, edit, "HP after respawn", $"{TeamSettings.RespawnHp * 100f:0}%", 3, TeamSettings.RespawnHp, 0.1f);
            y += 12 * sc;
        }

        private static void SettingRow(float x, ref float y, float w, float rowH, float sc, MenuStyles m, bool edit,
                                       string label, string value, int which, float cur, float step)
        {
            float bw = rowH * 0.9f, vw = 52 * sc;
            GUI.Label(new Rect(x, y, w - bw * 2 - vw - 8 * sc, rowH), label, m.Label);
            float bx = x + w - bw * 2 - vw - 4 * sc;
            if (edit)
            {
                if (GUI.Button(new Rect(bx, y + 3 * sc, bw, rowH - 6 * sc), "−", m.Btn)) TeamSettings.Set(which, Mathf.Round((cur - step) / step) * step);
                if (GUI.Button(new Rect(bx + bw + vw + 4 * sc, y + 3 * sc, bw, rowH - 6 * sc), "+", m.Btn)) TeamSettings.Set(which, Mathf.Round((cur + step) / step) * step);
            }
            var vs = m.FieldText; var keep = vs.alignment; vs.alignment = TextAnchor.MiddleCenter;
            GUI.Label(new Rect(bx + bw + 2 * sc, y, vw, rowH), value, vs);
            vs.alignment = keep;
            y += rowH;
        }

        private static bool Caret => (int)(Time.unscaledTime * 2f) % 2 == 0;

        private static void PlayerRow(float x, ref float y, float w, string name, int color, bool leader, bool me, float sc, MenuStyles m)
        {
            float h = 22 * sc;
            Fill(new Rect(x, y + 4 * sc, 5 * sc, h - 8 * sc), ColorOf(color));
            string tags = (leader ? "  <color=#f2c766>leader</color>" : "") + (me ? "  <color=#b9a98a>(you)</color>" : "");
            GUI.Label(new Rect(x + 11 * sc, y, w - 11 * sc, h), $"<color=#{Hex(ColorOf(color))}>{Esc(name)}</color>{tags}", m.Row);
            y += h;
        }

        // ColorUtility.ToHtmlStringRGB crashes in this game's build (interop string formatting) - do it ourselves
        private static string Hex(Color c) =>
            ((int)(Mathf.Clamp01(c.r) * 255)).ToString("X2") + ((int)(Mathf.Clamp01(c.g) * 255)).ToString("X2") + ((int)(Mathf.Clamp01(c.b) * 255)).ToString("X2");

        private static string Esc(string s) => (s ?? "").Replace("<", "‹").Replace(">", "›");

        // ---------------- name editing (IMGUI key events: any language) ----------------
        private static void HandleNameEvents()
        {
            if (_focus != Focus.Name) return;
            var e = Event.current;
            if (e == null || e.type != EventType.KeyDown) return;
            var k = e.keyCode;
            if (k == KeyCode.Return || k == KeyCode.KeypadEnter) { CommitName(); e.Use(); return; }
            if (k == KeyCode.Escape) { _focus = Focus.None; _nameInput = null; e.Use(); return; }
            if (k == KeyCode.Backspace) { if (!string.IsNullOrEmpty(_nameInput)) _nameInput = _nameInput.Substring(0, _nameInput.Length - 1); e.Use(); return; }
            if ((e.control || e.command) && k == KeyCode.V)
            {
                string clip = ""; try { clip = GUIUtility.systemCopyBuffer ?? ""; } catch { }
                _nameInput = Clean((_nameInput ?? "") + clip); e.Use(); return;
            }
            char c = e.character;
            if (c != '\0' && !char.IsControl(c)) { _nameInput = Clean((_nameInput ?? "") + c); e.Use(); }
        }

        private static string Clean(string s)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var c in s) if (!char.IsControl(c) && c != '<' && c != '>') sb.Append(c);
            var r = sb.ToString();
            return r.Length > 20 ? r.Substring(0, 20) : r;
        }

        private static void CommitName()
        {
            _focus = Focus.None;
            var n = (_nameInput ?? "").Trim();
            _nameInput = null;
            string steam = ""; try { steam = SteamApi.Name(Net.Me); } catch { }
            Plugin.PlayerName.Value = n == steam ? "" : n;
            Net.BroadcastName();
            Toast("Name: " + Net.MyName);
            Plugin.Log.LogInfo("[Ui] name set to " + Net.MyName);
        }

        // ---------------- party frames (right side) ----------------
        private static void DrawTeam()
        {
            float sc = S;
            int n = 1 + Net.Peers.Count;
            float gap = (n > 6 ? 4 : 8) * sc;
            float h = Mathf.Clamp((Screen.height * 0.6f - (n - 1) * gap) / n, 26 * sc, 54 * sc);
            float w = 250 * sc;
            float x = Screen.width - w - 16 * sc;
            float y = Screen.height - 16 * sc - n * h - (n - 1) * gap;

            var s = Coop.Save;
            float myMax = 1f;
            try { if (Coop.InRun) myMax = Player.MaxHP(); } catch { }
            Frame(x, y, w, h, SteamName(), true, Plugin.PlayerColor.Value, s != null ? s.hp : 0, myMax, Coop.Downed, Coop.RespawnLeft, Coop.InRun, LobbyRoom.LocalReady);
            y += h + gap;
            foreach (var p in Net.Peers.Values)
            {
                Frame(x, y, w, h, p.Name, false, p.Color, p.Hp, p.MaxHp, p.Downed, p.RespawnLeft, p.InRun, p.Ready);
                y += h + gap;
            }
        }

        private static string _myName;
        private static string SteamName()
        {
            return Net.MyName;
        }

        private static void Frame(float x, float y, float w, float h, string name, bool me, int colorIdx,
                                  float hp, float max, bool downed, float respawn, bool inRun, bool ready = false)
        {
            float sc = S;
            var col = ColorOf(colorIdx);
            var r = new Rect(x, y, w, h);
            Fill(r, new Color(0.04f, 0.03f, 0.03f, 0.72f));
            Fill(new Rect(x, y, 6 * sc, h), col);                                   // color stripe
            if (me) { Fill(new Rect(x, y, w, 2 * sc), col); Fill(new Rect(x, y + h - 2 * sc, w, 2 * sc), col); }

            if (name != null && name.Length > 16) name = name.Substring(0, 16);
            bool compact = h < 44 * sc;   // many players: name and HP bar on one line
            _frameName.fontSize = Mathf.RoundToInt((compact ? 13 : 17) * sc);
            if (compact)
                Shadowed(new Rect(x + 10 * sc, y, w * 0.42f, h), name, _frameName, col);
            else
                Shadowed(new Rect(x + 14 * sc, y + 4 * sc, w - 80 * sc, 22 * sc), name, _frameName, col);
            if (me && !compact)
            {
                _small.fontSize = Mathf.RoundToInt(13 * sc);
                Fill(new Rect(x + w - 52 * sc, y + 7 * sc, 42 * sc, 18 * sc), col);
                _small.normal.textColor = Color.black;
                GUI.Label(new Rect(x + w - 52 * sc, y + 7 * sc, 42 * sc, 18 * sc), "YOU", _smallCenter(sc));
            }

            var bar = compact ? new Rect(x + w * 0.45f, y + (h - 14 * sc) / 2f, w * 0.52f, 14 * sc)
                              : new Rect(x + 14 * sc, y + 30 * sc, w - 26 * sc, 16 * sc);
            Fill(new Rect(bar.x - sc, bar.y - sc, bar.width + 2 * sc, bar.height + 2 * sc), new Color(0, 0, 0, 0.9f));
            Fill(bar, new Color(0.18f, 0.06f, 0.05f, 1f));
            string text;
            if (!inRun) { text = ready ? "READY" : "not ready"; if (ready) Fill(bar, new Color(0.15f, 0.45f, 0.15f, 1f)); }
            else if (downed)
            {
                bool on = (Time.unscaledTime * 3f) % 1f < 0.5f;
                if (on) Fill(bar, new Color(0.5f, 0.05f, 0.05f, 1f));
                text = $"DOWN  {Mathf.CeilToInt(Mathf.Max(0, respawn))}s";
            }
            else
            {
                float f = max > 0 ? Mathf.Clamp01(hp / max) : 0;
                var c = Color.Lerp(new Color(0.85f, 0.12f, 0.1f), new Color(0.3f, 0.85f, 0.3f), f);
                if (f > 0) Fill(new Rect(bar.x, bar.y, bar.width * f, bar.height), c);
                text = $"{Mathf.CeilToInt(hp)} / {Mathf.CeilToInt(max)}";
            }
            Shadowed(bar, text, _smallCenter(sc), Color.white);
        }

        private static GUIStyle _smallCenterStyle;
        private static GUIStyle _smallCenter(float sc)
        {
            _smallCenterStyle ??= MakeStyle(13, FontStyle.Bold, TextAnchor.MiddleCenter);
            _smallCenterStyle.fontSize = Mathf.RoundToInt(13 * sc);
            return _smallCenterStyle;
        }

        public static void Shadowed(Rect r, string text, GUIStyle st, Color c)
        {
            var keep = st.normal.textColor;
            st.normal.textColor = new Color(0, 0, 0, 0.85f);
            GUI.Label(new Rect(r.x + 1.5f, r.y + 1.5f, r.width, r.height), text, st);
            st.normal.textColor = c;
            GUI.Label(r, text, st);
            st.normal.textColor = keep;
        }

        // ---------------- own marker ----------------
        private static void DrawOwnMarker()
        {
            if (!Coop.InRun) return;
            var cam = Camera.main;
            var root = Visuals.RigRoot();
            if (cam == null || root == null) return;
            var sp = cam.WorldToScreenPoint(root.position + Vector3.up * Plugin.NameTagHeight.Value);
            if (sp.z <= 0f) return;
            float sc = S;
            float bob = Mathf.Sin(Time.unscaledTime * 4f) * 3f * sc;
            var col = ColorOf(Plugin.PlayerColor.Value);
            _tag.fontSize = Mathf.RoundToInt(22 * sc);
            Shadowed(new Rect(sp.x - 60 * sc, Screen.height - sp.y - 30 * sc + bob, 120 * sc, 26 * sc), "\u25BC", _tag, col);
            _tag.fontSize = Mathf.RoundToInt(14 * sc);
            Shadowed(new Rect(sp.x - 60 * sc, Screen.height - sp.y - 50 * sc + bob, 120 * sc, 20 * sc), "YOU", _tag, col);
        }

        private static void DrawDowned()
        {
            var r = new Rect(0, Screen.height * 0.35f, Screen.width, 60);
            GUI.Label(r, $"YOU ARE DOWN - back in {Mathf.CeilToInt(Mathf.Max(0, Coop.RespawnLeft))}s", _big);
            r.y += 50;
            GUI.Label(r, "Your team has to survive until then", _sub);
        }
    }
}
