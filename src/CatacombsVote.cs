using System;
using UnityEngine;

namespace KorridorCoop
{
    /// <summary>
    /// Catacombs: the team moves between rooms together. Clicking a door is a vote for it; when every player
    /// has voted for the same door, everyone walks through it at once (each game opens its own copy of that door).
    /// Locked doors behave as in the game (their message shows, no vote).
    /// </summary>
    internal static class CatacombsVote
    {
        public static string LocalVote = "";
        private static CatacombsDoor _door;
        private static bool _bypass;
        private static float _votedAt;

        private static string KeyOf(CatacombsDoor d)
        {
            try
            {
                var room = CatacombsManager.I != null ? CatacombsManager.I.currentInteractionManager : null;
                string r = room != null ? room.gameObject.name : "?";
                int idx = -1;
                var doors = room != null ? room.doors : null;
                if (doors != null) for (int i = 0; i < doors.Length; i++) if (doors[i] != null && doors[i].Pointer == d.Pointer) { idx = i; break; }
                if (idx < 0) { var p = d.transform.position; return $"{r}|{d.gameObject.name}@{Mathf.RoundToInt(p.x)},{Mathf.RoundToInt(p.z)}"; }
                return $"{r}#{idx}";
            }
            catch { return d.gameObject.name; }
        }

        private static float _lastClick = -99f;
        private static string _roomAtVote = "";

        private static string CurrentRoomName
        {
            get { try { var r = CatacombsManager.I != null ? CatacombsManager.I.currentInteractionManager : null; return r != null ? r.gameObject.name : ""; } catch { return ""; } }
        }

        // CatacombsDoor.Click prefix
        public static bool Click_Prefix(CatacombsDoor __instance)
        {
            if (!Net.Active || _bypass || __instance == null) return true;
            bool locked = false;
            try { locked = __instance.Locked(); } catch { }
            if (locked) return true;                      // let the game show "locked"
            if (Time.unscaledTime - _lastClick < 0.7f) return false;   // spam guard
            _lastClick = Time.unscaledTime;
            string key = KeyOf(__instance);
            if (LocalVote == key) { LocalVote = ""; _door = null; Ui.Toast("Vote cancelled"); return false; }
            LocalVote = key; _door = __instance; _votedAt = Time.unscaledTime; _roomAtVote = CurrentRoomName;
            Ui.Toast(Net.PlayerCount > 1 ? "Voted for this way - waiting for the team" : "Going");
            Plugin.Log.LogInfo("[Catacombs] vote " + key);
            return false;
        }

        public static int Agree
        {
            get
            {
                if (string.IsNullOrEmpty(LocalVote)) return 0;
                int n = 1;
                foreach (var p in Net.Peers.Values) if (p.Vote == LocalVote) n++;
                return n;
            }
        }

        private static float _nextRoomSync, _wrongRoomSince = -1f;
        private static string _leaderRoom = "";

        public static void Update()
        {
            if (!Net.Active || !LobbyRoom.InCatacombs) { LocalVote = ""; _door = null; _leaderRoom = ""; _wrongRoomSince = -1f; return; }
            // a vote belongs to the room it was cast in
            if (!string.IsNullOrEmpty(LocalVote) && _roomAtVote != CurrentRoomName) { LocalVote = ""; _door = null; }

            if (Net.IsHost)
            {
                // the leader alone decides: everyone agrees -> tell everybody to go through that door, and go
                if (!string.IsNullOrEmpty(LocalVote) && Agree >= Net.PlayerCount && Net.Peers.Count >= Net.PlayerCount - 1)
                {
                    string key = LocalVote;
                    Plugin.Log.LogInfo("[Catacombs] team agreed on " + key);
                    Net.Begin(Msg.RoomMove).Write(key); Net.SendAll(true);
                    Go(key);
                }
                if (Time.unscaledTime >= _nextRoomSync)
                {
                    _nextRoomSync = Time.unscaledTime + 1f;
                    Net.Begin(Msg.RoomSync).Write(CurrentRoomName); Net.SendAll(true);
                }
            }
            else ClientRecover();
        }

        /// <summary>Walk through the door with this key in our current room.</summary>
        private static void Go(string key)
        {
            CatacombsDoor d = _door;
            if (d == null || KeyOf(d) != key) d = FindDoor(key);
            LocalVote = ""; _door = null;
            if (d == null) { Plugin.Log.LogWarning("[Catacombs] door " + key + " not found here - will follow the leader's room"); return; }
            _bypass = true;
            try { d.Click(); } catch (Exception e) { Plugin.Log.LogWarning("door: " + e.Message); }
            finally { _bypass = false; }
        }

        private static CatacombsDoor FindDoor(string key)
        {
            try
            {
                var room = CatacombsManager.I != null ? CatacombsManager.I.currentInteractionManager : null;
                var doors = room != null ? room.doors : null;
                if (doors != null) foreach (var d in doors) if (d != null && KeyOf(d) == key) return d;
            }
            catch { }
            return null;
        }

        public static void OnRoomMove(System.IO.BinaryReader r)
        {
            string key = r.ReadString();
            if (Net.IsHost || !LobbyRoom.InCatacombs) return;
            Plugin.Log.LogInfo("[Catacombs] leader: go through " + key);
            Go(key);
        }

