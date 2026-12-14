using System;
using System.Collections.Generic;
using System.IO;

namespace KorridorCoop
{
    internal enum Msg : byte
    {
        Hello = 1,
        PlayerState = 2,
        Damage = 3,
        Kill = 4,
        EnemyHp = 5,
        GameOver = 6,
        Skeleton = 7,
        Pose = 8,
        Shots = 9,
        HostAction = 10,
        Spawn = 11,
        Pause = 12, // unused since 0.4.1
        EnemyPos = 13,
        Gold = 14,
        Item = 15,
        Phase = 16,
        PhaseRequest = 17,
        BossKilled = 18,
        TeamHit = 19,
        BossHp = 20,
        BossDamage = 21,
        BossDie = 22,
        Settings = 23,
        DebugBoss = 24,
        BossStack = 25,
        RoomMove = 26,
        RoomSync = 27,
    }

    internal sealed class Peer
    {
        public ulong Id;
        public string Name = "?";
        public float X, Hp = 1, MaxHp = 1, RespawnLeft;
        public bool Downed, InRun;
        public float Distance;
        public int Level, Stage;
        public float LastSeen;
        public int Color;
        public bool Ready;
        public string Room = "";
        public int Picks;
        public string Vote = "";
        public int SkeletonVersion = -1;
        public string[] SkeletonPaths;
    }

    /// <summary>Steam lobby with a short join code + P2P messaging through Steam relay.</summary>
    internal static class Net
    {
        public const int Channel = 7;
        public const int MaxPlayers = 250;   // Steam lobby limit - effectively unlimited
        private const string KeyCode = "kcoop_code", KeySeed = "kcoop_seed", KeyVer = "kcoop_ver";
        private const string ProtocolVersion = "26";

        public enum State { Off, Creating, Searching, Joining, InLobby, Failed }

        public static State Status = State.Off;
        public static string StatusText = "";
        public static ulong Lobby;
        public static string Code = "";
        public static int Seed;
        public static ulong Me;
        public static readonly Dictionary<ulong, Peer> Peers = new();

        public static bool Active => Status == State.InLobby;
        public static bool IsHost => Active && SteamApi.LobbyOwner(Lobby) == Me;
        /// <summary>Total players in the lobby, including me (1 when offline).</summary>
        public static int PlayerCount => Active ? Math.Clamp(SteamApi.NumMembers(Lobby), 1, MaxPlayers) : 1;

        public static event Action<ulong, Msg, BinaryReader> OnMessage;

        private static ulong _pendingCall;
        private static float _nextMemberRefresh;
        private static readonly byte[] _recv = new byte[1024 * 1024];
        private static readonly MemoryStream _sendStream = new();
        private static readonly BinaryWriter _w = new(_sendStream);

        // ---------------- lobby ----------------
        public static void CreateLobby()
        {
            if (!SteamApi.Init()) { Fail("Steam not available: " + SteamApi.Error); return; }
            Leave();
            Me = SteamApi.MySteamId();
            Code = NewCode();
            Seed = new Random().Next(1, int.MaxValue);
            _pendingCall = SteamApi.CreateLobby(MaxPlayers);
            Status = State.Creating;
            StatusText = "Creating lobby...";
        }

        public static void JoinByCode(string code)
        {
            code = (code ?? "").Trim().ToUpperInvariant();
            if (code.Length < 4) { Fail("Enter the code from the host"); return; }
            if (!SteamApi.Init()) { Fail("Steam not available: " + SteamApi.Error); return; }
            Leave();
            Me = SteamApi.MySteamId();
            Code = code;
            _pendingCall = SteamApi.RequestLobbiesWithCode(KeyCode, code);
            Status = State.Searching;
            StatusText = "Searching for lobby " + code + "...";
        }

        public static void Leave()
        {
            if (Lobby != 0)
            {
                foreach (var p in Peers.Keys) SteamApi.Close(p);
                SteamApi.LeaveLobby(Lobby);
            }
            Lobby = 0;
            Peers.Clear();
            Status = State.Off;
            StatusText = "";
        }

        private static void Fail(string why)
        {
            Status = State.Failed;
            StatusText = why;
            Plugin.Log.LogWarning("[Net] " + why);
        }

        private static string NewCode()
        {
            const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no O/0/I/1 confusion
            var r = new Random();
            var c = new char[6];
            for (int i = 0; i < c.Length; i++) c[i] = alphabet[r.Next(alphabet.Length)];
            return new string(c);
        }

        // ---------------- per frame ----------------
        public static void Update(float now)
        {
            switch (Status)
            {
                case State.Creating: PollCreate(); break;
                case State.Searching: PollSearch(); break;
                case State.Joining: PollJoin(); break;
                case State.InLobby:
                    if (now >= _nextMemberRefresh) { RefreshMembers(now); _nextMemberRefresh = now + 0.5f; }
                    Receive(now);
                    break;
            }
        }

