using System;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

namespace TpcCoop
{
    /// <summary>What the runner needs from the game besides the bridge (game side: src/Game/GameRunnerPort.cs; tests: a fake).</summary>
    public interface IRunnerGame
    {
        /// <summary>The game is loading or not ready to start a client session (main menu still coming up...).</summary>
        bool Busy { get; }
        /// <summary>A client leaves the host's campus: back to the main menu without saving anything.</summary>
        void LeaveHostGame();
        /// <summary>Stop a join in progress (session ended).</summary>
        void CancelJoin(string why);
        /// <summary>What the join flow is doing, or null when no join runs.</summary>
        string JoinPhase { get; }
        void Toast(string text, ToastKind kind);
    }

    /// <summary>Owns the co-op session in the game: the Campus port of Museum's Runner (museum/src/Runner.cs), with the
    /// game, the transport and the clock passed in so the whole lifecycle is tested in the cloud (campus/tests/RunnerTest.cs).
    ///
    /// What to do comes from the <see cref="CoopController"/> (window, hotkeys, coop.cfg role= at boot); each change bumps its
    /// Generation and the runner drops the old session and starts the new one, so host, join and leave work at runtime.
    /// * Host: listens once a campus is loaded. A port that cannot be opened stops hosting (fatal, shown in the window).
    /// * Client: connects from anywhere. A lost link reconnects with backoff (coop.cfg retries / retry_seconds /
    ///   retry_max_seconds); a refusal by the host, the host ending the session (its goodbye) or used-up retries stop it and
    ///   take it to the main menu without saving.
    /// * Off: nothing; the game stays vanilla.</summary>
    public sealed class CampusRunner
    {
        readonly CoopCfg _cfg;
        readonly CoopController _ctl;
        readonly CampusBridge _bridge;
        readonly IRunnerGame _game;
        readonly Func<ITransport> _newTransport;
        readonly Func<double> _clock;
        readonly string _modVersion;

        CampusLink _link;
        ITransport _transport;
        double _nextTry;
        string _status = "off";
        string _fatal;
        string _closeWhy;
        bool _closeRejected;
        int _gen = -1;
        CoopMode _prevMode;
        int _attempt;
        bool _reached;
        int _leftCount; string _lastLeft;
        long _got, _total;
        double _nextRoster;
        readonly RosterWatcher _roster = new RosterWatcher();
        bool _hosting;
        ulong _steamHost;

        /// <summary>Steam friends co-op (lobbies, invites, Join Game) over the game's steam_api64; null = TCP only.</summary>
        public SteamCoopLink Steam;
        /// <summary>The Steam transport while hosting or joining via Steam (lobby code, invites), else null.</summary>
        public P2PTransport SteamTransport { get { return _transport as P2PTransport; } }

        public CampusRunner(CoopCfg cfg, CoopController ctl, CampusBridge bridge, IRunnerGame game, string modVersion,
            Func<ITransport> newTransport = null, Func<double> clock = null)
        {
            _cfg = cfg; _ctl = ctl; _bridge = bridge; _game = game; _modVersion = modVersion;
            _newTransport = newTransport ?? (() => new Transport());
            if (clock == null) { var sw = System.Diagnostics.Stopwatch.StartNew(); clock = () => sw.Elapsed.TotalSeconds; }
            _clock = clock;
        }

        double Now { get { return _clock(); } }
        public CoopController Controller { get { return _ctl; } }
        public CoopSession Session { get { return _link == null ? null : _link.Session; } }
        public string Status { get { return _status; } }
        public string FatalError { get { return _fatal; } }
        public int Attempt { get { return _attempt; } }

        public bool IsHost { get { var s = Session; return s != null && s.Role == Role.Host; } }
        public bool IsClient
        {
            get { var s = Session; return s != null && s.Role == Role.Client && (s.State == ClientState.Loading || s.State == ClientState.Active); }
        }

