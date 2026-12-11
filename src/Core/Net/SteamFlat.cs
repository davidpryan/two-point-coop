using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace TwoPointCoop.Core.Net
{
    /// <summary>
    /// The few Steam calls co-op needs, as plain ids and strings. NativeFlatSteam answers them from the game's own
    /// steam_api64.dll through Steam's C ("flat") API, so a game whose managed Steamworks.NET was stripped of matchmaking and
    /// networking (Museum, Campus) still gets lobbies, invites and relayed peer-to-peer messages. Tests use a fake.
    /// Every call is polled: no Steam callbacks are registered, because the game owns callback dispatch.
    /// </summary>
    public interface IFlatSteam
    {
        /// <summary>Finds Steam's interfaces. False (with the reason) while the game has not started Steam yet: call again later.</summary>
        bool TryInit(out string why);
        ulong MySteamId();
        uint AppId();
        string PersonaName();
        /// <summary>Starts a lobby call; returns its call handle (0 = Steam refused at once).</summary>
        ulong CreateLobby(bool friendsOnly, int maxMembers);
        ulong JoinLobby(ulong lobby);
        /// <summary>0 = still running, 1 = done, 2 = failed (or unknown handle).</summary>
        int CallState(ulong call);
        /// <summary>The lobby a finished CreateLobby call made (0 when it failed).</summary>
        ulong CreatedLobby(ulong call);
        /// <summary>The lobby a finished JoinLobby call entered (0 when Steam said no: full, gone, banned...).</summary>
        ulong EnteredLobby(ulong call);
        void LeaveLobby(ulong lobby);
        ulong LobbyOwner(ulong lobby);
        int LobbyMemberCount(ulong lobby);
        ulong LobbyMember(ulong lobby, int index);
        string GetLobbyData(ulong lobby, string key);
        bool SetLobbyData(ulong lobby, string key, string value);
        bool InviteToLobby(ulong lobby, ulong friend);
        /// <summary>Reliable, ordered, relayed by Steam when a direct route fails (no port forwarding).</summary>
        bool SendP2P(ulong to, byte[] data, int channel);
        bool ReadP2P(int channel, out ulong from, out byte[] data);
        void AcceptP2P(ulong user);
        void CloseP2P(ulong user);
        /// <summary>Bytes Steam holds for this user, -1 when there is no session.</summary>
        int BytesQueued(ulong to);
        void SetRichPresence(string key, string value);
        void RequestFriendRichPresence(ulong friend);
        string FriendRichPresence(ulong friend, string key);
        int FriendCount();
        ulong FriendAt(int index);
        string FriendName(ulong friend);
        bool FriendOnline(ulong friend);
        /// <summary>The app a friend is playing now (0 when none) and the lobby Steam reports for it (0 when none).</summary>
        bool FriendGame(ulong friend, out uint appId, out ulong lobby);
        void OpenInviteDialog(ulong lobby);
        /// <summary>What Steam passed when it started the game (e.g. "+connect_lobby 1234" after accepting an invite).</summary>
        string LaunchCommandLine();
    }

    /// <summary>
    /// IFlatSteam over the game's steam_api64.dll (Windows x64). The mod never calls SteamAPI_Init, Shutdown or RunCallbacks:
    /// the game owns Steam. Interface accessors are tried newest first; the one the DLL exports is the one its flat functions
    /// were built for, so the vtables always match.
    /// </summary>
    public sealed class NativeFlatSteam : IFlatSteam
    {
        const string Lib = "steam_api64";
        const CallingConvention CC = CallingConvention.Cdecl;
        IntPtr _user, _friends, _mm, _net, _utils, _apps;

        // ---- interface accessors (one per SDK version; only some exist in a given DLL) ----
        [DllImport(Lib, CallingConvention = CC, EntryPoint = "SteamAPI_SteamUser_v023")] static extern IntPtr User23();
        [DllImport(Lib, CallingConvention = CC, EntryPoint = "SteamAPI_SteamUser_v022")] static extern IntPtr User22();
        [DllImport(Lib, CallingConvention = CC, EntryPoint = "SteamAPI_SteamUser_v021")] static extern IntPtr User21();
        [DllImport(Lib, CallingConvention = CC, EntryPoint = "SteamAPI_SteamUser_v020")] static extern IntPtr User20();
        [DllImport(Lib, CallingConvention = CC, EntryPoint = "SteamAPI_SteamFriends_v017")] static extern IntPtr Friends17();
        [DllImport(Lib, CallingConvention = CC, EntryPoint = "SteamAPI_SteamMatchmaking_v009")] static extern IntPtr Mm9();
        [DllImport(Lib, CallingConvention = CC, EntryPoint = "SteamAPI_SteamNetworking_v006")] static extern IntPtr Net6();
        [DllImport(Lib, CallingConvention = CC, EntryPoint = "SteamAPI_SteamUtils_v010")] static extern IntPtr Utils10();
        [DllImport(Lib, CallingConvention = CC, EntryPoint = "SteamAPI_SteamUtils_v009")] static extern IntPtr Utils9();
        [DllImport(Lib, CallingConvention = CC, EntryPoint = "SteamAPI_SteamApps_v008")] static extern IntPtr Apps8();

        // ---- ISteamUser / ISteamUtils / ISteamApps ----
        [DllImport(Lib, CallingConvention = CC)] static extern ulong SteamAPI_ISteamUser_GetSteamID(IntPtr self);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUser_BLoggedOn(IntPtr self);
        [DllImport(Lib, CallingConvention = CC)] static extern uint SteamAPI_ISteamUtils_GetAppID(IntPtr self);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUtils_IsAPICallCompleted(IntPtr self, ulong call, [MarshalAs(UnmanagedType.I1)] out bool failed);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUtils_GetAPICallResult(IntPtr self, ulong call, IntPtr buf, int size, int callbackExpected, [MarshalAs(UnmanagedType.I1)] out bool failed);
        [DllImport(Lib, CallingConvention = CC)] static extern int SteamAPI_ISteamApps_GetLaunchCommandLine(IntPtr self, byte[] buf, int size);

        // ---- ISteamFriends ----
        [DllImport(Lib, CallingConvention = CC)] static extern IntPtr SteamAPI_ISteamFriends_GetPersonaName(IntPtr self);
        [DllImport(Lib, CallingConvention = CC)] static extern int SteamAPI_ISteamFriends_GetFriendCount(IntPtr self, int flags);
        [DllImport(Lib, CallingConvention = CC)] static extern ulong SteamAPI_ISteamFriends_GetFriendByIndex(IntPtr self, int index, int flags);
        [DllImport(Lib, CallingConvention = CC)] static extern int SteamAPI_ISteamFriends_GetFriendPersonaState(IntPtr self, ulong friend);
        [DllImport(Lib, CallingConvention = CC)] static extern IntPtr SteamAPI_ISteamFriends_GetFriendPersonaName(IntPtr self, ulong friend);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamFriends_GetFriendGamePlayed(IntPtr self, ulong friend, IntPtr info);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamFriends_SetRichPresence(IntPtr self, byte[] key, byte[] value);
        [DllImport(Lib, CallingConvention = CC)] static extern IntPtr SteamAPI_ISteamFriends_GetFriendRichPresence(IntPtr self, ulong friend, byte[] key);
        [DllImport(Lib, CallingConvention = CC)] static extern void SteamAPI_ISteamFriends_RequestFriendRichPresence(IntPtr self, ulong friend);
        [DllImport(Lib, CallingConvention = CC)] static extern void SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog(IntPtr self, ulong lobby);

        // ---- ISteamMatchmaking ----
        [DllImport(Lib, CallingConvention = CC)] static extern ulong SteamAPI_ISteamMatchmaking_CreateLobby(IntPtr self, int lobbyType, int maxMembers);
        [DllImport(Lib, CallingConvention = CC)] static extern ulong SteamAPI_ISteamMatchmaking_JoinLobby(IntPtr self, ulong lobby);
        [DllImport(Lib, CallingConvention = CC)] static extern void SteamAPI_ISteamMatchmaking_LeaveLobby(IntPtr self, ulong lobby);
        [DllImport(Lib, CallingConvention = CC)] static extern ulong SteamAPI_ISteamMatchmaking_GetLobbyOwner(IntPtr self, ulong lobby);
        [DllImport(Lib, CallingConvention = CC)] static extern int SteamAPI_ISteamMatchmaking_GetNumLobbyMembers(IntPtr self, ulong lobby);
        [DllImport(Lib, CallingConvention = CC)] static extern ulong SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex(IntPtr self, ulong lobby, int index);
        [DllImport(Lib, CallingConvention = CC)] static extern IntPtr SteamAPI_ISteamMatchmaking_GetLobbyData(IntPtr self, ulong lobby, byte[] key);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamMatchmaking_SetLobbyData(IntPtr self, ulong lobby, byte[] key, byte[] value);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamMatchmaking_InviteUserToLobby(IntPtr self, ulong lobby, ulong friend);

        // ---- ISteamNetworking (classic P2P: reliable, relayed through Valve when a direct route fails) ----
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamNetworking_SendP2PPacket(IntPtr self, ulong to, byte[] data, uint size, int sendType, int channel);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamNetworking_IsP2PPacketAvailable(IntPtr self, out uint size, int channel);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamNetworking_ReadP2PPacket(IntPtr self, byte[] dest, uint size, out uint read, out ulong remote, int channel);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamNetworking_AcceptP2PSessionWithUser(IntPtr self, ulong user);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamNetworking_CloseP2PSessionWithUser(IntPtr self, ulong user);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamNetworking_GetP2PSessionState(IntPtr self, ulong user, IntPtr state);
        [DllImport(Lib, CallingConvention = CC)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamNetworking_AllowP2PPacketRelay(IntPtr self, [MarshalAs(UnmanagedType.I1)] bool allow);

        // Callback ids and layouts (Windows packs Steam callback structs to 8 bytes).
        const int LobbyEnterId = 504, LobbyCreatedId = 513;
        const int LobbyCreatedSize = 16, LobbyEnterSize = 24, FriendGameInfoSize = 24, P2PStateSize = 20;
        const int FriendFlagImmediate = 4, LobbyTypeFriendsOnly = 1, LobbyTypePublic = 2, P2PSendReliable = 2;

        static IntPtr First(params Func<IntPtr>[] accessors)
        {
            foreach (var a in accessors)
            {
                try { IntPtr p = a(); if (p != IntPtr.Zero) return p; }
                catch (EntryPointNotFoundException) { }
            }
            return IntPtr.Zero;
        }

        public bool TryInit(out string why)
        {
            why = "";
            try
            {
                _user = First(User23, User22, User21, User20);
                _friends = First(Friends17);
                _mm = First(Mm9);
                _net = First(Net6);
                _utils = First(Utils10, Utils9);
                _apps = First(Apps8);
            }
            catch (DllNotFoundException) { why = "steam_api64.dll is not loaded"; return false; }
            if (_user == IntPtr.Zero || _utils == IntPtr.Zero) { why = "the game has not started Steam yet"; return false; }
            if (_friends == IntPtr.Zero || _mm == IntPtr.Zero || _net == IntPtr.Zero) { why = "this Steam API has no friends/lobby/networking interface"; return false; }
            if (!SteamAPI_ISteamUser_BLoggedOn(_user)) { why = "Steam is not logged on"; return false; }
            SteamAPI_ISteamNetworking_AllowP2PPacketRelay(_net, true);
            return true;
        }

        public ulong MySteamId() { return SteamAPI_ISteamUser_GetSteamID(_user); }
        public uint AppId() { return SteamAPI_ISteamUtils_GetAppID(_utils); }
        public string PersonaName() { return Utf8.Read(SteamAPI_ISteamFriends_GetPersonaName(_friends)); }

        public ulong CreateLobby(bool friendsOnly, int maxMembers) { return SteamAPI_ISteamMatchmaking_CreateLobby(_mm, friendsOnly ? LobbyTypeFriendsOnly : LobbyTypePublic, maxMembers); }
        public ulong JoinLobby(ulong lobby) { return SteamAPI_ISteamMatchmaking_JoinLobby(_mm, lobby); }

        public int CallState(ulong call)
        {
            if (call == 0) return 2;
            bool failed;
            if (!SteamAPI_ISteamUtils_IsAPICallCompleted(_utils, call, out failed)) return failed ? 2 : 0;
            return failed ? 2 : 1;
        }

        byte[] Result(ulong call, int id, int size)
        {
            IntPtr mem = Marshal.AllocHGlobal(size);
            try
            {
                bool failed;
                if (!SteamAPI_ISteamUtils_GetAPICallResult(_utils, call, mem, size, id, out failed) || failed) return null;
                var b = new byte[size];
                Marshal.Copy(mem, b, 0, size);
                return b;
            }
            finally { Marshal.FreeHGlobal(mem); }
        }

        public ulong CreatedLobby(ulong call)
        {
            var b = Result(call, LobbyCreatedId, LobbyCreatedSize);   // int m_eResult; (pad) uint64 m_ulSteamIDLobby
            return b != null && BitConverter.ToInt32(b, 0) == 1 ? BitConverter.ToUInt64(b, 8) : 0;
        }

        public ulong EnteredLobby(ulong call)
        {
            var b = Result(call, LobbyEnterId, LobbyEnterSize);       // uint64 lobby; uint32 perms; bool locked; (pad) uint32 response
            return b != null && BitConverter.ToUInt32(b, 16) == 1 ? BitConverter.ToUInt64(b, 0) : 0;
        }

        public void LeaveLobby(ulong lobby) { SteamAPI_ISteamMatchmaking_LeaveLobby(_mm, lobby); }
        public ulong LobbyOwner(ulong lobby) { return SteamAPI_ISteamMatchmaking_GetLobbyOwner(_mm, lobby); }
        public int LobbyMemberCount(ulong lobby) { return SteamAPI_ISteamMatchmaking_GetNumLobbyMembers(_mm, lobby); }
        public ulong LobbyMember(ulong lobby, int index) { return SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex(_mm, lobby, index); }
        public string GetLobbyData(ulong lobby, string key) { return Utf8.Read(SteamAPI_ISteamMatchmaking_GetLobbyData(_mm, lobby, Utf8.Z(key))); }
        public bool SetLobbyData(ulong lobby, string key, string value) { return SteamAPI_ISteamMatchmaking_SetLobbyData(_mm, lobby, Utf8.Z(key), Utf8.Z(value)); }
        public bool InviteToLobby(ulong lobby, ulong friend) { return SteamAPI_ISteamMatchmaking_InviteUserToLobby(_mm, lobby, friend); }

        public bool SendP2P(ulong to, byte[] data, int channel) { return SteamAPI_ISteamNetworking_SendP2PPacket(_net, to, data, (uint)data.Length, P2PSendReliable, channel); }

        public bool ReadP2P(int channel, out ulong from, out byte[] data)
        {
            from = 0; data = null;
            uint size;
            if (!SteamAPI_ISteamNetworking_IsP2PPacketAvailable(_net, out size, channel)) return false;
            var buf = new byte[size];
            uint read;
            if (!SteamAPI_ISteamNetworking_ReadP2PPacket(_net, buf, size, out read, out from, channel)) return false;
            if (read != size) Array.Resize(ref buf, (int)read);
            data = buf;
            return true;
        }

        public void AcceptP2P(ulong user) { SteamAPI_ISteamNetworking_AcceptP2PSessionWithUser(_net, user); }
        public void CloseP2P(ulong user) { SteamAPI_ISteamNetworking_CloseP2PSessionWithUser(_net, user); }

        public int BytesQueued(ulong to)
        {
            IntPtr mem = Marshal.AllocHGlobal(P2PStateSize);   // 4 x uint8 flags; int32 bytesQueued; int32 packetsQueued; uint32 ip; uint16 port
            try { return SteamAPI_ISteamNetworking_GetP2PSessionState(_net, to, mem) ? Marshal.ReadInt32(mem, 4) : -1; }
            finally { Marshal.FreeHGlobal(mem); }
        }

        public void SetRichPresence(string key, string value) { SteamAPI_ISteamFriends_SetRichPresence(_friends, Utf8.Z(key), Utf8.Z(value ?? "")); }
        public void RequestFriendRichPresence(ulong friend) { SteamAPI_ISteamFriends_RequestFriendRichPresence(_friends, friend); }
        public string FriendRichPresence(ulong friend, string key) { return Utf8.Read(SteamAPI_ISteamFriends_GetFriendRichPresence(_friends, friend, Utf8.Z(key))); }
        public int FriendCount() { return SteamAPI_ISteamFriends_GetFriendCount(_friends, FriendFlagImmediate); }
        public ulong FriendAt(int index) { return SteamAPI_ISteamFriends_GetFriendByIndex(_friends, index, FriendFlagImmediate); }
        public string FriendName(ulong friend) { return Utf8.Read(SteamAPI_ISteamFriends_GetFriendPersonaName(_friends, friend)); }
        public bool FriendOnline(ulong friend) { return SteamAPI_ISteamFriends_GetFriendPersonaState(_friends, friend) != 0; }

        public bool FriendGame(ulong friend, out uint appId, out ulong lobby)
        {
            appId = 0; lobby = 0;
            IntPtr mem = Marshal.AllocHGlobal(FriendGameInfoSize);   // uint64 gameID; uint32 ip; uint16 port; uint16 qport; uint64 lobby
            try
            {
                if (!SteamAPI_ISteamFriends_GetFriendGamePlayed(_friends, friend, mem)) return false;
                appId = (uint)(Marshal.ReadInt64(mem, 0) & 0xFFFFFF);
                lobby = (ulong)Marshal.ReadInt64(mem, 16);
                return true;
            }
            finally { Marshal.FreeHGlobal(mem); }
        }

        public void OpenInviteDialog(ulong lobby) { SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog(_friends, lobby); }

        public string LaunchCommandLine()
        {
            if (_apps == IntPtr.Zero) return "";
            var buf = new byte[1024];
            int n = SteamAPI_ISteamApps_GetLaunchCommandLine(_apps, buf, buf.Length);
            if (n <= 0) return "";
            int len = Array.IndexOf(buf, (byte)0); if (len < 0 || len > n) len = Math.Min(n, buf.Length);
            return Encoding.UTF8.GetString(buf, 0, len);
        }

        static class Utf8
        {
            public static byte[] Z(string s)
            {
                var b = Encoding.UTF8.GetBytes(s ?? "");
                var z = new byte[b.Length + 1];
                Buffer.BlockCopy(b, 0, z, 0, b.Length);
                return z;
            }

            public static string Read(IntPtr p)
            {
                if (p == IntPtr.Zero) return "";
                int n = 0;
                while (Marshal.ReadByte(p, n) != 0 && n < 65536) n++;
                var b = new byte[n];
                Marshal.Copy(p, b, 0, n);
                return Encoding.UTF8.GetString(b);
            }
        }
    }
}
