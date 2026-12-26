using System;
using System.Diagnostics;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TpmCoop
{
    /// <summary>Owns the co-op session in the game. Port of the Hospital CoopRunner (src/Mod/Net/CoopRunner.cs, 0.6.0) without
    /// a MonoBehaviour (ClassInjector is broken on this Unity build): <see cref="Tick"/> runs once per frame from the
    /// GameApp.Update postfix.
    ///
    /// Always present. What to do comes from <see cref="CoopCfg.Ctl"/> (the co-op window, the hotkeys, or coop.cfg role= at
    /// boot); every change bumps its Generation and the runner tears the old session down and starts the new one, so hosting,
    /// joining and leaving work at runtime without a restart.
    /// * Host: listens once a museum is loaded (the join sends a save). A port that cannot be opened stops hosting (fatal).
    /// * Client: connects from anywhere (main menu included: the join flow brings up the host's museum). After a lost link it
    ///   reconnects with backoff (coop.cfg retries / retry_seconds / retry_max_seconds); a host refusal or used-up retries
    ///   stop it and take it back to the main menu without saving.
    /// * Off: nothing; the game stays vanilla.</summary>
    public sealed class Runner
    {
        public static Runner Instance { get; private set; }
        public static CoopSession Session { get; private set; }

        readonly CoopCfg _cfg;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        ITransport _transport;
        UpnpMapper _upnp;

        /// <summary>UPnP result for the host over TCP ("Players can join at ..."), or empty.</summary>
        public static string Reach { get { var r = Instance; var u = r != null ? r._upnp : null; return u != null ? u.Advice : ""; } }
        ulong _steamHost;   // the Steam host this client reached (to find its new lobby after it comes back)

        /// <summary>Steam friends co-op over the game's own steam_api64 (the game's Steamworks.NET has no networking).
        /// Polled, no callbacks; without Steam it only reports why and TCP keeps working.</summary>
        public static readonly SteamCoopLink Steam = new SteamCoopLink(() => new NativeFlatSteam(), "TwoPointMuseumCoop", CoopPlugin.Version, CoopPlugin.Say);
        /// <summary>The Steam transport while hosting or joining via Steam (lobby code, invites), else null.</summary>
        public static P2PTransport SteamTransport { get { var r = Instance; return r == null ? null : r._transport as P2PTransport; } }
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
        Action<string> _resync;
        bool _hosting;   // the running session is a host session

        static CoopController Ctl { get { return CoopCfg.Ctl; } }

        Runner(CoopCfg cfg) { _cfg = cfg; }

        public static void Create(CoopCfg cfg)
        {
            if (Instance != null) return;
            Instance = new Runner(cfg);
        }

        public static double Now { get { return Instance == null ? 0 : Instance._clock.Elapsed.TotalSeconds; } }
        public static string Status { get { return Instance == null ? "off" : Instance._status; } }
        /// <summary>Test only (step fake-version): the mod version this copy claims at its next session start.</summary>
        public static string FakeVersion;
        public static string FatalError { get { return Instance == null ? null : Instance._fatal; } }

        /// <summary>A client session that is getting or has the host's game (local actions become requests).</summary>
        public static bool IsClient
        {
            get
            {
                var s = Session;
                return s != null && s.Role == CoopRole.Client && (s.State == ClientState.Loading || s.State == ClientState.Active);
            }
        }

        public static bool IsHost { get { var s = Session; return s != null && s.Role == CoopRole.Host; } }

        /// <summary>Set once CoopPlugin has applied the late patch classes; nothing runs before (no intercepts yet).</summary>
        public static bool PatchesReady { get; private set; }
        public static void OnPatchesReady() { PatchesReady = true; }

        /// <summary>Called on the Unity main thread every frame.</summary>
        public void Tick()
        {
            try
            {
                if (!PatchesReady) return;
                var bridge = MuseumBridge.Instance;
                if (bridge == null) return;
                Ui.CoopUi.Tick();
                JoinFlow.Pump();
                if (_cfg.Steam)
                {
                    if (Steam.InviteSeen == null) Steam.InviteSeen = f => Ui.CoopUi.Toast(f.Name + " invited you to co-op: open the co-op window (" + Ui.Hotkeys.KeyName + ") to join", ToastKind.Good);
                    Steam.Tick(Now);
                    if (Ctl.Mode == CoopMode.Off) TakeSteamInvite();
                }
                if (_gen != Ctl.Generation) ApplyIntent(bridge);
                if (Ctl.Mode == CoopMode.Off) return;
                if (Session == null)
                {
                    if (_fatal != null || Now < _nextTry) return;
                    _nextTry = Now + 2;
                    bool host = Ctl.Mode == CoopMode.Host;
                    if (host && !bridge.InLevel) { SetStatus("host: waiting for a museum (load a save)"); return; }
                    if (!host && GameBusy()) { SetStatus("client: waiting for the game to finish loading before connecting"); return; }
                    Begin(bridge, host);
                }
                if (Session != null) { Session.Update(); WatchRoster(); }
                if (_closeWhy != null)
                {
                    string why = _closeWhy; bool rejected = _closeRejected;
                    _closeWhy = null; _closeRejected = false;
                    AfterClose(why, rejected);
                }
            }
            catch (Exception ex) { CoopPlugin.Error("coop tick", ex); _status = "error: " + ex.Message; }
        }

        static bool GameBusy()
        {
            try { var app = GameApp.Instance; return app == null || app.IsLoading; } catch (Exception) { return true; }
        }

        void SetStatus(string s) { if (s != _status) { _status = s; CoopPlugin.Say("[coop] " + s); } }

        void Begin(MuseumBridge bridge, bool host)
        {
            bool steam = Ctl.Link == LinkKind.Steam;
            if (steam)
            {
                if (!_cfg.Steam) { Fail("Steam is off in coop.cfg (steam=0): host or join by address instead", bridge); return; }
                if (!Steam.Ready) { SetStatus("waiting for Steam: " + Steam.Why); return; }   // retried in 2 s; the game may still be starting Steam
                ulong lobby = Ctl.Lobby;
                if (!host && _steamHost != 0) { ulong now = Steam.FriendLobby(_steamHost); if (now != 0) lobby = now; }   // the host came back with a new lobby
                try { _transport = host ? Steam.CreateHost(false, _cfg.AllowOtherVersion) : Steam.CreateJoin(lobby); }
                catch (Exception ex) { Fail("Steam: " + ex.Message, bridge); return; }
                Start(bridge, host, _transport, true);
                return;
            }
            var t = new Transport();
            if (host)
            {
                try { t.Listen(Ctl.Port); }
                catch (Exception ex)
                {
                    try { t.Dispose(); } catch (Exception) { }
                    Fail("cannot listen on port " + Ctl.Port + ": " + ex.Message + " (is another copy or program using it? pick another port)", bridge);
                    return;
                }
                // over the internet: ask the router to forward the port (UPnP) and learn the public address; never during test runs
                if (_cfg.Upnp && _upnp == null && string.IsNullOrEmpty(_cfg.Autotest))
                {
                    _upnp = new UpnpMapper { Log = CoopPlugin.Say };
                    try { _upnp.Start(Ctl.Port); } catch (Exception ex) { CoopPlugin.Error("upnp", ex); _upnp = null; }
                }
            }
            _transport = t;
            Start(bridge, host, t, false);
        }

        void Start(MuseumBridge bridge, bool host, ITransport t, bool steam)
        {
            _hosting = host;
            Sys.ResetCounters();   // nesting counters and echo tokens start clean with every session
            string name = string.IsNullOrEmpty(_cfg.Name) ? (steam ? Steam.PersonaName() : "") : _cfg.Name;
            if (string.IsNullOrEmpty(name)) name = host ? "Host" : "Player";
            var opt = new SessionOptions
            {
                PlayerKey = steam ? Steam.MyKey() : "",
                Name = name, ModVersion = FakeVersion ?? CoopPlugin.Version, Log = l => { CoopPlugin.Say(l); if (_cfg.TraceHits) Testing.Bot.Trace(l); }, Os = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX) ? "mac" : "windows",
                MaxPlayers = _cfg.MaxPlayers, LoadTimeoutSeconds = _cfg.LoadTimeoutSeconds, AllowOtherModVersion = _cfg.AllowOtherVersion,
            };
            var s = new CoopSession(bridge, t, host ? CoopRole.Host : CoopRole.Client, opt, () => Now);
            PatchTrace.Rearm(host ? "hosting" : "joining");
            Session = s;
            bridge.LocalPlayer = host ? 0 : -1;
            MuseumBridge.DecisionSink = (d, subj, o, p) => { var cur = Session; if (cur != null && cur.Role == CoopRole.Host) cur.Decide(d, subj, o, p); };
            _resync = why => { var cur = Session; if (cur != null) cur.RequestResync(why); };
            bridge.ResyncWanted += _resync;
            _got = _total = 0;
            s.Joined += () =>
            {
                bridge.LocalPlayer = s.LocalIndex;
                _attempt = 0;
                var p2p = _transport as P2PTransport;
                if (p2p != null && p2p.HostSteamId != 0) _steamHost = p2p.HostSteamId;
                SetStatus("client: joined as player " + s.LocalIndex);
                Ui.CoopUi.Toast("Joined the host's museum as player " + (s.LocalIndex + 1), ToastKind.Good);
            };
            s.Rejected += r => { _status = "rejected: " + r; _closeWhy = r; _closeRejected = true; Ui.CoopUi.Toast("The host refused you: " + r, ToastKind.Error); };
            s.Notice += n => Ui.CoopUi.Toast(n, ToastKind.Warn);
            s.Closed += r => { if (_closeWhy == null) _closeWhy = r; };
            s.LoadProgress += (got, total) => { _got = got; _total = total; };
            _roster.Reset(); _nextRoster = 0;
            s.PlayerJoined += (i, n) => { CoopPlugin.Say("[coop] player " + i + " joined: " + n); try { HirePlace.DropPlayer(i); } catch (Exception) { } try { ItemRepair.HostSendAfterLoad(); } catch (Exception) { } };
            s.PlayerLeft += (i, n) => { _leftCount++; _lastLeft = n; CoopPlugin.Say("[coop] player " + i + " left: " + n); try { HirePlace.DropPlayer(i); } catch (Exception) { } };
            s.ActionRefused += (a, r) => { CoopPlugin.Say("[coop] action " + a.Kind + " refused: " + r); Ui.CoopUi.Toast(CoopText.RefusedText(a, r), ToastKind.Error); StaffSync.OnRefused(a, r); };
            if (host && steam)
            {
                SetStatus("host: opening a Steam lobby as " + name);
                Ui.CoopUi.Toast("Hosting via Steam: invite friends from the co-op window", ToastKind.Good);
            }
            else if (host)
            {
                SetStatus("host: listening on port " + Ctl.Port + " as " + name);
                Ui.CoopUi.Toast("Hosting on port " + Ctl.Port, ToastKind.Good);
            }
            else if (steam) SetStatus("client: joining Steam lobby " + P2PTransport.LobbyCode(Ctl.Lobby) + " as " + name + AttemptText());
            else
            {
                ((Transport)t).Connect(Ctl.Address, Ctl.Port);
                SetStatus("client: connecting to " + Ctl.Address + ":" + Ctl.Port + " as " + name + AttemptText());
            }
        }

        string AttemptText()
        {
            if (_attempt == 0) return "";
            return _reached ? " (retry " + _attempt + "/" + _cfg.Retries + ")" : " (attempt " + (_attempt + 1) + ", waiting for the host)";
        }

        /// <summary>The session closed (link lost, host dropped us, load failed) or the host refused us.</summary>
        void AfterClose(string why, bool rejected)
        {
            var bridge = MuseumBridge.Instance;
            if (Session != null && Session.LocalIndex >= 0) _reached = true;
            bool wasHost = _hosting;
            bool hostLeft = Session != null && Session.HostSaidBye;   // the host stopped on purpose: don't retry
            Stop(why);
            if (wasHost || Ctl.Mode == CoopMode.Host) return;
            if (hostLeft)
            {
                SetFatal("the host ended the co-op session");
                GiveUp();
                return;
            }
            if (rejected)
            {
                SetFatal("the host refused this client: " + why);
                GiveUp();
                return;
            }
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
            CoopPlugin.Say("[coop] client: connection closed (" + why + "); " + (_reached ? "retry " + _attempt + "/" + _cfg.Retries : "the host has not answered yet, trying again") + " in " + wait.ToString("0.#") + " s");
        }

        /// <summary>No more attempts: a client in the host's museum goes back to the main menu without saving.</summary>
        static void GiveUp()
        {
            try { JoinFlow.LeaveHostGame(); } catch (Exception ex) { CoopPlugin.Error("coop give up", ex); }
        }

        /// <summary>Carry out the player's latest choice: drop whatever runs now and start fresh from the controller's state.</summary>
        void ApplyIntent(MuseumBridge bridge)
        {
            _gen = Ctl.Generation;
            CoopMode was = _prevMode; _prevMode = Ctl.Mode;
            if (Session != null || _transport != null) Stop("changed by the player");
            if (was == CoopMode.Join && Ctl.Mode != CoopMode.Join) GiveUp();   // leaving a host's game: back to the menu, nothing saved
            _fatal = null; _attempt = 0; _reached = false; _leftCount = 0; _lastLeft = null;
            _closeWhy = null; _closeRejected = false; _nextTry = 0; _got = _total = 0;
            _roster.Reset();
            _status = Ctl.Mode == CoopMode.Off ? "off" : Ctl.Describe();
            CoopPlugin.Say("[coop] " + (Ctl.Mode == CoopMode.Off ? "solo (co-op off)" : Ctl.Describe()));
            if (Ctl.Mode == CoopMode.Off && was != CoopMode.Off) Ui.CoopUi.Toast("Left co-op", ToastKind.Info);
        }

        void SetFatal(string reason)
        {
            _fatal = reason;
            Ctl.ReportStopped(reason);
            CoopPlugin.Say("[coop] stopped: " + reason);
            Ui.CoopUi.Toast(reason, ToastKind.Error);
        }

        void Fail(string reason, MuseumBridge bridge)
        {
            CoopPlugin.Say("[coop] " + (Ctl.Mode == CoopMode.Host ? "host: " : "client: ") + reason);
            _status = "error: " + reason;
            SetFatal(reason);
        }

        void WatchRoster()
        {
            if (Now < _nextRoster) return;
            _nextRoster = Now + 0.5;
            var s = Session;
            if (s == null || s.State == ClientState.Closed || (s.Role == CoopRole.Client && s.LocalIndex < 0)) return;
            foreach (var kv in _roster.Observe(s.Players, s.LocalIndex)) Ui.CoopUi.Toast(kv.Key, kv.Value);
        }

        void Stop(string why)
        {
            var s = Session;
            Session = null;
            try { if (s != null) s.Dispose(); } catch (Exception ex) { CoopPlugin.Error("session dispose", ex); }
            var bridge = MuseumBridge.Instance;
            if (bridge != null)
            {
                if (_resync != null) bridge.ResyncWanted -= _resync;
                bridge.LocalPlayer = -1;
            }
            _resync = null;
            MuseumBridge.DecisionSink = null;
            Sys.ResetCounters();
            JoinFlow.Cancel("session ended: " + why);
            try { if (_transport != null) _transport.Dispose(); } catch (Exception) { }
            _transport = null;
            if (_upnp != null) { try { _upnp.Dispose(); } catch (Exception) { } _upnp = null; }
            _hosting = false;
            _status = "stopped: " + why;
        }

        /// <summary>What the session is doing or waiting for (window, status line, logs).</summary>
        /// <summary>An invite accepted before the game started (+connect_lobby): join that lobby once co-op is off.</summary>
        void TakeSteamInvite()
        {
            ulong lobby = Steam.TakePendingLobby();
            if (lobby == 0) return;
            string err;
            if (Ctl.TryJoin(LinkKind.Steam, P2PTransport.LobbyCode(lobby), Ctl.Port, out err)) Ui.CoopUi.Toast("Joining the invited Steam lobby", ToastKind.Info);
            else Ui.CoopUi.Toast("Steam invite: " + err, ToastKind.Error);
        }

        public static string Phase
        {
            get
            {
                var r = Instance;
                if (r == null) return "no co-op runner";
                if (Ctl.Mode == CoopMode.Off) return "solo (co-op off)";
                if (r._fatal != null) return "stopped: " + r._fatal;
                var s = Session;
                if (Ctl.Mode == CoopMode.Host)
                {
                    if (s == null) return r._status;
                    var p2p = r._transport as P2PTransport;
                    if (p2p != null && !p2p.LobbyReady) return "opening a Steam lobby";
                    string where = p2p != null ? "Steam lobby " + P2PTransport.LobbyCode(p2p.LobbyId) : "port " + Ctl.Port;
                    int loading = s.LoadingCount, connected = s.Players.Count - 1;
                    if (s.ActivePlayers.Count > 0) return s.ActivePlayers.Count + " client(s) playing" + (loading > 0 ? ", " + loading + " loading" : "");
                    if (loading > 0) return loading + " client(s) loading the save (host waits up to " + r._cfg.LoadTimeoutSeconds + " s)";
                    if (connected > 0) return connected + " client(s) connected, in the handshake";
                    if (r._leftCount > 0) return "open on " + where + ", no client now; " + r._leftCount + " joined and left (last: " + r._lastLeft + ")";
                    string reach = Reach; return "open on " + where + ", no client connected yet" + (reach.Length > 0 ? ". " + reach : "");
                }
                if (s == null) return r._status;
                switch (s.State)
                {
                    case ClientState.Connecting: return (Ctl.Link == LinkKind.Steam ? "joining Steam lobby " + P2PTransport.LobbyCode(Ctl.Lobby) : "connecting to " + Ctl.Address + ":" + Ctl.Port) + r.AttemptText();
                    case ClientState.Handshake: return "connected, handshake with the host";
                    case ClientState.Loading:
                    {
                        string jp = JoinFlow.Phase;
                        if (jp != null) return "join: " + jp;
                        if (r._total > 0 && r._got < r._total) return "receiving the host's save (" + r._got / 1024 + "/" + r._total / 1024 + " KB)";
                        return "waiting for the host's save";
                    }
                    case ClientState.Active:
                    {
                        var b = MuseumBridge.Instance;
                        return b != null && b.InLevel ? "in the host's museum as player " + (s.LocalIndex + 1) : "joined, waiting for the museum to be up";
                    }
                    case ClientState.Closed: return "closed: " + (s.RejectReason ?? r._status);
                    default: return s.State.ToString();
                }
            }
        }
    }
}
