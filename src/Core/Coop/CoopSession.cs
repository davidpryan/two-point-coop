using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>
    /// The game-free co-op session: one host and up to three clients driving an <see cref="IGameBridge"/> over an
    /// <see cref="ITransport"/>. Single threaded: create it, then call <see cref="Update"/> once per frame on the
    /// game's main thread. The transport is already listening (host) or connecting (client); the session does not dispose it.
    /// Flows and messages are written up in docs/SESSION.md.
    /// </summary>
    public sealed partial class CoopSession : IDisposable
    {
        public const string Tag = "[coop] ";

        readonly IGameBridge _bridge;
        readonly ITransport _t;
        readonly SessionOptions _o;
        /// <summary>The options this session runs with (read only by convention).</summary>
        public SessionOptions Options { get { return _o; } }
        readonly Func<double> _clock;
        readonly Role _role;
        double _now;
        bool _disposed;

        public Role Role { get { return _role; } }
        /// <summary>0 for the host; the index the host gave this client (-1 until welcomed).</summary>
        public int LocalIndex { get; private set; }
        public long Epoch { get { return _epoch; } }
        /// <summary>The last number of the host's ordered stream (confirmed actions and decisions) this copy has issued (host) or applied (client).</summary>
        public long Seq { get { return _role == Role.Host ? _seq : _applied; } }
        public ClientState State { get; private set; }
        public int ReplayFailures { get; private set; }
        public int Resyncs { get; private set; }
        public string RejectReason { get; private set; }

        // events (raised on the thread that calls Update, or Submit)
        public event Action<PlayerAction, string> ActionRefused;
        /// <summary>Host: a client's request was refused (action, the client's name, why): the host sees it too.</summary>
        public event Action<PlayerAction, string, string> ClientActionRefused;
        /// <summary>Client: the host took one of this copy's requests (answer or confirmed action). The replay may follow a moment later.</summary>
        public event Action<PlayerAction> ActionAccepted;
        public event Action<int, string> PlayerJoined, PlayerLeft;
        /// <summary>Player-facing notices: a desync was found, a resync started (text for a toast).</summary>
        public event Action<string> Notice;
        void RaiseNotice(string s) { var h = Notice; if (h != null) { try { h(s); } catch (Exception) { } } }
        /// <summary>Client: save bytes received so far, total. Host: (player index, sent, total) via <see cref="SendProgress"/>.</summary>
        public event Action<long, long> LoadProgress;
        public event Action<int, long, long> SendProgress;
        /// <summary>Client: loaded the host's save and is in step.</summary>
        public event Action Joined;
        /// <summary>Client: the host said no (text for the player).</summary>
        public event Action<string> Rejected;
        /// <summary>Client: the connection is gone (text).</summary>
        public event Action<string> Closed;
        /// <summary>A test/scenario message from the other side (player index it came from, 0 = host). Not part of the game stream: lost if the link is down, never buffered.</summary>
        public event Action<int, Dictionary<string, string>> ScenarioMessage;

        static void Raise(Action<int, Dictionary<string, string>> h, int from, Dictionary<string, string> v) { if (h != null) h(from, v); }

        /// <summary>Sends a small scenario/test message: host to every active client, client to the host. Returns false when there is nobody to send to.</summary>
        public bool SendScenario(Dictionary<string, string> v)
        {
            if (_disposed) return false;
            if (_role == Role.Host) { if (!_peers.Any(p => p.Active && !p.Dropped)) return false; HostScenario(v); return true; }
            if (State != ClientState.Active || _hostConn < 0) return false;
            Send(_hostConn, Wire.Scn, v);
            return true;
        }

        long _epoch = 1;
        long _seq;          // host: last stream number issued
        long _applied;      // client: last stream number applied
        long _hsCounter;
        long _ridCounter;

        public CoopSession(IGameBridge bridge, ITransport transport, Role role, SessionOptions options = null, Func<double> clock = null)
        {
            if (bridge == null) throw new ArgumentNullException("bridge");
            if (transport == null) throw new ArgumentNullException("transport");
            if (role != Role.Host && role != Role.Client) throw new ArgumentException("role must be Host or Client");
            _bridge = bridge; _t = transport; _role = role; _o = options ?? new SessionOptions();
            if (_o.MaxPlayers < 2) _o.MaxPlayers = 2;
            if (clock == null) { var w = Stopwatch.StartNew(); clock = () => w.Elapsed.TotalSeconds; }
            _clock = clock; _now = clock();
            LocalIndex = role == Role.Host ? 0 : -1;
            State = role == Role.Host ? ClientState.Active : ClientState.Connecting;
            _bridge.LocalAction += OnLocalAction;
            if (role == Role.Host) HostInit(); else ClientInit();
        }

        /// <summary>Per frame: reads the network, runs timers, sends what is due.</summary>
        public void Update()
        {
            if (_disposed) return;
            _now = _clock();
            try { _t.Poll(); } catch (Exception ex) { Say("transport poll failed: " + ex.Message); }
            NetEvent e;
            int guard = 0;
            while (guard++ < 10000 && _t.TryDequeue(out e)) Guard(() => OnEvent(e), "event");
            if (_role == Role.Host) Guard(HostTick, "host tick"); else Guard(ClientTick, "client tick");
        }

        /// <summary>Leave on purpose: tells the others, stops listening to the bridge. The transport is the caller's to dispose.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            // a host that stops while a join holds the game paused: the join pause was the session's, so it goes with it (S27-J6)
            if (_role == Role.Host && _pausedByJoin)
            {
                _pausedByJoin = false;
                foreach (var p in _peers) p.PausedJoin = false;
                Say("hosting stopped during a join: resuming the game the join had paused");
                Guard(() => SetPauseInternal(false), "join pause end");
            }
            _disposed = true;
            _bridge.LocalAction -= OnLocalAction;
            try { if (_role == Role.Host) HostBye(); else ClientBye(); } catch (Exception) { }
            State = ClientState.Closed;
        }

        void Say(string s) { NoteResync(s); var l = _o.Log; if (l != null) { try { l(Tag + (_role == Role.Host ? "host " : "client ") + _o.Name + ": " + s); } catch (Exception) { } } }

        T Guard2<T>(Func<T> f, string what) where T : class
        {
            try { return f(); }
            catch (Exception ex) { Say(what + " threw: " + ex.Message); return null; }
        }

        void Guard(Action a, string what)
        {
            try { a(); }
            catch (Exception ex) { Say(what + " threw: " + ex); }
        }

        void OnEvent(NetEvent e)
        {
            switch (e.Kind)
            {
                case NetEventKind.Connected: if (_role == Role.Host) HostConnected(e.ConnId, e.PeerKey); else ClientConnected(e.ConnId); break;
                case NetEventKind.Disconnected: if (_role == Role.Host) HostDisconnected(e.ConnId); else ClientDisconnected(e.ConnId); break;
                case NetEventKind.Error:
                    Say("transport error: " + e.Text);
                    if (_role == Role.Client && State != ClientState.Active && State != ClientState.Closed)
                    {
                        // trying again cannot help (not an address, another mod version): ends like the host's own refusal
                        if (e.Final) { RejectReason = e.Text; State = ClientState.Closed; Raise(Rejected, e.Text); }
                        else CloseClient(e.Text ?? "connection failed");
                    }
                    break;
                case NetEventKind.Note: Say(e.Text); break;
                case NetEventKind.Data:
                {
                    Message m;
                    try { m = Protocol.Decode(e.Data); }
                    catch (Exception ex) { Say("undecodable message dropped: " + ex.Message); return; }
                    if (_role == Role.Host) HostMessage(e.ConnId, m); else ClientMessage(m);
                    break;
                }
            }
        }

        static void Raise<T>(Action<T> h, T a) { if (h != null) h(a); }

        void Send(int conn, string topic, Dictionary<string, string> v) { _t.Send(conn, Wire.Encode(topic, v)); }
        void Send(int conn, Message m) { _t.Send(conn, Protocol.Encode(m)); }

        void OnLocalAction(PlayerAction a)
        {
            if (_disposed || a == null) return;
            Submit(a);
        }

        /// <summary>Ask for an action as the local player (what the bridge's LocalAction event does). Host: apply, then broadcast. Client: request to the host.</summary>
        public void Submit(PlayerAction a)
        {
            if (_role == Role.Host) { a.Player = 0; if (a.RequestId == 0) a.RequestId = ++_ridCounter; HostProcessLocal(a); }
            else ClientSubmit(a);
        }

        public void RequestPause(bool paused)
        {
            var a = new PlayerAction { Kind = ActionKind.SetPause };
            a.Args["paused"] = paused ? "1" : "0";
            Submit(a);
        }

        public void RequestSpeed(int speedIndex)
        {
            var a = new PlayerAction { Kind = ActionKind.SetSpeed };
            a.Args["speed"] = speedIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Submit(a);
        }

        // ---- the ordered stream, client side (confirmed actions and decisions)

        readonly SortedDictionary<long, KeyValuePair<string, Dictionary<string, string>>> _buffer = new SortedDictionary<long, KeyValuePair<string, Dictionary<string, string>>>();
        double _gapSince = -1;

        void ClientOrdered(string topic, Dictionary<string, string> v)
        {
            long seq = Wire.GetLong(v, "seq");
            if (seq <= _applied) return;   // a repeat, or before the snapshot
            if (topic == Wire.ActDone && Wire.GetLong(v, "p", -1) == LocalIndex) NoteMineConfirmed(Wire.GetLong(v, "rid"));
            _buffer[seq] = new KeyValuePair<string, Dictionary<string, string>>(topic, v);
            DrainOrdered();
        }

        void DrainOrdered()
        {
            if (State != ClientState.Active || !_bridge.InLevel || _hostAway) return;
            while (_buffer.Count > 0)
            {
                long first = _buffer.Keys.First();
                if (first != _applied + 1) break;
                var item = _buffer[first];
                _buffer.Remove(first);
                _applied = first;
                Guard(() => ApplyOrdered(item.Key, item.Value), "apply #" + first);
            }
            if (_buffer.Count > 0) { if (_gapSince < 0) _gapSince = _now; } else _gapSince = -1;
            ApplyHeldHostState();
        }

        void ApplyOrdered(string topic, Dictionary<string, string> v)
        {
            if (topic == Wire.ActDone)
            {
                var a = Wire.ReadAction(v);
                if (a == null) { Say("confirmed action of an unknown kind"); ReplayFailures++; return; }
                string why;
                bool ok = _bridge.Apply(a, true, out why);
                if (!ok) { ReplayFailures++; Say("replay of " + a.Kind + " #" + a.RequestId + " from player " + a.Player + " failed: " + why); ResyncAfterReplayFailure(a, why); }
                else RaiseApplied(a.Player, NameOfPlayer(a.Player), a);
            }
            else
            {
                _bridge.ApplyDecision(Wire.Get(v, "dom"), Wire.Get(v, "sub"), (int)Wire.GetLong(v, "occ"), Wire.FromB64(Wire.Get(v, "pl")));
            }
        }

        double _replayResyncAt = double.NegativeInfinity;

        /// <summary>Client: the host applied this action and this copy could not, so the two now differ (a moved item, a price, a plot,
        /// a salary...), and the digest compares counts, so it may never notice. Ask for a fresh snapshot, throttled; the host
        /// rate-limits resyncs as well.</summary>
        void ResyncAfterReplayFailure(PlayerAction a, string why)
        {
            if (_role != Role.Client || _o.ReplayResyncSeconds <= 0) return;
            if (_now - _replayResyncAt < _o.ReplayResyncSeconds) return;
            _replayResyncAt = _now;
            RequestResync("replay of " + a.Kind + " failed here: " + why);
        }

        static Dictionary<string, string> ReadCursorValues(PlayerInfo p)
        {
            var v = new Dictionary<string, string>();
            if (p != null)
            {
                v["x"] = Wire.S(p.CursorX); v["y"] = Wire.S(p.CursorY); v["z"] = Wire.S(p.CursorZ);
                string h = HeldText.Clean(p.Held);
                if (h.Length > 0) v["hd"] = h;   // optional: an older host ignores it
                string d = PresenceText.Clean(p.Doing);
                if (d.Length > 0) v["do"] = d;
                if (p.EditRoom > 0) v["er"] = Wire.S(p.EditRoom);
            }
            return v;
        }

        PlayerInfo LocalCursorSafe()
        {
            try { return _bridge.LocalCursor(); } catch (Exception) { return null; }
        }
    }
}