        public static void OnRoomSync(System.IO.BinaryReader r)
        {
            _leaderRoom = r.ReadString();
        }

        /// <summary>Client: standing in a different room than the leader for 2+ s (missed move, spam...) -> jump to the leader's room.</summary>
        private static void ClientRecover()
        {
            if (string.IsNullOrEmpty(_leaderRoom)) return;
            string mine = CurrentRoomName;
            bool switching = false;
            try { switching = CatacombsManager.I.switching || CatacombsManager.I.leavingScene; } catch { }
            if (mine == _leaderRoom || switching) { _wrongRoomSince = -1f; return; }
            if (_wrongRoomSince < 0f) { _wrongRoomSince = Time.unscaledTime; return; }
            if (Time.unscaledTime - _wrongRoomSince < 2f) return;
            _wrongRoomSince = -1f;
            try
            {
                foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<CatacombsInteractionManager>()))
                {
                    var m = o.TryCast<CatacombsInteractionManager>();
                    if (m == null || m.gameObject.name != _leaderRoom || !m.gameObject.scene.IsValid()) continue;
                    Plugin.Log.LogInfo($"[Catacombs] out of sync ({mine}) - moving to the leader's room {_leaderRoom}");
                    LocalVote = ""; _door = null;
                    CatacombsManager.I.SwitchInteraction(m);
                    Ui.Toast("Rejoined the team");
                    return;
                }
                Plugin.LogOnce("noroom_" + _leaderRoom, "[Catacombs] leader's room not found here: " + _leaderRoom);
            }
            catch (Exception e) { Plugin.LogOnce("recover", "[Catacombs] recover failed: " + e.Message); }
        }

        /// <summary>Above every door of the room: who voted for it (colored names) and n/N.</summary>
        private static void DrawDoorLabels(GUIStyle tag)
        {
            try
            {
                var cam = Camera.main;
                var room = CatacombsManager.I != null ? CatacombsManager.I.currentInteractionManager : null;
                var doors = room != null ? room.doors : null;
                if (cam == null || doors == null) return;
                float sc = Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f);
                int total = Net.PlayerCount;
                foreach (var d in doors)
                {
                    if (d == null || !d.gameObject.activeInHierarchy) continue;
                    string key = KeyOf(d);
                    var sb = new System.Text.StringBuilder();
                    int n = 0;
                    void Add(string name, int c, string vote)
                    {
                        if (vote != key) return;
                        n++;
                        var col = Ui.ColorOf(c);
                        if (sb.Length > 0) sb.Append("  ");
                        sb.Append("<color=#").Append(((int)(col.r * 255)).ToString("X2")).Append(((int)(col.g * 255)).ToString("X2")).Append(((int)(col.b * 255)).ToString("X2")).Append(">").Append(name).Append("</color>");
                    }
                    Add(Net.MyName, Plugin.PlayerColor.Value, LocalVote);
                    foreach (var p in Net.Peers.Values) Add(p.Name, p.Color, p.Vote);
                    var b = LobbyRoom.Bounds(d.gameObject);
                    Vector3 wp = b.HasValue ? new Vector3(b.Value.center.x, b.Value.max.y, b.Value.center.z) : d.transform.position;
                    var sp = cam.WorldToScreenPoint(wp);
                    if (sp.z <= 0f) continue;
                    float y = Screen.height - sp.y;
                    var c2 = n >= total ? new Color(0.4f, 1f, 0.4f) : n > 0 ? new Color(1f, 0.85f, 0.45f) : new Color(1f, 1f, 1f, 0.6f);
                    tag.fontSize = Mathf.RoundToInt(24 * sc);
                    Ui.Shadowed(new Rect(sp.x - 160 * sc, y - 34 * sc, 320 * sc, 30 * sc), $"{n}/{total}", tag, c2);
                    if (n > 0)
                    {
                        tag.fontSize = Mathf.RoundToInt(14 * sc);
                        Ui.Shadowed(new Rect(sp.x - 160 * sc, y - 8 * sc, 320 * sc, 20 * sc), sb.ToString(), tag, Color.white);
                    }
                }
            }
            catch (System.Exception e) { Plugin.LogOnce("doorlabels", "[Catacombs] door labels: " + e.Message); }
        }

        public static void Draw(GUIStyle tag)
        {
            if (!Net.Active || !LobbyRoom.InCatacombs || Net.PlayerCount < 2) return;
            DrawDoorLabels(tag);
            float sc = Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f);
            string line;
            if (string.IsNullOrEmpty(LocalVote))
            {
                int others = 0; foreach (var p in Net.Peers.Values) if (!string.IsNullOrEmpty(p.Vote)) others++;
                line = others > 0 ? $"{others} teammate(s) picked a way - click a door to vote" : "choose the way together: click a door to vote";
            }
            else line = $"your way: {Agree}/{Net.PlayerCount} agree (click the same door again to cancel)";
            tag.fontSize = Mathf.RoundToInt(16 * sc);
            Ui.Shadowed(new Rect(Screen.width / 2f - 400 * sc, 80 * sc, 800 * sc, 24 * sc), line, tag, new Color(0.75f, 0.9f, 1f));
        }
    }
}

