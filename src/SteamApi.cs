using System;
using System.Runtime.InteropServices;

namespace KorridorCoop
{
    /// <summary>
    /// Thin wrapper over the Steamworks flat C API exported by steam_api64.dll.
    /// The game already initializes Steam (SteamManager), so we only borrow the interfaces.
    /// Async results (lobby create/join/list) are polled through ISteamUtils, so we never
    /// touch the game's callback dispatch.
    /// </summary>
    internal static unsafe class SteamApi
    {
        private static IntPtr _lib;
        private static IntPtr _mm, _utils, _user, _friends, _net;

        // ISteamMatchmaking
        private static delegate* unmanaged[Cdecl]<IntPtr, int, int, ulong> _createLobby;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong> _joinLobby;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, void> _leaveLobby;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, IntPtr, IntPtr, byte> _setLobbyData;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, IntPtr, IntPtr> _getLobbyData;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, int> _getNumMembers;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, int, ulong> _getMemberByIndex;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong> _getLobbyOwner;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, byte, byte> _setLobbyJoinable;
        private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int, void> _addStringFilter;
        private static delegate* unmanaged[Cdecl]<IntPtr, int, void> _addDistanceFilter;
        private static delegate* unmanaged[Cdecl]<IntPtr, int, void> _addResultCountFilter;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong> _requestLobbyList;
        private static delegate* unmanaged[Cdecl]<IntPtr, int, ulong> _getLobbyByIndex;
        // ISteamUtils
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, byte*, byte> _isCallCompleted;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, void*, int, int, byte*, byte> _getCallResult;
        // ISteamUser / ISteamFriends
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong> _getSteamId;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, IntPtr> _getFriendName;
        // ISteamNetworking (classic P2P, goes through Steam relay)
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, void*, uint, int, int, byte> _sendP2P;
        private static delegate* unmanaged[Cdecl]<IntPtr, uint*, int, byte> _isP2PAvailable;
        private static delegate* unmanaged[Cdecl]<IntPtr, void*, uint, uint*, ulong*, int, byte> _readP2P;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, byte> _acceptP2P;
        private static delegate* unmanaged[Cdecl]<IntPtr, ulong, byte> _closeP2P;
        private static delegate* unmanaged[Cdecl]<IntPtr, byte, byte> _allowRelay;

        public static bool Ready { get; private set; }
        public static string Error { get; private set; } = "";

        public const int LobbyCreated_t = 513, LobbyEnter_t = 504, LobbyMatchList_t = 510;

        public static bool Init()
        {
            if (Ready) return true;
            try
            {
                if (!NativeLibrary.TryLoad("steam_api64", out _lib) &&
                    !NativeLibrary.TryLoad("steam_api64.dll", out _lib))
                {
                    // Unity keeps it under <Game>_Data/Plugins/x86_64
                    string p = System.IO.Path.Combine(UnityEngine.Application.dataPath, "Plugins", "x86_64", "steam_api64.dll");
                    _lib = NativeLibrary.Load(p);
                }

                _mm = Accessor("SteamAPI_SteamMatchmaking_v009");
                _utils = Accessor("SteamAPI_SteamUtils_v010", "SteamAPI_SteamUtils_v009");
                _user = Accessor("SteamAPI_SteamUser_v023", "SteamAPI_SteamUser_v022", "SteamAPI_SteamUser_v021");
                _friends = Accessor("SteamAPI_SteamFriends_v017");
                _net = Accessor("SteamAPI_SteamNetworking_v006");

                _createLobby = (delegate* unmanaged[Cdecl]<IntPtr, int, int, ulong>)F("SteamAPI_ISteamMatchmaking_CreateLobby");
                _joinLobby = (delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong>)F("SteamAPI_ISteamMatchmaking_JoinLobby");
                _leaveLobby = (delegate* unmanaged[Cdecl]<IntPtr, ulong, void>)F("SteamAPI_ISteamMatchmaking_LeaveLobby");
                _setLobbyData = (delegate* unmanaged[Cdecl]<IntPtr, ulong, IntPtr, IntPtr, byte>)F("SteamAPI_ISteamMatchmaking_SetLobbyData");
                _getLobbyData = (delegate* unmanaged[Cdecl]<IntPtr, ulong, IntPtr, IntPtr>)F("SteamAPI_ISteamMatchmaking_GetLobbyData");
                _getNumMembers = (delegate* unmanaged[Cdecl]<IntPtr, ulong, int>)F("SteamAPI_ISteamMatchmaking_GetNumLobbyMembers");
                _getMemberByIndex = (delegate* unmanaged[Cdecl]<IntPtr, ulong, int, ulong>)F("SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex");
                _getLobbyOwner = (delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong>)F("SteamAPI_ISteamMatchmaking_GetLobbyOwner");
                _setLobbyJoinable = (delegate* unmanaged[Cdecl]<IntPtr, ulong, byte, byte>)F("SteamAPI_ISteamMatchmaking_SetLobbyJoinable");
                _addStringFilter = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int, void>)F("SteamAPI_ISteamMatchmaking_AddRequestLobbyListStringFilter");
                _addDistanceFilter = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)F("SteamAPI_ISteamMatchmaking_AddRequestLobbyListDistanceFilter");
                _addResultCountFilter = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)F("SteamAPI_ISteamMatchmaking_AddRequestLobbyListResultCountFilter");
                _requestLobbyList = (delegate* unmanaged[Cdecl]<IntPtr, ulong>)F("SteamAPI_ISteamMatchmaking_RequestLobbyList");
                _getLobbyByIndex = (delegate* unmanaged[Cdecl]<IntPtr, int, ulong>)F("SteamAPI_ISteamMatchmaking_GetLobbyByIndex");

