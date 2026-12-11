using System;
using System.Collections.Generic;
using System.Globalization;

namespace TwoPointCoop.Core.Net
{
    /// <summary>
    /// IP2PBackend over IFlatSteam: what P2PTransport needs, with no Steam callbacks at all. Lobby calls are polled; the
    /// host's lobby and the friends it invited are published as rich presence (SteamPresence), so a friend's mod finds the
    /// invite by polling too, even where Steam's own invite callback never reaches a mod.
    /// </summary>
    public sealed class FlatSteamBackend : IP2PBackend, IP2PQueueInfo
    {
        const int Channel = 7;
        readonly IFlatSteam _s;
        readonly Func<double> _clock;
        ulong _call; bool _creating; ulong _lobbyResult;
        ulong _joinable;
        readonly Dictionary<ulong, double> _invited = new Dictionary<ulong, double>();
        double _nextPresence;
        /// <summary>Seconds an invite stays in the host's rich presence (the friend may be loading the game).</summary>
        public double InviteSeconds = 15 * 60;
        /// <summary>Seconds between rich presence refreshes (the game may clear it).</summary>
        public double PresenceSeconds = 30;
        /// <summary>A public lobby instead of a friends-only one (anyone with the lobby code).</summary>
        public bool OpenToAnyoneWithCode;

        public FlatSteamBackend(IFlatSteam steam, Func<double> clock = null)
        {
            _s = steam;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _clock = clock ?? (() => sw.Elapsed.TotalSeconds);
        }

        public ulong MyId { get { return _s.MySteamId(); } }

        /// <summary>Friends this host has invited and that have not joined yet.</summary>
        public IEnumerable<ulong> Invited { get { return _invited.Keys; } }

        public void Pump()
        {
            double now = _clock();
            if (_call != 0)
            {
                int st = _s.CallState(_call);
                if (st != 0)
                {
                    ulong got = st == 1 ? (_creating ? _s.CreatedLobby(_call) : _s.EnteredLobby(_call)) : 0;
                    _lobbyResult = got != 0 ? got : 1;
                    _call = 0;
                }
            }
            if (_joinable != 0 && now >= _nextPresence) { _nextPresence = now + PresenceSeconds; Publish(now); }
        }

        void Publish(double now)
        {
            if (_joinable == 0) return;
            var members = new HashSet<ulong>(LobbyMembers(_joinable));
            var drop = new List<ulong>();
            foreach (var kv in _invited) if (members.Contains(kv.Key) || now - kv.Value > InviteSeconds) drop.Add(kv.Key);
            foreach (var d in drop) _invited.Remove(d);
            _s.SetRichPresence(SteamPresence.ConnectKey, SteamPresence.ConnectValue(_joinable));
            _s.SetRichPresence(SteamPresence.LobbyKey, _joinable.ToString(CultureInfo.InvariantCulture));
            _s.SetRichPresence(SteamPresence.InvitesKey, SteamPresence.EncodeInvites(_invited.Keys));
        }

        void Unpublish()
        {
            _joinable = 0;
            _invited.Clear();
            _s.SetRichPresence(SteamPresence.ConnectKey, "");
            _s.SetRichPresence(SteamPresence.LobbyKey, "");
            _s.SetRichPresence(SteamPresence.InvitesKey, "");
        }

        public void CreateLobby(int maxMembers) { _creating = true; _lobbyResult = 0; _call = _s.CreateLobby(!OpenToAnyoneWithCode, maxMembers); if (_call == 0) _lobbyResult = 1; }
        public void JoinLobby(ulong lobby) { _creating = false; _lobbyResult = 0; _call = _s.JoinLobby(lobby); if (_call == 0) _lobbyResult = 1; }
        public ulong LobbyResult { get { return _lobbyResult; } }

        public void LeaveLobby(ulong lobby)
        {
            _s.LeaveLobby(lobby);
            if (lobby == _joinable) Unpublish();
        }

        public ulong LobbyOwner(ulong lobby) { return _s.LobbyOwner(lobby); }

        public List<ulong> LobbyMembers(ulong lobby)
        {
            var r = new List<ulong>();
            int n = _s.LobbyMemberCount(lobby);
            for (int i = 0; i < n; i++) r.Add(_s.LobbyMember(lobby, i));
            return r;
        }

        public void SetLobbyData(ulong lobby, string key, string value) { _s.SetLobbyData(lobby, key, value); }
        public string GetLobbyData(ulong lobby, string key) { return _s.GetLobbyData(lobby, key) ?? ""; }
        public bool Send(ulong to, byte[] data) { return _s.SendP2P(to, data, Channel); }
        public int BytesQueuedForSend(ulong to) { return _s.BytesQueued(to); }
        public bool TryRead(out ulong from, out byte[] data) { return _s.ReadP2P(Channel, out from, out data); }
        public void Accept(ulong user) { _s.AcceptP2P(user); }
        public void Close(ulong user) { _s.CloseP2P(user); }

        public void SetJoinable(ulong lobby) { _joinable = lobby; _nextPresence = 0; Publish(_clock()); }
        public void OpenInviteDialog(ulong lobby) { _s.OpenInviteDialog(lobby); }

        public List<KeyValuePair<ulong, string>> OnlineFriends()
        {
            var r = new List<KeyValuePair<ulong, string>>();
            int n = _s.FriendCount();
            for (int i = 0; i < n; i++)
            {
                ulong f = _s.FriendAt(i);
                if (f != 0 && _s.FriendOnline(f)) r.Add(new KeyValuePair<ulong, string>(f, _s.FriendName(f)));
            }
            return r;
        }

        /// <summary>Steam's own lobby invite (a chat message with a Join button) and the polled one in rich presence.</summary>
        public bool Invite(ulong lobby, ulong friend)
        {
            bool steam = _s.InviteToLobby(lobby, friend);
            _invited[friend] = _clock();
            if (lobby == _joinable) Publish(_clock());
            return steam || _joinable == lobby;
        }
    }

    /// <summary>The co-op keys in Steam rich presence, shared by every game's mod. "connect" is Steam's own (friends list "Join Game").</summary>
    public static class SteamPresence
    {
        public const string ConnectKey = "connect", LobbyKey = "tpcoop_lobby", InvitesKey = "tpcoop_inv";
        /// <summary>Steam caps a rich presence value at 256 bytes: 13 ids of up to 17 digits plus commas fit.</summary>
        public const int MaxInvites = 13;

        public static string ConnectValue(ulong lobby) { return "+connect_lobby " + lobby.ToString(CultureInfo.InvariantCulture); }

        /// <summary>The lobby in a "+connect_lobby N" string (a command line or a "connect" rich presence), 0 when none.</summary>
        public static ulong ParseConnect(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            string[] parts = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i + 1 < parts.Length; i++)
            {
                ulong id;
                if (parts[i] == "+connect_lobby" && ulong.TryParse(parts[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out id) && id != 0) return id;
            }
            return 0;
        }

        public static string EncodeInvites(IEnumerable<ulong> ids)
        {
            var parts = new List<string>();
            foreach (var id in ids) { if (parts.Count >= MaxInvites) break; parts.Add(id.ToString(CultureInfo.InvariantCulture)); }
            return string.Join(",", parts.ToArray());
        }

        public static bool InvitesContain(string value, ulong me)
        {
            if (string.IsNullOrEmpty(value) || me == 0) return false;
            foreach (var p in value.Split(','))
            {
                ulong id;
                if (ulong.TryParse(p.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out id) && id == me) return true;
            }
            return false;
        }
    }
}
