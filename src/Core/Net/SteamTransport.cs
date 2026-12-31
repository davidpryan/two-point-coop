#if !NOSTEAM
using System;
using System.Collections.Generic;
using Steamworks;

namespace TwoPointCoop.Core.Net
{
    /// <summary>
    /// The real Steam side of P2PTransport, using the game's own Steam session (its real app id).
    /// Everything that names a Steamworks type lives in this file, so the rest of the mod still loads
    /// on a copy of the game without Steam. Three callbacks are registered (invite accepted, "Join Game",
    /// and P2PSessionConnectFail); everything else is polled.
    /// </summary>
    public class SteamBackend : IP2PBackend, IP2PQueueInfo, IP2PSessionErrors
    {
        const int Channel = 7;

        static Callback<GameLobbyJoinRequested_t> _joinRequested;
        static Callback<GameRichPresenceJoinRequested_t> _richJoinRequested;
        static ulong _pendingLobby;
        // S34-N1: Steam's word that a P2P session failed (what it held for that user is gone), read by P2PTransport.
        static Callback<P2PSessionConnectFail_t> _sessionFailed;
        static readonly System.Collections.Concurrent.ConcurrentQueue<KeyValuePair<ulong, int>> _failedSessions = new System.Collections.Concurrent.ConcurrentQueue<KeyValuePair<ulong, int>>();

        SteamAPICall_t _call = SteamAPICall_t.Invalid;
        bool _creating;
        ulong _lobbyResult;

        /// <summary>
        /// Throws InvalidOperationException while the game has not started Steam yet (call again later),
        /// and a type-load error if the game has no Steamworks at all.
        /// </summary>
        public static void Install()
        {
            SteamUser.GetSteamID();
            // S34-N3: Steam in offline mode has an id but no lobbies or P2P; say "not ready" (retried) instead of "Steam ready".
            if (!SteamUser.BLoggedOn()) throw new InvalidOperationException("Steam is not logged on");
            _sessionFailed = Callback<P2PSessionConnectFail_t>.Create(e => _failedSessions.Enqueue(new KeyValuePair<ulong, int>(e.m_steamIDRemote.m_SteamID, (int)e.m_eP2PSessionError)));
            _joinRequested = Callback<GameLobbyJoinRequested_t>.Create(e => _pendingLobby = e.m_steamIDLobby.m_SteamID);
            _richJoinRequested = Callback<GameRichPresenceJoinRequested_t>.Create(e => TakeConnectString(e.m_rgchConnect));

            // If the game was started by accepting an invite, Steam passes the lobby on the command line.
            TakeConnectString(string.Join(" ", Environment.GetCommandLineArgs()));
        }

        static void TakeConnectString(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            string[] parts = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i + 1 < parts.Length; i++)
            {
                ulong id;
                if (parts[i] == "+connect_lobby" && ulong.TryParse(parts[i + 1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out id)) _pendingLobby = id;
            }
        }

        /// <summary>Lobby the player has asked to join (0 when none). Reading it clears it.</summary>
        public static ulong TakePendingLobby()
        {
            ulong id = _pendingLobby;
            _pendingLobby = 0;
            return id;
        }

        public static string PersonaName() { return SteamFriends.GetPersonaName(); }

        /// <summary>This player's Steam id as text: who they are when they rejoin a host.</summary>
        public static string MyKey() { return SteamUser.GetSteamID().m_SteamID.ToString(System.Globalization.CultureInfo.InvariantCulture); }

        /// <summary>
        /// The lobby a friend is in now (0 if none is known): their "Join Game" rich presence, else the lobby Steam
        /// reports for the game they play. Used to rejoin a host that came back with a new lobby.
        /// </summary>
        public static ulong FriendLobby(ulong friend)
        {
            var id = new CSteamID(friend);
            SteamFriends.RequestFriendRichPresence(id);
            string connect = SteamFriends.GetFriendRichPresence(id, "connect") ?? "";
            string[] parts = connect.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i + 1 < parts.Length; i++)
            {
                ulong lobby;
                if (parts[i] == "+connect_lobby" && ulong.TryParse(parts[i + 1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out lobby) && lobby != 0) return lobby;
            }
            FriendGameInfo_t game;
            if (SteamFriends.GetFriendGamePlayed(id, out game) && game.m_steamIDLobby.IsValid()) return game.m_steamIDLobby.m_SteamID;
            return 0;
        }