        /// <summary>Once per frame on the main thread.</summary>
        public void Tick()
        {
            try
            {
                if (Steam != null)
                {
                    Steam.Tick(Now);
                    if (_ctl.Mode == CoopMode.Off) TakeSteamInvite();
                }
                if (_gen != _ctl.Generation) ApplyIntent();
                if (_ctl.Mode == CoopMode.Off) return;
                if (_link == null)
                {
                    if (_fatal != null || Now < _nextTry) return;
                    _nextTry = Now + 2;
                    bool host = _ctl.Mode == CoopMode.Host;
                    if (host && !_bridge.InLevel) { SetStatus("host: waiting for a campus (load a save)"); return; }
                    if (!host && _game.Busy) return;
                    Begin(host);
                }
                if (_link != null) { _link.Update(); WatchRoster(); }
                if (_closeWhy != null)
                {
                    string why = _closeWhy; bool rejected = _closeRejected;
                    _closeWhy = null; _closeRejected = false;
                    AfterClose(why, rejected);
                }
            }
            catch (Exception ex) { CampusLog.Error("coop tick", ex); _status = "error: " + ex.Message; }
        }

        void SetStatus(string s) { if (s != _status) { _status = s; CampusLog.Say("[coop] " + s); } }

        void Begin(bool host)
        {
            bool steam = _ctl.Link == LinkKind.Steam;
            ITransport t;
            if (steam)
            {
                if (Steam == null) { Fail("Steam is not available in this build; use LAN or a VPN (Tailscale, ZeroTier)"); return; }
                if (!Steam.Ready) { SetStatus("waiting for Steam: " + Steam.Why); return; }   // retried in 2 s; the game may still be starting Steam
                ulong lobby = _ctl.Lobby;
                if (!host && _steamHost != 0) { ulong now = Steam.FriendLobby(_steamHost); if (now != 0) lobby = now; }   // the host came back with a new lobby
                try { t = host ? Steam.CreateHost(false, _cfg.AllowOtherVersion) : Steam.CreateJoin(lobby); }
                catch (Exception ex) { Fail("Steam: " + ex.Message); return; }
            }
            else t = _newTransport();
            if (host && !steam)
            {
                var tcp = t as Transport;
                try { if (tcp != null) tcp.Listen(_ctl.Port); }
                catch (Exception ex)
                {
                    try { t.Dispose(); } catch (Exception) { }
                    Fail("cannot listen on port " + _ctl.Port + ": " + ex.Message + " (is another copy or program using it? pick another port)");
                    return;
                }
            }
            _transport = t;
            _hosting = host;
            string name = string.IsNullOrEmpty(_cfg.Name) ? (steam ? Steam.PersonaName() : "") : _cfg.Name;
            if (string.IsNullOrEmpty(name)) name = host ? "Host" : "Player";
            var opt = new SessionOptions
            {
                PlayerKey = steam ? Steam.MyKey() : "",
                Name = name, ModVersion = _modVersion, Log = CampusLog.Say, Os = "Windows",
                MaxPlayers = _cfg.MaxPlayers, LoadTimeoutSeconds = _cfg.LoadTimeoutSeconds, AllowOtherModVersion = _cfg.AllowOtherVersion,
            };
            var link = host ? CampusLink.Host(_bridge, t, opt, _clock) : CampusLink.Client(_bridge, t, opt, _clock);
            _link = link;
            var s = link.Session;
            _got = _total = 0;
            s.Joined += () =>
            {
                _attempt = 0;
                var p2p = _transport as P2PTransport;
                if (p2p != null && p2p.HostSteamId != 0) _steamHost = p2p.HostSteamId;
                SetStatus("client: joined as player " + s.LocalIndex);
                _game.Toast("Joined the host's campus as player " + (s.LocalIndex + 1), ToastKind.Good);
            };
            s.Rejected += r => { _status = "rejected: " + r; _closeWhy = r; _closeRejected = true; _game.Toast("The host refused you: " + r, ToastKind.Error); };
            s.Notice += n => _game.Toast(n, ToastKind.Warn);
            s.Closed += r => { if (_closeWhy == null) _closeWhy = r; };
            s.LoadProgress += (got, total) => { _got = got; _total = total; };
            _roster.Reset(); _nextRoster = 0;
            s.PlayerJoined += (i, n) => CampusLog.Say("[coop] player " + i + " joined: " + n);
            s.PlayerLeft += (i, n) => { _leftCount++; _lastLeft = n; CampusLog.Say("[coop] player " + i + " left: " + n); };
            s.ActionRefused += (a, r) => { CampusLog.Say("[coop] action " + a.Kind + " refused: " + r); _game.Toast(CoopText.RefusedText(a, r), ToastKind.Error); };
            if (host && steam)
            {
                SetStatus("host: opening a Steam lobby as " + name);
                _game.Toast("Hosting via Steam: invite friends from the co-op window", ToastKind.Good);
            }
            else if (host)
            {
                SetStatus("host: listening on port " + _ctl.Port + " as " + name);
                _game.Toast("Hosting on port " + _ctl.Port, ToastKind.Good);
            }
            else if (steam) SetStatus("client: joining Steam lobby " + P2PTransport.LobbyCode(_ctl.Lobby) + " as " + name + AttemptText());
            else
            {
                var tcp = t as Transport;
                if (tcp != null) tcp.Connect(_ctl.Address, _ctl.Port);
                SetStatus("client: connecting to " + _ctl.Address + ":" + _ctl.Port + " as " + name + AttemptText());
            }
        }

