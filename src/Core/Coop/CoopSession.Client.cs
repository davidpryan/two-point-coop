using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Core.Coop
{
    public sealed partial class CoopSession
    {
        /// <summary>Set by the game bridge just before it reports a failed snapshot load: why, in player words (e.g. a missing DLC).</summary>
        public static string LoadFailure;
        /// <summary>Set with LoadFailure when retrying can't help (a missing DLC, no career save here): the client stops instead of reconnecting.</summary>
        public static bool LoadFailurePermanent;
        /// <summary>Why this session's load failed for good (LoadFailure with LoadFailurePermanent), or null.</summary>
        public string PermanentLoadFailure { get; private set; }

        sealed class PendAct { public PlayerAction Action; public int Tries; public double SentAt; }

        int _hostConn = -1;
        byte[] _save; int _saveAt; bool _saveZ; long _saveRaw; long _loadGen, _loadNo;
        // _saveIn: the whole save arrived (SaveEnd), so only this copy's own game is loading it and the host owes nothing more;
        // _resyncAfterLoad: a resync asked while loading, sent once the load is done (Sweep 20 R4)
        bool _saveIn, _resyncAfterLoad;
        bool _joinFlag;
        int _rttMs = -1;   // measured from the host's echo in the player list
        List<PlayerInfo> _clientPlayers = new List<PlayerInfo>();
        SnapdeltaClient _snapC = new SnapdeltaClient();
        Hostask _ask = new Hostask();
        readonly Dictionary<string, PendAct> _pend = new Dictionary<string, PendAct>(StringComparer.Ordinal);
        double _nextCurC;

        void ClientInit() { State = ClientState.Connecting; }

        void ClientConnected(int conn)
        {
            if (State == ClientState.Closed) return;   // refused, removed or lost: a link the transport brings back does not revive this session
            _hostConn = conn;
            State = ClientState.Handshake;
            _lastHeardHost = _now;   // the silence limit runs from here: a host that never answers the hello is given up (Sweep 20 R2)
            SendHello(null);
        }

        /// <summary>The Hello; with the host's password challenge, a second one that answers it (SessionAuth).</summary>
        void SendHello(string challenge)
        {
            int conn = _hostConn;
            var cur = _bridge.InLevel ? _bridge.LevelId : "";
            string proof = challenge == null ? "" : ";" + SessionAuth.ProofKey + "=" + SessionAuth.Proof(_o.Password, challenge, !string.IsNullOrEmpty(_o.PlayerKey) ? _o.PlayerKey : _o.Name);
            var hello = new Message
            {
                Type = MsgType.Hello, ProtocolVersion = Protocol.Version, Text = _o.Name, GameVersion = _bridge.GameVersion ?? "",
                HasFingerprint = true, ModVersion = _o.ModVersion, Dlcs = Wire.CleanDlc(_bridge.InstalledDlc),
                PlayerKey = _o.PlayerKey ?? "", JoinFacts = JoinCheck.Encode(_o.Os, "-") + ";" + JoinCheck.RunKey + "=" + (_o.RunId ?? "").Replace(";", "").Replace("=", "")
                    + (_bridge.InstalledDlc == null ? ";" + JoinCheck.NoDlcKey + "=1" : "")
                    + (InstallId.Valid(_o.InstallId) ? ";" + JoinCheck.InstallKey + "=" + _o.InstallId : "")
                    + (_o.PackSave && Squeeze.Works() ? ";" + Squeeze.FactKey + "=1" : "") + proof, Area = cur ?? "",
            };
            Send(conn, hello);
        }

        void ClientDisconnected(int conn)
        {
            CloseClient("the connection to the host was lost");
        }

        /// <summary>The session is over (link lost, host left, load failed): pending requests are reported, then Closed is raised once.</summary>
        void CloseClient(string why)
        {
            if (State == ClientState.Closed) return;
            State = ClientState.Closed;
            EndPending(why);
            Raise(Closed, why);
        }

        /// <summary>The session ended with requests still on their way: each is reported, so nothing keeps showing them as waiting.</summary>
        void EndPending(string why)
        {
            var pending = _pend.Values.ToList();
            _pend.Clear();
            var h = ActionRefused;
            if (h != null) foreach (var pa in pending) h(pa.Action, why + "; the request may or may not have been applied");
        }

        void ClientBye()
        {
            if (_hostConn >= 0 && State != ClientState.Closed) Send(_hostConn, new Message { Type = MsgType.Bye, Text = "left" });
        }

        double _lastHeardHost;
        /// <summary>While the host said it is busy (saving: an autosave, a save for a join), silence is waited out this long.</summary>
        public const double BusySilenceSeconds = 300;

        void ClientMessage(Message m)
        {
            // removed or refused earlier in this same update: the rest of the save may be right behind it and must not start a level load
            if (State == ClientState.Closed) return;
            _lastHeardHost = _now;
            switch (m.Type)
            {
                case MsgType.Welcome: LocalIndex = m.PlayerId; break;
                case MsgType.Challenge:
                    if (State != ClientState.Handshake) break;
                    if (string.IsNullOrEmpty(_o.Password))
                    {
                        const string need = "The host's game has a password: type it in the co-op window, then join again.";
                        RejectReason = need; State = ClientState.Closed; Say("rejected: " + need); Raise(Rejected, need);
                        try { _t.Disconnect(_hostConn); } catch (Exception) { }
                        break;
                    }
                    SendHello(PlayerNames.Clean(m.Text, 64));
                    break;
                case MsgType.Reject:
                    // a refusal for now (the host is loading or saving its level): closed like a lost link, so the runner tries again
                    if (m.Retry) { Say("refused for now: " + m.Text); CloseClient(m.Text); break; }
                    // (also a player the host removes while playing, whose requests on their way end here: SessionStressTest)
                    if (State == ClientState.Closed) break;
                    RejectReason = m.Text; State = ClientState.Closed; Say("rejected: " + m.Text); EndPending(m.Text); Raise(Rejected, m.Text); break;
                case MsgType.Bye: HostSaidBye = true; CloseClient(string.IsNullOrEmpty(m.Text) ? "the host left" : m.Text); break;
                case MsgType.SaveBegin:
                    if (m.Size < 0 || m.Size > Protocol.MaxSaveBytes) { Say("host announced a save of " + m.Size + " bytes: refused"); return; }
                    _save = new byte[m.Size]; _saveAt = 0;
                    Raise2(LoadProgress, 0, m.Size);   // 0%: the save is on its way
                    break;
                case MsgType.SaveChunk:
                    if (_save == null) return;
                    if (_saveAt + m.PieceLength > _save.Length) { Say("save chunk past the announced size: dropped"); _save = null; return; }
                    Buffer.BlockCopy(m.Bytes, m.BytesCount >= 0 ? m.BytesOffset : 0, _save, _saveAt, m.PieceLength);
                    _saveAt += m.PieceLength;
                    Raise2(LoadProgress, _saveAt, _save.Length);
                    break;
                case MsgType.SaveEnd: ClientLoad(); break;
                case MsgType.Snapshot: OnEntityKey(m); break;
                case MsgType.SnapDelta: OnEntityDelta(m); break;
                case MsgType.Game: ClientGame(m); break;
            }
        }

        static void Raise2(Action<long, long> h, long a, long b) { if (h != null) h(a, b); }

        void ClientGame(Message m)
        {
            var v = m.Values;
            switch (m.Text)
            {
                case Wire.JoinInfo: OnJoinInfo(v); break;
                case Wire.ActAns: OnAnswer(v); break;
                case Wire.ActDone: case Wire.Decision: ClientOrdered(m.Text, v); break;
                case Wire.Life: OnLife(v); break;
                case Wire.Meta: OnMeta(v); break;
                case Wire.HostStateTopic: OnHostState(v); break;
                case Wire.Dig: OnDig(v); break;
                case Wire.Scn: Raise(ScenarioMessage, 0, v); break;
                case Wire.Players: OnPlayers(v); break;
                case Wire.Chat: ClientOnChat(v); break;
                case Wire.Ping: ClientOnPing(v); break;
                case Wire.Report: ClientOnReport(v); break;
            }
        }

        // host state: the newest one seen (by its counter "n") and, when it is ahead of the ordered stream, held until the stream catches up
        long _hsN = -1, _hsEpoch = -1; HostState _hsHeld; long _hsHeldSq;

        void OnHostState(Dictionary<string, string> v)
        {
            if (State != ClientState.Active || !_bridge.InLevel || _hostAway) return;
            var s = Wire.ReadState(v);
            if (s.Epoch < _epoch) return;
            long n = Wire.GetLong(v, "n", -1), sq = Wire.GetLong(v, "sq", -1);
            // an older state that arrives after a newer one would put money, loans, day back until the next change
            if (n >= 0 && s.Epoch == _hsEpoch && n <= _hsN) return;
            if (n >= 0) { _hsN = n; _hsEpoch = s.Epoch; }
            _epoch = s.Epoch;
            // a state that already includes confirmed actions this copy has not replayed yet (they are late or buffered behind a gap):
            // applying it now and replaying them afterwards would count them twice, or replay them against numbers they already changed
            if (sq > _applied) { _hsHeld = s; _hsHeldSq = sq; return; }
            // and one from before confirmed actions this copy has already replayed (it was held back behind them on the way): applying it
            // would undo them (a loan taken at #373 gone again, then the repay at #375 fails with "no loan"); the next state includes them
            if (sq >= 0 && sq < _applied) return;
            _hsHeld = null;
            _bridge.ApplyHostState(s);
        }

        void ApplyHeldHostState()
        {
            if (_hsHeld == null || _applied < _hsHeldSq) return;
            var s = _hsHeld; _hsHeld = null;
            if (s.Epoch >= _epoch && State == ClientState.Active && _bridge.InLevel && !_hostAway) _bridge.ApplyHostState(s);
        }

        void OnJoinInfo(Dictionary<string, string> v)
        {
            _hsHeld = null;
            _epoch = Wire.GetLong(v, "ep", _epoch);
            LocalIndex = (int)Wire.GetLong(v, "you", LocalIndex);
            long seq = Wire.GetLong(v, "seq");
            _joinFlag = Wire.Get(v, "join") == "1";
            _loadNo = Wire.GetLong(v, "ld");
            _applied = seq;
            bool newLevel = Wire.Get(v, "lvl") == "1";
            _hostAway = false; _hostBusy = false;
            foreach (long k in _buffer.Keys.Where(k => k <= seq).ToList()) _buffer.Remove(k);
            _gapSince = -1;
            _loadGen++;
            State = ClientState.Loading;
            _saveIn = false; _resyncAfterLoad = false;   // this save is the fresh state a resync would have asked for
            foreach (var d in _ask.NewEpoch()) { PendAct pa; if (_pend.TryGetValue(d.Key, out pa)) { var h = ActionRefused; if (h != null) h(pa.Action, "the game was reloaded; ask again"); } }
            _pend.Clear();
            _snapC.Clear();
            _save = null; _saveAt = 0;
            _saveZ = Wire.Get(v, "z") == "1"; _saveRaw = Wire.GetLong(v, "raw");
            if (newLevel) { _slow.NewLevel(); _slowSaid.Clear(); RaiseNotice("The host is in a new " + _o.Place + ": loading it..."); RaiseLife("reload", ""); }
            else if (!_joinFlag) RaiseNotice("Resyncing with the host...");
            Say("join info: epoch " + _epoch + ", stream from #" + seq + ", you are player " + LocalIndex);
        }

        /// <summary>Client: ask the host for a fresh snapshot (the game side found a difference it cannot repair). The host rate-limits it.</summary>
        public void RequestResync(string reason)
        {
            if (_hostConn < 0 || State == ClientState.Closed) return;
            // asked while the save loads (the bridge binding its entities before it reports done): the host reads a Resync from a
            // loading client as "your save was broken", so it sent the save again at once and never deflated one for it again
            // (Sweep 20 R4). It goes once this copy is in step, where the host's usual resync limits apply.
            if (State == ClientState.Loading) { Say("resync wanted while loading (" + reason + "): asking once the load is done"); _resyncAfterLoad = true; return; }
            Say("asking for a resync: " + reason);
            Send(_hostConn, new Message { Type = MsgType.Resync });
        }

        void ClientLoad()
        {
            if (_save == null || _saveAt != _save.Length) { Say("save incomplete (" + _saveAt + "/" + (_save == null ? 0 : _save.Length) + "): asking again"); Send(_hostConn, new Message { Type = MsgType.Resync }); return; }
            byte[] bytes = _save; _save = null;
            if (_saveZ)
            {
                try { bytes = Squeeze.Unpack(bytes, _saveRaw > Protocol.MaxSaveBytes ? -1 : _saveRaw); }
                catch (Exception ex) { Say("the deflated save did not unpack (" + ex.Message + "): asking again"); Send(_hostConn, new Message { Type = MsgType.Resync }); return; }
            }
            _saveIn = true;
            long gen = _loadGen;
            bool answered = false;
            var done = LoadDone(gen);
            try { _bridge.LoadSnapshot(bytes, ok => { answered = true; done(ok); }); }
            catch (Exception ex)
            {
                if (answered) throw;   // the load was answered; what threw after it is not a load failure
                // the game threw on the save (a broken one from a buggy host): it would wait in Loading until the host's load limit
                // dropped it; ends as a failed load does (S21-F5)
                Say("loading the host's save threw: " + ex.GetType().Name + ": " + ex.Message);
                if (gen != _loadGen || State == ClientState.Closed) return;
                Send(_hostConn, new Message { Type = MsgType.Bye, Text = "load failed" });
                CloseClient("could not load the host's save: the game threw " + ex.GetType().Name);
            }
        }

        Action<bool> LoadDone(long gen)
        {
            return ok =>
            {
                if (_disposed || gen != _loadGen) return;
                // the link died (or the host refused us) while the game was loading: the session is over, it must not come back to life
                if (State == ClientState.Closed) { Say("the host's save finished loading after the session closed: ignored"); return; }
                if (!ok)
                {
                    string detail = LoadFailure; bool permanent = LoadFailurePermanent; LoadFailure = null; LoadFailurePermanent = false;
                    if (permanent && !string.IsNullOrEmpty(detail)) PermanentLoadFailure = detail;
                    string why = "could not load the host's save" + (string.IsNullOrEmpty(detail) ? "" : ": " + detail);
                    Say(why);
                    Send(_hostConn, new Message { Type = MsgType.Bye, Text = "load failed" });
                    CloseClient(why); return;
                }
                State = ClientState.Active; _slow.Loaded(_now, _o.SlowKeySeconds);   // a fresh load: slow-key differences start over (SlowKeys.cs)
                Send(_hostConn, Wire.Ready, new Dictionary<string, string> { { "ld", Wire.S(_loadNo) } });
                Say("loaded the host's save; in step from #" + _applied);
                DrainOrdered();
                if (_joinFlag) { _joinFlag = false; var j = Joined; if (j != null) j(); }
                if (_resyncAfterLoad && State == ClientState.Active) { _resyncAfterLoad = false; Say("sending the resync asked for during the load"); Send(_hostConn, new Message { Type = MsgType.Resync }); }
            };
        }

        // ---- actions

        /// <summary>How the refusal of a request starts that the host never answered.</summary>
        public const string NoAnswer = "the host did not answer";

        /// <summary>Client: how many requests the host has not answered yet.</summary>
        public int WaitingRequests { get { return _pend.Count; } }

        /// <summary>Client: adds the requests the host has not answered yet (for showing them; RequestMarks). The actions are not to be changed.</summary>
        public void CopyWaiting(List<WaitingRequest> into) { foreach (var pa in _pend.Values) into.Add(new WaitingRequest { Action = pa.Action, SentAt = pa.SentAt }); }

        void ClientSubmit(PlayerAction a)
        {
            if (a.RequestId == 0) a.RequestId = ++_ridCounter;   // before any refusal: the markers tell requests apart by it
            if (State != ClientState.Active) { var h = ActionRefused; if (h != null) h(a, "not in step with the host"); return; }
            if (_hostAway) { var h2 = ActionRefused; if (h2 != null) h2(a, "the host is changing level (" + _hostAwayWhy + ")"); return; }
            a.Player = LocalIndex;
            var pa = new PendAct { Action = a, Tries = 1, SentAt = _now };
            if (!SendAsk(pa)) { var h = ActionRefused; if (h != null) h(a, "that request is already waiting"); }
        }

        bool SendAsk(PendAct pa)
        {
            var v = new Dictionary<string, string>();
            Wire.WriteAction(pa.Action, v);
            string key = "a" + pa.Action.RequestId;
            var ask = _ask.Ask(key, pa.Action.Kind.ToString(), _now, _o.ActionSeconds, v);
            if (ask == null) return false;
            _pend[key] = pa;
            Send(_hostConn, Wire.ActReq, ask);
            return true;
        }

        /// <summary>The confirmed action of mine came before (or without) the host's answer: it was taken, so the request is done.</summary>
        void NoteMineConfirmed(long rid)
        {
            string key = "a" + rid;
            var p = _ask.Get(key);
            if (p == null) return;
            _ask.OnAnswer(new Dictionary<string, string> { { Hostask.KeyField, key }, { Hostask.ReqField, p.Req }, { Hostask.EpochField, p.Epoch.ToString(System.Globalization.CultureInfo.InvariantCulture) }, { Hostask.OkField, "1" } });
            PendAct mine; _pend.TryGetValue(key, out mine);
            _pend.Remove(key);
            if (mine != null) { var h = ActionAccepted; if (h != null) h(mine.Action); }
        }

        void OnAnswer(Dictionary<string, string> v)
        {
            string key = Wire.Get(v, Hostask.KeyField);
            PendAct pa; _pend.TryGetValue(key, out pa);
            var o = _ask.OnAnswer(v);
            if (o.Verdict == Hostask.Verdict.Ignored) return;
            _pend.Remove(key);
            if (o.Verdict == Hostask.Verdict.Taken && pa != null) { var ha = ActionAccepted; if (ha != null) ha(pa.Action); }
            if (o.Verdict == Hostask.Verdict.Refused && pa != null) { var h = ActionRefused; if (h != null) h(pa.Action, o.Why); }
        }

        const double IdleCursorSeconds = 1.0;
        string _curSig = ""; double _curSentAt = -100;

        void ClientTick()
        {
            if (State == ClientState.Closed || State == ClientState.Connecting) return;
            foreach (var p in _ask.Expire(_now))
            {
                PendAct pa;
                if (!_pend.TryGetValue(p.Key, out pa)) continue;
                _pend.Remove(p.Key);
                if (pa.Tries < 2 && State == ClientState.Active) { pa.Tries++; Say("no answer for " + p.What + "; asking again"); SendAsk(pa); }
                else { var h = ActionRefused; if (h != null) h(pa.Action, NoAnswer + "; nothing changed here"); }
            }
            // The host owes this copy messages in the handshake (it answers a hello at once), while the save comes (chunks, and the
            // player list every second) and in step. Only after SaveEnd, while this copy's own game loads the save, is a long quiet
            // fine. A wait that reset the timer in the handshake and the transfer never gave up on a host that died (Sweep 20 R2).
            bool owed = State == ClientState.Active || State == ClientState.Handshake || (State == ClientState.Loading && !_saveIn);
            if (!owed) { _lastHeardHost = _now; return; }
            // the host away from its level (loading another, the menu) or saving may hold its game for minutes, but it says "away"
            // again every few seconds: a long limit instead of none, which waited forever for a host that died away (Sweep 20 R1)
            double silence = (_hostBusy || _hostAway) ? Math.Max(_o.SilenceSeconds, BusySilenceSeconds) : _o.SilenceSeconds;
            if (_o.SilenceSeconds > 0 && _now - _lastHeardHost > silence)
            {
                Say("nothing heard from the host for " + (int)(_now - _lastHeardHost) + " s; the connection is taken as lost");
                try { if (_hostConn >= 0) _t.Disconnect(_hostConn); } catch (Exception) { }
                CloseClient("the connection to the host was lost (nothing heard for " + (int)(_now - _lastHeardHost) + " s)");
                return;
            }
            if (State != ClientState.Active) return;
            if (_now >= _nextCurC)
            {
                _nextCurC = _now + 1.0 / _o.CursorHz;
                var cv = ReadCursorValues(LocalCursorSafe());
                // an idle cursor is a heartbeat once a second (the host's round trip echo rides on it), a moving one 10 times a second.
                // While the host is away only the heartbeat goes: the host drops a player that died meanwhile before it sends the new
                // level (that player held everyone paused for the load limit, Sweep 20 R3)
                string sig = Wire.Get(cv, "x") + "|" + Wire.Get(cv, "y") + "|" + Wire.Get(cv, "z") + "|" + Wire.Get(cv, "hd") + "|" + Wire.Get(cv, "do") + "|" + Wire.Get(cv, "er");
                if ((sig != _curSig && !_hostAway) || _now - _curSentAt >= IdleCursorSeconds)
                {
                    _curSig = sig; _curSentAt = _now;
                    cv["t"] = Wire.S((long)(_now * 1000.0)); cv["r"] = Wire.S(_rttMs);
                    Send(_hostConn, Wire.Cursor, cv);
                }
            }
            if (_hostAway) _gapSince = -1;
            if (_gapSince >= 0 && _now - _gapSince > _o.GapSeconds)
            {
                Say("the host's stream has a gap at #" + (_applied + 1) + "; asking for a fresh snapshot");
                _gapSince = _now;
                Send(_hostConn, new Message { Type = MsgType.Resync });
            }
            DrainOrdered();
        }

        // ---- digest, players, entities

        /// <summary>Client: result of the last digest compare with the host ("ok", "diff" or "skip"); "" before the first.</summary>
        public string LastDigestStatus = "";
        public long LastDigestSeq = -1;

        /// <summary>Client: asks the host for a digest of its state now. The answer is compared as soon as this copy has applied exactly the stream number the host reports (LastDigestStatus/LastDigestSeq).</summary>
        public void RequestDigest() { if (_hostConn >= 0 && State == ClientState.Active) Send(_hostConn, Wire.DigReq, new Dictionary<string, string>()); }

        /// <summary>Client: true when every stream message the host sent so far is applied (nothing buffered).</summary>
        public bool InStep { get { return State == ClientState.Active && _buffer.Count == 0; } }

        readonly SlowKeys _slow = new SlowKeys();
        readonly HashSet<string> _slowSaid = new HashSet<string>(StringComparer.Ordinal);

        void OnDig(Dictionary<string, string> v)
        {
            if (State != ClientState.Active || !_bridge.InLevel || _hostAway) return;
            long seq = Wire.GetLong(v, "seq");
            _slow.Digest(_now);
            var res = new Dictionary<string, string> { { "seq", Wire.S(seq) } };
            if (seq != _applied || _buffer.Count > 0) res["st"] = "skip";
            else
            {
                var host = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kv in v) if (kv.Key.StartsWith("k.", StringComparison.Ordinal)) host[kv.Key.Substring(2)] = kv.Value;
                var mine = _bridge.Digest();
                var diffs = new List<string>();
                foreach (var kv in host)
                {
                    string x;
                    bool same = mine != null && mine.TryGetValue(kv.Key, out x) && x == kv.Value;
                    if (SlowKeys.IsSlow(kv.Key))
                    {
                        // state each copy changes on its own clock: a difference counts only once it has lasted (SlowKeys.cs)
                        if (same) { _slow.Matched(kv.Key); continue; }
                        string here = null; if (mine != null) mine.TryGetValue(kv.Key, out here);
                        if (!_slow.Counts(kv.Key, kv.Value, here, _now, _o.SlowKeySeconds))
                        {
                            if (_slow.Muted(kv.Key) && _slowSaid.Add(kv.Key)) Say(kv.Key + " still differs after a resync (host=" + kv.Value + "): not resyncing for it again this session");
                            continue;
                        }
                    }
                    if (mine == null || !mine.TryGetValue(kv.Key, out x)) diffs.Add(kv.Key + "|host=" + kv.Value + " here=(missing)");
                    else if (x != kv.Value) diffs.Add(kv.Key + "|host=" + kv.Value + " here=" + x);
                }
                if (mine != null) foreach (var kv in mine) if (!host.ContainsKey(kv.Key) && !SlowKeys.IsSlow(kv.Key)) diffs.Add(kv.Key + "|host=(missing) here=" + kv.Value);
                res["st"] = diffs.Count == 0 ? "ok" : "diff";
                if (diffs.Count > 0) { _mismatchKeys = diffs.Select(d => d.Substring(0, d.IndexOf('|'))).ToList(); DigestDiffHook.Raise("client", _mismatchKeys); }
                foreach (string d in diffs) { int bar = d.IndexOf('|'); res["d." + d.Substring(0, bar)] = d.Substring(bar + 1); }
            }
            LastDigestStatus = res["st"]; LastDigestSeq = seq;
            Send(_hostConn, Wire.DigRes, res);
        }

        void OnPlayers(Dictionary<string, string> v)
        {
            int n = (int)Wire.GetLong(v, "n");
            var list = new List<PlayerInfo>();
            for (int i = 0; i < n && i < 16; i++)
                list.Add(new PlayerInfo { Index = (int)Wire.GetLong(v, "i" + i), Name = Wire.Get(v, "n" + i), CursorX = Wire.GetFloat(v, "x" + i), CursorY = Wire.GetFloat(v, "y" + i), CursorZ = Wire.GetFloat(v, "z" + i), Held = HeldText.Clean(Wire.Get(v, "hd" + i)), Doing = PresenceText.Clean(Wire.Get(v, "do" + i)), EditRoom = Wire.GetRoom(v, "er" + i), PingMs = (int)Wire.GetLong(v, "r" + i, -1), Loading = Wire.Get(v, "l" + i) == "1", LoadPercent = Wire.Get(v, "l" + i) == "1" ? LoadingText.Percent(Wire.GetLong(v, "lp" + i, -1)) : -1, Perms = (int)Wire.GetLong(v, "pm" + i, (int)PermCategory.All), Status = (int)Wire.GetLong(v, "st" + i) });
            for (int i = 0; i < list.Count; i++)
                if (list[i].Index == LocalIndex && v.ContainsKey("e" + i))
                {
                    long rtt = (long)(_now * 1000.0) - Wire.GetLong(v, "e" + i) - Wire.GetLong(v, "h" + i);
                    if (rtt >= 0 && rtt < 60000) _rttMs = (int)rtt;
                }
            _clientPlayers = list; _waitForLoader = Wire.Get(v, "pj") == "1";
            if (State == ClientState.Active) ShowOthers(list, LocalIndex);
        }

        void AckEntities(int seq) { Send(_hostConn, Snapdelta.AckTopic, new Dictionary<string, string> { { "seq", Wire.S(seq) } }); }

        void OnEntityKey(Message m)
        {
            if (State != ClientState.Active || !_bridge.InLevel || _hostAway) return;
            if (!_snapC.OnKey(m)) return;
            _bridge.ApplyEntities(m.Entities);
            AckEntities(m.Seq);
        }

        void OnEntityDelta(Message m)
        {
            if (State != ClientState.Active || !_bridge.InLevel || _hostAway) return;
            bool askKey;
            var f = _snapC.OnDelta(m, out askKey);
            if (askKey) { Send(_hostConn, Snapdelta.KeyTopic, new Dictionary<string, string>()); return; }
            if (f == null) return;
            _bridge.ApplyEntities(f.Entities);
            AckEntities(f.Seq);
        }
    }
}
