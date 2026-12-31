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
        /// <summary>What players outside this network can type to join (the router said it opened the port), or empty.</summary>
        public static string PublicAddress { get { var r = Instance; var u = r != null ? r._upnp : null; return u != null ? u.JoinAddress ?? "" : ""; } }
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
        readonly ReconnectPolicy _again = new ReconnectPolicy();
        string _waiting;   // a problem outside the session that is tried again by itself, for the window
        string _lastWhy;   // why the last session ended
        int _leftCount; string _lastLeft;
        readonly JoinProgress _progress = new JoinProgress();
        /// <summary>The download of the host's museum (the window's bar).</summary>
        public static JoinProgress Progress { get { var r = Instance; return r == null ? null : r._progress; } }
        readonly TimeFeedFold _timeFold = new TimeFeedFold(3.0);
        double _lastRestore = -100, _lastRefusalFeed = -100;

        /// <summary>"Games on your network": the host's answers and the window's search. Not in test runs, and off with lan=0.</summary>
        public static readonly LanGames Lan = new LanGames("museum", 7787, () => { var c = CoopCfg.Current; return c != null && c.Lan && string.IsNullOrEmpty(c.Autotest); },
            () => CoopCfg.Current.Recent.Items, CoopPlugin.Say, () => Now);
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
            _frame++;
            Cost.Begin(_frame);
            try { TickCore(); } finally { Cost.End(); }
            if (Session != null && Now >= _nextCost) LogCost();
        }

        static readonly CostMeter Cost = new CostMeter("session");
        internal static readonly CostMeter UiCost = new CostMeter("interface");
        static int _frame; double _nextCost;
        internal static int Frame { get { return _frame; } }

        /// <summary>What co-op cost since the last such line: every 5 minutes of a session and at its end.</summary>
        void LogCost()
        {
            if (Cost.Frames > 600) CoopPlugin.Say("[coop] cost: " + Cost + "; " + UiCost);
            Cost.Reset(); UiCost.Reset(); _nextCost = Now + 300;
        }

        void TickCore()
        {
            try
            {
                if (!PatchesReady) return;
                var bridge = MuseumBridge.Instance;
                if (bridge == null) return;
                Ui.CoopUi.Tick();
                foreach (var e in _timeFold.Due(Now)) Ui.CoopUi.Activity(e.Player, e.Name, e.Text);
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
                if (Session != null) { Session.Update(); Lan.PollHost(); WatchRoster(); if (Session.State == ClientState.Loading) _restoreLater = null;   // a fresh copy is on its way: it puts that right too
                    if (_restoreLater != null && Now - _lastRestore >= 15 && Session.State == ClientState.Active) Restore(Session, _restoreLater); }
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
            _waiting = null;
            if (steam)
            {
                if (!_cfg.Steam) { Fail("Steam is off in coop.cfg (steam=0): host or join by address instead", bridge); return; }
                if (!Steam.Ready) { _waiting = "Steam: " + Steam.Why; SetStatus("waiting for Steam: " + Steam.Why); return; }   // retried in 2 s; the game may still be starting Steam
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
                    CoopPlugin.Say("[coop] host: cannot listen on port " + Ctl.Port + ": " + ex.Message);
                    Fail("Port " + Ctl.Port + " cannot be opened. Another copy of the game or another program is probably using it. Close that, or choose another port and tell your friends.", bridge);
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
            _hosting = host; _restoreLater = null;
            Sys.ResetCounters();   // nesting counters and echo tokens start clean with every session
            string name = string.IsNullOrEmpty(_cfg.Name) ? (steam ? Steam.PersonaName() : "") : _cfg.Name;
            if (string.IsNullOrEmpty(name)) name = host ? "Host" : "Player";
            var opt = new SessionOptions
            {
                PlayerKey = steam ? Steam.MyKey() : "",
                Name = name, ModVersion = FakeVersion ?? CoopPlugin.Version, Log = l => { CoopPlugin.Say(l); if (_cfg.TraceHits) Testing.Bot.Trace(l); }, Os = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX) ? "mac" : "windows",
                MaxPlayers = _cfg.MaxPlayers, LoadTimeoutSeconds = _cfg.LoadTimeoutSeconds, AllowOtherModVersion = _cfg.AllowOtherVersion,
                Password = _cfg.Password ?? "", Place = "museum", JoinerMayHaveMoreDlc = true, CategoryOf = a => OpTable.CategoryOf(a, x => HirePlace.ReservedBy(x.Get("name")) == x.Player), DescribeCategory = OpTable.DescribeCategory,
                // batch 37b: a client whose link drops while it loads the host's museum usually reconnects (2 s, then 4 s, ...):
                // the host stays paused for it a while instead of playing on alone
                JoinPauseGraceSeconds = 20,
            };
            // so a host that removed this copy still knows it after a restart
            if (!host && string.IsNullOrEmpty(_cfg.Autotest)) { try { opt.InstallId = InstallId.LoadOrCreate(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "coop-player-id.txt")); } catch (Exception) { } }
            var s = new CoopSession(bridge, t, host ? CoopRole.Host : CoopRole.Client, opt, () => Now);
            PatchTrace.Rearm(host ? "hosting" : "joining");
            Session = s;
            bridge.LocalPlayer = host ? 0 : -1;
            MuseumBridge.DecisionSink = (d, subj, o, p) => { var cur = Session; if (cur != null && cur.Role == CoopRole.Host) cur.Decide(d, subj, o, p); };
            _resync = why => { var cur = Session; if (cur != null) cur.RequestResync(why); };
            bridge.ResyncWanted += _resync;
            _progress.Reset();
            Ui.CoopUi.ResetSession(); _timeFold.Clear();
            Listen(s);
            s.Joined += () =>
            {
                bridge.LocalPlayer = s.LocalIndex;
                _again.Joined();
                if (!steam) RememberHost();
                var p2p = _transport as P2PTransport;
                if (p2p != null && p2p.HostSteamId != 0) _steamHost = p2p.HostSteamId;
                SetStatus("client: joined as player " + s.LocalIndex);
                Ui.CoopUi.Toast("Joined the host's museum as player " + (s.LocalIndex + 1), ToastKind.Good);
            };
            s.Rejected += r => { _status = "rejected: " + r; _closeWhy = r; _closeRejected = true; Ui.CoopUi.Toast(r, ToastKind.Error); };
            s.Notice += n => Ui.CoopUi.Toast(n, ToastKind.Warn);
            s.Closed += r => { if (_closeWhy == null) _closeWhy = r; };
            s.LoadProgress += (got, total) => _progress.Report(got, total, Now);
            _roster.Reset(); _nextRoster = 0;
            s.PlayerJoined += (i, n) => { CoopPlugin.Say("[coop] player " + i + " joined: " + n); try { HirePlace.PlayerJoined(i); } catch (Exception) { } try { StaffSync.ResendLeaving(); } catch (Exception) { } try { ItemRepair.HostSendAfterLoad(); } catch (Exception) { } };
            s.PlayerLeft += (i, n) => { _leftCount++; _lastLeft = n; CoopPlugin.Say("[coop] player " + i + " left: " + n); try { HirePlace.DropPlayer(i); } catch (Exception) { } };
            s.ActionRefused += ClientRequests.OnRefused;   // batch 30c: log, plain-words toast with the game's label (not for silent repeats), staff cleanup, repeat guard
            s.ActionRefused += (a, r) => Ui.Overlay.Refused(s, a, r);   // at the spot
            s.ActionRefused += (a, r) => RestoreIfShown(s, a, r);
            if (host && steam)
            {
                SetStatus("host: opening a Steam lobby as " + name);
                Ui.CoopUi.Toast("Hosting via Steam: invite friends from the co-op window", ToastKind.Good);
            }
            else if (host)
            {
                Lan.StartHost(Ctl.Port, () => new LanGame { Name = name, ModVersion = opt.ModVersion, Port = Ctl.Port, Players = s.Players.Count, MaxPlayers = opt.MaxPlayers, Password = !string.IsNullOrEmpty(opt.Password) });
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

        /// <summary>What the window shows of the session: the who-did-what list, chat, pings, reports.</summary>
        void Listen(CoopSession s)
        {
            s.ActionApplied += (pl, nm, a) =>
            {
                if (_timeFold.Add(pl, nm, a, Now)) return;   // pause / resume / speed: folded, shown once the player settles
                string line = OpTable.Describe(a, Ui.LocalView.Noun);
                if (line != null) Ui.CoopUi.Activity(pl, nm, line);
            };
            s.ClientActionRefused += (a, nm, why) =>
            {
                if (CoopText.IsSilentRefusal(a, why)) return;
                CoopPlugin.Say("[coop] refused " + a.Kind + " " + (a.Get("op") ?? "") + " from player " + a.Player + ": " + why);
                if (Now - _lastRefusalFeed < 2) return;   // a refused action can repeat (a drag, a held key): one quiet line per 2 s
                _lastRefusalFeed = Now;
                Ui.CoopUi.Activity(a.Player, nm, CoopText.FeedRefusal(a, why, OpTable.Label(a)));
            };
            s.ChatReceived += (from, nm, text) => Ui.CoopUi.ChatIn(from, nm, text);
            s.PingReceived += (from, nm, x, y, z) => Ui.CoopUi.PingIn(from, nm, x, y, z);
            s.ReportRequested += (id, from) => Ui.CoopUi.WriteReport(s, id, from);
        }

        /// <summary>Some changes show on this copy before the host was asked (OpTable: Local). When the host refuses one, this copy shows a
        /// wrong value: ask for a fresh copy of the host's museum, at most every 15 s.</summary>
        void RestoreIfShown(CoopSession s, PlayerAction a, string reason)
        {
            try
            {
                if (s.Role != CoopRole.Client || !OpTable.NeedsRestore(a, reason)) return;
                string why = "the host refused our " + a.Get("op") + ": " + reason;
                if (Now - _lastRestore < 15) { _restoreLater = why; return; }   // one at a time: this one follows when the wait is over
                Restore(s, why);
            }
            catch (Exception ex) { CoopPlugin.Error("restore after refusal", ex); }
        }
        string _restoreLater;

        void Restore(CoopSession s, string why)
        {
            try
            {
                _restoreLater = null; _lastRestore = Now;
                Ui.CoopUi.Toast("Putting back what the host has...", ToastKind.Info);
                s.RequestResync(why);
            }
            catch (Exception ex) { CoopPlugin.Error("restore after refusal", ex); }
        }

        /// <summary>A join over TCP worked: its address becomes a one-click button in the window. Not for test runs.</summary>
        void RememberHost()
        {
            try { if (string.IsNullOrEmpty(_cfg.Autotest) && _cfg.Recent.Add(Ctl.Address, Ctl.Port)) _cfg.Save(); }
            catch (Exception ex) { CoopPlugin.Error("recent hosts", ex); }
        }

        string AttemptText()
        {
            int n = _again.Attempt;
            if (n == 0) return "";
            return _again.Reached ? " (retry " + n + "/" + _cfg.Retries + ")" : " (attempt " + (n + 1) + ", waiting for the host)";
        }

        /// <summary>The session closed (link lost, host dropped us, load failed) or the host refused us. What to do next is Core's
        /// ReconnectPolicy: the host ending the game, a refusal, a load that can never work and used-up retries all stop here.</summary>
        void AfterClose(string why, bool rejected)
        {
            bool everIn = Session != null && Session.LocalIndex >= 0;
            bool wasHost = _hosting;
            bool hostLeft = Session != null && Session.HostSaidBye;   // the host stopped on purpose: don't retry
            string permanent = Session != null ? Session.PermanentLoadFailure : null;   // read before Stop disposes the session
            Stop(why);
            _lastWhy = why;
            if (wasHost || Ctl.Mode == CoopMode.Host) return;
            var v = _again.Closed(why, everIn, rejected, hostLeft, permanent, _cfg.Retries, n => _cfg.RetryDelay(n));
            if (v.Stop)
            {
                if (v.Tell) SetFatal(v.Text);
                else { _fatal = v.Text; Ctl.ReportStopped(v.Text); CoopPlugin.Say("[coop] stopped: " + v.Text); }   // a refusal: the Rejected handler already showed it
                GiveUp();
                return;
            }
            if (v.Tell) Ui.CoopUi.Toast(v.Text, ToastKind.Error);
            _nextTry = Now + v.Wait;
            _status = "client: " + why + "; reconnecting in " + v.Wait.ToString("0.#") + " s" + AttemptText();
            CoopPlugin.Say("[coop] client: connection closed (" + why + "); " + (_again.Reached ? "retry " + _again.Attempt + "/" + _cfg.Retries : "the host has not answered yet, trying again") + " in " + v.Wait.ToString("0.#") + " s");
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
            _steamHost = 0;   // a new choice: not the friend joined before
            _fatal = null; _again.Reset(); _leftCount = 0; _lastLeft = null;
            _closeWhy = null; _closeRejected = false; _nextTry = 0; _progress.Reset(); _lastWhy = null; _waiting = null;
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
            if (Session != null) LogCost();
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
            Lan.StopHost();
            if (_upnp != null) { try { _upnp.Dispose(); } catch (Exception) { } _upnp = null; }
            _hosting = false;
            _status = "stopped: " + why;
        }

        /// <summary>An invite accepted before the game started (+connect_lobby): join that lobby once co-op is off.</summary>
        void TakeSteamInvite()
        {
            ulong lobby = Steam.TakePendingLobby();
            if (lobby == 0) return;
            string err;
            if (Ctl.TryJoin(LinkKind.Steam, P2PTransport.LobbyCode(lobby), Ctl.Port, out err)) Ui.CoopUi.Toast("Joining the invited Steam lobby", ToastKind.Info);
            else Ui.CoopUi.Toast("Steam invite: " + err, ToastKind.Error);
        }

        /// <summary>What the session is doing or waiting for, in words for players (Core PhaseText: window, status line, bot notes).</summary>
        public static string Phase
        {
            get
            {
                // drawn on every GUI event: rebuilt at most 4 times a second, and at once when the session changes
                var r = Instance; var s = Session; double now = Now;
                string key = Ctl.Generation + "|" + (s == null ? "" : s.State.ToString()) + "|" + (r == null ? "" : r._fatal ?? r._waiting);
                if (_phase == null || key != _phaseKey || !ReferenceEquals(s, _phaseOf) || now - _phaseAt >= 0.25 || now < _phaseAt)
                { _phase = BuildPhase(); _phaseKey = key; _phaseOf = s; _phaseAt = now; }
                return _phase;
            }
        }
        static string _phase, _phaseKey; static object _phaseOf; static double _phaseAt;

        static string BuildPhase()
        {
            {
                var r = Instance;
                if (r == null) return "Co-op is not running";
                var s = Session;
                var bridge = MuseumBridge.Instance;
                var i = new PhaseInfo
                {
                    Mode = Ctl.Mode, Link = Ctl.Link, Place = "museum", Stopped = r._fatal, HasSession = s != null, Waiting = r._waiting, Port = Ctl.Port,
                    Address = Ctl.Address, Attempt = r._again.Attempt, Retries = r._cfg.Retries, Reached = r._again.Reached, Why = r._lastWhy, RetryIn = r._nextTry - Now,
                    Progress = r._progress, Now = Now, InLevel = bridge != null && bridge.InLevel,
                };
                if (s != null && i.Mode == CoopMode.Host)
                {
                    var p2p = r._transport as P2PTransport;
                    if (p2p != null) { i.LobbyReady = p2p.LobbyReady; if (p2p.LobbyReady) i.LobbyCode = P2PTransport.LobbyCode(p2p.LobbyId); }
                    i.Playing = s.ActivePlayers.Count;
                    var all = s.Players;
                    foreach (var p in all) if (p.Index != 0 && p.Loading) i.Loading.Add(new System.Collections.Generic.KeyValuePair<string, int>(p.Name, s.LoadPercentOf(p.Index)));
                    i.Connecting = all.Count - 1 - i.Playing - i.Loading.Count;
                    if (r._leftCount > 0) i.LastLeft = r._lastLeft ?? "";
                }
                else if (s != null)
                {
                    i.State = s.State; i.RejectReason = s.RejectReason; i.PlayerNumber = s.LocalIndex + 1;
                    i.Opening = JoinFlow.Phase != null;
                }
                return PhaseText.Of(i);
            }
        }
    }
}