        private static void PollCreate()
        {
            var r = SteamApi.PollCall<LobbyCreated>(_pendingCall, SteamApi.LobbyCreated_t, out var res);
            if (r == null) return;
            if (r == false || res.Result != 1) { Fail("Could not create lobby (Steam result " + res.Result + ")"); return; }
            Lobby = res.Lobby;
            SteamApi.SetLobbyData(Lobby, KeyCode, Code);
            SteamApi.SetLobbyData(Lobby, KeySeed, Seed.ToString());
            SteamApi.SetLobbyData(Lobby, KeyVer, ProtocolVersion);
            SteamApi.SetJoinable(Lobby, true);
            Status = State.InLobby;
            StatusText = "Hosting. Code: " + Code;
            Plugin.Log.LogInfo($"[Net] Lobby {Lobby} created, code {Code}, seed {Seed}");
        }

        private static void PollSearch()
        {
            var r = SteamApi.PollCall<LobbyMatchList>(_pendingCall, SteamApi.LobbyMatchList_t, out var res);
            if (r == null) return;
            if (r == false || res.Count == 0) { Fail("No lobby found with code " + Code); return; }
            ulong lobby = SteamApi.LobbyByIndex(0);
            _pendingCall = SteamApi.JoinLobby(lobby);
            Status = State.Joining;
            StatusText = "Joining " + Code + "...";
        }

        private static void PollJoin()
        {
            var r = SteamApi.PollCall<LobbyEnter>(_pendingCall, SteamApi.LobbyEnter_t, out var res);
            if (r == null) return;
            if (r == false || res.Response != 1) { Fail("Could not join (lobby full or closed, code " + res.Response + ")"); return; }
            Lobby = res.Lobby;
            if (SteamApi.GetLobbyData(Lobby, KeyVer) != ProtocolVersion)
            {
                SteamApi.LeaveLobby(Lobby); Lobby = 0;
                Fail("Host has a different version of the co-op mod");
                return;
            }
            int.TryParse(SteamApi.GetLobbyData(Lobby, KeySeed), out Seed);
            Status = State.InLobby;
            StatusText = "Joined lobby " + Code;
            Plugin.Log.LogInfo($"[Net] Joined lobby {Lobby}, seed {Seed}");
        }

        private static void RefreshMembers(float now)
        {
            int n = SteamApi.NumMembers(Lobby);
            var seen = new HashSet<ulong>();
            for (int i = 0; i < n; i++)
            {
                ulong id = SteamApi.MemberByIndex(Lobby, i);
                if (id == 0 || id == Me) continue;
                seen.Add(id);
                if (!Peers.ContainsKey(id))
                {
                    Peers[id] = new Peer { Id = id, Name = SteamApi.Name(id), LastSeen = now };
                    SteamApi.Accept(id);
                    // Sending first opens the P2P session from our side, so neither side needs the session-request callback.
                    Begin(Msg.Hello); _w.Write(MyName); SendTo(id, true);
                    Plugin.Log.LogInfo("[Net] Player joined: " + Peers[id].Name);
                }
                else SteamApi.Accept(id);
            }
            var gone = new List<ulong>();
            foreach (var id in Peers.Keys) if (!seen.Contains(id)) gone.Add(id);
            foreach (var id in gone) { Plugin.Log.LogInfo("[Net] Player left: " + Peers[id].Name); SteamApi.Close(id); Peers.Remove(id); }
        }

        private static void Receive(float now)
        {
            int guard = 0;
            while (guard++ < 512 && SteamApi.Available(Channel, out uint size))
            {
                if (size > _recv.Length) { SteamApi.Read(new byte[size], Channel, out _, out _); continue; }
                if (!SteamApi.Read(_recv, Channel, out uint got, out ulong from) || got == 0) break;
                if (!Peers.TryGetValue(from, out var peer)) continue; // not in our lobby
                peer.LastSeen = now;
                try
                {
                    using var ms = new MemoryStream(_recv, 0, (int)got, false);
                    using var r = new BinaryReader(ms);
                    var type = (Msg)r.ReadByte();
                    if (type == Msg.Hello) { peer.Name = r.ReadString(); continue; }
                    OnMessage?.Invoke(from, type, r);
                }
                catch (Exception e) { Plugin.Log.LogWarning("[Net] bad packet: " + e.Message); }
            }
        }

        // ---------------- sending ----------------
        public static BinaryWriter Begin(Msg type)
        {
            _sendStream.SetLength(0);
            _w.Write((byte)type);
            return _w;
        }

        public static void SendAll(bool reliable)
        {
            if (!Active) return;
            _w.Flush();
            var buf = _sendStream.GetBuffer();
            int len = (int)_sendStream.Length;
            foreach (var id in Peers.Keys)
                SteamApi.Send(id, buf, len, reliable ? SteamApi.Reliable : SteamApi.Unreliable, Channel);
        }

        /// <summary>Our name in co-op: the one typed in the co-op menu, else the Steam name.</summary>
        public static string MyName
        {
            get
            {
                var n = Plugin.PlayerName.Value;
                if (!string.IsNullOrWhiteSpace(n)) return n.Trim();
                try { return SteamApi.Name(Me); } catch { return "Player"; }
            }
        }

        public static void BroadcastName()
        {
            if (!Active) return;
            Begin(Msg.Hello); _w.Write(MyName); SendAll(true);
        }

        public static void SendTo(ulong id, bool reliable)
        {
            _w.Flush();
            SteamApi.Send(id, _sendStream.GetBuffer(), (int)_sendStream.Length,
                reliable ? SteamApi.Reliable : SteamApi.Unreliable, Channel);
        }
    }
}