        /// <summary>
        /// Test bot (steam-state): a user's "connect" rich presence as Steam reports it now, "" when none. Asked for
        /// first, as FriendLobby does; for a user who is neither a friend nor in a shared lobby Steam may answer later
        /// or not at all (#327).
        /// </summary>
        public static string Presence(ulong user)
        {
            var id = new CSteamID(user);
            SteamFriends.RequestFriendRichPresence(id);
            return SteamFriends.GetFriendRichPresence(id, "connect") ?? "";
        }

        // #327: a lobby search for a host's lobby, by its lobby data "hostid" (P2PTransport.LobbyHostKey). Steam answers a
        // search later (a call result, polled here like the lobby calls), so the first call starts it and returns 0, and
        // a later call (the next reconnect attempt) reads the answer. Only public lobbies are found by a search.
        static SteamAPICall_t _searchCall = SteamAPICall_t.Invalid;
        static ulong _searchFor, _foundFor, _foundLobby;
        static DateTime _searchStarted;

        /// <summary>The lobby a search found for this host (0 while searching or when none), starting a search when none runs.</summary>
        public static ulong LobbyOfHost(ulong host, string modTag)
        {
            if (_searchCall != SteamAPICall_t.Invalid)
            {
                bool failed;
                bool done = SteamUtils.IsAPICallCompleted(_searchCall, out failed);
                if (!done && (DateTime.UtcNow - _searchStarted).TotalSeconds < 60) return _foundFor == host ? _foundLobby : 0;
                ulong found = 0;
                LobbyMatchList_t list;
                if (done && !failed && TryResult(_searchCall, LobbyMatchList_t.k_iCallback, out list))
                {
                    string want = _searchFor.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    for (int i = 0; i < (int)list.m_nLobbiesMatching && found == 0; i++)
                    {
                        CSteamID l = SteamMatchmaking.GetLobbyByIndex(i);
                        if (SteamMatchmaking.GetLobbyData(l, P2PTransport.LobbyHostKey) == want) found = l.m_SteamID;
                    }
                }
                _foundFor = _searchFor; _foundLobby = found;
                _searchCall = SteamAPICall_t.Invalid;
                if (_foundFor == host && found != 0) return found;
            }
            SteamMatchmaking.AddRequestLobbyListStringFilter(P2PTransport.LobbyHostKey, host.ToString(System.Globalization.CultureInfo.InvariantCulture), ELobbyComparison.k_ELobbyComparisonEqual);
            if (!string.IsNullOrEmpty(modTag)) SteamMatchmaking.AddRequestLobbyListStringFilter("mod", modTag, ELobbyComparison.k_ELobbyComparisonEqual);
            SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
            _searchCall = SteamMatchmaking.RequestLobbyList();
            _searchFor = host; _searchStarted = DateTime.UtcNow;
            return _foundFor == host ? _foundLobby : 0;
        }

        public ulong MyId { get { return SteamUser.GetSteamID().m_SteamID; } }

