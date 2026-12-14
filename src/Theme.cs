using System;
using UnityEngine;

namespace KorridorCoop
{
    /// <summary>
    /// Game-styled IMGUI look: the game's own serif font (taken from its loaded fonts) and procedurally drawn
    /// dark-stone panels / bevelled stone buttons with a bronze inner line (9-sliced).
    /// </summary>
    internal static class Theme
    {
        public static readonly Color Parchment = new(0.93f, 0.86f, 0.70f);
        public static readonly Color Gold = new(0.97f, 0.80f, 0.42f);
        public static readonly Color Dim = new(0.75f, 0.68f, 0.56f);

        public static Font GameFont;
        private static float _nextFontTry;
        private static bool _fontLogged;

        public static Texture2D Panel, Button, ButtonHover, ButtonDown, Field, FieldFocus;

        // ---------------- font ----------------
        private static readonly string[] Preferred =
            { "alegreya", "garamond", "cormorant", "spectral", "fell", "crimson", "lora", "merriweather", "serif", "book", "old", "goth", "pt" };

        public static void TryFindFont()
        {
            if (GameFont != null || Time.unscaledTime < _nextFontTry) return;
            _nextFontTry = Time.unscaledTime + 2f;
            try
            {
                var names = new System.Collections.Generic.List<string>();
                Font best = null; int bestScore = -1;
                void Consider(Font f)
                {
                    if (f == null) return;
                    string n = f.name ?? "";
                    names.Add(n);
                    string l = n.ToLowerInvariant();
                    if (l.Contains("arial") || l.Contains("legacyruntime") || l.Contains("liberation")) return;
                    bool cyr = false;
                    try { cyr = f.HasCharacter('К') && f.HasCharacter('ж'); } catch { }
                    int score = cyr ? 10 : 0;
                    for (int i = 0; i < Preferred.Length; i++) if (l.Contains(Preferred[i])) { score += 20 - i; break; }
                    if (score > bestScore) { bestScore = score; best = f; }
                }
                foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<Font>()))
                    Consider(o.TryCast<Font>());
                foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<TMPro.TMP_FontAsset>()))
                {
                    try { var fa = o.TryCast<TMPro.TMP_FontAsset>(); if (fa != null) Consider(fa.sourceFontFile); } catch { }
                }
                string forced = Plugin.UiFont.Value;
                if (!string.IsNullOrWhiteSpace(forced))
                    foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<Font>()))
                    {
                        var f = o.TryCast<Font>();
                        if (f != null && f.name.IndexOf(forced, StringComparison.OrdinalIgnoreCase) >= 0) { best = f; bestScore = 999; break; }
                    }
                if (!_fontLogged && names.Count > 0)
                {
                    _fontLogged = true;
                    Plugin.Log.LogInfo("[Ui] fonts in game: " + string.Join(", ", names));
                }
                if (best != null && bestScore >= 10)
                {
                    GameFont = best;
                    Plugin.Log.LogInfo($"[Ui] using game font '{best.name}' (score {bestScore})");
                    Ui.ResetStyles();
                }
            }
            catch (Exception e) { Plugin.LogOnce("fontfail", "[Ui] font lookup failed: " + e.Message); }
        }

        // ---------------- textures ----------------
        public static void EnsureTextures()
        {
            if (Panel != null) return;
            Panel = Stone(64, new Color(0.10f, 0.075f, 0.06f, 0.94f), 0.022f, true);
            Button = Stone(48, new Color(0.24f, 0.20f, 0.16f, 1f), 0.03f, false);
            ButtonHover = Stone(48, new Color(0.34f, 0.27f, 0.19f, 1f), 0.03f, false);
            ButtonDown = Stone(48, new Color(0.16f, 0.13f, 0.10f, 1f), 0.03f, false);
            Field = Inset(32, new Color(0.045f, 0.035f, 0.03f, 1f), new Color(0.35f, 0.27f, 0.17f, 1f));
            FieldFocus = Inset(32, new Color(0.07f, 0.05f, 0.035f, 1f), Gold);
        }

        private static Texture2D NewTex(int s)
        {
            var t = new Texture2D(s, s, TextureFormat.RGBA32, false);
            t.filterMode = FilterMode.Bilinear;
            t.wrapMode = TextureWrapMode.Clamp;
            t.hideFlags = HideFlags.HideAndDontSave;
            return t;
        }

        /// <summary>Noisy stone with a bevel (light top-left, dark bottom-right) and, for panels, a bronze inner line.</summary>
        private static Texture2D Stone(int s, Color baseC, float noise, bool bronzeLine)
        {
            var rnd = new System.Random(1234 + s);
            var t = NewTex(s);
            var px = new Color32[s * s];
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    float n = (float)(rnd.NextDouble() * 2 - 1) * noise;
                    var c = new Color(baseC.r + n, baseC.g + n * 0.9f, baseC.b + n * 0.8f, baseC.a);
                    int top = s - 1 - y; // texture y goes up
                    int edge = Math.Min(Math.Min(x, s - 1 - x), Math.Min(y, top));
                    if (edge == 0) c = new Color(0.02f, 0.015f, 0.01f, 1f);                       // outer dark rim
                    else if (edge <= 2)
                    {
                        bool lit = top <= 2 || x <= 2;                                              // top / left bevel
                        c = lit ? Color.Lerp(c, new Color(0.55f, 0.45f, 0.32f, 1f), 0.55f)
                                : Color.Lerp(c, new Color(0.0f, 0.0f, 0.0f, 1f), 0.6f);
                        c.a = 1f;
                    }
                    else if (bronzeLine && edge == 6) c = new Color(0.62f, 0.46f, 0.22f, 0.9f);
                    px[y * s + x] = c;
                }
            t.SetPixels32(px);
            t.Apply();
            return t;
        }

        private static Texture2D Inset(int s, Color baseC, Color line)
        {
            var t = NewTex(s);
            var px = new Color32[s * s];
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    int top = s - 1 - y;
                    int edge = Math.Min(Math.Min(x, s - 1 - x), Math.Min(y, top));
                    Color c = baseC;
                    if (edge == 0) c = line;
                    else if (edge <= 2 && (top <= 2 || x <= 2)) c = Color.Lerp(baseC, Color.black, 0.6f); // inner shadow
                    px[y * s + x] = c;
                }
            t.SetPixels32(px);
            t.Apply();
            return t;
        }

        // ---------------- styles ----------------
        public static GUIStyle Text(int size, FontStyle fs, TextAnchor a, Color c)
        {
            var st = new GUIStyle();
            if (GameFont != null) st.font = GameFont;
            st.fontSize = size;
            st.fontStyle = fs;
            st.alignment = a;
            st.wordWrap = false;
            st.richText = true;
            st.normal.textColor = c;
            return st;
        }

        public static GUIStyle Box(Texture2D bg, int border)
        {
            var st = new GUIStyle();
            st.normal.background = bg;
            try { var b = st.border; b.left = border; b.right = border; b.top = border; b.bottom = border; } catch { }
            return st;
        }

        public static GUIStyle ButtonStyle(int size)
        {
            var st = Text(size, FontStyle.Bold, TextAnchor.MiddleCenter, Parchment);
            st.normal.background = Button;
            st.hover.background = ButtonHover; st.hover.textColor = Gold;
            st.active.background = ButtonDown; st.active.textColor = Gold;
            try { var b = st.border; b.left = 8; b.right = 8; b.top = 8; b.bottom = 8; } catch { }
            return st;
        }
    }
}
