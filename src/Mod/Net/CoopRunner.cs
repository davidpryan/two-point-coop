using System;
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
        float _nextTry;
        string _status = "off";
        int _leftCount; string _lastLeft;   // clients that joined and left, for Phase
        string _fatal;
        /// <summary>Client: attempts since the last successful join (0 = the first connection).</summary>
        int _attempt;
        /// <summary>Client: this run has reached the host at least once (before that, a refused connection is not counted
        /// against the retry limit: the host may still be loading its level).</summary>
        bool _reached;
        string _closeWhy;
        bool _closeRejected;
        long _got, _total;
        Action<string> _resync;

        public static string Status { get { return Instance == null ? "off" : Instance._status; } }

        /// <summary>Set when the runner stopped for good (the host port cannot be opened, the host refused this client, or
        /// every reconnect failed). Nothing more is attempted until the game restarts.</summary>
        public static string FatalError { get { return Instance == null ? null : Instance._fatal; } }

        public static void Create()
        {
            if (Instance != null || Settings.Role == Role.Solo) return;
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

        void Update()
        {
            try
            {
                var bridge = GameBridge.Instance;
                if (bridge == null || Game.App == null) return;
                if (Session == null)
                {
                    if (_fatal != null || Time.unscaledTime < _nextTry) return;
                    _nextTry = Time.unscaledTime + 2f;
                    bool host = Settings.Role == Role.Host;
                    if (host && !bridge.InLevel) { _status = "host: waiting for a level"; return; }
                    if (!host && Game.App.IsLoading) return;
                    Begin(bridge, host);
                }
                if (Session != null) Session.Update();
                if (_closeWhy != null)
                {
                    string why = _closeWhy; bool rejected = _closeRejected;
                    _closeWhy = null; _closeRejected = false;
                    AfterClose(why, rejected);
                }
            }
            catch (Exception ex) { Log.Error("coop update", ex); _status = "error: " + ex.Message; }
        }

        void Begin(GameBridge bridge, bool host)
        {
            var t = new Transport();
            if (host)
            {
                try { t.Listen(Settings.Port); }
                catch (Exception ex)
                {
                    try { t.Dispose(); } catch (Exception) { }
                    _fatal = "cannot listen on " + Settings.Port + ": " + ex.Message;
                    Log.Write("[coop] host: " + _fatal + " (is another copy or program using the port? change port= in coop.cfg)");
                    bridge.EndSession("listen failed");
                    _status = "error: " + _fatal;
                    return;
                }
            }
            _transport = t;
            string name = string.IsNullOrEmpty(Settings.PlayerName) ? (host ? "Host" : "Player") : Settings.PlayerName;
            // the session prefixes its own lines with "[coop] host <name>: " / "[coop] client <name>: "
            var opt = new SessionOptions { Name = name, ModVersion = Main.ModVersion, Log = Log.Write, LoadTimeoutSeconds = Settings.LoadTimeoutSeconds };
            bridge.LocalName = name;
            if (host) bridge.BeginHosting();   // a client becomes Client only when it starts loading the host's save
            Session = new CoopSession(bridge, t, host ? CoopRole.Host : CoopRole.Client, opt, () => Time.realtimeSinceStartup);
            GameBridge.DecisionSink = (d, s, o, p) => { if (Session != null) Session.Decide(d, s, o, p); };
            _resync = why => { if (Session != null) Session.RequestResync(why); };
            bridge.ResyncWanted += _resync;
            var session = Session;
            Bot.Sync.Attach(session);
            Bot.Requests.Attach(session, bridge);
            _got = _total = 0;
            session.Joined += () =>
            {
                bridge.LocalPlayer = session.LocalIndex;
                _attempt = 0;
                _status = "client: joined as player " + session.LocalIndex;
                Log.Write("[coop] joined as player " + session.LocalIndex);
            };
            session.Rejected += r => { _status = "rejected: " + r; _closeWhy = r; _closeRejected = true; };
            session.Closed += r => { if (_closeWhy == null) _closeWhy = r; };
            session.LoadProgress += (got, total) => { _got = got; _total = total; };
            session.PlayerJoined += (i, n) => Log.Write("[coop] player " + i + " joined: " + n);
            session.PlayerLeft += (i, n) => { _leftCount++; _lastLeft = n; Log.Write("[coop] player " + i + " left: " + n); };
            session.ActionRefused += (a, r) => Log.Write("[coop] action " + a.Kind + " refused: " + r);
            session.ActionRefused += (a, r) => bridge.OnActionRefused(a);   // e.g. a refused move puts the item back
            if (host) { bridge.LocalPlayer = 0; _status = "host: listening on " + Settings.Port; }
            else
            {
                t.Connect(Settings.HostIp, Settings.Port);
                _status = "client: connecting to " + Settings.HostIp + ":" + Settings.Port + AttemptText();
            }
            Log.Write("[coop] " + _status + " as " + name);
        }

        string AttemptText()
        {
            if (_attempt == 0) return "";
            return _reached ? " (retry " + _attempt + "/" + Settings.Retries + ")" : " (attempt " + (_attempt + 1) + ", waiting for the host)";
        }

        /// <summary>Client: the session closed (link lost, host dropped us, load failed) or the host refused us.</summary>
        void AfterClose(string why, bool rejected)
        {
            var bridge = GameBridge.Instance;
            if (Session != null && Session.LocalIndex >= 0) _reached = true;
            Stop(why);
            if (Settings.Role == Role.Host) return;
            if (rejected)
            {
                _fatal = "the host refused this client: " + why;
                Log.Write("[coop] client: " + _fatal + " (not retrying)");
                GiveUp(bridge);
                return;
            }
            _attempt++;
            if (_reached && _attempt > Settings.Retries)
            {
                _fatal = "gave up after " + Settings.Retries + " reconnect attempt(s); last: " + why;
                Log.Write("[coop] client: " + _fatal);
                GiveUp(bridge);
                return;
            }
            float wait = Settings.RetryDelay(_attempt);
            _nextTry = Time.unscaledTime + wait;
            _status = "client: " + why + "; reconnecting in " + wait.ToString("0.#") + " s" + AttemptText();
            Log.Write("[coop] client: connection closed (" + why + "); " + (_reached ? "retry " + _attempt + "/" + Settings.Retries : "the host has not answered yet, trying again") + " in " + wait.ToString("0.#") + " s");
        }

        /// <summary>No more attempts: a client left in the host's hospital goes back to the main menu without saving (the
        /// host's hospital, or the career metagame that played it, must not end up in this player's slots).</summary>
        static void GiveUp(GameBridge bridge)
        {
            try
            {
                var app = Game.App;
                if (bridge != null && app != null && bridge.HostDataLoaded && !app.IsLoading && !TH20.App.IsQuitting)
                {
                    Log.Write("[coop] client: leaving the host's hospital for the main menu without saving");
                    app.QuitToMenuDontSave();
                }
            }
            catch (Exception ex) { Log.Error("coop give up", ex); }
        }

        void Stop(string why)
        {
            try { if (Session != null) Session.Dispose(); } catch (Exception ex) { Log.Error("coop dispose", ex); }
            Session = null;
            var bridge = GameBridge.Instance;
            if (bridge != null)
            {
                if (_resync != null) bridge.ResyncWanted -= _resync;
                try { bridge.EndSession(why); } catch (Exception ex) { Log.Error("coop end session", ex); }
            }
            _resync = null;
            GameBridge.DecisionSink = null;
            var d = _transport as IDisposable; if (d != null) try { d.Dispose(); } catch (Exception) { }
            _transport = null;
            _status = "stopped: " + why;
        }

        /// <summary>What the session is doing or waiting for, for logs and the test bot's wait-session failures.</summary>
        public static string Phase
        {
            get
            {
                var r = Instance;
                if (r == null) return "no co-op runner (role=solo?)";
                if (r._fatal != null) return "stopped: " + r._fatal;
                var s = Session;
                var bridge = GameBridge.Instance;
                if (Settings.Role == Role.Host)
                {
                    if (s == null) return r._status;
                    int loading = s.LoadingCount, connected = s.Players.Count - 1;
                    if (s.ActivePlayers.Count > 0) return s.ActivePlayers.Count + " client(s) active";
                    if (loading > 0) return loading + " client(s) getting their game ready / loading the save (host waits up to " + Settings.LoadTimeoutSeconds + " s)";
                    if (connected > 0) return connected + " client(s) connected, in the handshake";
                    if (r._leftCount > 0) return "listening on " + Settings.Port + ", no client now; " + r._leftCount + " joined and left (last: " + r._lastLeft + "; see the [coop] ... left: lines for why)";
                    return "listening on " + Settings.Port + ", no client connected yet";
                }
                if (s == null) return r._status;
                switch (s.State)
                {
                    case ClientState.Connecting: return "connecting to " + Settings.HostIp + ":" + Settings.Port + r.AttemptText();
                    case ClientState.Handshake: return "connected, handshake with the host";
                    case ClientState.Loading:
                    {
                        string jp = bridge == null ? null : bridge.JoinPhase;
                        if (jp != null) return "join: " + jp;
                        if (r._total > 0 && r._got < r._total) return "receiving the host's save (" + r._got + "/" + r._total + " bytes)";
                        return "waiting for the host's save";
                    }
                    case ClientState.Active: return bridge != null && bridge.InLevel ? "in the host's level as player " + s.LocalIndex : "joined, waiting for the level to be up";
                    case ClientState.Closed: return "closed: " + (s.RejectReason ?? r._status);
                    default: return s.State.ToString();
                }
            }
        }

        void OnDestroy() { Stop("destroyed"); }
    }
}