                _isCallCompleted = (delegate* unmanaged[Cdecl]<IntPtr, ulong, byte*, byte>)F("SteamAPI_ISteamUtils_IsAPICallCompleted");
                _getCallResult = (delegate* unmanaged[Cdecl]<IntPtr, ulong, void*, int, int, byte*, byte>)F("SteamAPI_ISteamUtils_GetAPICallResult");

                _getSteamId = (delegate* unmanaged[Cdecl]<IntPtr, ulong>)F("SteamAPI_ISteamUser_GetSteamID");
                _getFriendName = (delegate* unmanaged[Cdecl]<IntPtr, ulong, IntPtr>)F("SteamAPI_ISteamFriends_GetFriendPersonaName");

                _sendP2P = (delegate* unmanaged[Cdecl]<IntPtr, ulong, void*, uint, int, int, byte>)F("SteamAPI_ISteamNetworking_SendP2PPacket");
                _isP2PAvailable = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int, byte>)F("SteamAPI_ISteamNetworking_IsP2PPacketAvailable");
                _readP2P = (delegate* unmanaged[Cdecl]<IntPtr, void*, uint, uint*, ulong*, int, byte>)F("SteamAPI_ISteamNetworking_ReadP2PPacket");
                _acceptP2P = (delegate* unmanaged[Cdecl]<IntPtr, ulong, byte>)F("SteamAPI_ISteamNetworking_AcceptP2PSessionWithUser");
                _closeP2P = (delegate* unmanaged[Cdecl]<IntPtr, ulong, byte>)F("SteamAPI_ISteamNetworking_CloseP2PSessionWithUser");
                _allowRelay = (delegate* unmanaged[Cdecl]<IntPtr, byte, byte>)F("SteamAPI_ISteamNetworking_AllowP2PPacketRelay");

                if (_mm == IntPtr.Zero || _utils == IntPtr.Zero || _user == IntPtr.Zero || _net == IntPtr.Zero)
                    throw new Exception("Steam interfaces unavailable (is Steam running and the game launched from Steam?)");

                _allowRelay(_net, 1);
                Ready = true;
            }
            catch (Exception e)
            {
                Error = e.Message;
                Ready = false;
            }
            return Ready;
        }

        private static IntPtr F(string name)
        {
            if (!NativeLibrary.TryGetExport(_lib, name, out var p))
                throw new EntryPointNotFoundException(name);
            return p;
        }

        private static IntPtr Accessor(params string[] names)
        {
            foreach (var n in names)
                if (NativeLibrary.TryGetExport(_lib, n, out var p))
                    return ((delegate* unmanaged[Cdecl]<IntPtr>)p)();
            return IntPtr.Zero;
        }

        // ---------- matchmaking ----------
        public static ulong CreateLobby(int maxMembers) => _createLobby(_mm, 2 /*public*/, maxMembers);
        public static ulong JoinLobby(ulong lobby) => _joinLobby(_mm, lobby);
        public static void LeaveLobby(ulong lobby) { if (lobby != 0) _leaveLobby(_mm, lobby); }
        public static int NumMembers(ulong lobby) => _getNumMembers(_mm, lobby);
        public static ulong MemberByIndex(ulong lobby, int i) => _getMemberByIndex(_mm, lobby, i);
        public static ulong LobbyOwner(ulong lobby) => _getLobbyOwner(_mm, lobby);
        public static void SetJoinable(ulong lobby, bool j) => _setLobbyJoinable(_mm, lobby, (byte)(j ? 1 : 0));

        public static bool SetLobbyData(ulong lobby, string key, string value)
        {
            IntPtr k = Marshal.StringToCoTaskMemUTF8(key), v = Marshal.StringToCoTaskMemUTF8(value);
            try { return _setLobbyData(_mm, lobby, k, v) != 0; }
            finally { Marshal.FreeCoTaskMem(k); Marshal.FreeCoTaskMem(v); }
        }

        public static string GetLobbyData(ulong lobby, string key)
        {
            IntPtr k = Marshal.StringToCoTaskMemUTF8(key);
            try { return Marshal.PtrToStringUTF8(_getLobbyData(_mm, lobby, k)) ?? ""; }
            finally { Marshal.FreeCoTaskMem(k); }
        }

        public static ulong RequestLobbiesWithCode(string key, string code)
        {
            IntPtr k = Marshal.StringToCoTaskMemUTF8(key), v = Marshal.StringToCoTaskMemUTF8(code);
            try
            {
                _addStringFilter(_mm, k, v, 0 /*equal*/);
                _addDistanceFilter(_mm, 3 /*worldwide*/);
                _addResultCountFilter(_mm, 5);
                return _requestLobbyList(_mm);
            }
            finally { Marshal.FreeCoTaskMem(k); Marshal.FreeCoTaskMem(v); }
        }

        public static ulong LobbyByIndex(int i) => _getLobbyByIndex(_mm, i);

        // ---------- async call results ----------
        /// <returns>null while pending; true/false when done (false = io failure)</returns>
        public static bool? PollCall<T>(ulong call, int callbackId, out T result) where T : unmanaged
        {
            result = default;
            byte failed = 0;
            if (_isCallCompleted(_utils, call, &failed) == 0) return null;
            T tmp;
            byte ok = _getCallResult(_utils, call, &tmp, sizeof(T), callbackId, &failed);
            result = tmp;
            return ok != 0 && failed == 0;
        }

        // ---------- users ----------
        public static ulong MySteamId() => _getSteamId(_user);
        public static string Name(ulong id)
        {
            if (_friends == IntPtr.Zero) return id.ToString();
            return Marshal.PtrToStringUTF8(_getFriendName(_friends, id)) ?? id.ToString();
        }

        // ---------- P2P ----------
        public const int Unreliable = 0, Reliable = 2;
        public static bool Send(ulong to, byte[] data, int len, int sendType, int channel)
        {
            fixed (byte* p = data) return _sendP2P(_net, to, p, (uint)len, sendType, channel) != 0;
        }

        public static bool Available(int channel, out uint size)
        {
            uint s = 0;
            bool r = _isP2PAvailable(_net, &s, channel) != 0;
            size = s;
            return r;
        }

        public static bool Read(byte[] buf, int channel, out uint size, out ulong from)
        {
            uint s = 0; ulong f = 0;
            bool r;
            fixed (byte* p = buf) r = _readP2P(_net, p, (uint)buf.Length, &s, &f, channel) != 0;
            size = s; from = f;
            return r;
        }

        public static void Accept(ulong user) => _acceptP2P(_net, user);
        public static void Close(ulong user) => _closeP2P(_net, user);
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    internal struct LobbyCreated
    {
        [FieldOffset(0)] public int Result;          // EResult, 1 = OK
        [FieldOffset(8)] public ulong Lobby;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct LobbyEnter
    {
        [FieldOffset(0)] public ulong Lobby;
        [FieldOffset(8)] public uint Permissions;
        [FieldOffset(12)] public byte Locked;
        [FieldOffset(16)] public uint Response;      // 1 = success
    }

    [StructLayout(LayoutKind.Explicit, Size = 4)]
    internal struct LobbyMatchList
    {
        [FieldOffset(0)] public uint Count;
    }
}
