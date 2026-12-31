using System;
using System.Collections.Generic;
using System.Globalization;

namespace TwoPointCoop.Core.Net
{
    /// <summary>A friend seen through Steam: hosting co-op (Lobby != 0), and whether they invited this player.</summary>
    public sealed class SteamFriendCoop
    {
        public ulong Id, Lobby;
        public string Name = "";
        public bool InvitedMe;
    }

    /// <summary>
    /// The game-free side of "co-op through Steam friends" for the mods that reach Steam through IFlatSteam (Museum, Campus):
    /// waits for the game to bring Steam up, builds P2PTransport hosts and joiners over FlatSteamBackend, and polls friends'
    /// rich presence for hosts and invites. Call Tick about once a frame on the game thread. Nothing here throws to the
    /// caller: a copy of the game without Steam just reports Why and keeps TCP working.
    /// </summary>
    public sealed class SteamCoopLink
    {
        readonly Func<IFlatSteam> _make;
        readonly string _modTag, _modVersion;
        readonly Action<string> _log;
        readonly Func<double> _clock;
        IFlatSteam _s;
        FlatSteamBackend _backend;
        bool _ready, _dead, _launchTaken;
        string _why = "Steam has not started yet";
        double _nextTry, _nextScan;
        uint _app;
        ulong _me;
        List<SteamFriendCoop> _friends = new List<SteamFriendCoop>();
        readonly HashSet<string> _announced = new HashSet<string>();
        ulong _pendingLobby;

        public double RetrySeconds = 3, ScanSeconds = 10;
        /// <summary>Told once per new invite (friend name, lobby) so the game can show a toast.</summary>
        public Action<SteamFriendCoop> InviteSeen;

        public SteamCoopLink(Func<IFlatSteam> make, string modTag, string modVersion, Action<string> log = null, Func<double> clock = null)
        {
            _clock = clock; _make = make; _modTag = modTag; _modVersion = modVersion ?? ""; _log = log ?? (s => { });
        }

        public bool Ready { get { return _ready; } }
        public string Why { get { return _ready ? "" : _why; } }
        public FlatSteamBackend Backend { get { return _backend; } }
        /// <summary>Friends playing this game now, hosts and invites first.</summary>
        public List<SteamFriendCoop> Friends { get { return _friends; } }

        public string PersonaName() { try { return _ready ? _s.PersonaName() : ""; } catch (Exception) { return ""; } }
        /// <summary>This player's Steam id as text: who they are when they rejoin a host.</summary>
        public string MyKey() { return _ready ? _me.ToString(CultureInfo.InvariantCulture) : ""; }

        public void Tick(double now)
        {
            if (_dead) return;
            try
            {
                if (_ready) P2PTransport.PumpClosings();   // S34-N2: sessions of a disposed transport close once Steam sent its last packets
                if (!_ready)
                {
                    if (now < _nextTry) return;
                    _nextTry = now + RetrySeconds;
                    if (_s == null) _s = _make();
                    string why;
                    if (!_s.TryInit(out why)) { _why = "Steam is not ready yet (" + why + ")"; return; }
                    _me = _s.MySteamId(); _app = _s.AppId();
                    _backend = new FlatSteamBackend(_s, _clock);
                    _ready = true;
                    _log("[coop] Steam ready: " + PersonaName() + " (app " + _app + ")");
                    if (!_launchTaken)
                    {
                        _launchTaken = true;
                        ulong l = SteamPresence.ParseConnect(_s.LaunchCommandLine());
                        if (l == 0) l = SteamPresence.ParseConnect(string.Join(" ", Environment.GetCommandLineArgs()));
                        if (l != 0) { _pendingLobby = l; _log("[coop] started from a Steam invite: lobby " + P2PTransport.LobbyCode(l)); }
                    }
                }
                _backend.Pump();
                if (now >= _nextScan) { _nextScan = now + ScanSeconds; Scan(); }
            }
            catch (DllNotFoundException) { _dead = true; _why = "Steam is not available in this copy of the game (no steam_api64.dll)"; _log("[coop] " + _why); }
            catch (Exception ex)
            {
                _why = "Steam error: " + ex.GetType().Name + " " + ex.Message;
                _log("[coop] " + _why);
                if (!_ready) { _dead = ex is EntryPointNotFoundException || ex is BadImageFormatException; }
            }
        }

        /// <summary>Reads every online friend playing this game: are they hosting, did they invite me.</summary>
        void Scan()
        {
            var list = new List<SteamFriendCoop>();
            int n = _s.FriendCount();
            for (int i = 0; i < n; i++)
            {
                ulong f = _s.FriendAt(i);
                uint app; ulong gameLobby;
                if (f == 0 || !_s.FriendGame(f, out app, out gameLobby) || app != _app) continue;
                _s.RequestFriendRichPresence(f);
                ulong lobby;
                if (!ulong.TryParse(_s.FriendRichPresence(f, SteamPresence.LobbyKey), NumberStyles.None, CultureInfo.InvariantCulture, out lobby)) lobby = 0;
                if (lobby == 0) lobby = SteamPresence.ParseConnect(_s.FriendRichPresence(f, SteamPresence.ConnectKey));
                if (lobby == 0) lobby = gameLobby;
                var c = new SteamFriendCoop { Id = f, Lobby = lobby, Name = _s.FriendName(f) };
                c.InvitedMe = lobby != 0 && SteamPresence.InvitesContain(_s.FriendRichPresence(f, SteamPresence.InvitesKey), _me);
                list.Add(c);
                string key = f + ":" + lobby;
                if (c.InvitedMe && _announced.Add(key))
                {
                    _log("[coop] " + c.Name + " invited you to co-op (lobby " + P2PTransport.LobbyCode(lobby) + ")");
                    if (InviteSeen != null) InviteSeen(c);
                }
            }
            list.Sort((a, b) =>
            {
                int ka = (a.InvitedMe ? 0 : 2) + (a.Lobby != 0 ? 0 : 1), kb = (b.InvitedMe ? 0 : 2) + (b.Lobby != 0 ? 0 : 1);
                return ka != kb ? ka.CompareTo(kb) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            _friends = list;
        }

        /// <summary>Asks for a fresh friends scan on the next Tick (after the window opens, say).</summary>
        public void ScanSoon() { _nextScan = 0; }

        /// <summary>The lobby Steam started the game for (an invite accepted while the game was closed): 0 when none. Reading it clears it.</summary>
        public ulong TakePendingLobby() { ulong l = _pendingLobby; _pendingLobby = 0; return l; }

        /// <summary>The lobby a friend hosts now, from the last scan (0 when none).</summary>
        public ulong FriendLobby(ulong friend)
        {
            foreach (var f in _friends) if (f.Id == friend) return f.Lobby;
            return 0;
        }

        public P2PTransport CreateHost(bool openToAnyoneWithCode = false, bool allowOtherVersions = false)
        {
            if (!_ready) throw new InvalidOperationException(Why);
            _backend.OpenToAnyoneWithCode = openToAnyoneWithCode;
            return P2PTransport.Host(_backend, _modTag, _modVersion, allowOtherVersions, _clock);
        }

        public P2PTransport CreateJoin(ulong lobby)
        {
            if (!_ready) throw new InvalidOperationException(Why);
            return P2PTransport.Join(_backend, lobby, _modTag, _modVersion, 0, _clock);
        }
    }
}
