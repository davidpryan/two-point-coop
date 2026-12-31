using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TwoPointCoop.Core.Coop;

namespace TpmCoop.Testing
{
    /// <summary>Scenario messages over the co-op session (CoopSession.SendScenario), as in the Hospital bot (src/Mod/Bot/Sync.cs):
    /// barriers and on-demand digest compares. Attached to each new session from Bot.Tick.</summary>
    public static class Sync
    {
        static CoopSession _session;
        static readonly Dictionary<string, HashSet<int>> _arrived = new Dictionary<string, HashSet<int>>();
        static readonly HashSet<string> _released = new HashSet<string>();
        static long _replyId = -1, _replySeq = -1, _nextId;
        static Dictionary<string, string> _reply = new Dictionary<string, string>();
        static int _notices; static string _noticeText = "";

        public static void Poll()
        {
            var s = Runner.Session;
            if (s == null || ReferenceEquals(s, _session)) return;
            _session = s;
            _notices = 0; _noticeText = ""; _baseNotices = _baseResyncs = _baseReplay = 0;
            s.ScenarioMessage += OnMessage;
            s.Notice += m => { _notices++; _noticeText += (_noticeText.Length > 0 ? " | " : "") + m; };
        }

        static void OnMessage(int from, Dictionary<string, string> v)
        {
            switch (Wire.Get(v, "k"))
            {
                case "barrier":
                {
                    string name = Wire.Get(v, "name");
                    HashSet<int> set;
                    if (!_arrived.TryGetValue(name, out set)) _arrived[name] = set = new HashSet<int>();
                    set.Add(from);
                    if (_session != null && _session.Role == Role.Host && _released.Contains(name)) Send("go", name);
                    break;
                }
                case "go": _released.Add(Wire.Get(v, "name")); break;
                case "bye": PeerDone = "client " + from + " finished its scenario (" + Wire.Get(v, "t") + ")"; break;
                case "digreq":
                    if (_session != null && _session.Role == Role.Host) Answer(from, v);
                    break;
                case "digres":
                    if (_session != null && Wire.Get(v, "to").Length > 0 && Wire.GetLong(v, "to") != _session.LocalIndex) break;
                    _replyId = Wire.GetLong(v, "id"); _replySeq = Wire.GetLong(v, "seq");
                    _reply = v.Where(kv => kv.Key.StartsWith("v.", StringComparison.Ordinal)).ToDictionary(kv => kv.Key.Substring(2), kv => kv.Value);
                    break;
            }
        }

        /// <summary>Host: set when a client's bot finished (its last step ran, or it aborted): the host's barriers and digest waits
        /// for it then fail at once instead of running into their 5-minute timeouts (the run's verdict is already known).</summary>
        public static string PeerDone;

        /// <summary>Client, from Bot.Finish: tell the host this copy's scenario is over.</summary>
        public static void Bye(string text)
        {
            var s = _session;
            if (s == null || s.Role == Role.Host) return;
            try { s.SendScenario(new Dictionary<string, string> { { "k", "bye" }, { "t", text } }); } catch (Exception) { }
        }

        static bool Send(string k, string name)
        {
            var s = _session;
            return s != null && s.SendScenario(new Dictionary<string, string> { { "k", k }, { "name", name } });
        }

        public static StepResult Barrier(StepCtx c)
        {
            if (Bot.Role == "solo") return StepResult.Skip("role=solo");
            if (Runner.FatalError != null) return StepResult.Fail("co-op stopped: " + Runner.FatalError);
            var s = _session;
            if (s == null) { c.Note = "no session; " + Runner.Status; return StepResult.Pending; }
            string name = c.Line.Arg(0);
            if (name.Length == 0) return StepResult.Fail("usage: barrier <name>");
            if (Bot.Role == "client")
            {
                if (c.First || c.Elapsed - c.Get<double>("sent", -10) >= 1) { c.State["sent"] = c.Elapsed; Send("barrier", name); }
                c.Note = "waiting for the host to release '" + name + "'; " + Runner.Status;
                return _released.Contains(name) ? StepResult.Pass("released after " + c.Elapsed.ToString("0.0", CultureInfo.InvariantCulture) + " s") : StepResult.Pending;
            }
            HashSet<int> set;
            _arrived.TryGetValue(name, out set);
            var active = s.ActivePlayers;
            var missing = active.Where(i => set == null || !set.Contains(i)).ToList();
            c.Note = (active.Count - missing.Count) + "/" + active.Count + " client(s) at '" + name + "'";
            if ((active.Count == 0 || missing.Count > 0) && PeerDone != null) return StepResult.Fail(PeerDone + "; it will not reach '" + name + "'");
            if (active.Count == 0 || missing.Count > 0) return StepResult.Pending;
            _released.Add(name);
            Send("go", name);
            return StepResult.Pass("reached by " + (active.Count + 1) + " copies after " + c.Elapsed.ToString("0.0", CultureInfo.InvariantCulture) + " s");
        }

        static void Answer(int from, Dictionary<string, string> v)
        {
            var d = Steps.Digest();
            var r = new Dictionary<string, string> { { "k", "digres" }, { "id", Wire.Get(v, "id") }, { "to", Wire.S(from) }, { "seq", Wire.S(_session.Seq) } };
            foreach (var key in Wire.Get(v, "keys").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t;
                if (d.TryGetValue(key.Trim(), out t)) r["v." + key.Trim()] = t;
            }
            _session.SendScenario(r);
        }

