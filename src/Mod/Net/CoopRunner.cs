using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using TwoPointCoop.Mod.Bridge;
using UnityEngine;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Net
{
    /// <summary>Owns the co-op session in the game: creates it from coop.cfg / settings, pumps it every frame on the
    /// main thread, and connects it to the game bridge. Host: starts listening once a level is loaded (the join flow
    /// needs a save to send); a port that cannot be opened stops hosting for good (<see cref="FatalError"/>).
    /// Client: connects from wherever the game is (main menu included: the bridge's join flow brings up the host's game
    /// mode); after the link closes or the host drops it, reconnects with backoff (coop.cfg retries / retry_seconds /
    /// retry_max_seconds). Solo: does nothing, the game stays vanilla. The bridge's role is live only while a session is.</summary>
    public class CoopRunner : MonoBehaviour
    {
        public static CoopRunner Instance { get; private set; }
        public static CoopSession Session { get; private set; }
        ITransport _transport;
        ITransport _sessionNet;   // what the session sends through: _transport, or the test copies' simulated network around it
        float _nextTry;
        string _status = "off";
        int _leftCount; string _lastLeft;   // clients that joined and left, for Phase
        string _fatal;
        int _gen = -1;                 // the CoopController generation this runner is carrying out
        float _nextRoster; readonly RosterWatcher _roster = new RosterWatcher();
        CoopMode _prevMode;
        static CoopController Ctl { get { return Settings.Ctl; } }
        /// <summary>Client: tries since the last join that worked, and whether to try again after a close (Core).</summary>
        readonly ReconnectPolicy _again = new ReconnectPolicy();
        string _closeWhy;
        string _lastWhy, _waiting;   // for Phase: why the last session ended; what outside the session is being waited for
        UpnpMapper _upnp;

        /// <summary>Host over TCP: how players reach this computer (automatic port forwarding's result), or "".</summary>
        public static string Reach { get { var r = Instance; var u = r != null ? r._upnp : null; return u != null ? u.Advice : ""; } }
        /// <summary>Host over TCP: the address for friends on the internet once the router has opened the port, or "".</summary>
        public static string PublicAddress { get { var r = Instance; var u = r != null ? r._upnp : null; return u != null ? u.JoinAddress : ""; } }
        /// <summary>Joining: how far the host's save has come in.</summary>
        public static JoinProgress Progress { get { return Instance == null ? null : Instance._progress; } }
        bool _closeRejected;
        readonly JoinProgress _progress = new JoinProgress();
        Action<string> _resync;
        Action _onSandbox; Action<string> _onLeft; Action<bool> _onEntered; Action<bool, string> _onSaving;   // host: the bridge's level-lifecycle events, forwarded to the session

        /// <summary>Steam host: the lobby id (0 until Steam has opened it, or when not hosting via Steam).</summary>
        public static ulong LobbyId { get { var r = Instance; var p = r == null ? null : r._transport as P2PTransport; return p == null || !p.LobbyReady ? 0UL : p.LobbyId; } }
        /// <summary>Steam host: opens Steam's overlay invite dialog for the lobby.</summary>
        public static void InviteFriends() { var r = Instance; var p = r == null ? null : r._transport as P2PTransport; if (p != null) p.InviteFriends(); }

        public static string Status { get { return Instance == null ? "off" : Instance._status; } }

        /// <summary>Set when the runner stopped for good (the host port cannot be opened, the host refused this client, or
        /// every reconnect failed). Nothing more is attempted until the game restarts.</summary>
        public static string FatalError { get { return Instance == null ? null : Instance._fatal; } }

        public static void Create()
        {
            if (Instance != null) return;   // always present: the co-op window starts and stops sessions at runtime
            var go = new GameObject("TwoPointCoopRunner");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<CoopRunner>();
        }

        public static void Shutdown()
        {
            if (Instance == null) return;
            Instance.Stop("shutdown");
            Destroy(Instance.gameObject);
            Instance = null;
        }

        /// <summary>The game is about to quit on purpose (test bot's quit step): close the session cleanly and never reconnect.</summary>
        public static void LeaveForQuit()
        {
            var r = Instance;
            if (r == null) return;
            r._fatal = "quitting";
            r.Stop("quit");
            Log.Write("[coop] left the session for a deliberate quit (no reconnect)");
        }

        /// <summary>Test bot (kill-link): close the transport under the session with no goodbye, as a dead connection would. The other side
        /// sees the link drop; this side's session closes and the usual reconnect logic runs.</summary>
        public static bool KillLink()
        {
            var r = Instance;
            if (r == null || r._transport == null || Session == null) return false;
            try { var d = r._transport as IDisposable; if (d != null) d.Dispose(); } catch (Exception ex) { Log.Error("kill link", ex); }
            if (r._closeWhy == null) r._closeWhy = "link killed by the test bot";
            Log.Write("[coop] test bot: killed the connection (no goodbye)");
            return true;
        }

        static readonly CostMeter Cost = new CostMeter("session");
        float _nextCost;

        /// <summary>What co-op cost since the last such line: every 5 minutes of a session and at its end.</summary>
        void LogCost()
        {
            string apply = GameBridge.ApplyMaxSummary();   // S33-1
            if (Cost.Frames > 600) Log.Write("[coop] cost: " + Cost + "; " + CoopUi.Cost + (apply.Length > 0 ? "; " + apply : ""));
            string worst = FrameBudget.PeriodSummary();   // S35-F1: the slowest frame in a level since the last cost line, by section
            if (worst.Length > 0) Log.Write("[coop] " + worst);
            Cost.Reset(); CoopUi.Cost.Reset(); _nextCost = Time.unscaledTime + 300f;
        }

        void Update()
        {
            Cost.Begin(Time.frameCount);
            int fb = FrameBudget.Enter(FrameBudget.S.Session);   // S35-F1: the session's own time (core, transport) is what the bridge calls leave
            try { Tick(); } finally { FrameBudget.Exit(fb); Cost.End(); }
            if (Session != null && Time.unscaledTime >= _nextCost) LogCost();
            KeepRunningInBackground();
        }

        // S47-1: a session keeps running with the window in the background (heartbeats, frames and digests come from this Update);
        // the player's own setting comes back after it.
        readonly BackgroundRun _bgRun = new BackgroundRun();
        void KeepRunningInBackground()
        {
            try
            {
                bool? set = _bgRun.Want(Session != null, Application.runInBackground);
                if (set == null) return;
                Application.runInBackground = set.Value;
                Log.Write("[coop] run in background " + (set.Value ? "on for the session" : "back off (the game's setting)"));
            }
            catch (Exception ex) { Log.Error("KeepRunningInBackground", ex); }
        }

        void Tick()
        {
            int fl = FrameBudget.Enter(FrameBudget.S.Log);
            try { Log.Flush(); } finally { FrameBudget.Exit(fl); }   // probe.log once a frame (S33-7: no AutoFlush); UMM lines written off the main thread (UPnP)
            try
            {
                var bridge = GameBridge.Instance;
                if (bridge == null || Game.App == null) return;
                int fn = FrameBudget.Enter(FrameBudget.S.Net);
                try { SteamLink.Tick(Time.unscaledTime); } finally { FrameBudget.Exit(fn); }
                RestoreWaiting();
                foreach (var e in _timeFold.Due(Time.realtimeSinceStartup)) CoopUi.Activity(e.Player, e.Name, e.Text);
                TakeSteamInvite();   // every tick: an invite accepted mid-session is dropped now, not held and used later (S27-J5)
                if (_gen != Ctl.Generation) ApplyIntent(bridge);
                if (Ctl.Mode == CoopMode.Off) return;
                if (Session == null)
                {
                    if (_fatal != null || Time.unscaledTime < _nextTry) return;
                    bool host = Ctl.Mode == CoopMode.Host;
                    // the level / loading gates are cheap and checked every frame, so a host listens in the frame its level is up
                    // (was up to 2 s later, on every join's critical path: docs/TEST-SPEED.md Round 2); a Begin that fails waits 2 s
                    if (host && !bridge.InLevel) { _status = "host: waiting for a level"; return; }
                    if (!host && Game.App.IsLoading) return;
                    _nextTry = Time.unscaledTime + 2f;
                    if (!host) JoinTimeline.Start();
                    Begin(bridge, host);
                }
                if (Session != null)
                {
                    Session.Update();
                    int fp = FrameBudget.Enter(FrameBudget.S.Net);
                    try { LanLink.PollHost(); } finally { FrameBudget.Exit(fp); }
                    WatchRoster(); SandboxResyncTick(false);
                }
                if (_closeWhy != null)
                {
                    string why = _closeWhy; bool rejected = _closeRejected;
                    _closeWhy = null; _closeRejected = false;
                    AfterClose(why, rejected);
                }
            }
            catch (Exception ex) { Log.Error("coop update", ex); _status = "error: " + ex.Message; }
        }

        // S34-B2: host, players still owed a resync for a mid-game sandbox settings change. Session.Resync refuses while the player is
        // loading (its save still on the way), within MinResyncSeconds of its last load, or while the host's level is away; the change
        // must still reach it, so it is retried each second until it starts or the player is gone (left, dropped).
        readonly Dictionary<int, float> _sandboxPending = new Dictionary<int, float>();
        float _sandboxRetryAt;

        void SandboxResyncTick(bool now)
        {
            if (_sandboxPending.Count == 0) return;
            var s = Session;
            if (s == null || s.Role != CoopRole.Host) { _sandboxPending.Clear(); return; }
            if (!now && Time.unscaledTime < _sandboxRetryAt) return;
            _sandboxRetryAt = Time.unscaledTime + 1f;
            var present = new HashSet<int>();
            foreach (var p in s.Players) present.Add(p.Index);
            foreach (int i in new List<int>(_sandboxPending.Keys))
            {
                if (!present.Contains(i)) { _sandboxPending.Remove(i); continue; }
                if (!s.Resync(i)) continue;
                float since = _sandboxPending[i];
                _sandboxPending.Remove(i);
                Log.Write("[coop] sandbox settings: resync of player " + i + " started" + (Time.unscaledTime - since > 0.5f ? " after " + (Time.unscaledTime - since).ToString("0.0") + " s" : ""));
            }
        }

        void Begin(GameBridge bridge, bool host)
        {
            bool steam = Ctl.Link == LinkKind.Steam;
            _waiting = null;
            ITransport t;
            string key = "";
            if (steam)
            {
                if (!SteamLink.Ready) { _status = "waiting for Steam: " + SteamLink.Why; _waiting = "Steam: " + SteamLink.Why; return; }   // retried in 2 s; Steam may still be starting
                try { t = host ? (ITransport)SteamLink.CreateHost() : SteamLink.CreateJoin(Ctl.Lobby); }
                catch (Exception ex) { Fail("Steam: " + ex.Message, bridge); return; }
                key = SteamLink.MyKey();
            }
            else
            {
                var tcp = new Transport();
                if (host)
                {
                    try { tcp.Listen(Ctl.Port); }
                    catch (Exception ex)
                    {
                        try { tcp.Dispose(); } catch (Exception) { }
                        Log.Write("[coop] host: cannot listen on port " + Ctl.Port + ": " + ex.Message);
                        Fail("Port " + Ctl.Port + " cannot be opened. Another copy of the game or another program is probably using it. Close that, or choose another port and tell your friends.", bridge);
                        return;
                    }
                    // over the internet: ask the router to forward the port (UPnP), and learn the public address (docs/players/HOSTING.md)
                    if (Settings.Upnp && _upnp == null && string.IsNullOrEmpty(Settings.AutoTest))   // never during test runs on the PC
                    {
                        _upnp = new UpnpMapper { Log = Log.Write };
                        try { _upnp.Start(Ctl.Port); } catch (Exception ex) { Log.Error("upnp", ex); _upnp = null; }
                    }
                }
                t = tcp;
            }
            _transport = t;
            string name = Settings.PlayerName;
            if (string.IsNullOrEmpty(name) && steam) name = SteamLink.PersonaName();
            if (string.IsNullOrEmpty(name)) name = host ? "Host" : "Player";
            // the session prefixes its own lines with "[coop] host <name>: " / "[coop] client <name>: "
            var opt = new SessionOptions { Name = name, ModVersion = Main.ModVersion, Os = Application.platform == RuntimePlatform.OSXPlayer ? "mac" : "windows", Log = Log.Write, LoadTimeoutSeconds = Settings.LoadTimeoutSeconds, PlayerKey = key, Password = Settings.Password ?? "", DecisionsBeforeAction = new[] { GameBridge.RoomIdDomain, SimFollowDomains.ResearchPick }, EditRoomOf = i => bridge.Locks.RoomOf(i) };
            if (!host && string.IsNullOrEmpty(Settings.AutoTest)) try { opt.InstallId = InstallId.LoadOrCreate(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Log.FilePath), "player-id.txt")); } catch (Exception) { }   // so a host that removed us still knows us after a restart
            bridge.LocalName = name;
            if (host) bridge.BeginHosting();   // a client becomes Client only when it starts loading the host's save
            // test copies only: "netsim=" in coop-test.flag puts a simulated network between the session and the transport
            // (_transport stays the real one, for Steam lobby calls and Dispose)
            ITransport sessionNet = Testing.NetSim.Wrap(t, () => Time.realtimeSinceStartup);
            _sessionNet = sessionNet;
            Session = new CoopSession(bridge, sessionNet, host ? CoopRole.Host : CoopRole.Client, opt, () => Time.realtimeSinceStartup);
            GameBridge.DecisionSink = (d, s, o, p) => { if (Session != null) Session.Decide(d, s, o, p); };
            _resync = why => { if (Session != null) Session.RequestResync(why); };
            bridge.ResyncWanted += _resync;
            var session = Session;
            if (host)
            {
                // the host's level coming and going (loading another hospital or a save, level complete, map, menu) and its saves
                _onLeft = why => { var s = Session; if (s != null) s.HostLevelChanging(why); };
                _onEntered = same => { if (!same) _sandboxPending.Clear(); var s = Session; if (s != null) s.HostLevelReady(same); };   // a new level: every client loads it anyway
                _onSaving = (on, why) => { var s = Session; if (s != null) s.HostBusy(on, why); };
                _onSandbox = () => { var s = Session; if (s != null) foreach (var p in s.Players) if (p.Index != 0) _sandboxPending[p.Index] = Time.unscaledTime; SandboxResyncTick(true); };   // sandbox settings changed mid-game: the snapshot carries them
                bridge.HostLevelLeft += _onLeft; bridge.HostLevelEntered += _onEntered; bridge.HostSaving += _onSaving; bridge.SandboxChanged += _onSandbox;
            }
            else
            {
                session.HostLifecycle += (k, txt) =>
                {
                    bridge.OnHostLifecycle(k, txt);
                    if (k == "away") CoopUi.Toast(char.ToUpperInvariant(txt[0]) + txt.Substring(1) + ". Waiting for it...", ToastKind.Warn);
                    else if (k == "back") CoopUi.Toast("The host is back", ToastKind.Good);
                };
            }
            CoopUi.ResetSession(); _timeFold.Clear();
            session.ActionApplied += (pl, nm, a) =>
            {
                if (_timeFold.Add(pl, nm, a, Time.realtimeSinceStartup)) return;   // pause / resume / speed: folded, shown once the player settles
                string line = ActivityText.Describe(a, ActionNoun);
                if (line != null) CoopUi.Activity(pl, nm, line);
            };
            session.ClientActionRefused += (a, nm, why) =>
            {
                if (CoopText.IsSilentRefusal(a, why)) return;
                Log.Write("[coop] refused " + a.Kind + " from player " + a.Player + ": " + why);
                float tnow = Time.realtimeSinceStartup;
                if (tnow - _lastRefusalFeed < 2f) return;   // a refused action can repeat (a drag, a held key): one quiet line per 2 s
                _lastRefusalFeed = tnow;
                CoopUi.Activity(a.Player, nm, CoopText.FeedRefusal(a, why));
            };
            session.ChatReceived += (from, nm, text) => CoopUi.ChatIn(from, nm, text);
            session.PingReceived += (from, nm, x, y, z) => CoopUi.PingIn(from, nm, x, y, z);
            session.ReportRequested += (id, from) => CoopUi.WriteReport(session, id, from);
            Bot.Sync.Attach(session);
            Bot.Requests.Attach(session, bridge);
            _progress.Reset();
            session.Joined += () =>
            {
                bridge.LocalPlayer = session.LocalIndex;
                _again.Joined();
                if (!steam) RememberHost();
                _status = "client: joined as player " + session.LocalIndex;
                CoopUi.Toast("Joined the host's game as player " + (session.LocalIndex + 1), ToastKind.Good);
                Log.Write("[coop] joined as player " + session.LocalIndex);
                JoinTimeline.Active();   // one "[coop] join timeline:" line, seconds per phase
            };
            session.Rejected += r => { _status = "rejected: " + r; _closeWhy = r; _closeRejected = true; CoopUi.Toast(r, ToastKind.Error); };
            session.Notice += n => CoopUi.Toast(n, ToastKind.Warn);
            session.Closed += r => { if (_closeWhy == null) _closeWhy = r; };
            session.LoadProgress += (got, total) => _progress.Report(got, total, Time.realtimeSinceStartup);
            _roster.Reset(); _nextRoster = 0;
            session.PlayerJoined += (i, n) => Log.Write("[coop] player " + i + " joined: " + n);
            session.PlayerJoined += (i, n) => { try { bridge.LevelMessagePlayerLoaded(i); } catch (Exception ex) { Log.Error("LevelMessagePlayerLoaded", ex); } };   // host only (S25-P5)
            session.PlayerLeft += (i, n) => { _leftCount++; _lastLeft = n; Log.Write("[coop] player " + i + " left: " + n); bridge.ReleaseEditLocks(i); };
            GameBridge.PlayerNameOf = i => { if (i == session.LocalIndex) return bridge.LocalName; foreach (var p in session.Players) if (p.Index == i) return p.Name; return null; };
            session.ActionRefused += (a, r) => { Log.Write("[coop] action " + a.Kind + " refused: " + r); if (!CoopText.IsSilentRefusal(a, r)) CoopUi.Toast(CoopText.RefusedText(a, r), ToastKind.Error); };
            session.ActionRefused += (a, r) => Overlay.Refused(session, a, r);   // at the spot; before the bridge puts things back
            session.ActionRefused += (a, r) => bridge.OnActionRefused(a);   // e.g. a refused move puts the item back
            session.ActionRefused += (a, r) => RestoreIfOptimistic(session, a, r);
            if (host)
            {
                bridge.LocalPlayer = 0;
                if (!steam) LanLink.StartHost(Ctl.Port, () => new LanGame { Name = name, ModVersion = Main.ModVersion, Port = Ctl.Port, Players = session.Players.Count, MaxPlayers = opt.MaxPlayers, Password = !string.IsNullOrEmpty(opt.Password) });
                _status = steam ? "host: opening a Steam lobby" : "host: listening on " + Ctl.Port;
                CoopUi.Toast(steam ? "Hosting via Steam" : "Hosting on port " + Ctl.Port, ToastKind.Good);
            }
            else if (steam) _status = "client: joining Steam lobby " + P2PTransport.LobbyCode(Ctl.Lobby) + AttemptText();
            else
            {
                ((Transport)t).Connect(Ctl.Address, Ctl.Port);
                _status = "client: connecting to " + Ctl.Address + ":" + Ctl.Port + AttemptText();
            }
            Log.Write("[coop] " + _status + " as " + name);
        }

        /// <summary>The object an action is about, for the who-did-what feed: the room type of a build (the plan in the blob). Null = generic text.</summary>
        internal static string ActionNoun(PlayerAction a)
        {
            try
            {
                if ((a.Kind == ActionKind.BuildRoom || a.Kind == ActionKind.EditRoom) && a.Blob != null)
                {
                    var plan = RoomPlan.FromBytes(a.Blob);
                    if (plan == null) return null;
                    return LocalRoomName(plan.RoomDef) ?? ActivityText.RoomFallback(plan.RoomDef);
                }
                if (a.Kind == ActionKind.PlaceItem) return LocalItemName(a.Get("def"));
                var gb = GameBridge.Instance;
                switch (a.Kind)
                {
                    case ActionKind.AssignStaffJob: case ActionKind.StaffJobs: case ActionKind.StaffOutfit:
                    {
                        var st = gb == null || string.IsNullOrEmpty(a.Get("staff")) ? null : gb.Find<TH20.Staff>(a.Get("staff"));
                        string nm = st == null ? null : st.Name;
                        if (string.IsNullOrEmpty(nm)) return null;
                        if (a.Kind == ActionKind.AssignStaffJob && !string.IsNullOrEmpty(a.Get("pos")))
                        {
                            try
                            {
                                var rm = Game.WorldState.GetRoomAtWorldCoord(Inv.V(a.Get("pos")), true, false);
                                string rn = rm == null || rm.Definition == null ? null : rm.Definition.GetLocalisedName();
                                if (!ActivityText.IsMissing(rn)) return nm + "\u0001" + rn;
                            }
                            catch (Exception) { }
                        }
                        return nm;
                    }
                    case ActionKind.RoomCosmetic: case ActionKind.RoomSetting:
                    {
                        var rm = gb == null || string.IsNullOrEmpty(a.Get("room")) ? null : gb.Find<TH20.Room>(a.Get("room"));
                        string nm = rm == null || rm.Definition == null ? null : rm.Definition.GetLocalisedName();
                        return ActivityText.IsMissing(nm) ? null : nm;
                    }
                    case ActionKind.DeleteRoom: case ActionKind.SellItem: case ActionKind.MoveItem: case ActionKind.OpenCloseRoom:
                    {
                        string nm = a.Get("nm");   // the origin copy names it (a sold room / item is gone by now)
                        if (!string.IsNullOrEmpty(nm)) return nm;
                        var rm = gb == null || string.IsNullOrEmpty(a.Get("room")) ? null : gb.Find<TH20.Room>(a.Get("room"));
                        string rn = rm == null || rm.Definition == null ? null : rm.Definition.GetLocalisedName();
                        return ActivityText.IsMissing(rn) ? null : rn;
                    }
                    case ActionKind.SetPrice: return LocalPriceName(a.Get("type"), a.Get("def"));
                }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>The game's own player-facing room name (its localised text), null when the definition is not found.</summary>
        static string LocalRoomName(string key)
        {
            var d = string.IsNullOrEmpty(key) ? null : Defs.Find<TH20.RoomDefinition>(key);
            string n = d == null ? null : d.GetLocalisedName();
            return ActivityText.IsMissing(n) ? null : n;
        }

        /// <summary>The player-facing name of a price-modifier definition (an illness, treatment...): its LocalisedString Name, null when unknown.</summary>
        static string LocalPriceName(string type, string def)
        {
            Type t = string.IsNullOrEmpty(type) ? null : typeof(TH20.Room).Assembly.GetType(type);
            object d = t == null || string.IsNullOrEmpty(def) ? null : Defs.Find(t, def);
            if (d == null) return null;
            try
            {
                var il = d as TH20.IllnessDefinition;
                string tr = il == null ? null : il.Name.Translation;
                if (!string.IsNullOrEmpty(tr)) return tr;
            }
            catch (Exception) { }
            return null;
        }

        static string LocalItemName(string key)
        {
            var d = string.IsNullOrEmpty(key) ? null : Defs.Find<TH20.RoomItemDefinition>(key);
            string n = d == null ? null : d.ToLocalisedString();
            return ActivityText.IsMissing(n) ? null : n;
        }

        readonly TimeFeedFold _timeFold = new TimeFeedFold(3.0);
        float _lastRestore = -100f, _lastRefusalFeed = -100f;

        /// <summary>Optimistic local changes (policy, cosmetics, queue moves, staff jobs and sliders) stay on screen while the request is out. When the
        /// host refuses one (permission, a stale object, no answer), this copy's value is wrong: ask the host for a fresh snapshot, which puts every
        /// host value back (generic: it needs no per-setting undo). At most one every 15 s; the host rate-limits too, and the digest check is the net.</summary>
        void RestoreIfOptimistic(CoopSession session, PlayerAction a, string reason)
        {
            try
            {
                if (session == null || session.Role != CoopRole.Client || !RestorePolicy.NeedsRestore(a, reason)) return;
                string why = "the host refused our " + a.Kind + ": " + reason;
                if (Time.realtimeSinceStartup - _lastRestore < 15f) { _restoreLater = why; _restoreFor = session; return; }   // one at a time: this one follows when the wait is over
                Restore(session, why);
            }
            catch (Exception ex) { Log.Error("restore after refusal", ex); }
        }
        string _restoreLater;
        CoopSession _restoreFor;

        void RestoreWaiting()
        {
            if (_restoreLater == null) return;
            // a fresh copy of the host's game is on its way already (the first refusal's, or for any other reason): it puts this one right too
            if (_restoreFor != Session || Session.State == ClientState.Loading) { _restoreLater = null; _restoreFor = null; return; }
            if (Time.realtimeSinceStartup - _lastRestore >= 15f && Session.State == ClientState.Active) Restore(Session, _restoreLater);
        }

        void Restore(CoopSession session, string why)
        {
            try
            {
                _restoreLater = null; _lastRestore = Time.realtimeSinceStartup;
                CoopUi.Toast("Putting back the host's settings...", ToastKind.Info);
                session.RequestResync(why);
            }
            catch (Exception ex) { Log.Error("restore after refusal", ex); }
        }

        /// <summary>A join over TCP worked: its address becomes a one-click button in the window (coop.cfg "recent"). Not for test runs.</summary>
        static void RememberHost()
        {
            try { if (string.IsNullOrEmpty(Settings.AutoTest) && Settings.Recent.Add(Ctl.Address, Ctl.Port)) Settings.Save(); }
            catch (Exception ex) { Log.Error("recent hosts", ex); }
        }

        string AttemptText()
        {
            int n = _again.Attempt;
            if (n == 0) return "";
            return _again.Reached ? " (retry " + n + "/" + Settings.Retries + ")" : " (attempt " + (n + 1) + ", waiting for the host)";
        }

        /// <summary>Client: the session closed (link lost, host dropped us, load failed) or the host refused us.</summary>
        void AfterClose(string why, bool rejected)
        {
            var bridge = GameBridge.Instance;
            bool everIn = Session != null && Session.LocalIndex >= 0;
            bool hostLeft = Session != null && Session.HostSaidBye;
            string permanent = Session != null ? Session.PermanentLoadFailure : null;   // read before Stop disposes the session
            Stop(why);
            _lastWhy = why;
            if (Settings.Role == Role.Host) return;
            var v = _again.Closed(why, everIn, rejected, hostLeft, permanent, Settings.Retries, n => Settings.RetryDelay(n));
            if (v.Stop)
            {
                if (v.Tell) SetFatal(v.Text); else { _fatal = v.Text; Ctl.ReportStopped(v.Text); }   // a refusal: the Rejected handler already toasted it
                Log.Write("[coop] client: " + _fatal + " (not retrying)");
                KeepPaused(bridge);
                return;
            }
            if (v.Tell) CoopUi.Toast(v.Text, ToastKind.Error);
            _nextTry = Time.unscaledTime + (float)v.Wait;
            _status = "client: " + why + "; reconnecting in " + v.Wait.ToString("0.#") + " s" + AttemptText();
            Log.Write("[coop] client: connection closed (" + why + "); " + (_again.Reached ? "retry " + _again.Attempt + "/" + Settings.Retries : "the host has not answered yet, trying again") + " in " + v.Wait.ToString("0.#") + " s");
        }

        /// <summary>No more attempts and no host: the client keeps the host's hospital on screen, paused (EndSession did that), and the
        /// "Return to the main menu" button of the co-op banner (LifecycleUi) takes it back without saving. Nothing is quit behind the
        /// player's back: they may want to look at the hospital, and can join again from the co-op window.</summary>
        static void KeepPaused(GameBridge bridge)
        {
            if (bridge != null && bridge.HostDataLoaded) Log.Write("[coop] client: the host's hospital stays loaded here, paused and never saved; the co-op banner offers \"Return to the main menu\"");
        }

        /// <summary>The player chose to leave: a client left in the host's hospital goes back to the main menu without saving (the
        /// host's hospital, or the career metagame that played it, must not end up in this player's slots).</summary>
        static void GiveUp(GameBridge bridge)
        {
            try
            {
                var app = Game.App;
                // the host's level is still loading (the session ended mid-load): leave once it is up (S27-J1)
                if (bridge != null && bridge.OrphanLoadInFlight) { bridge.LeaveAfterOrphanLoad(); return; }
                if (bridge != null && app != null && bridge.HostDataLoaded && !app.IsLoading && !TH20.App.IsQuitting)
                {
                    Log.Write("[coop] client: leaving the host's hospital for the main menu without saving");
                    app.QuitToMenuDontSave();
                }
            }
            catch (Exception ex) { Log.Error("coop give up", ex); }
        }

        /// <summary>Carry out the player's latest choice: drop whatever runs now and start fresh from the controller's state.</summary>
        void ApplyIntent(GameBridge bridge)
        {
            _gen = Ctl.Generation;
            CoopMode was = _prevMode; _prevMode = Ctl.Mode;
            bool hadSession = Session != null || _transport != null;
            if (hadSession) Stop("changed by the player");
            if (was == CoopMode.Join && Ctl.Mode != CoopMode.Join) GiveUp(bridge);   // leaving a host's game: back to the menu, nothing saved
            _fatal = null; _again.Reset(); _leftCount = 0; _lastLeft = null;
            _closeWhy = null; _closeRejected = false; _nextTry = 0; _progress.Reset(); _lastWhy = null; _waiting = null;
            _roster.Reset();
            Settings.Role = Ctl.Mode == CoopMode.Host ? Role.Host : Ctl.Mode == CoopMode.Join ? Role.Client : Role.Solo;
            _status = Ctl.Mode == CoopMode.Off ? "off" : Ctl.Describe();
            Log.Write("[coop] " + (Ctl.Mode == CoopMode.Off ? "solo (co-op off)" : Ctl.Describe()));
            if (Ctl.Mode == CoopMode.Off && was != CoopMode.Off) CoopUi.Toast("Left co-op", ToastKind.Info);
        }

        /// <summary>The runner stops for good: remember it for the window and the bot.</summary>
        void SetFatal(string reason)
        {
            _fatal = reason;
            Ctl.ReportStopped(reason);
            CoopUi.Toast(reason, ToastKind.Error);
        }

        void Fail(string reason, GameBridge bridge)
        {
            Log.Write("[coop] " + (Settings.Role == Role.Host ? "host: " : "client: ") + reason);
            try { bridge.EndSession("start failed"); } catch (Exception) { }
            _status = "error: " + reason;
            SetFatal(reason);
        }

        /// <summary>A Steam invite accepted in the overlay (or the game started with +connect_lobby): join that lobby.</summary>
        void TakeSteamInvite()
        {
            ulong lobby = SteamLink.TakePendingLobby();
            if (lobby == 0) return;
            if (Ctl.Mode != CoopMode.Off && (Session != null || _fatal == null))   // hosting or in (or joining) a game; a stopped join may take it
            {
                Log.Write("[coop] Steam invite to lobby " + lobby + " ignored: this copy is already " + (Ctl.Mode == CoopMode.Host ? "hosting" : "in a co-op game") + " (leave it first)");
                CoopUi.Toast("Steam invite ignored: leave the current co-op game first, then accept the invite again.", ToastKind.Warn);
                return;
            }
            string err;
            if (Ctl.TryJoin(LinkKind.Steam, P2PTransport.LobbyCode(lobby), Ctl.Port, out err)) CoopUi.Toast("Joining the invited Steam lobby", ToastKind.Info);
            else CoopUi.Toast(err, ToastKind.Error);
        }

        /// <summary>Joins and leaves of other players as toasts (from the player list, so clients see them too).</summary>
        void WatchRoster()
        {
            if (Time.unscaledTime < _nextRoster) return;
            _nextRoster = Time.unscaledTime + 0.5f;
            var s = Session;
            if (s == null || s.State == ClientState.Closed || (s.Role == CoopRole.Client && s.LocalIndex < 0)) return;
            foreach (var kv in _roster.Observe(s.Players, s.LocalIndex)) CoopUi.Toast(kv.Key, kv.Value);
        }

        void Stop(string why)
        {
            if (Session != null) LogCost();
            try { if (Session != null) Session.Dispose(); } catch (Exception ex) { Log.Error("coop dispose", ex); }
            Session = null;
            var bridge = GameBridge.Instance;
            if (bridge != null)
            {
                if (_resync != null) bridge.ResyncWanted -= _resync;
            if (_onLeft != null) bridge.HostLevelLeft -= _onLeft;
            if (_onEntered != null) bridge.HostLevelEntered -= _onEntered;
            if (_onSaving != null) bridge.HostSaving -= _onSaving;
            if (_onSandbox != null) bridge.SandboxChanged -= _onSandbox;
            _onLeft = null; _onEntered = null; _onSaving = null; _onSandbox = null; _sandboxPending.Clear();
                try { bridge.EndSession(why); } catch (Exception ex) { Log.Error("coop end session", ex); }
            }
            _resync = null;
            GameBridge.DecisionSink = null;
            // Dispose the transport the session sent through: the simulated network of a test copy still holds the goodbye it delayed,
            // and only its Dispose hands it on (disposing the real transport under it lost the Bye on -Net bad-link runs). It
            // disposes the real one in turn.
            var d = (_sessionNet ?? _transport) as IDisposable; if (d != null) try { d.Dispose(); } catch (Exception) { }
            _transport = null; _sessionNet = null;
            LanLink.StopHost();
            if (_upnp != null) { try { _upnp.Dispose(); } catch (Exception) { } _upnp = null; }
            _status = "stopped: " + why;
        }

        /// <summary>What the session is doing or waiting for, in words for players (Core PhaseText); the test bot's wait-session
        /// failures quote it too.</summary>
        public static string Phase
        {
            get
            {
                // drawn on every GUI event: rebuilt at most 4 times a second, and at once when the session changes
                var r = Instance; var s = Session; double now = Time.realtimeSinceStartup;
                int gen = Ctl.Generation, state = s == null ? -1 : (int)s.State; string wait = r == null ? null : r._fatal ?? r._waiting;
                if (_phase == null || gen != _phaseGen || state != _phaseState || wait != _phaseWait || !ReferenceEquals(s, _phaseOf) || now - _phaseAt >= 0.25 || now < _phaseAt)
                { _phase = BuildPhase(); _phaseGen = gen; _phaseState = state; _phaseWait = wait; _phaseOf = s; _phaseAt = now; }
                return _phase;
            }
        }
        static string _phase, _phaseWait; static int _phaseGen, _phaseState; static object _phaseOf; static double _phaseAt;

        static string BuildPhase()
        {
            {
                var r = Instance;
                if (r == null) return "Co-op is not running";
                var s = Session;
                var bridge = GameBridge.Instance;
                var i = new PhaseInfo
                {
                    Mode = Ctl.Mode, Link = Ctl.Link, Place = "hospital", Stopped = r._fatal, HasSession = s != null, Waiting = r._waiting, Port = Ctl.Port,
                    Address = Ctl.Address, Attempt = r._again.Attempt, Retries = Settings.Retries, Reached = r._again.Reached, Why = r._lastWhy, RetryIn = r._nextTry - Time.unscaledTime,
                    Progress = r._progress, Now = Time.realtimeSinceStartup, InLevel = bridge != null && bridge.InLevel,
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
                    i.Opening = bridge != null && bridge.JoinPhase != null;
                }
                return PhaseText.Of(i);
            }
        }

        void OnDestroy() { Stop("destroyed"); Log.FlushFile(); }

        void OnApplicationQuit() { Log.FlushFile(); }   // S33-7: the last lines reach probe.log
    }
}
