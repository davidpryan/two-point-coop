using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Core.Coop
{
    public sealed partial class CoopSession
    {
        sealed class Peer
        {
            public int Conn, Index;
            public string Name = "", Key = "", Run = "", Verified = "", Claimed = "", Install = "";   // Verified: the account the network vouches for (Steam); Claimed: the key its Hello sent
            public bool Loading, Active, Dropped, PausedJoin;
            public double GraceUntil = -1;   // a dropped peer's join pause held until then (SessionOptions.JoinPauseGraceSeconds)
            public double LoadStart, LastLoad = -1000;
            public double LastHeard;   // host clock when anything last came from this peer (SilenceSeconds)
            // The load limit counts from the end of the save transfer: over a slow internet upload the transfer alone can take
            // longer than the limit. While bytes still flow, LoadStart follows the last progress (SentMark: save bytes off the link).
            public long SentMark; public bool Drained;
            public double Tokens, FloodAt;   // flood limit (WithinFlood)
            public double ActTokens = -1, ActAt;   // action request limit
            public byte[] Save; public int SaveAt; public bool EndSent;
            public readonly Dictionary<long, string> Answers = new Dictionary<long, string>();   // request id -> refusal (null = taken)
            public readonly Queue<long> AnswerOrder = new Queue<long>();
            public int Mismatch; public long LoadNo;   // LoadNo: which save this peer was last sent; a Ready for an older one is stale
            public float CurX, CurY, CurZ; public string Held = "", Doing = ""; public long EditRoom;
            public int RttMs = -1;
            public long EchoT = -1; public double EchoAt;   // client timestamp (ms) from its last cursor message, and when it arrived (host clock)
            public long LevelGen; public long MetaVer = -1;   // lifecycle: which level generation its save came from; the last metagame version sent
            // Inflate: the joiner said it can unpack a deflated save (Hello join facts "z=1"). SentPacked: the save on its way is deflated.
            // NoPack: a deflated save came back broken once, so this peer gets whole saves from now on (no resync loop).
            public bool Inflate, SentPacked, NoPack;
            // BrokenSaves: saves in a row it said came broken (a Resync while loading); over MaxBrokenSaves it is dropped (S21-F3)
            public int BrokenSaves;
            // SaveWait: host clock since this peer waits for a save of the host's new level that the game could not give at once
            // (-1: not waiting); it is neither Active nor Loading meanwhile and still sees the host as away. SaveRetryAt: next ask.
            public double SaveWait = -1, SaveRetryAt;
            public double InStepAt = -1000, FirstDiffAt = -1000, HeldUntil = -1; public int Repeats; public string ResyncKeys;   // repeat-resync hold
            public double ResyncAsked = -1, ResyncRetryAt;   // a client asked for a resync that could not start yet (save not ready)
            public List<string> Dlcs;   // the content packs its Hello listed (null: it sent none); PlayersLackingDlc
        }

        readonly List<Peer> _peers = new List<Peer>();
        readonly Dictionary<int, Peer> _byConn = new Dictionary<int, Peer>();
        readonly Dictionary<string, int> _slotOf = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly List<KeyValuePair<int, double>> _closeAt = new List<KeyValuePair<int, double>>();
        readonly SnapdeltaHost _snap = new SnapdeltaHost();
        readonly Dictionary<string, long> _occ = new Dictionary<string, long>(StringComparer.Ordinal);
        double _nextHs, _nextEnt, _nextCur, _nextDig, _lastHsSent = -1;
        string _lastCrit = "";
        bool _hsNow;
        double _nextHsPoll;
        bool _pausedByJoin;
        bool _joinPauseSeen; double _nextJoinPausePoll;   // S63-1: the join pause has shown in the host's state; next look
        readonly Dictionary<string, double> _droppedAt = new Dictionary<string, double>(StringComparer.Ordinal);   // player key -> when its slot's player left
        const int AnswerCache = 2048;
        /// <summary>Saves in a row a loading player may report broken (each is sent again at once, outside the resync limit): a real
        /// player needs one (a deflated save it could not unpack, then a whole one). More is a broken or hostile client making the host
        /// save its game over and over (Sweep 21 S21-F3).</summary>
        const int MaxBrokenSaves = 3;
        /// <summary>Steady-state traffic (host state, player list, digests, entity frames) is not sent to a client whose link has this much waiting: the next one supersedes it.</summary>
        const long CongestedBytes = 128 * 1024;

        bool Congested(Peer p)
        {
            var b = _t as IPriorityBacklog;
            return b != null && b.PriorityBytesWaiting(p.Conn) > CongestedBytes;
        }

        /// <summary>The save of a loading peer has left the send queue entirely, so a new load cannot be overtaken by chunks of the old one.</summary>
        bool LoadDrained(Peer p)
        {
            var lanes = _t as ISendLanes;
            return p.EndSent && (lanes == null || lanes.BulkBytesWaiting(p.Conn) == 0);
        }

        void HostInit() { _nextHs = _nextEnt = _nextCur = _nextDig = _now; }

        /// <summary>Connected clients (Loading or Active), as player infos with the latest cursors, host first.</summary>
        public IList<PlayerInfo> Players
        {
            get
            {
                if (_role == Role.Client)
                {
                    var cl = _clientPlayers.ToList();
                    foreach (var q in cl) if (q.Index == LocalIndex) q.Status = (int)Sync;   // our own state is known better here than from the host's last list
                    return cl;
                }
                var l = new List<PlayerInfo>();
                var me = LocalCursorSafe();
                l.Add(new PlayerInfo { Index = 0, PingMs = 0, Name = _o.Name, CursorX = me != null ? me.CursorX : 0, CursorY = me != null ? me.CursorY : 0, CursorZ = me != null ? me.CursorZ : 0, Held = me != null ? HeldText.Clean(me.Held) : "", Doing = me != null ? PresenceText.Clean(me.Doing) : "", EditRoom = EditRoomOf(0, me != null ? me.EditRoom : 0) });
                foreach (var p in _peers.Where(x => !x.Dropped).OrderBy(x => x.Index)) l.Add(new PlayerInfo { Index = p.Index, Name = p.Name, CursorX = p.CurX, CursorY = p.CurY, CursorZ = p.CurZ, Held = p.Held, Doing = p.Doing, EditRoom = EditRoomOf(p.Index, p.EditRoom), PingMs = p.RttMs, Loading = p.Loading, LoadPercent = LoadPercentOf(p.Index), Perms = _perms.Get(p.Key), Status = PeerStatus(p) });
                return l;
            }
        }

        /// <summary>Host: indexes of clients that are loaded and in step.</summary>
        public IList<int> ActivePlayers { get { return _peers.Where(p => p.Active && !p.Dropped).Select(p => p.Index).OrderBy(i => i).ToList(); } }
        /// <summary>Host: clients that are still loading a save.</summary>
        public int LoadingCount { get { return _peers.Count(p => p.Loading && !p.Dropped); } }
        /// <summary>Host: a join pause the session set is in force (the session resumes it when the last joiner is in). False once a
        /// player or the host's own pause key took the pause over (S63-1).</summary>
        public bool JoinPaused { get { return _pausedByJoin; } }
        /// <summary>Host: how often the host resumed natively (its own pause key) during a join pause, so the join's end left the
        /// pause alone ("the host resumed the game during a join"; JoinPauseWatch, S63-8 test hook).</summary>
        public int JoinPauseTakeovers { get; private set; }

        // ------------------------------------------------------------ host API for the game bridge

        /// <summary>Host: a host-only outcome (patient spawn, applicant, treatment result, event) for clients to apply in host order.
        /// occurrence &lt; 0 numbers it per (domain, subject). Returns the stream number. The host's own game already did it: ApplyDecision is only called on clients.
        /// A decision made while the host applies an action (a client's request or its own) is held and sent right after that action, so clients
        /// get them in the order the host lived through (the action, then its consequences); its number is then provisional (the one it gets if the action is confirmed).</summary>
        public long Decide(string domain, string subject, int occurrence, byte[] payload)
        {
            if (_role != Role.Host) return -1;
            domain = domain ?? ""; subject = subject ?? "";
            if (occurrence < 0)
            {
                string k = domain + "|" + subject; long n; _occ.TryGetValue(k, out n); occurrence = (int)n; _occ[k] = n + 1;
            }
            var v = new Dictionary<string, string> { { "dom", domain }, { "sub", subject }, { "occ", Wire.S(occurrence) }, { "pl", Wire.B64(payload) } };
            if (_heldDuringApply != null && _o.DecisionsBeforeAction != null && Array.IndexOf(_o.DecisionsBeforeAction, domain) >= 0)
            {   // the action being applied depends on it: out now, ahead of the action (as before batch 28a)
                var held = _heldDuringApply; _heldDuringApply = null;
                try { return ToStreamOrdered(Wire.Decision, v); } finally { _heldDuringApply = held; }
            }
            return ToStreamOrdered(Wire.Decision, v);
        }

        /// <summary>Host, while the game applies an action: the stream entries its apply produced (decisions, actions submitted from inside it), sent after the action. Null outside an apply.</summary>
        List<KeyValuePair<string, Dictionary<string, string>>> _heldDuringApply;

        /// <summary>Host: numbers an entry of the ordered stream and sends it, or holds it until the action being applied has gone out (then the
        /// return value is the number it gets if that action is confirmed).</summary>
        long ToStreamOrdered(string topic, Dictionary<string, string> v)
        {
            if (_heldDuringApply != null) { _heldDuringApply.Add(new KeyValuePair<string, Dictionary<string, string>>(topic, v)); return _seq + 1 + _heldDuringApply.Count; }
            long seq = ++_seq;
            v["seq"] = Wire.S(seq);
            var data = Wire.Encode(topic, v);
            KeepBacklog(seq, data);
            ToStream(data);
            return seq;
        }

        // ---- the recent ordered stream (batch 32b): a two-step snapshot (ISnapshotSeq, Museum) was captured at an older stream
        // number than the one at pickup; the entries numbered in between are in neither the save nor the joiner's stream, so they are
        // replayed to that joiner from here
        struct BacklogEntry { public long Seq; public byte[] Data; public double At; }
        readonly Queue<BacklogEntry> _backlog = new Queue<BacklogEntry>();
        public const int BacklogMax = 4096;
        public const double BacklogSeconds = 120;

        void KeepBacklog(long seq, byte[] data)
        {
            _backlog.Enqueue(new BacklogEntry { Seq = seq, Data = data, At = _now });
            while (_backlog.Count > BacklogMax || (_backlog.Count > 0 && _now - _backlog.Peek().At > BacklogSeconds)) _backlog.Dequeue();
        }

        /// <summary>The backlog entries numbered after capSeq up to the newest, or null when the backlog does not hold every one of them.</summary>
        List<byte[]> BacklogAfter(long capSeq)
        {
            while (_backlog.Count > 0 && _now - _backlog.Peek().At > BacklogSeconds) _backlog.Dequeue();
            var l = new List<byte[]>();
            long want = capSeq + 1;
            foreach (var e in _backlog)
            {
                if (e.Seq <= capSeq) continue;
                if (e.Seq != want) return null;
                l.Add(e.Data); want++;
            }
            return want == _seq + 1 ? l : null;
        }

        /// <summary>Host: push the HostState now (something important changed).</summary>
        public void NotifyHostStateChanged() { _hsNow = true; }

        /// <summary>Host: fresh snapshot to one client (epoch bump). The desync check does this by itself.</summary>
        public bool Resync(int playerIndex)
        {
            var p = _peers.FirstOrDefault(x => x.Index == playerIndex && !x.Dropped && (x.Active || x.Loading));
            if (p == null) return false;
            if (p.Loading && !LoadDrained(p)) return false;   // its save is still on the way: a second one would be mixed into it
            return StartLoad(p, false, p.Loading);
        }
        // ------------------------------------------------------------ connections


        // ---- the door (SecurityTest): connections not welcomed yet, joins per minute, a password, a flood limit

        /// <summary>Connections waiting for their Hello at once; more are closed at once.</summary>
        public const int MaxWaitingConnections = 8;
        /// <summary>A connection that has not said Hello in this long is closed.</summary>
        public const double HelloSeconds = 15;
        /// <summary>Joins (save sent) per minute; more are refused for now (the joiner retries).</summary>
        public const int JoinsPerMinute = 6;
        /// <summary>Joins per minute of one returning player (its slot is kept), counted apart from new players'.</summary>
        public const int RejoinsPerMinute = 12;
        /// <summary>Messages a welcomed player may send: a burst of this many, refilled at FloodRate a second. Play sends ~15.</summary>
        public const double FloodBurst = 600, FloodRate = 200;
        /// <summary>Action requests a player may make: a burst of this many, refilled at ActionRate a second; more are refused
        /// ("slow down"), not applied. A person clicking fast makes a few a second.</summary>
        public const double ActionBurst = 60, ActionRate = 20;
        /// <summary>Messages a connection may send before a valid Hello.</summary>
        public const int MaxBeforeHello = 12;

        sealed class Waiting { public double Since; public string Challenge, Verified = ""; public int Count; }
        readonly Dictionary<int, Waiting> _waiting = new Dictionary<int, Waiting>();
        readonly Dictionary<string, Queue<double>> _joinsBy = new Dictionary<string, Queue<double>>(StringComparer.Ordinal);
        readonly AuthFailures _authFail = new AuthFailures();

        void HostConnected(int conn, string verified)
        {
            if (_waiting.Count >= MaxWaitingConnections)
            {
                Say("connection " + conn + " closed: " + _waiting.Count + " connections are already waiting for their hello");
                try { _t.Disconnect(conn); } catch (Exception) { }
                return;
            }
            var wt = new Waiting { Since = _now, Verified = verified ?? "" };
            _waiting[conn] = wt;
            if (!string.IsNullOrEmpty(_o.Password))
            {
                wt.Challenge = SessionAuth.NewChallenge();
                Send(conn, new Message { Type = MsgType.Challenge, Text = wt.Challenge });
            }
            Say("connection " + conn + " opened; waiting for its hello");
        }

        void DoorTick()
        {
            foreach (var kv in _waiting.Where(kv => _now - kv.Value.Since > HelloSeconds).ToList())
            {
                _waiting.Remove(kv.Key);
                Say("connection " + kv.Key + " closed: no hello in " + HelloSeconds + " s");
                try { _t.Disconnect(kv.Key); } catch (Exception) { }
            }
        }

        /// <summary>Token bucket per player: false = over the limit (the caller drops it).</summary>
        bool WithinFlood(Peer p)
        {
            if (p.FloodAt == 0 && p.Tokens == 0) { p.Tokens = FloodBurst; p.FloodAt = _now; }
            p.Tokens = Math.Min(FloodBurst, p.Tokens + (_now - p.FloodAt) * FloodRate); p.FloodAt = _now;
            p.Tokens -= 1;
            return p.Tokens >= 0;
        }

        void HostDisconnected(int conn)
        {
            _waiting.Remove(conn);
            Peer p;
            if (_byConn.TryGetValue(conn, out p)) DropPeer(p, "connection lost", false, true);
        }

        void HostBye()
        {
            foreach (var p in _peers.Where(x => !x.Dropped))
                Send(p.Conn, new Message { Type = MsgType.Bye, Text = "the host left" });
        }

        void DropPeer(Peer p, string why, bool disconnect, bool grace = false)
        {
            if (p.Dropped) return;
            p.Dropped = true; p.Active = false; p.Loading = false; p.Save = null; p.Answers.Clear(); p.AnswerOrder.Clear();
            _droppedAt[p.Key] = _now;
            _byConn.Remove(p.Conn);
            _snap.Drop(p.Conn);
            if (disconnect) { try { _t.Disconnect(p.Conn); } catch (Exception) { } }
            Say("player " + p.Index + " (" + p.Name + ") left: " + why);
            if (grace && p.PausedJoin && _pausedByJoin && _o.JoinPauseGraceSeconds > 0)
            {
                p.GraceUntil = _now + _o.JoinPauseGraceSeconds;
                Say("keeping the join pause up to " + _o.JoinPauseGraceSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s for " + p.Name + " to come back");
            }
            else JoinPauseEnd(p);
            var h = PlayerLeft; if (h != null) h(p.Index, p.Name);
            BroadcastPlayers();
        }

        /// <summary>The host drops a welcomed player on its own (load timeout, flooding, a slow link, broken saves): the player is told
        /// why before the link closes, instead of seeing a bare lost link (sweep 27, S27-J4). retry: the client closes as after a lost
        /// link and its runner tries again (a limited number of times); false: a refusal, the client stops at once (trying again can't
        /// help, e.g. a copy that keeps breaking saves).</summary>
        void DropTold(Peer p, string why, string tell, bool retry)
        {
            if (p.Dropped) return;
            int conn = p.Conn;
            Send(conn, new Message { Type = MsgType.Reject, Text = tell, Retry = retry });
            _closeAt.Add(new KeyValuePair<int, double>(conn, _now + 0.5));   // time for the message to leave; nothing more is read from it
            DropPeer(p, why, false, retry);
        }

        /// <summary>retry: only for now (the host is not in its level, or could not save): the client closes as after a lost link, so its
        /// runner tries again, instead of giving up for good as on a real refusal (another version, the game is full).</summary>
        void Reject(int conn, string text, bool retry = false)
        {
            Say("refusing connection " + conn + (retry ? " for now" : "") + ": " + text);
            _waiting.Remove(conn);
            Send(conn, new Message { Type = MsgType.Reject, Text = text, Retry = retry });
            _closeAt.Add(new KeyValuePair<int, double>(conn, _now + 0.5));
        }

        void HostMessage(int conn, Message m)
        {
            Peer p;
            _byConn.TryGetValue(conn, out p);
            if (p == null)
            {
                // not welcomed: only a Hello is taken, and only a few messages at all
                Waiting wt;
                if (!_waiting.TryGetValue(conn, out wt)) return;   // refused or over the cap: on its way out
                if (++wt.Count > MaxBeforeHello)
                {
                    _waiting.Remove(conn);
                    Say("connection " + conn + " closed: " + wt.Count + " messages without a valid hello");
                    try { _t.Disconnect(conn); } catch (Exception) { }
                    return;
                }
                if (m.Type == MsgType.Hello) OnHello(conn, m, wt);
                if (_byConn.TryGetValue(conn, out p)) { p.LastHeard = _now; _waiting.Remove(conn); }
                return;
            }
            if (!WithinFlood(p)) { DropTold(p, "it sent more than " + FloodRate + " messages a second (flooding)", "The host dropped you: your game sent it too many messages at once.", true); return; }
            p.LastHeard = _now;
            switch (m.Type)
            {
                case MsgType.Bye: { string why = PlayerNames.Clean(m.Text, 120); DropPeer(p, why.Length == 0 ? "left" : why, true); break; }   // its text goes into the log: one line, bounded (S21-F2)
                case MsgType.Resync:
                    if (m.Text == ManualResyncText) HostManualResync(p);
                    else if (p.Active && !_levelAway)
                    {
                        // a game whose save takes more than one call (Museum: the first call starts it, a later one returns it) answered
                        // "not yet": without a retry the client's request was lost and it waited forever (Museum round 19i)
                        bool soon = _now - p.LastLoad < _o.MinResyncSeconds;   // the log said "save not ready" for a refusal by the rate limit (Sweep 20 R7)
                        if (!StartLoad(p, false) && p.ResyncAsked < 0) { p.ResyncAsked = _now; p.ResyncRetryAt = _now + 1; Say(p.Name + " asked for a resync " + (soon ? "within " + _o.MinResyncSeconds + " s of its last load" : "; the host's save is not ready yet") + ": trying again every second"); }
                    }
                    else if (p.Loading && LoadDrained(p))
                    {
                        // it got a broken save: send it again (whole, when the broken one was deflated)
                        if (++p.BrokenSaves > MaxBrokenSaves) { DropTold(p, "it reported " + p.BrokenSaves + " broken saves in a row (a broken or modded client?)", "The host dropped you: every copy of its save arrived broken here (" + p.BrokenSaves + " in a row). Check that both games run the same mod version without other mods.", false); break; }
                        if (p.SentPacked && !p.NoPack) { p.NoPack = true; Say(p.Name + " could not use the deflated save: it gets whole saves from now on"); }
                        StartLoad(p, false, true);
                    }
                    break;
                case MsgType.Game: HostGame(p, m); break;
            }
        }

        void HostGame(Peer p, Message m)
        {
            var v = m.Values;
            switch (m.Text)
            {
                case Wire.ActReq: OnRequest(p, v); break;
                case Wire.Ready: if (Wire.GetLong(v, "ld") == p.LoadNo) OnReady(p); break;   // a Ready for an earlier save (resync started since) is stale
                case Wire.DigRes: OnDigestResult(p, v); break;
                case Wire.DigReq: if (p.Active && !p.Dropped && !Congested(p)) _t.Send(p.Conn, DigestMessage()); break;   // the client asked for a digest at the current stream number
                case Wire.Scn: if (p.Active) Raise(ScenarioMessage, p.Index, v); break;
                case Wire.Chat: HostOnChat(p, v); break;
                case Wire.Ping: HostOnPing(p, v); break;
                case Wire.Report: HostOnReport(p, v); break;
                case Wire.Cursor:
                    p.Held = HeldText.Clean(Wire.Get(v, "hd")); p.Doing = PresenceText.Clean(Wire.Get(v, "do")); p.EditRoom = Wire.GetRoom(v, "er");
                    p.CurX = PlayerNames.Coord(Wire.GetFloat(v, "x")); p.CurY = PlayerNames.Coord(Wire.GetFloat(v, "y")); p.CurZ = PlayerNames.Coord(Wire.GetFloat(v, "z"));
                    p.RttMs = (int)Wire.GetLong(v, "r", -1);
                    p.EchoT = Wire.GetLong(v, "t", -1); p.EchoAt = _now;
                    break;
                case Snapdelta.AckTopic: if (p.Active) _snap.Ack(p.Conn, (int)Wire.GetLong(v, "seq"), _now); break;
                case Snapdelta.KeyTopic: if (p.Active) _snap.AskedKey(p.Conn); break;
            }
        }

        // ------------------------------------------------------------ join

        void OnHello(int conn, Message m, Waiting wt)
        {
            var facts = JoinCheck.Decode(m.JoinFacts);
            if (!string.IsNullOrEmpty(_o.Password) && m.ProtocolVersion == Protocol.Version)
            {
                string proof; facts.TryGetValue(SessionAuth.ProofKey, out proof);
                if (string.IsNullOrEmpty(proof)) return;   // the first Hello, sent before the challenge arrived: the answer follows
                if (_authFail.Locked(_now)) { _waiting.Remove(conn); Reject(conn, "The host refused you: too many wrong passwords just now. Wait a minute, then try again.", true); return; }   // for now: whoever typed them, a friend reconnecting in that minute keeps trying (SessionStressTest)
                string who = !string.IsNullOrEmpty(m.PlayerKey) ? m.PlayerKey : (m.Text ?? "");
                if (wt.Challenge == null || !SessionAuth.Same(proof, SessionAuth.Proof(_o.Password, wt.Challenge, who)))
                {
                    _authFail.Add(_now);
                    _waiting.Remove(conn);
                    Say("connection " + conn + ": wrong password");
                    Reject(conn, "The host refused you: wrong password.");
                    return;
                }
            }
            if (m.ProtocolVersion != Protocol.Version)
            { Reject(conn, "The host refused you: " + Protocol.ProtocolRefusalText(_o.ModVersion, Protocol.Version, m.ModVersion, m.ProtocolVersion)); return; }
            string install; facts.TryGetValue(JoinCheck.InstallKey, out install);
            if (!InstallId.Valid(install)) install = "";
            string runId; facts.TryGetValue(JoinCheck.RunKey, out runId);
            runId = PlayerNames.Clean(runId, 40);
            if (_removed.Find(PlayerNames.Clean(m.Text), wt.Verified, PlayerNames.Clean(m.PlayerKey, PlayerNames.MaxKeyLength), install, runId) != null) { Reject(conn, RemovedRejoinText); return; }
            if (!_bridge.InLevel) { Reject(conn, "The host is not in a " + _o.Place + " yet: try again in a moment.", true); return; }
            if (_levelAway) { Reject(conn, "The host is changing level (" + _awayWhy + "): try again in a moment.", true); return; }
            string name = PlayerNames.Clean(m.Text);
            if (name.Length == 0) name = "Player";
            string pk = PlayerNames.Clean(m.PlayerKey, PlayerNames.MaxKeyLength);
            string key = !string.IsNullOrEmpty(pk) ? pk : name;
            if (m.ProtocolVersion == Protocol.Version && _bridge.InLevel && !_levelAway)
            {
                // every join makes the host save (and pause): new players share JoinsPerMinute, a returning player (its slot is
                // kept) has RejoinsPerMinute of its own, so players reconnecting over a bad line never block each other
                bool back = _slotOf.ContainsKey(key);
                Queue<double> q;
                if (!_joinsBy.TryGetValue(back ? key : "", out q)) _joinsBy[back ? key : ""] = q = new Queue<double>();
                while (q.Count > 0 && _now - q.Peek() >= 60) q.Dequeue();
                if (q.Count >= (back ? RejoinsPerMinute : JoinsPerMinute)) { Reject(conn, "The host refused you for now: too many joins in the last minute. Trying again shortly.", true); return; }
                q.Enqueue(_now);
            }

            string os; facts.TryGetValue(JoinCheck.OsKey, out os);
            var theirs = new JoinFacts { Game = m.GameVersion, Mod = m.ModVersion, Os = os ?? "", Dlcs = m.HasFingerprint && !facts.ContainsKey(JoinCheck.NoDlcKey) ? Wire.CleanDlc(m.Dlcs) : null, Switches = "-" };
            var mine = new JoinFacts { Game = _bridge.GameVersion, Mod = _o.ModVersion, Os = _o.Os, Dlcs = _bridge.InstalledDlc == null ? null : Wire.CleanDlc(_bridge.InstalledDlc), Switches = "-" };
            if (_o.JoinerMayHaveMoreDlc && theirs.Dlcs != null && mine.Dlcs != null) theirs.Dlcs = theirs.Dlcs.Where(mine.Dlcs.Contains).ToList();
            var items = JoinCheck.MustChange(mine, theirs, name, _o.AllowOtherModVersion);
            if (items.Count > 0) { Reject(conn, "The host refused you. " + JoinCheck.JoinerLine(items, false)); return; }
            if (!string.IsNullOrEmpty(m.Area) && m.Area != _bridge.LevelId) Say(name + " is in level '" + m.Area + "'; it will load the host's '" + _bridge.LevelId + "'");

            // a returning player (same key) gets the same index; a stale connection of theirs is replaced
            string run = runId;
            var old = _peers.FirstOrDefault(x => x.Key == key && !x.Dropped);
            if (old != null && string.IsNullOrEmpty(pk) && run != "" && old.Run != "" && run != old.Run)
            {
                // no player key, so the key is the name: this is someone else with the same name (another computer), not that
                // player reconnecting. Replacing would throw the first out, whose reconnect would throw this one out, and so on.
                key = name + "#" + run;
                old = _peers.FirstOrDefault(x => x.Key == key && !x.Dropped);
            }
            if (old != null) { Say(name + " came back before the old connection was noticed lost; replacing it"); DropPeer(old, "replaced by a new connection", true, true); }
            int index;
            if (!_slotOf.TryGetValue(key, out index))
            {
                var used = new HashSet<int>(_peers.Where(x => !x.Dropped).Select(x => x.Index));
                var reserved = new HashSet<int>(_slotOf.Values);
                index = 0;
                for (int i = 1; i < _o.MaxPlayers && index == 0; i++) if (!used.Contains(i) && !reserved.Contains(i)) index = i;
                if (index == 0)
                {
                    // only slots kept for players who left are free: take the one whose player has been gone longest
                    double oldest = double.MaxValue;
                    for (int i = 1; i < _o.MaxPlayers; i++)
                    {
                        if (used.Contains(i)) continue;
                        var holder = _slotOf.Where(kv => kv.Value == i).Select(kv => kv.Key).FirstOrDefault();
                        double at; if (holder == null || !_droppedAt.TryGetValue(holder, out at)) at = double.MinValue;
                        if (at < oldest) { oldest = at; index = i; }
                    }
                }
                if (index == 0) { Reject(conn, "The host refused you: the game is full (" + _o.MaxPlayers + " players)."); return; }
                foreach (var k in _slotOf.Where(kv => kv.Value == index).Select(kv => kv.Key).ToList()) _slotOf.Remove(k);
                _slotOf[key] = index;
            }
            if (name == _o.Name || _peers.Any(x => !x.Dropped && x.Name == name)) name = name + " " + (index + 1);   // two of the same name: tell them apart in the player list
            string zf; facts.TryGetValue(Squeeze.FactKey, out zf);
            var p = new Peer { Conn = conn, Index = index, Name = name, Key = key, Run = run, Verified = wt.Verified, Claimed = pk, Install = install, Inflate = zf == "1", Dlcs = theirs.Dlcs };
            _peers.Add(p); _byConn[conn] = p;
            Say(name + " joins as player " + index);
            Send(conn, new Message { Type = MsgType.Welcome, PlayerId = index, Text = "welcome" });
            if (!StartLoad(p, true)) { DropPeer(p, "the host could not save", false); Reject(conn, "The host could not save the game to send it to you.", true); }
        }

        // the last snapshot, and the frame, stream number and level it was taken at
        byte[] _snapBytes; double _snapAt = double.NaN; long _snapSeq = -1, _snapGen = -1;
        // the stream number the bridge says _snapBytes were captured at (ISnapshotSeq; -1: at _snapSeq, i.e. "now")
        long _snapCapSeq = -1;
        // the packed form of _snapBytes, made at most once (packing a big save holds the host's game like the save does)
        byte[] _snapPacked; bool _snapPackTried, _toldBusy;

        /// <summary>One save of the game per frame: several players loading at once (a level change sends the new level to every client,
        /// two friends join together) share it. Writing a big hospital's save takes the host a second or more each time; nothing
        /// can change between two of them in the same frame at the same stream number.</summary>
        byte[] SnapshotNow()
        {
            if (_snapBytes != null && _snapAt == _now && _snapSeq == _seq && _snapGen == _levelGen) return _snapBytes;
            byte[] save;
            // a big hospital's save holds the host's game for seconds: the players in the game are told first, so that their
            // silence limit (SilenceSeconds) waits for it like for an autosave (the message leaves on the send thread meanwhile)
            // (StartLoad says "idle" once the save is also packed, which holds the game as long again for a big save)
            if (!_levelAway && _peers.Any(x => (x.Active || x.Loading) && !x.Dropped)) { SendLife("busy", "saving for a join"); _toldBusy = true; }
            var took = System.Diagnostics.Stopwatch.StartNew();
            try { save = _bridge.SaveSnapshot(); }
            catch (Exception ex) { Say("SaveSnapshot threw: " + ex.Message); save = null; }
            if (save != null) Say("taking the save held the game for " + took.ElapsedMilliseconds + " ms (" + save.Length / 1024 + " KB)");
            long cap = -1;
            var sq = _bridge as ISnapshotSeq;
            if (save != null && sq != null) { try { cap = sq.SnapshotSeq; } catch (Exception ex) { Say("SnapshotSeq threw: " + ex.Message); cap = -1; } }
            _snapBytes = save; _snapAt = _now; _snapSeq = _seq; _snapGen = _levelGen; _snapCapSeq = cap; _snapPacked = null; _snapPackTried = false;
            return save;
        }

        /// <summary>A level change could not be sent to this peer because the host's save of the new level is not ready yet (or
        /// failed): the peer waits, not Active and not Loading (it still sees the host as away), and the host asks the game again
        /// every second (<see cref="SaveWaitTick"/>) for up to SaveWaitSeconds.</summary>
        void WaitForSave(Peer p)
        {
            if (p.Dropped) return;
            p.Active = false; p.Loading = false; p.Save = null;
            if (p.SaveWait < 0)
            {
                p.SaveWait = _now; p.SaveRetryAt = _now + 1;
                Say("player " + p.Index + " (" + p.Name + ") waits for the host's save of its new level");
            }
            BroadcastPlayers();
        }

        void ResyncRetryTick()
        {
            foreach (var p in _peers)
            {
                if (p.ResyncAsked < 0) continue;
                if (p.Dropped || !p.Active || p.Loading) { p.ResyncAsked = -1; continue; }
                if (_now - p.ResyncAsked > _o.SaveWaitSeconds) { p.ResyncAsked = -1; Say(p.Name + "'s resync gave up: the host's save was not ready in " + (int)_o.SaveWaitSeconds + " s"); continue; }
                if (_levelAway || _now < p.ResyncRetryAt) continue;
                p.ResyncRetryAt = _now + 1;
                if (StartLoad(p, false)) { Say(p.Name + "'s resync started after " + (_now - p.ResyncAsked).ToString("0.0") + " s"); p.ResyncAsked = -1; }
            }
        }

        void SaveWaitTick()
        {
            foreach (var p in _peers.Where(x => x.SaveWait >= 0 && !x.Dropped).ToList())
            {
                if (_levelAway) { p.SaveRetryAt = _now + 1; continue; }   // the host left again: its next level is sent on return
                if (_now - p.SaveWait > _o.SaveWaitSeconds) { p.SaveWait = -1; DropTold(p, "the host could not save its new level in " + (int)_o.SaveWaitSeconds + " s", "The host could not save its new level to send it to you.", true); continue; }
                if (_now < p.SaveRetryAt) continue;
                p.SaveRetryAt = _now + 1;
                if (StartLoad(p, false, true, true))
                {
                    Say("player " + p.Index + " (" + p.Name + ") gets the new level after waiting " + (_now - p.SaveWait).ToString("0.0") + " s for the host's save");
                    p.SaveWait = -1;
                }
            }
        }

        /// <summary>Join (join=true: pauses the game) or resync (epoch bump): the save goes to the peer; ordered stream messages after it are buffered there.</summary>
        bool StartLoad(Peer p, bool join, bool force = false, bool levelChange = false)
        {
            if (!join && !force && _now - p.LastLoad < _o.MinResyncSeconds) return false;
            // the host's level is away: there is nothing valid to save, and a save taken now would carry the current level generation, so the
            // client would count as up to date for the new level (found by the four-player test: a forced resync during a level change).
            // HostLevelReady reloads every active client anyway; one that was loading gets the new level when it reports ready.
            if (_levelAway && !levelChange) return false;
            if (join || levelChange) JoinPauseBegin(p);
            // a joiner still in its handshake hears nothing until the save is taken: told "busy" like the players in the game, its
            // silence limit (now kept in the handshake, Sweep 20 R2) waits out a big save; its JoinInfo clears it
            if (join && !p.Loading && !p.Active && !_levelAway) { Send(p.Conn, Wire.Life, new Dictionary<string, string> { { "k", "busy" }, { "t", "saving for a join" } }); _toldBusy = true; }
            byte[] save = SnapshotNow();
            try { return StartLoadWith(p, save, join, levelChange); }
            finally { if (_toldBusy) { _toldBusy = false; SendLife("idle", ""); } }
        }

        bool StartLoadWith(Peer p, byte[] save, bool join, bool levelChange)
        {
            // a level change waits for the save (WaitForSave, retried every second): the pause is kept meanwhile, or it resumed and
            // paused again on each retry (Sweep 20 R6); OnReady or DropPeer ends it
            if (save == null) { if (!levelChange) JoinPauseEnd(p); return false; }
            byte[] rawSave = save;
            if (levelChange) Resyncs++;   // the epoch was bumped once for everybody (HostLevelReady)
            else if (!join) { _epoch++; Resyncs++; }
            p.LevelGen = _levelGen; p.MetaVer = -1;
            p.LoadNo++;
            // the save goes deflated when that is much smaller (the level save is JSON text; 5-15 MB in a late-game hospital)
            // only for a joiner that said it can inflate (a Unity player without the native MonoPosixHelper cannot), and only while that works
            byte[] packed = null;
            if (_o.PackSave && p.Inflate && !p.NoPack && Squeeze.Works())
            {
                if (!_snapPackTried || !ReferenceEquals(save, _snapBytes)) { _snapPacked = Guard2(() => Squeeze.PackIfSmaller(save), "packing the save"); _snapPackTried = ReferenceEquals(save, _snapBytes); }
                packed = _snapPacked;
            }
            if (packed != null) Say("save " + save.Length / 1024 + " KB goes as " + packed.Length / 1024 + " KB (deflated)");
            long rawLength = save.Length;
            if (packed != null) save = packed;
            p.SentPacked = packed != null;
            p.Save = save; p.SaveAt = 0; p.EndSent = false; p.Active = false; p.Loading = true; p.LoadStart = _now; p.LastLoad = _now; p.Mismatch = 0; p.SentMark = 0; p.Drained = false;
            _snap.Drop(p.Conn);
            // a two-step snapshot (ISnapshotSeq) captured before the entries numbered since: the stream starts at its capture and
            // those entries follow JoinInfo to this peer only, from the backlog (the client buffers them while it loads, keyed by number)
            long from = _seq; List<byte[]> replay = null;
            long cap = ReferenceEquals(rawSave, _snapBytes) ? _snapCapSeq : -1;
            if (cap >= 0 && cap < _seq)
            {
                replay = BacklogAfter(cap);
                if (replay != null) { from = cap; Say("snapshot captured at #" + cap + ", now #" + _seq + ": replaying " + replay.Count + " stream entries to " + p.Name); }
                else Say("snapshot captured at #" + cap + ", now #" + _seq + ": the backlog does not hold #" + (cap + 1) + "-#" + _seq + "; " + p.Name + " misses them (a resync follows if they matter)");
            }
            else if (cap > _seq) Say("snapshot captured at #" + cap + ", past the stream's #" + _seq + "; ignored");
            var info = new Dictionary<string, string>
            {
                { "seq", Wire.S(from) }, { "ep", Wire.S(_epoch) }, { "lv", _bridge.LevelId ?? "" }, { "you", Wire.S(p.Index) }, { "size", Wire.S(save.Length) }, { "z", packed != null ? "1" : "0" }, { "raw", Wire.S(rawLength) }, { "join", join ? "1" : "0" }, { "ld", Wire.S(p.LoadNo) }, { "lvl", levelChange ? "1" : "0" },
            };
            Send(p.Conn, Wire.JoinInfo, info);
            if (replay != null) foreach (var data in replay) _t.Send(p.Conn, data);   // same path as ToStream to a Loading peer
            Send(p.Conn, new Message { Type = MsgType.SaveBegin, Text = _bridge.LevelId ?? "", Size = save.Length });
            PumpSave(p);
            BroadcastPlayers();
            return true;
        }

        void PumpSave(Peer p)
        {
            if (!p.Loading || p.Save == null || p.EndSent) return;
            var lanes = _t as ISendLanes;
            int n = 0;
            while (p.SaveAt < p.Save.Length && n < _o.ChunksPerUpdate)
            {
                if (lanes != null && lanes.BulkBytesWaiting(p.Conn) > 4L * _o.ChunkBytes) break;
                int len = Math.Min(_o.ChunkBytes, p.Save.Length - p.SaveAt);
                var piece = new byte[len];
                Buffer.BlockCopy(p.Save, p.SaveAt, piece, 0, len);
                byte[] data = Protocol.Encode(new Message { Type = MsgType.SaveChunk, Bytes = piece });
                if (lanes != null) lanes.SendBulk(p.Conn, data); else _t.Send(p.Conn, data);
                p.SaveAt += len; n++;
            }
            var h = SendProgress; if (h != null) h(p.Index, p.SaveAt, p.Save.Length);
            if (p.SaveAt >= p.Save.Length)
            {
                var end = Protocol.Encode(new Message { Type = MsgType.SaveEnd });
                if (lanes != null) lanes.SendBulk(p.Conn, end); else _t.Send(p.Conn, end);
                p.EndSent = true;
            }
        }

        void OnReady(Peer p)
        {
            if (!p.Loading) return;
            if (p.LevelGen != _levelGen && !_levelAway)
            {
                // the host changed level while this client was loading the old one: send the new one now
                p.Loading = false;
                Say("player " + p.Index + " (" + p.Name + ") loaded a level the host has left; sending the new one");
                if (!StartLoad(p, false, true, true)) WaitForSave(p);
                return;
            }
            p.Loading = false; p.Active = true; p.Save = null; p.Mismatch = 0; p.InStepAt = _now; p.BrokenSaves = 0;
            Say("player " + p.Index + " (" + p.Name + ") loaded and in step");
            _snap.ForceKey(p.Conn);
            SendHostState(p);
            JoinPauseEnd(p);
            if (_levelAway) Send(p.Conn, Wire.Life, new Dictionary<string, string> { { "k", "away" }, { "t", _awayWhy } });
            var h = PlayerJoined; if (h != null) h(p.Index, p.Name);
            BroadcastPlayers();
        }

        void JoinPauseBegin(Peer p)
        {
            if (!_o.PauseDuringJoin || p.PausedJoin) return;
            // pause unless a join pause already holds: a player who paused or resumed during an earlier join took that pause over
            // (PlayerPaused), so this join pauses again even while the earlier joiner still loads (S25-P2)
            p.PausedJoin = true;
            if (!_pausedByJoin) PauseForJoin();
            // the same player coming back within the grace: this join holds the pause now
            foreach (var old in _peers.Where(x => x != p && x.Dropped && x.PausedJoin && x.Key == p.Key).ToList()) { old.GraceUntil = -1; JoinPauseEnd(old); }
        }

        void PauseForJoin()
        {
            bool paused = false;
            try { paused = _bridge.ReadHostState().Paused; } catch (Exception) { }
            if (!paused) { _pausedByJoin = SetPauseInternal(true); _joinPauseSeen = false; }
        }

        /// <summary>S63-1: the host's own pause key, button or speed-up runs natively and is not a session action, so PlayerPaused never saw
        /// it: a host that resumed during a join and paused again had its game resumed by the end of the join. Once the join pause has
        /// shown in the host's state (a game may apply it a frame late), a running game means someone resumed it outside the session,
        /// and the pause is theirs from then on, as for a player's SetPause.</summary>
        void JoinPauseWatch()
        {
            if (!_pausedByJoin || _now < _nextJoinPausePoll) return;
            _nextJoinPausePoll = _now + 0.05;
            bool paused;
            try { var s = _bridge.ReadHostState(); if (s == null) return; paused = s.Paused; } catch (Exception) { return; }
            if (paused) { _joinPauseSeen = true; return; }
            if (!_joinPauseSeen) return;
            _pausedByJoin = false; JoinPauseTakeovers++;
            Say("the host resumed the game during a join: the join will not resume or pause it again");
        }

        void JoinPauseEnd(Peer p)
        {
            if (!p.PausedJoin) return;
            p.PausedJoin = false; p.GraceUntil = -1;
            if (_pausedByJoin && !_peers.Any(x => x.PausedJoin)) { _pausedByJoin = false; SetPauseInternal(false); }
        }

        /// <summary>A player paused or resumed while a join had the game paused: from now on the pause is theirs, and the end of the
        /// join leaves it as they set it (it used to resume a game a player had paused again meanwhile).</summary>
        void PlayerPaused(PlayerAction a)
        {
            if (a.Kind == ActionKind.SetPause && _pausedByJoin) { _pausedByJoin = false; Say("player " + a.Player + " set the pause during a join: the join will not resume the game"); }
        }

        bool SetPauseInternal(bool on)
        {
            var a = new PlayerAction { Player = 0, RequestId = ++_ridCounter, Kind = ActionKind.SetPause };
            a.Args["paused"] = on ? "1" : "0";
            a.Args["sys"] = "1";   // the session's own join pause: not "who did what"
            string why;
            bool ok = HostApplyAndBroadcast(a, out why);
            if (!ok) Say("could not " + (on ? "pause" : "resume") + " for the join: " + why);
            return ok;
        }

        // ------------------------------------------------------------ actions

        bool HostApplyAndBroadcast(PlayerAction a, out string why)
        {
            bool ok;
            var outer = _heldDuringApply; var held = new List<KeyValuePair<string, Dictionary<string, string>>>();
            _heldDuringApply = held;   // decisions the game makes inside this apply go out after the action (batch 28a)
            try { ok = _bridge.Apply(a, false, out why); }
            catch (Exception ex) { ok = false; why = "the game threw: " + ex.Message; }
            finally { _heldDuringApply = outer; }
            if (!ok) { if (why == null) why = "refused"; }
            else
            {
                var v = new Dictionary<string, string>();
                Wire.WriteAction(a, v);
                held.Insert(0, new KeyValuePair<string, Dictionary<string, string>>(Wire.ActDone, v));
            }
            foreach (var e in held) ToStreamOrdered(e.Key, e.Value);   // a refused or throwing apply still sends what the host's game decided; nested: stays behind the outer action
            return ok;
        }

        void ToStream(byte[] data)
        {
            // the host's level is away: kept until it is clear whether the level comes back (HostLevelReady(true) sends them after
            // "back") or a new one does (its snapshot covers them). Dropped, a same-level away left a gap in the stream, so a resync.
            // (Sweep 20 R5)
            if (_levelAway) { if (_awayStream.Count < MaxAwayStream) _awayStream.Add(data); else _awayStreamLost = true; return; }
            foreach (var p in _peers) if (!p.Dropped && (p.Loading || p.Active)) _t.Send(p.Conn, data);
        }

        void HostProcessLocal(PlayerAction a)
        {
            string why;
            if (!_bridge.InLevel) why = "not in a " + _o.Place;
            else if (HostApplyAndBroadcast(a, out why)) { RaiseApplied(0, _o.Name, a); PlayerPaused(a); return; }
            var h = ActionRefused; if (h != null) h(a, why);
        }

        void OnRequest(Peer p, Dictionary<string, string> v)
        {
            var a = Wire.ReadAction(v);
            if (a == null) { SendAnswer(p, v, "unknown action"); return; }
            a.Player = p.Index;
            a.Args.Remove("sys");   // only the host's own bookkeeping is kept out of "who did what": a client's action always shows
            if (!p.Active) { SendAnswer(p, v, "you are not in step with the host yet"); return; }
            if (p.ActTokens < 0) { p.ActTokens = ActionBurst; p.ActAt = _now; }
            p.ActTokens = Math.Min(ActionBurst, p.ActTokens + (_now - p.ActAt) * ActionRate); p.ActAt = _now;
            if (p.ActTokens < 1) { SendAnswer(p, v, "slow down: too many requests at once"); return; }
            p.ActTokens -= 1;
            if (_levelAway) { SendAnswer(p, v, "the host is changing level (" + _awayWhy + ")"); return; }
            string cached;
            if (p.Answers.TryGetValue(a.RequestId, out cached)) { SendAnswer(p, v, cached); return; }   // a retry: same answer, nothing applied twice
            string why;
            if (!_bridge.InLevel) why = "the host is not in a " + _o.Place;
            else if ((why = _perms.Check(p.Key, a, _o)) != null) Say("refused " + a.Kind + " from player " + p.Index + " (" + p.Name + "): " + why);
            else if (HostApplyAndBroadcast(a, out why)) { why = null; RaiseApplied(p.Index, p.Name, a); PlayerPaused(a); }
            if (why != null) { var hr = ClientActionRefused; if (hr != null) hr(a, p.Name, why); }
            p.Answers[a.RequestId] = why; p.AnswerOrder.Enqueue(a.RequestId);
            while (p.AnswerOrder.Count > AnswerCache) p.Answers.Remove(p.AnswerOrder.Dequeue());
            SendAnswer(p, v, why);
        }

        void SendAnswer(Peer p, Dictionary<string, string> ask, string why)
        {
            var ans = Hostask.MakeAnswer(ask, why);
            ans["rid"] = Wire.Get(ask, "rid");
            Send(p.Conn, Wire.ActAns, ans);
        }

        // ------------------------------------------------------------ timers

        /// <summary>Tests: whether the host still holds a join snapshot (it should only for the frame it was taken in).</summary>
        public bool HoldsSnapshot { get { return _snapBytes != null || _snapPacked != null; } }

        /// <summary>Host: a player's last cursor (x, y, z), or null.</summary>
        public float[] CursorOf(int index)
        {
            var p = _peers.FirstOrDefault(x => x.Index == index && !x.Dropped);
            return p == null ? null : new[] { p.CurX, p.CurY, p.CurZ };
        }

        /// <summary>A player who left stays in _peers (its name for the feed, its slot); one who joined after it under the same index makes it
        /// useless. Without this, players coming and going under new names grew the list (and their answer caches) without end (S21-F4).</summary>
        void PruneDropped()
        {
            if (_peers.Count <= _o.MaxPlayers * 2) return;
            var keep = new HashSet<Peer>();
            for (int i = _peers.Count - 1; i >= 0; i--) { var p = _peers[i]; if (!p.Dropped || p.PausedJoin || !keep.Any(k => k.Index == p.Index)) keep.Add(p); }
            _peers.RemoveAll(p => !keep.Contains(p));
            foreach (var k in _droppedAt.Keys.Where(k => !_slotOf.ContainsKey(k)).ToList()) _droppedAt.Remove(k);
        }

        void HostTick()
        {
            DoorTick();
            foreach (var p in _peers.Where(x => x.Dropped && x.PausedJoin && x.GraceUntil >= 0 && _now >= x.GraceUntil).ToList())
            {
                Say(p.Name + " did not come back in " + _o.JoinPauseGraceSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s: ending the join pause");
                JoinPauseEnd(p);
            }
            PruneDropped();
            // the shared snapshot is only for joiners of the same frame; a late-game save is tens of MB, not kept after
            if (_snapBytes != null && _snapAt != _now) { _snapBytes = null; _snapPacked = null; _snapPackTried = false; }
            for (int i = _closeAt.Count - 1; i >= 0; i--)
                if (_now >= _closeAt[i].Value) { try { _t.Disconnect(_closeAt[i].Key); } catch (Exception) { } _closeAt.RemoveAt(i); }

            var bl = _t as IPriorityBacklog;
            if (bl != null && _o.MaxBacklogBytes > 0)
                foreach (var p in _peers.Where(x => (x.Loading || x.Active) && !x.Dropped).ToList())
                    if (bl.PriorityBytesWaiting(p.Conn) > _o.MaxBacklogBytes) DropTold(p, "its link cannot keep up (" + bl.PriorityBytesWaiting(p.Conn) + " bytes waiting)", "The host dropped you: your connection could not keep up with the game.", true);

            if (_o.SilenceSeconds > 0)
                foreach (var p in _peers.Where(x => !x.Dropped).ToList())
                {
                    // only an active player in the host's level owes a heartbeat; a loading one has LoadTimeoutSeconds
                    // (also while the host is away: the client heartbeats on, so a player that died then is dropped before the new
                    // level's load holds everyone paused for it, Sweep 20 R3)
                    if (!p.Active) { p.LastHeard = _now; continue; }
                    if (_now - p.LastHeard > _o.SilenceSeconds)
                        DropPeer(p, "nothing heard from it for " + (int)(_now - p.LastHeard) + " s (the connection died)", true, true);
                }

            foreach (var p in _peers.Where(x => x.Loading && !x.Dropped).ToList())
            {
                PumpSave(p);
                if (!p.Drained)
                {
                    if (LoadDrained(p)) { p.Drained = true; p.LoadStart = _now; }
                    else if (p.Save != null)
                    {
                        var lanes = _t as ISendLanes;
                        long off = p.SaveAt - (lanes != null ? lanes.BulkBytesWaiting(p.Conn) : 0);
                        if (off > p.SentMark) { p.SentMark = off; p.LoadStart = _now; }
                    }
                }
                if (_now - p.LoadStart > _o.LoadTimeoutSeconds)
                    DropTold(p, p.Drained ? "did not finish loading in " + _o.LoadTimeoutSeconds + " s" : "the save transfer made no progress for " + _o.LoadTimeoutSeconds + " s",
                        p.Drained ? "The host dropped you: your game did not finish loading its save in " + (int)_o.LoadTimeoutSeconds + " s."
                                  : "The host dropped you: its save stopped arriving here for " + (int)_o.LoadTimeoutSeconds + " s.", true);
            }

            SaveWaitTick();
            ResyncRetryTick();
            // while away the host says so again every few seconds: a keepalive, so that a client can tell a host that died away
            // from one still loading (it waited forever, Sweep 20 R1)
            if (_levelAway && _now >= _nextAwaySay) { _nextAwaySay = _now + AwaySaySeconds; SendLife("away", _awayWhy); }
            if (_levelAway) return;   // nothing of the old level goes out while the host loads another
            JoinPauseWatch();
            if (!_peers.Any(p => p.Active) && !_peers.Any(p => p.Loading)) { if (_now >= _nextCur) _nextCur = _now + 1.0 / _o.CursorHz; return; }

            // host state: at HostStateHz, and at once (at most every 50 ms) when what clients must follow without delay changes (pause, speed,
            // the game frozen by a menu, level, epoch) or the game side asks (NotifyHostStateChanged). The balance, date and mirrored totals
            // change all the time in a busy hospital: they ride the periodic one (a send of every change was 15 messages a second a client).
            bool hsNow = _now >= _nextHs;
            if (!hsNow && _now - _lastHsSent >= 0.05)
            {
                if (_hsNow) hsNow = true;
                else if (_now >= _nextHsPoll) { _nextHsPoll = _now + 0.05; hsNow = CriticalKey(ReadState()) != _lastCrit; }
            }
            if (hsNow)
            {
                _nextHs = _now + 1.0 / _o.HostStateHz;
                SendHostStateToAll();
                _lastHsSent = _now;
            }
            if (_now >= _nextEnt) { _nextEnt = _now + 1.0 / _o.EntityHz; EntitiesTick(); }
            if (_now >= _nextCur) { _nextCur = _now + 1.0 / _o.CursorHz; BroadcastPlayers(false); }
            if (_now >= _nextDig) { _nextDig = _now + _o.DigestSeconds; DigestTick(); }
            MetaTick();
        }

        HostState ReadState()
        {
            var s = _bridge.ReadHostState() ?? new HostState();
            s.Epoch = _epoch; if (string.IsNullOrEmpty(s.LevelId)) s.LevelId = _bridge.LevelId ?? "";
            return s;
        }

        /// <summary>What a client must follow at once when it changes.</summary>
        static string CriticalKey(HostState s)
        {
            string frozen; if (s.Extra == null || !s.Extra.TryGetValue("frozen", out frozen)) frozen = "";
            return s.Epoch + "|" + s.LevelId + "|" + (s.Paused ? "1" : "0") + "|" + s.SpeedIndex + "|" + frozen;
        }

        void SendHostState(Peer p)
        {
            var st = ReadState(); _lastCrit = CriticalKey(st);
            var v = Wire.WriteState(st);
            v["n"] = Wire.S(++_hsCounter);
            v["sq"] = Wire.S(_seq);
            Send(p.Conn, Wire.HostStateTopic, v);
        }

        void SendHostStateToAll()
        {
            _hsNow = false;
            HostState st = null; byte[] data = null;
            foreach (var p in _peers)
            {
                if (!p.Active || p.Dropped || Congested(p)) continue;
                if (data == null)
                {
                    st = ReadState(); _lastCrit = CriticalKey(st);
                    var v = Wire.WriteState(st);
                    v["n"] = Wire.S(++_hsCounter);
                    v["sq"] = Wire.S(_seq);   // the stream number this state already includes: a client applies it only once it has applied that far
                    data = Wire.Encode(Wire.HostStateTopic, v);
                }
                _t.Send(p.Conn, data);
            }
        }

        void EntitiesTick()
        {
            var active = _peers.Where(p => p.Active && !p.Dropped).ToList();
            if (active.Count == 0 || !_bridge.InLevel) return;
            var list = _bridge.ReadEntities();
            var frame = new SnapFrame { Seq = _snap.NextSeq(), Area = _bridge.LevelId ?? "", HostTime = _now, GameHours = 0 };
            if (list != null)
            {
                var copy = new List<EntityState>(list.Count);
                for (int i = 0; i < list.Count; i++) copy.Add(list[i].Copy());
                if (!SortedById(copy)) copy = copy.OrderBy(e => e.NetId).ToList();   // the bridge lists staff first, then patients: usually in order already
                frame.Entities = copy;
            }
            byte[] keyBytes = null;
            Func<byte[]> key = () => keyBytes ?? (keyBytes = Protocol.Encode(Snapdelta.AsSnapshot(frame)));
            foreach (var p in active)
            {
                if (Congested(p)) continue;   // the link is behind: skip this frame
                bool isKey;
                _t.Send(p.Conn, _snap.For(p.Conn, frame, key, _now, out isKey));
            }
        }

        static bool SortedById(List<EntityState> l)
        {
            for (int i = 1; i < l.Count; i++) if (l[i].NetId < l[i - 1].NetId) return false;
            return true;
        }

        void DigestTick()
        {
            var active = _peers.Where(p => p.Active && !p.Dropped).ToList();
            if (active.Count == 0) return;
            var data = DigestMessage();
            foreach (var p in active) if (!Congested(p)) _t.Send(p.Conn, data);
        }

        byte[] DigestMessage()
        {
            var d = _bridge.Digest();
            var v = new Dictionary<string, string> { { "seq", Wire.S(_seq) } };
            if (d != null) foreach (var kv in d) v["k." + kv.Key] = kv.Value ?? "";
            return Wire.Encode(Wire.Dig, v);
        }

        /// <summary>Host: sends a scenario/test message to every active client (see <see cref="ScenarioMessage"/>).</summary>
        void HostScenario(Dictionary<string, string> v)
        {
            var data = Wire.Encode(Wire.Scn, v);
            foreach (var p in _peers) if (p.Active && !p.Dropped) _t.Send(p.Conn, data);
        }

        void OnDigestResult(Peer p, Dictionary<string, string> v)
        {
            if (!p.Active) return;
            string st = Wire.Get(v, "st");
            if (st == "ok") { p.Mismatch = 0; p.HeldUntil = -1; return; }
            if (st != "diff") return;   // "skip": not comparable right now
            if (p.Mismatch == 0 && p.HeldUntil < 0) p.FirstDiffAt = _now;
            p.Mismatch++;
            _mismatchKeys = v.Keys.Where(k => k.StartsWith("d.", StringComparison.Ordinal)).Select(k => k.Substring(2)).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var lines = v.Where(kv => kv.Key.StartsWith("d.", StringComparison.Ordinal)).Select(kv => kv.Key.Substring(2) + ": " + kv.Value).OrderBy(x => x, StringComparer.Ordinal).ToList();
            RaiseNotice("Out of sync with " + p.Name + " (" + p.Mismatch + "/" + _o.DesyncLimit + ")");
            if (p.Mismatch == 1) DigestDiffHook.Raise("host", _mismatchKeys);
            Say("desync with player " + p.Index + " (" + p.Name + ") #" + p.Mismatch + " at #" + Wire.Get(v, "seq") + ": " + Digestbuckets.Summary(lines) + " | " + string.Join("; ", lines.Take(6).ToArray()));
            if (p.Mismatch >= _o.DesyncLimit)
            {
                int n = p.Mismatch;
                p.Mismatch = 0;
                string keys = string.Join(",", _mismatchKeys.ToArray());
                if (p.HeldUntil >= 0)
                {
                    if (_now < p.HeldUntil && keys == p.ResyncKeys) return;   // still held: said so when the hold began
                }
                else
                {
                    bool repeat = keys == p.ResyncKeys && p.FirstDiffAt - p.InStepAt < _o.RepeatResyncWindow && p.InStepAt >= p.LastLoad;
                    p.Repeats = repeat ? p.Repeats + 1 : 0;
                    if (repeat)
                    {
                        double wait = Math.Min(_o.RepeatResyncMaxWait, _o.RepeatResyncWait * Math.Pow(2, p.Repeats - 1));
                        p.HeldUntil = p.LastLoad + wait;
                        if (_now < p.HeldUntil)
                        {
                            Say("player " + p.Index + " (" + p.Name + ") is out of step again " + (p.FirstDiffAt - p.InStepAt).ToString("0.0") + " s after its resync (" + keys
                                + "): resync " + p.Repeats + " in a row did not help; the next automatic one waits " + (p.HeldUntil - _now).ToString("0") + " s");
                            return;
                        }
                    }
                }
                p.HeldUntil = -1;
                p.ResyncKeys = keys;
                if (StartLoad(p, false))
                {
                    Say("resyncing player " + p.Index + " after " + n + " mismatches");
                    RaiseNotice("Resyncing " + p.Name);
                }
                else Say("player " + p.Index + " (" + p.Name + ") needs a resync after " + n + " mismatches; it waits (last load " + (_now - p.LastLoad).ToString("0.0") + " s ago)");
            }
        }

        // The player list goes out 10 times a second while a cursor moves, a load starts or ends, or someone joins or leaves, else once a second
        // (names, pings and the round trip echoes ride on it).
        string _playersSig = ""; double _playersSentAt = -100;
        const double IdlePlayersSeconds = 1.0;

        void BroadcastPlayers(bool force = true)
        {
            var peers = _peers.Where(p => !p.Dropped && (p.Active || p.Loading)).ToList();
            if (peers.Count == 0) return;
            var list = Players;
            var v = new Dictionary<string, string> { { "n", Wire.S(list.Count) } };
            if (_pausedByJoin) v["pj"] = "1";
            for (int i = 0; i < list.Count; i++)
            {
                var pl = list[i];
                v["i" + i] = Wire.S(pl.Index); v["n" + i] = pl.Name; v["x" + i] = Wire.S(pl.CursorX); v["y" + i] = Wire.S(pl.CursorY); v["z" + i] = Wire.S(pl.CursorZ);
                if (!string.IsNullOrEmpty(pl.Held)) v["hd" + i] = pl.Held;
                if (!string.IsNullOrEmpty(pl.Doing)) v["do" + i] = pl.Doing;
                if (pl.EditRoom > 0) v["er" + i] = Wire.S(pl.EditRoom);
                v["r" + i] = Wire.S(pl.PingMs); v["l" + i] = pl.Loading ? "1" : "0";
                if (pl.LoadPercent >= 0) v["lp" + i] = Wire.S(pl.LoadPercent);   // not in the signature below: once a second is enough
                v["pm" + i] = Wire.S(pl.Perms); v["st" + i] = Wire.S(pl.Status);
                // echo of the client's own timestamp and how long the host held it, so that client can measure its round trip
                var pe = _peers.FirstOrDefault(q => q.Index == pl.Index && !q.Dropped);
                if (pe != null && pe.EchoT >= 0) { v["e" + i] = Wire.S(pe.EchoT); v["h" + i] = Wire.S((long)((_now - pe.EchoAt) * 1000.0)); }
            }
            if (!force)
            {
                var sb = new System.Text.StringBuilder(_pausedByJoin ? "p" : "");
                for (int i = 0; i < list.Count; i++) sb.Append(v["i" + i]).Append('|').Append(v["n" + i]).Append('|').Append(v["x" + i]).Append('|').Append(v["y" + i]).Append('|').Append(v["z" + i]).Append('|').Append(Wire.Get(v, "hd" + i)).Append('|').Append(Wire.Get(v, "do" + i)).Append('|').Append(Wire.Get(v, "er" + i)).Append('|').Append(v["l" + i]).Append(';');
                string sig = sb.ToString();
                bool same = sig == _playersSig;
                _playersSig = sig;
                if (same && _now - _playersSentAt < IdlePlayersSeconds) return;
            }
            _playersSentAt = _now;
            var data = Wire.Encode(Wire.Players, v);
            foreach (var p in peers) if (!Congested(p)) _t.Send(p.Conn, data);
            ShowOthers(list, 0);
        }

        /// <summary>The room a player edits: the game side's edit locks when it keeps them (a client's own word is then not asked), else what the player said.</summary>
        long EditRoomOf(int player, long said)
        {
            if (_o.EditRoomOf == null) return said > 0 ? said : 0;
            try { return Math.Max(0, _o.EditRoomOf(player)); } catch (Exception) { return 0; }
        }

        void ShowOthers(IList<PlayerInfo> all, int me)
        {
            Guard(() => _bridge.ShowCursors(all.Where(x => x.Index != me).ToList()), "ShowCursors");
        }
    }
}