        public void Pump()
        {
            // The game owns Steamworks: it initializes it and pumps callbacks. This mod never calls SteamAPI.Init,
            // Shutdown or RunCallbacks; it only polls the results of its own calls here.
            if (_call == SteamAPICall_t.Invalid) return;
            bool failed;
            if (!SteamUtils.IsAPICallCompleted(_call, out failed)) return;
            _lobbyResult = 1;
            if (!failed)
            {
                if (_creating)
                {
                    LobbyCreated_t created;
                    if (TryResult(_call, LobbyCreated_t.k_iCallback, out created) && created.m_eResult == EResult.k_EResultOK)
                        _lobbyResult = created.m_ulSteamIDLobby;
                }
                else
                {
                    LobbyEnter_t entered;
                    if (TryResult(_call, LobbyEnter_t.k_iCallback, out entered) &&
                        entered.m_EChatRoomEnterResponse == (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
                        _lobbyResult = entered.m_ulSteamIDLobby;
                }
            }
            _call = SteamAPICall_t.Invalid;
        }

        static bool TryResult<T>(SteamAPICall_t call, int callbackId, out T result) where T : struct
        {
            result = default(T);
            int size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(T));
            IntPtr memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
            try
            {
                bool failed;
                if (!SteamUtils.GetAPICallResult(call, memory, size, callbackId, out failed) || failed) return false;
                result = (T)System.Runtime.InteropServices.Marshal.PtrToStructure(memory, typeof(T));
                return true;
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(memory); }
        }

        /// <summary>Set by the mod window before hosting: a public lobby instead of a friends-only one.</summary>
        public static bool OpenToAnyoneWithCode;

        public void CreateLobby(int maxMembers)
        {
            _creating = true;
            _lobbyResult = 0;
            // Friends-only by default. A public lobby is returned by any Steam lobby search for this game, not only to
            // people given the code (issue #49), so the session asks the host before letting each new player in
            // (Session.AskBeforeLettingIn, set by the mod window together with this).
            _call = SteamMatchmaking.CreateLobby(OpenToAnyoneWithCode ? ELobbyType.k_ELobbyTypePublic : ELobbyType.k_ELobbyTypeFriendsOnly, maxMembers);
            if (_call == SteamAPICall_t.Invalid) _lobbyResult = 1;   // S34-N3: Steam refused at once (k_uAPICallInvalid), as FlatSteamBackend
        }

        public void JoinLobby(ulong lobby)
        {
            _creating = false;
            _lobbyResult = 0;
            _call = SteamMatchmaking.JoinLobby(new CSteamID(lobby));
            if (_call == SteamAPICall_t.Invalid) _lobbyResult = 1;   // S34-N3
        }

        public ulong LobbyResult { get { return _lobbyResult; } }

        public void LeaveLobby(ulong lobby)
        {
            SteamMatchmaking.LeaveLobby(new CSteamID(lobby));
            // S34-N4: only this mod's "Join Game" key; ClearRichPresence wiped the game's own presence keys too.
            SteamFriends.SetRichPresence(SteamPresence.ConnectKey, "");
        }

        public ulong LobbyOwner(ulong lobby) { return SteamMatchmaking.GetLobbyOwner(new CSteamID(lobby)).m_SteamID; }

        public List<ulong> LobbyMembers(ulong lobby)
        {
            var id = new CSteamID(lobby);
            var result = new List<ulong>();
            int count = SteamMatchmaking.GetNumLobbyMembers(id);
            for (int i = 0; i < count; i++) result.Add(SteamMatchmaking.GetLobbyMemberByIndex(id, i).m_SteamID);
            return result;
        }

        public void SetLobbyData(ulong lobby, string key, string value) { SteamMatchmaking.SetLobbyData(new CSteamID(lobby), key, value); }
        public string GetLobbyData(ulong lobby, string key) { return SteamMatchmaking.GetLobbyData(new CSteamID(lobby), key); }

        public bool Send(ulong to, byte[] data)
        {
            return SteamNetworking.SendP2PPacket(new CSteamID(to), data, (uint)data.Length, EP2PSend.k_EP2PSendReliable, Channel);
        }

        /// <summary>What Steam still holds for this user (its reliable send queue), -1 when it has no session with them.</summary>
        public int BytesQueuedForSend(ulong to)
        {
            P2PSessionState_t state;
            if (!SteamNetworking.GetP2PSessionState(new CSteamID(to), out state)) return -1;
            return state.m_nBytesQueuedForSend;
        }

        public bool TryRead(out ulong from, out byte[] data)
        {
            from = 0; data = null;
            uint size;
            if (!SteamNetworking.IsP2PPacketAvailable(out size, Channel)) return false;
            var buffer = new byte[size];
            uint read;
            CSteamID remote;
            if (!SteamNetworking.ReadP2PPacket(buffer, size, out read, out remote, Channel)) return false;
            if (read != size) Array.Resize(ref buffer, (int)read);
            from = remote.m_SteamID;
            data = buffer;
            return true;
        }

        public bool TryTakeSessionError(out ulong user, out int error)
        {
            KeyValuePair<ulong, int> e;
            if (!_failedSessions.TryDequeue(out e)) { user = 0; error = 0; return false; }
            user = e.Key; error = e.Value;
            return true;
        }

        public void Accept(ulong user) { SteamNetworking.AcceptP2PSessionWithUser(new CSteamID(user)); }
        public void Close(ulong user) { SteamNetworking.CloseP2PSessionWithUser(new CSteamID(user)); }

        public void SetJoinable(ulong lobby) { SteamFriends.SetRichPresence("connect", "+connect_lobby " + lobby); }
        public void OpenInviteDialog(ulong lobby) { SteamFriends.ActivateGameOverlayInviteDialog(new CSteamID(lobby)); }

        public List<KeyValuePair<ulong, string>> OnlineFriends()
        {
            var result = new List<KeyValuePair<ulong, string>>();
            int count = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
            for (int i = 0; i < count; i++)
            {
                CSteamID friend = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                if (SteamFriends.GetFriendPersonaState(friend) == EPersonaState.k_EPersonaStateOffline) continue;
                result.Add(new KeyValuePair<ulong, string>(friend.m_SteamID, SteamFriends.GetFriendPersonaName(friend)));
            }
            return result;
        }

        public bool Invite(ulong lobby, ulong friend) { return SteamMatchmaking.InviteUserToLobby(new CSteamID(lobby), new CSteamID(friend)); }
    }
}
#endif
