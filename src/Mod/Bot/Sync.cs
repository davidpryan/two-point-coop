using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CoopRole = TwoPointCoop.Core.Coop.Role;
using CoopSession = TwoPointCoop.Core.Coop.CoopSession;
using Wire = TwoPointCoop.Core.Coop.Wire;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Scenario-level messages between the two copies over the co-op session (CoopSession.SendScenario): sync barriers
    /// ("barrier &lt;name&gt;") and on-demand digest compares ("expect-same-digest"). Attached by CoopRunner when the session is created,
    /// so a message that arrives before the step runs is not lost.</summary>
    public static class Sync
    {
        static CoopSession _session;
        static readonly Dictionary<string, HashSet<int>> _peerArrived = new Dictionary<string, HashSet<int>>();   // barrier -> player indexes seen there
        static readonly HashSet<string> _mine = new HashSet<string>();                                            // barriers this copy has reached
        static readonly HashSet<string> _released = new HashSet<string>();
        static readonly Dictionary<string, HashSet<int>> _goAcked = new Dictionary<string, HashSet<int>>();   // host: clients that confirmed a release
        static string _lastReleased;   // host: the latest barrier it released                                        // host: barriers every active client reached; client: barriers the host released
        public static long ReplyId = -1, ReplySeq = -1;
        public static Dictionary<string, string> ReplyValues = new Dictionary<string, string>();
        static long _nextId;
        public static int Notices; public static string NoticeText = "";

        /// <summary>expect-no-resync [allow=N]: this copy saw no desync/resync notice since the session started, the host did no resync
        /// (CoopSession.Resyncs) and no replay failed (ReplayFailures). Run it on both copies.
        /// Counts from the last mark-resyncs of this session when there is one (sweep 28, S28-T1).</summary>
        public static StepResult NoResync(StepCtx c)
        {
            if (Settings.Role == Role.Solo) return StepResult.Skip("role=solo");
            var s = _session;
            if (s == null) return StepResult.Fail("no co-op session");
            int allow = (int)c.Line.OptNum("allow", 0);
            bool marked = ReferenceEquals(_markSession, s);
            int notices = Notices - (marked ? _markNotices : 0), resyncs = s.Resyncs - (marked ? _markResyncs : 0), fails = s.ReplayFailures - (marked ? _markFails : 0);
            string m = "notices=" + notices + " resyncs=" + resyncs + " replayFailures=" + fails + " state=" + s.State + (marked ? " (since mark-resyncs)" : "");
            string text = marked && NoticeText.Length >= _markText ? NoticeText.Substring(_markText) : NoticeText;
            if (notices + resyncs > allow || fails > allow) return StepResult.Fail(m + (text.Trim(' ', '|').Length > 0 ? " [" + text.Trim(' ', '|') + "]" : ""));
            return StepResult.Pass(m);
        }

        static CoopSession _markSession;
        static int _markNotices, _markResyncs, _markFails, _markText;

        /// <summary>mark-resyncs: later expect-no-resync steps in this session count notices, resyncs and replay failures from here
        /// (a scenario body included after one that resyncs on purpose, e.g. coop-ux after coop-joinedge in coop-suite).</summary>
        public static StepResult MarkResyncs(StepCtx c)
        {
            if (Settings.Role == Role.Solo) return StepResult.Skip("role=solo");
            var s = _session;
            if (s == null) return StepResult.Fail("no co-op session");
            _markSession = s; _markNotices = Notices; _markResyncs = s.Resyncs; _markFails = s.ReplayFailures; _markText = NoticeText.Length;
            return StepResult.Pass("marked at notices=" + Notices + " resyncs=" + s.Resyncs + " replayFailures=" + s.ReplayFailures);
        }

        /// <summary>wait-resync (host): passes once the host has resynced a client since this step began (the session's resync count
        /// went up). Pair with timeout=.</summary>
        public static StepResult WaitResync(StepCtx c)
        {
            if (Settings.Role == Role.Solo) return StepResult.Skip("role=solo");
            var s = _session;
            if (s == null) return StepResult.Fail("no co-op session");
            if (!c.State.ContainsKey("r0")) c.State["r0"] = s.Resyncs;
            int r0 = c.Get<int>("r0");
            if (s.Resyncs > r0) return StepResult.Pass("resyncs " + r0 + " -> " + s.Resyncs);
            c.Note = "waiting for a resync (resyncs=" + s.Resyncs + ")";
            return StepResult.Pending;
        }

        public static void Attach(CoopSession s)
        {
            _session = s;
            Notices = 0; NoticeText = "";
            s.ScenarioMessage += OnMessage;
            // "Out of sync with ..." / "Resyncing ..." / "The host is in a new hospital": what expect-no-resync counts
            s.Notice += m => { Notices++; NoticeText += (NoticeText.Length > 0 ? " | " : "") + m; };   // the Warn toast logs the same text: one entry per event
            s.Rejected += r => MessageLog.Add("rejected", r);
            s.Closed += r => MessageLog.Add("closed", r);
        }

        static void OnMessage(int from, Dictionary<string, string> v)
        {
            string kind = Wire.Get(v, "k");
            switch (kind)
            {
                case "barrier":
                {
                    // client -> host only (the host does not relay): who has arrived. The host releases a barrier once every active client
                    // is there ("go", sent to all), so a client never passes before the others.
                    string name = Wire.Get(v, "name");
                    HashSet<int> set;
                    if (!_peerArrived.TryGetValue(name, out set)) _peerArrived[name] = set = new HashSet<int>();
                    set.Add(from);
                    if (_session != null && _session.Role == CoopRole.Host && _released.Contains(name)) SendGo(name);   // a late or repeated arrival: release again
                    break;
                }
                case "go":
                {
                    string name = Wire.Get(v, "name");
                    _released.Add(name);
                    // confirm it, so a host about to quit knows the release reached this client (slow links: the host quit right after
                    // releasing the last barrier and the client failed it with "The host ended the co-op session")
                    if (_session != null) _session.SendScenario(new Dictionary<string, string> { { "k", "gone" }, { "name", name } });
                    break;
                }
                case "gone":
                {
                    string name = Wire.Get(v, "name");
                    HashSet<int> set;
                    if (!_goAcked.TryGetValue(name, out set)) _goAcked[name] = set = new HashSet<int>();
                    set.Add(from);
                    break;
                }
                case "digreq":
                    if (_session != null && _session.Role == CoopRole.Host) AnswerDigest(from, v);
                    break;
                case "digres":
                    if (_session != null && Wire.Get(v, "to").Length > 0 && Wire.GetLong(v, "to") != _session.LocalIndex) break;   // another client's answer (the host broadcasts scenario messages)
                    ReplyId = Wire.GetLong(v, "id"); ReplySeq = Wire.GetLong(v, "seq");
                    ReplyValues = v.Where(kv => kv.Key.StartsWith("v.", StringComparison.Ordinal)).ToDictionary(kv => kv.Key.Substring(2), kv => kv.Value);
                    break;
            }
        }

        // ---- barrier

        static bool SendBarrier(string name)
        {
            var s = _session;
            return s != null && s.SendScenario(new Dictionary<string, string> { { "k", "barrier" }, { "name", name } });
        }

        static bool SendGo(string name)
        {
            var s = _session;
            return s != null && s.SendScenario(new Dictionary<string, string> { { "k", "go" }, { "name", name } });
        }

        /// <summary>Barrier step poll. Client: announces itself to the host (repeated once a second) and passes when the host released the
        /// barrier. Host: passes when every currently active client has announced itself (so it waits for all N-1 clients), then releases
        /// all of them. Timeout names who is missing.</summary>
        public static StepResult Barrier(StepCtx c)
        {
            if (Settings.Role == Role.Solo) return StepResult.Skip("role=solo");
            string fatal = Net.CoopRunner.FatalError;
            if (fatal != null) return StepResult.Fail("co-op session stopped: " + fatal);
            var s = _session;
            if (s == null) return StepResult.Pending;
            string name = c.Line.Arg(0);
            if (name.Length == 0) return StepResult.Fail("usage: barrier <name> [timeout=<s>]");
            string took = c.Elapsed.ToString("0.0", CultureInfo.InvariantCulture);
            if (Settings.Role == Role.Client)
            {
                if (c.First || c.Elapsed - c.Get<float>("sent", -10f) >= 1f) { c.State["sent"] = c.Elapsed; SendBarrier(name); }
                c.Note = "barrier '" + name + "': waiting for the host to release it; " + Net.CoopRunner.Phase;
                return _released.Contains(name) ? StepResult.Pass("barrier '" + name + "' released by the host after " + took + " s") : StepResult.Pending;
            }
            HashSet<int> set;
            _peerArrived.TryGetValue(name, out set);
            var active = s.ActivePlayers;
            var missing = active.Where(i => set == null || !set.Contains(i)).ToList();
            c.Note = "barrier '" + name + "': " + (active.Count - missing.Count) + "/" + active.Count + " client(s) there" + (missing.Count > 0 ? ", missing player " + string.Join(",", missing.Select(i => i.ToString()).ToArray()) : "") + "; " + Net.CoopRunner.Phase;
            if (active.Count == 0 || missing.Count > 0) return StepResult.Pending;
            _released.Add(name);
            _lastReleased = name;
            SendGo(name);
            return StepResult.Pass("barrier '" + name + "' reached by " + (active.Count + 1) + " copies after " + took + " s");
        }

        /// <summary>Host "quit": waits (wait-acks=, default 20 s) until every active client confirmed the release of the last barrier,
        /// so a slow client is not cut off just before passing it. Then passes either way (a client may have gone).</summary>
        public static StepResult QuitReady(StepCtx c)
        {
            var s = _session;
            if (s == null || Settings.Role != Role.Host || _lastReleased == null) return StepResult.Pass("quitting the game");
            HashSet<int> set;
            _goAcked.TryGetValue(_lastReleased, out set);
            var missing = s.ActivePlayers.Where(i => set == null || !set.Contains(i)).ToList();
            if (missing.Count == 0) return StepResult.Pass("quitting the game (every client is past barrier '" + _lastReleased + "')");
            if (c.Elapsed - c.Get<float>("resent", 0f) >= 1f) { c.State["resent"] = c.Elapsed; SendGo(_lastReleased); }
            if (c.Elapsed < c.Line.OptNum("wait-acks", 20))
            {
                c.Note = "quit: waiting for player " + string.Join(",", missing.Select(i => i.ToString()).ToArray()) + " to confirm barrier '" + _lastReleased + "'";
                return StepResult.Pending;
            }
            return StepResult.Pass("quitting the game (no confirmation of barrier '" + _lastReleased + "' from player " + string.Join(",", missing.Select(i => i.ToString()).ToArray()) + ")");
        }

        // ---- digest compare

        static void AnswerDigest(int from, Dictionary<string, string> v)
        {
            var r = new Dictionary<string, string> { { "k", "digres" }, { "id", Wire.Get(v, "id") }, { "to", Wire.S(from) }, { "seq", Wire.S(_session.Seq) } };
            Digest.BeginBatch();   // S33-2: one bridge digest for all keys
            try
            {
                foreach (string key in Wire.Get(v, "keys").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string txt;
                    if (Digest.TryGetText(key.Trim(), out txt)) r["v." + key.Trim()] = txt;
                }
            }
            finally { Digest.EndBatch(); }
            _session.SendScenario(r);
        }

        static bool StreamKey(string k) { k = k.ToLowerInvariant(); return k == "rooms" || k == "items" || k == "hospital-items" || k == "staff" || Digest.IsBridgeKey(k); }

        /// <summary>Client: asks the host for its values (every 0.25 s until they match). The host answers with its stream number and the
        /// values read in the same frame; keys that follow the ordered stream (rooms, items, staff) are only compared once this copy has
        /// applied exactly that number (so there is no waiting for a coincidence), host-mirrored ones (balance, day, speed) are compared
        /// as they arrive and retried while the mirror catches up.</summary>
        public static StepResult SameDigest(StepCtx c)
        {
            var s = _session;
            if (s == null) return StepResult.Fail("no co-op session");
            if (Settings.Role == Role.Host) return StepResult.Skip("checked on the client");
            string[] keys = c.Line.Opt("keys", "balance,rooms,items,staff").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (c.First) { c.State["id"] = ++_nextId; c.State["tries"] = 0; c.State["next"] = 0f; }
            long id = c.Get<long>("id");
            // the session is over (the host quit or ended it): no reply can come, so fail now instead of waiting out the timeout
            // (PC run coop-random -Net bad-link: a 90 s wait after "The host ended the co-op session")
            if (s.State == TwoPointCoop.Core.Coop.ClientState.Closed) return StepResult.Fail("the co-op session is closed (" + Net.CoopRunner.Phase + ")");
            if (!Ops.InLevel() || !s.InStep) { c.Note = "client not in step (" + s.State + "); " + Net.CoopRunner.Phase; c.State["next"] = c.Elapsed + 0.25f; return StepResult.Pending; }
            if (ReplyId == id)
            {
                bool streamOk = s.Seq == ReplySeq;
                var diffs = new List<string>();
                int compared = 0;
                Digest.BeginBatch();   // S33-2: one bridge digest for all keys
                try
                {
                foreach (string k in keys)
                {
                    string hv, mine;
                    if (!ReplyValues.TryGetValue(k, out hv)) { diffs.Add(k + ": host has no value"); continue; }
                    if (StreamKey(k) && !streamOk) { diffs.Add(k + ": client at #" + s.Seq + ", host reply at #" + ReplySeq); continue; }
                    if (!Digest.TryGetText(k, out mine)) { diffs.Add(k + ": unknown here"); continue; }
                    compared++;
                    // a digest that threw on either copy reads "error: X" (Digest.TryGetText); two equal errors prove nothing, so they
                    // never count as a match (Sweep 21 S21-T1)
                    if (Digest.IsError(hv) || Digest.IsError(mine)) { diffs.Add(k + ": digest failed (host=" + hv + " here=" + mine + ")"); continue; }
                    if (Digest.TextEquals(hv, mine)) continue;
                    double hd, md, dayTol = c.Line.OptNum("day-tolerance", 0);
                    // While the clock runs the two calendars can straddle a midnight for a moment (either way); a client ahead across a
                    // midnight holds rather than rewinds (ClockSync.Plan: the daily logic would run twice), also while the host is paused.
                    if (k.ToLowerInvariant() == "day" && dayTol > 0 && double.TryParse(hv, NumberStyles.Float, CultureInfo.InvariantCulture, out hd)
                        && double.TryParse(mine, NumberStyles.Float, CultureInfo.InvariantCulture, out md) && Math.Abs(md - hd) <= dayTol) continue;
                    // This client is holding its calendar one midnight ahead of the host (ClockSync.Plan Hold): by design it waits there
                    // for the host, which can take as long as the host stays paused (PC run 241: the host paused 2.1 s short of its
                    // midnight right after a rejoin, and coop-lifecycle read day 159 vs 160 for the whole 90 s). That is the agreed
                    // state, not a divergence, so a one-day lead counts as a match while the hold lasts.
                    if (k.ToLowerInvariant() == "day" && TwoPointCoop.Mod.Bridge.GameBridge.ClockLead > 0f
                        && double.TryParse(hv, NumberStyles.Float, CultureInfo.InvariantCulture, out hd)
                        && double.TryParse(mine, NumberStyles.Float, CultureInfo.InvariantCulture, out md) && md - hd == 1) continue;
                    diffs.Add(k + ": host=" + hv + " here=" + mine);
                }
                }
                finally { Digest.EndBatch(); }
                if (diffs.Count == 0) return StepResult.Pass("matches host at #" + ReplySeq + " (" + string.Join(",", keys) + ") after " + c.Get<int>("tries") + " ask(s), " + c.Elapsed.ToString("0.0", CultureInfo.InvariantCulture) + " s");
                c.Note = "no match yet: " + string.Join("; ", diffs.ToArray());
                ReplyId = -1;   // asked again below
                c.State["next"] = c.Elapsed + 0.25f; c.State["asked"] = false;
            }
            if (c.Elapsed >= c.Get<float>("next") && !c.Get<bool>("asked"))
            {
                c.State["asked"] = true; c.State["tries"] = c.Get<int>("tries") + 1;
                s.SendScenario(new Dictionary<string, string> { { "k", "digreq" }, { "id", Wire.S(id) }, { "keys", string.Join(",", keys) } });
                c.State["retry"] = c.Elapsed + 2f;   // a lost request is asked again
            }
            else if (c.Get<bool>("asked") && ReplyId != id && c.Elapsed >= c.Get<float>("retry")) c.State["asked"] = false;
            return StepResult.Pending;
        }
    }
}
