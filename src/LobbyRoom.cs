using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KorridorCoop
{
    /// <summary>
    /// Main menu and catacombs (between levels): one knight per teammate next to our own knight, with name,
    /// READY and (catacombs) which room they are in. Clicking the door marks you ready; when everyone is
    /// ready the leader's game goes through the door (menu: start the run, catacombs: next level).
    /// </summary>
    internal static class LobbyRoom
    {
        public static bool LocalReady;
        private static bool _bypass;
        private static bool _started;

        private static Transform _knight;              // the game's menu knight (us)
        private static Transform _door;
        private static float _spacing = 1f, _height = 2f;
        private static readonly Dictionary<ulong, GameObject> _knights = new();
        private static IntPtr _menuPtr;
        private static string _scene = "";

        public static bool InMenu
        {
            get { try { return SceneManager.GetActiveScene().name == "Menu" && MenuManager.I != null; } catch { return false; } }
        }

        public static bool InCatacombs
        {
            get { try { return SceneManager.GetActiveScene().name == "Catacombs" && CatacombsManager.I != null; } catch { return false; } }
        }

        private static bool Showroom => InMenu || InCatacombs;

        /// <summary>Which catacombs room we're looking at (sent to teammates).</summary>
        public static string LocalRoom
        {
            get
            {
                try
                {
                    if (!InCatacombs) return "";
                    var cur = CatacombsManager.I.currentInteractionManager;
                    if (cur == null) return "";
                    if (cur.TryCast<CatacombsInteractionManager_Shop>() != null) return "in the shop";
                    if (cur.TryCast<CatacombsInteractionManager_LevelDoor>() != null) return "at the door";
                    if (cur.TryCast<CatacombsInteractionManager_BanWall>() != null) return "at the ban wall";
                    var n = cur.gameObject.name;
                    return n.Length > 18 ? n.Substring(0, 18) : n;
                }
                catch { return ""; }
            }
        }

        // ------------- catacombs level door (CatacombsManager.NextLevel prefix) -------------
        public static bool NextLevel_Prefix()
        {
            if (!Net.Active || _bypass) return true;
            if (!LocalReady)
            {
                LocalReady = true;
                Ui.Toast(Net.IsHost ? "READY - the team goes on when everyone is ready" : "READY - waiting for the others");
                Plugin.Log.LogInfo("[Catacombs] ready");
            }
            return false;
        }

        // ------------- door click (MenuManager.ClickPlay prefix) -------------
        public static bool ClickPlay_Prefix()
        {
            if (!Net.Active || _bypass) return true;
            LocalReady = !LocalReady;
            Ui.Toast(LocalReady ? "READY - waiting for the others" : "Not ready");
            Plugin.Log.LogInfo("[Lobby] ready = " + LocalReady);
            return false;
        }

        public static int ReadyCount
        {
            get
            {
                int n = LocalReady ? 1 : 0;
                foreach (var p in Net.Peers.Values) if (p.Ready) n++;   // ready flags reset on every scene change
                return n;
            }
        }

        // ------------- every frame -------------
        public static void Update()
        {
            string scene = "";
            try { scene = SceneManager.GetActiveScene().name; } catch { }
            if (scene != _scene) { _scene = scene; LocalReady = false; _started = false; _knight = null; _door = null; _menuPtr = IntPtr.Zero; ClearKnights(); }
            if (!Net.Active || !Showroom) { ClearKnights(); return; }

            IntPtr owner = InMenu ? MenuManager.I.Pointer : CatacombsManager.I.Pointer;
            if (owner != _menuPtr) { _menuPtr = owner; _knight = null; _door = null; ClearKnights(); }
            if (_knight == null) { if (InMenu) FindScene(MenuManager.I); else FindCatacombs(); }

            // leader goes through the door once everyone is ready
            int total = Net.PlayerCount;
            if (Net.IsHost && !_started && LocalReady && ReadyCount >= total && Net.Peers.Count >= total - 1)
            {
                _started = true;
                Plugin.Log.LogInfo($"[{(InMenu ? "Lobby" : "Catacombs")}] all {total} ready - going on");
                _bypass = true;
                try { if (InMenu) MenuManager.I.ClickPlay(); else CatacombsManager.I.NextLevel(); }
                catch (Exception e) { Plugin.Log.LogWarning("start: " + e.Message); }
                finally { _bypass = false; }
            }
            if (_started && ReadyCount < total) { /* already walking through the door */ }

            SyncKnights();
        }

        private static void FindScene(MenuManager mm)
        {
            try
            {
                var anim = mm.playerAnimator;
                if (anim == null) return;
                // knight root = common ancestor of the animator and its body parts
                Transform root = anim.transform;
                // ...and of every bone the meshes are skinned to (otherwise a copy would still be bent by the original's bones)
                var need = new List<Transform>();
                var parts = mm.skinnedMR_bodyParts;
                if (parts != null)
                    foreach (var p in parts)
                    {
                        if (p == null) continue;
                        need.Add(p.transform);
                        if (p.rootBone != null) need.Add(p.rootBone);
                        var bones = p.bones;
                        if (bones != null) foreach (var bn in bones) if (bn != null) need.Add(bn);
                    }
                foreach (var t in need) while (root != null && !t.IsChildOf(root)) root = root.parent;
                _knight = root ?? anim.transform;
                var b = BoundsOf(_knight.gameObject);
                if (b.HasValue)
                {
                    _height = b.Value.max.y - _knight.position.y + 0.15f;
                    _spacing = Mathf.Clamp(_height * 0.6f, 0.7f, 1.6f);   // person-sized gap, whatever else the bounds caught
                }
                try { _door = mm.doorAnim != null ? mm.doorAnim.transform : null; } catch { }
                Plugin.Log.LogInfo($"[Lobby] knight '{_knight.name}' spacing {_spacing:0.00} height {_height:0.00}, door {(_door != null ? _door.name : "none")}");
            }
            catch (Exception e) { Plugin.LogOnce("lobbyfind", "[Lobby] scene lookup failed: " + e.Message); }
        }

        private static void FindCatacombs()
        {
            try
            {
                var pd = PlayerDisplay.I;
                if (pd == null) return;
                var need = new List<Transform>();
                var parts = pd.skinnedMR_bodyParts;
                if (parts != null)
                    foreach (var p in parts)
                    {
                        if (p == null) continue;
                        need.Add(p.transform);
                        if (p.rootBone != null) need.Add(p.rootBone);
                        var bones = p.bones;
                        if (bones != null) foreach (var bn in bones) if (bn != null) need.Add(bn);
                    }
                try { if (pd.gunModel != null) need.Add(pd.gunModel.transform); } catch { }
                Transform root = need.Count > 0 ? need[0] : pd.transform;
                foreach (var t in need) while (root != null && !t.IsChildOf(root)) root = root.parent;
                if (root == null || root.parent == null && root.GetComponentsInChildren<Renderer>(true).Length > 400) root = pd.transform;
                _knight = root;
                var b = BoundsOf(_knight.gameObject);
                if (b.HasValue)
                {
                    _height = b.Value.max.y - _knight.position.y + 0.15f;
                    _spacing = Mathf.Clamp(Mathf.Max(b.Value.size.x, b.Value.size.z) * 0.9f, 0.6f, 2.5f);
                }
                Plugin.Log.LogInfo($"[Catacombs] knight '{_knight.name}' spacing {_spacing:0.00} height {_height:0.00}");
            }
            catch (Exception e) { Plugin.LogOnce("catafind", "[Catacombs] player model lookup failed: " + e.Message); }
        }

        private static Bounds? BoundsOf(GameObject go)
        {
            Bounds? b = null;
            foreach (var r in go.GetComponentsInChildren<Renderer>(false))
            {
                if (r == null || !r.enabled) continue;
                if (b == null) b = r.bounds; else { var x = b.Value; x.Encapsulate(r.bounds); b = x; }
            }
            return b;
        }

        private static float _fit = 1f;   // spacing factor that keeps every knight on screen

        private static Vector3 SlotOffset(int i, float fit)
        {
            // everyone in a row to the RIGHT of the game's knight (the left side is a wall)
            var cam = Camera.main;
            Vector3 right = cam != null ? cam.transform.right : Vector3.right;
            Vector3 back = cam != null ? cam.transform.forward : Vector3.forward;
            right.y = 0; right.Normalize(); back.y = 0; back.Normalize();
            int col = i % 5, row = i / 5, step = col + 1;
            return right * step * _spacing * fit + back * (0.15f * step + row * 1.3f);
        }

        private static Vector3 SlotOffset(int i) => SlotOffset(i, _fit);

        /// <summary>Largest spacing (down to 45%) at which the last knight still stands left of the lobby panel.</summary>
        private static void FitToScreen(int count)
        {
            var cam = Camera.main;
            if (cam == null || count == 0 || _knight == null) { _fit = 1f; return; }
            float limit = InMenu ? Screen.width - 380f * Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f) : Screen.width - 40f;   // the co-op panel sits on the right in the menu
            for (float f = 1f; f >= 0.45f; f -= 0.05f)
            {
                var sp = cam.WorldToScreenPoint(_knight.position + SlotOffset(count - 1, f));
                if (sp.z > 0f && sp.x + 60f <= limit) { _fit = f; return; }
            }
            _fit = 0.45f;
        }

        private static void SyncKnights()
        {
            if (_knight == null) return;
            var ids = new List<ulong>(Net.Peers.Keys);
            ids.Sort();
            // drop knights of players who left
            var gone = new List<ulong>();
            foreach (var id in _knights.Keys) if (!ids.Contains(id)) gone.Add(id);
            foreach (var id in gone) { if (_knights[id] != null) UnityEngine.Object.Destroy(_knights[id]); _knights.Remove(id); }

            FitToScreen(Mathf.Min(ids.Count, 5));
            for (int i = 0; i < ids.Count && i < 30; i++)
            {
                if (!_knights.TryGetValue(ids[i], out var go) || go == null)
                {
                    go = Visuals.CloneRig(_knight.gameObject, "Lobby_" + i);
                    if (go == null) continue;
                    _knights[ids[i]] = go;
                    go.transform.SetPositionAndRotation(_knight.position + SlotOffset(i), _knight.rotation);
                    go.transform.localScale = _knight.lossyScale;
                    go.SetActive(true);
                    int rc = 0; foreach (var r in go.GetComponentsInChildren<Renderer>(true)) if (r != null && r.enabled) rc++;
                    var cam = Camera.main;
                    var sp = cam != null ? cam.WorldToScreenPoint(go.transform.position) : Vector3.zero;
                    Plugin.Log.LogInfo($"[Lobby] knight for {Net.Peers[ids[i]].Name}: root '{_knight.name}' renderers {rc}, pos {go.transform.position}, screen {sp}");
                }
                go.transform.SetPositionAndRotation(_knight.position + SlotOffset(i), _knight.rotation);
                go.transform.localScale = _knight.lossyScale;
                if (!go.activeSelf) go.SetActive(true);
            }
        }

        private static void ClearKnights()
        {
            foreach (var g in _knights.Values) if (g != null) UnityEngine.Object.Destroy(g);
            _knights.Clear();
        }

        // ------------- OnGUI -------------
        public static void Draw(GUIStyle tag, GUIStyle big)
        {
            if (!Net.Active || !Showroom) return;
            var cam = Camera.main;
            float sc = Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f);

            if (cam != null && _knight != null)
            {
                Label(cam, _knight.position, Ui_Name(), Plugin.PlayerColor.Value, LocalReady, "", tag, sc);
                foreach (var kv in _knights)
                    if (kv.Value != null && Net.Peers.TryGetValue(kv.Key, out var p))
                        Label(cam, kv.Value.transform.position, p.Name, p.Color, p.Ready, InCatacombs ? p.Room : "", tag, sc);
            }

            int ready = ReadyCount, total = Net.PlayerCount;
            var col = ready >= total ? new Color(0.4f, 1f, 0.4f) : new Color(1f, 0.85f, 0.45f);
            if (InMenu)
            {
                if (cam == null || _knight == null) return;
                Vector3 doorPos = _door != null ? (BoundsOf(_door.gameObject)?.center ?? _door.position) : _knight.position + Vector3.up * _height;
                var sp = cam.WorldToScreenPoint(doorPos);
                if (sp.z <= 0f) return;
                big.fontSize = Mathf.RoundToInt(40 * sc);
                Ui.Shadowed(new Rect(sp.x - 200 * sc, Screen.height - sp.y - 30 * sc, 400 * sc, 60 * sc), $"READY {ready}/{total}", big, col);
                tag.fontSize = Mathf.RoundToInt(15 * sc);
                Ui.Shadowed(new Rect(sp.x - 200 * sc, Screen.height - sp.y + 28 * sc, 400 * sc, 24 * sc),
                    LocalReady ? "click the door again to cancel" : "click the door when ready", tag, new Color(1, 1, 1, 0.8f));
            }
            else
            {
                // catacombs: READY on the level door itself when we're looking at it
                try
                {
                    var cur = CatacombsManager.I.currentInteractionManager;
                    var ld = cur != null ? cur.TryCast<CatacombsInteractionManager_LevelDoor>() : null;
                    Animator da = null;
                    try { da = ld != null ? ld.doorAnimator : null; } catch { }
                    if (cam != null && da != null)
                    {
                        var c = BoundsOf(da.gameObject)?.center ?? da.transform.position;
                        var dp = cam.WorldToScreenPoint(c);
                        if (dp.z > 0f)
                        {
                            big.fontSize = Mathf.RoundToInt(38 * sc);
                            Ui.Shadowed(new Rect(dp.x - 200 * sc, Screen.height - dp.y - 30 * sc, 400 * sc, 56 * sc), $"READY {ready}/{total}", big, col);
                            tag.fontSize = Mathf.RoundToInt(14 * sc);
                            Ui.Shadowed(new Rect(dp.x - 200 * sc, Screen.height - dp.y + 24 * sc, 400 * sc, 22 * sc), ReadyNames(), tag, new Color(1, 1, 1, 0.85f));
                        }
                    }
                }
                catch { }
                // catacombs: banner at the top
                big.fontSize = Mathf.RoundToInt(32 * sc);
                Ui.Shadowed(new Rect(Screen.width / 2f - 300 * sc, 14 * sc, 600 * sc, 44 * sc), $"NEXT LEVEL - READY {ready}/{total}", big, col);
                tag.fontSize = Mathf.RoundToInt(15 * sc);
                Ui.Shadowed(new Rect(Screen.width / 2f - 300 * sc, 56 * sc, 600 * sc, 22 * sc),
                    LocalReady ? "waiting for the team to finish choosing" : "choose your pages, then go through the level door", tag, new Color(1, 1, 1, 0.8f));
            }
        }

        private static string Ui_Name() => Net.MyName;

        /// <summary>"name ✓  name …" with each player's color, for door labels.</summary>
        public static string ReadyNames()
        {
            var sb = new System.Text.StringBuilder();
            void One(string n, int c, bool r)
            {
                if (sb.Length > 0) sb.Append("   ");
                var col = Ui.ColorOf(c);
                sb.Append("<color=#").Append(((int)(col.r * 255)).ToString("X2")).Append(((int)(col.g * 255)).ToString("X2")).Append(((int)(col.b * 255)).ToString("X2"))
                  .Append(">").Append(n).Append("</color>").Append(r ? " <color=#66ff66>✓</color>" : " <color=#999999>…</color>");
            }
            One(Net.MyName, Plugin.PlayerColor.Value, LocalReady);
            foreach (var p in Net.Peers.Values) One(p.Name, p.Color, p.Ready);
            return sb.ToString();
        }

        public static Bounds? Bounds(GameObject go) => BoundsOf(go);

        private static void Label(Camera cam, Vector3 pos, string name, int color, bool ready, string room, GUIStyle tag, float sc)
        {
            var sp = cam.WorldToScreenPoint(pos + Vector3.up * _height);
            if (sp.z <= 0f) return;
            float y = Screen.height - sp.y;
            tag.fontSize = Mathf.RoundToInt(20 * sc);
            Ui.Shadowed(new Rect(sp.x - 150 * sc, y - 52 * sc, 300 * sc, 26 * sc), name, tag, Ui.ColorOf(color));
            tag.fontSize = Mathf.RoundToInt(16 * sc);
            string status = ready ? "READY" : string.IsNullOrEmpty(room) ? "not ready" : room;
            Ui.Shadowed(new Rect(sp.x - 150 * sc, y - 28 * sc, 300 * sc, 22 * sc), status, tag,
                ready ? new Color(0.4f, 1f, 0.4f) : new Color(1f, 1f, 1f, 0.7f));
        }
    }
}