        /// <summary>Keys that change only through the ordered action stream: compared once this client has applied the host's
        /// stream number. Others (balance, speed, paused) are host-mirrored and retried until they match.</summary>
        static bool StreamKey(string k) { return k.StartsWith("n.", StringComparison.Ordinal) || k == "ticket"; }

        /// <summary>"Kind host/here" for each placed-item class whose count differs (items.kinds is "Class:n,...").</summary>
        static string KindsDiff(string host, string here)
        {
            Func<string, Dictionary<string, int>> parse = t =>
            {
                var m = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var part in (t ?? "").Split(','))
                {
                    int c = part.LastIndexOf(':'); int n;
                    if (c > 0 && int.TryParse(part.Substring(c + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) m[part.Substring(0, c)] = n;
                }
                return m;
            };
            var h = parse(host); var m2 = parse(here);
            var outp = new List<string>();
            foreach (var k in new SortedSet<string>(h.Keys.Concat(m2.Keys), StringComparer.Ordinal))
            {
                int a, b; h.TryGetValue(k, out a); m2.TryGetValue(k, out b);
                if (a != b) outp.Add(k + " " + a + "/" + b);
            }
            return outp.Count == 0 ? "same kinds" : string.Join(", ", outp.ToArray());
        }

        public static StepResult SameDigest(StepCtx c)
        {
            var s = _session;
            if (Bot.Role == "host" || Bot.Role == "solo") return StepResult.Skip("checked on the client");
            if (s == null) return StepResult.Fail("no co-op session");
            var keys = c.Line.Opt("keys", "balance,speed,paused,n.rooms,n.items,n.staff").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (c.First) { c.State["id"] = ++_nextId; c.State["tries"] = 0; c.State["next"] = 0.0; }
            long id = c.Get<long>("id");
            if (!s.InStep) { c.Note = "client not in step (" + s.State + "); " + Runner.Status; c.State["next"] = c.Elapsed + 0.25; return StepResult.Pending; }
            if (_replyId == id)
            {
                bool streamOk = s.Seq == _replySeq;
                var mine = Steps.Digest();
                var diffs = new List<string>();
                double tol = c.Line.OptNum("balance-tolerance", 0);
                foreach (var k in keys)
                {
                    string hv, mv;
                    if (!_reply.TryGetValue(k, out hv)) { diffs.Add(k + ": host has no value"); continue; }
                    if (StreamKey(k) && !streamOk) { diffs.Add(k + ": client at #" + s.Seq + ", host at #" + _replySeq); continue; }
                    if (!mine.TryGetValue(k, out mv)) { diffs.Add(k + ": no value here"); continue; }
                    if (hv == mv) continue;
                    if (k == "balance" && tol > 0 && Math.Abs(Steps.Num(hv, 0) - Steps.Num(mv, 0)) <= tol) continue;
                    string more = "";
                    string hk, mk;
                    if (k == "n.items" && _reply.TryGetValue("items.kinds", out hk) && mine.TryGetValue("items.kinds", out mk)) more = " (" + KindsDiff(hk, mk) + ")";
                    diffs.Add(k + ": host=" + hv + " here=" + mv + more);
                }
                if (diffs.Count == 0) return StepResult.Pass("matches the host at #" + _replySeq + " (" + string.Join(",", keys) + ")");
                c.Note = "differs: " + string.Join("; ", diffs.ToArray());
                _replyId = -1;
                c.State["next"] = c.Elapsed + 0.25; c.State["asked"] = false;
            }
            if (c.Elapsed >= c.Get<double>("next") && !c.Get<bool>("asked"))
            {
                c.State["asked"] = true; c.State["tries"] = c.Get<int>("tries") + 1;
                s.SendScenario(new Dictionary<string, string> { { "k", "digreq" }, { "id", Wire.S(id) }, { "keys", string.Join(",", keys) + (Array.IndexOf(keys, "n.items") >= 0 ? ",items.kinds" : "") } });
                c.State["retry"] = c.Elapsed + 2;
            }
            else if (c.Get<bool>("asked") && _replyId != id && c.Elapsed >= c.Get<double>("retry")) c.State["asked"] = false;
            return StepResult.Pending;
        }

        static int _baseNotices, _baseResyncs, _baseReplay;

        /// <summary>Counts only what happened since the previous expect-no-resync in this session (the first one: since the
        /// session started), so in a long run of included scenarios one resync fails one check, not every later one.</summary>
        public static StepResult NoResync(StepCtx c)
        {
            if (Bot.Role == "solo") return StepResult.Skip("role=solo");
            var s = _session;
            if (s == null) return StepResult.Fail("no co-op session");
            int allow = (int)c.Line.OptNum("allow", 0);
            int dn = _notices - _baseNotices, dr = s.Resyncs - _baseResyncs, dp = s.ReplayFailures - _baseReplay;
            _baseNotices = _notices; _baseResyncs = s.Resyncs; _baseReplay = s.ReplayFailures;
            string m = "since last check: notices=" + dn + " resyncs=" + dr + " replayFailures=" + dp + " (session: " + _notices + "/" + s.Resyncs + "/" + s.ReplayFailures + ") state=" + s.State;
            if (dn + dr > allow || dp > allow) return StepResult.Fail(m + (_noticeText.Length > 0 ? " [" + _noticeText + "]" : ""));
            return StepResult.Pass(m);
        }
    }
}