        /// <summary>An invite accepted before the game started (+connect_lobby): join that lobby once co-op is off.</summary>
        void TakeSteamInvite()
        {
            ulong lobby = Steam.TakePendingLobby();
            if (lobby == 0) return;
            string err;
            if (_ctl.TryJoin(LinkKind.Steam, P2PTransport.LobbyCode(lobby), _ctl.Port, out err)) _game.Toast("Joining the invited Steam lobby", ToastKind.Info);
            else _game.Toast("Steam invite: " + err, ToastKind.Error);
        }

        string AttemptText()
        {
            if (_attempt == 0) return "";
            return _reached ? " (retry " + _attempt + "/" + _cfg.Retries + ")" : " (attempt " + (_attempt + 1) + ", waiting for the host)";
        }

        void AfterClose(string why, bool rejected)
        {
            var s = Session;
            if (s != null && s.LocalIndex >= 0) _reached = true;
            bool hostLeft = s != null && s.HostSaidBye;
            bool wasHost = _hosting;
            Stop(why);
            if (wasHost || _ctl.Mode == CoopMode.Host) return;
            if (rejected) { SetFatal("the host refused this client: " + why); GiveUp(); return; }
            // the host closed the session on purpose (stop hosting, quit): no reconnects, back to the main menu
            if (hostLeft) { SetFatal("the host ended the co-op session"); GiveUp(); return; }
            _attempt++;
            if (_reached && _attempt > _cfg.Retries)
            {
                SetFatal("gave up after " + _cfg.Retries + " reconnect attempt(s); last: " + why);
                GiveUp();
                return;
            }
            double wait = _cfg.RetryDelay(_attempt);
            _nextTry = Now + wait;
            _status = "client: " + why + "; reconnecting in " + wait.ToString("0.#") + " s" + AttemptText();
            CampusLog.Say("[coop] client: connection closed (" + why + "); " + (_reached ? "retry " + _attempt + "/" + _cfg.Retries : "the host has not answered yet, trying again") + " in " + wait.ToString("0.#") + " s");
        }

        void GiveUp()
        {
            try { _game.LeaveHostGame(); } catch (Exception ex) { CampusLog.Error("coop give up", ex); }
        }

        void ApplyIntent()
        {
            _gen = _ctl.Generation;
            CoopMode was = _prevMode; _prevMode = _ctl.Mode;
            if (_link != null || _transport != null) Stop("changed by the player");
            if (was == CoopMode.Join && _ctl.Mode != CoopMode.Join) GiveUp();
            _fatal = null; _attempt = 0; _reached = false; _leftCount = 0; _lastLeft = null;
            _closeWhy = null; _closeRejected = false; _nextTry = 0; _got = _total = 0;
            _roster.Reset();
            _status = _ctl.Mode == CoopMode.Off ? "off" : _ctl.Describe();
            CampusLog.Say("[coop] " + (_ctl.Mode == CoopMode.Off ? "solo (co-op off)" : _ctl.Describe()));
            if (_ctl.Mode == CoopMode.Off && was != CoopMode.Off) _game.Toast("Left co-op", ToastKind.Info);
        }

        void SetFatal(string reason)
        {
            _fatal = reason;
            _ctl.ReportStopped(reason);
            CampusLog.Say("[coop] stopped: " + reason);
            _game.Toast(reason, ToastKind.Error);
        }

        void Fail(string reason)
        {
            CampusLog.Say("[coop] " + (_ctl.Mode == CoopMode.Host ? "host: " : "client: ") + reason);
            _status = "error: " + reason;
            SetFatal(reason);
        }

        void WatchRoster()
        {
            if (Now < _nextRoster) return;
            _nextRoster = Now + 0.5;
            var s = Session;
            if (s == null || s.State == ClientState.Closed || (s.Role == Role.Client && s.LocalIndex < 0)) return;
            foreach (var kv in _roster.Observe(s.Players, s.LocalIndex)) _game.Toast(kv.Key, kv.Value);
        }

        void Stop(string why)
        {
            var l = _link;
            _link = null;
            if (l != null) l.Dispose();
            try { _game.CancelJoin("session ended: " + why); } catch (Exception ex) { CampusLog.Error("cancel join", ex); }
            try { if (_transport != null) _transport.Dispose(); } catch (Exception) { }
            _transport = null;
            _hosting = false;
            _status = "stopped: " + why;
        }

        /// <summary>Unloading: end everything without reconnecting.</summary>
        public void Shutdown() { if (_link != null || _transport != null) Stop("plugin unloading"); }

        /// <summary>What the session is doing or waiting for (window, status line, logs).</summary>
        public string Phase
        {
            get
            {
                if (_ctl.Mode == CoopMode.Off) return "solo (co-op off)";
                if (_fatal != null) return "stopped: " + _fatal;
                var s = Session;
                if (_ctl.Mode == CoopMode.Host)
                {
                    if (s == null) return _status;
                    var p2p = _transport as P2PTransport;
                    if (p2p != null && !p2p.LobbyReady) return "opening a Steam lobby";
                    string where = p2p != null ? "Steam lobby " + P2PTransport.LobbyCode(p2p.LobbyId) : "port " + _ctl.Port;
                    int loading = s.LoadingCount, connected = s.Players.Count - 1;
                    if (s.ActivePlayers.Count > 0) return s.ActivePlayers.Count + " client(s) playing" + (loading > 0 ? ", " + loading + " loading" : "");
                    if (loading > 0) return loading + " client(s) loading the save (host waits up to " + _cfg.LoadTimeoutSeconds + " s)";
                    if (connected > 0) return connected + " client(s) connected, in the handshake";
                    if (_leftCount > 0) return "open on " + where + ", no client now; " + _leftCount + " joined and left (last: " + _lastLeft + ")";
                    return "open on " + where + ", no client connected yet";
                }
                if (s == null) return _status;
                switch (s.State)
                {
                    case ClientState.Connecting: return (_ctl.Link == LinkKind.Steam ? "joining Steam lobby " + P2PTransport.LobbyCode(_ctl.Lobby) : "connecting to " + _ctl.Address + ":" + _ctl.Port) + AttemptText();
                    case ClientState.Handshake: return "connected, handshake with the host";
                    case ClientState.Loading:
                    {
                        string jp = _game.JoinPhase;
                        if (jp != null) return "join: " + jp;
                        if (_total > 0 && _got < _total) return "receiving the host's save (" + _got / 1024 + "/" + _total / 1024 + " KB)";
                        return "waiting for the host's save";
                    }
                    case ClientState.Active:
                        return _bridge.InLevel ? "in the host's campus as player " + (s.LocalIndex + 1) : "joined, waiting for the campus to be up";
                    case ClientState.Closed: return "closed: " + (s.RejectReason ?? _status);
                    default: return s.State.ToString();
                }
            }
        }
    }
}
