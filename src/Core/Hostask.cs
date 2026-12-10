using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// #430 step 1 (docs/design/client-requests.md, section 3): the joined copy's table of requests to the host.
    /// A joined player's action is not made on its own copy; it is sent as a request with a request number and the
    /// intent epoch, and the copy waits. The host answers the asker (&lt;topic&gt;.answer: req, ep, ok, why) and, when it
    /// agrees, sends &lt;topic&gt;.done with the target state to every copy. This class keeps the waiting side:
    /// - one request per key at a time ("party", "levelup:&lt;unit&gt;");
    /// - the epoch goes up when this copy's world is replaced (a load, a rejoin) and every pending request is dropped;
    ///   an answer from an older epoch, or for a request that is not pending any more, is ignored;
    /// - a request not answered in time is dropped with the line "the host did not answer; nothing changed here";
    /// - a .done carries the host's sequence number per key; an older or repeated one is not applied again.
    /// Game-free. The game part sends, applies and shows; this class decides.
    /// </summary>
    public sealed class Hostask
    {
        /// <summary>#430 step 4: the host's "handled" for a request whose own answer (if any) has already gone out.</summary>
        public const string AckTopic = "req.ack";
        /// <summary>Run D: the host holds a tracked request while it saves and answers it when the save is written. It says so, and
        /// the asker's deadline moves out by <see cref="HeldSeconds"/> from then (a save of 11 s outlasted the 10 s wait).</summary>
        public const string HeldTopic = "req.held";
        public const double HeldSeconds = 60;
        public const string ReqField = "req", EpochField = "ep", KeyField = "key", OkField = "ok", WhyField = "why", SeqField = "seq";

        public sealed class Pending
        {
            public string Key, What, Req;
            public int Epoch;
            public double SentAt, Deadline;
            /// <summary>State-check keys this request will change once the host takes it ("story.party"): not compared meanwhile.</summary>
            public string[] Touches = new string[0];
        }

        public enum Verdict { Ignored, Taken, Refused }

        public sealed class Outcome
        {
            public Verdict Verdict;
            public Pending Request;   // null when ignored
            public string Why = "";
            public string Line = "";   // what to show the player ("" when nothing)
            public override string ToString() { return Verdict + (Request != null ? " " + Request.Key + "#" + Request.Req : "") + (Why.Length > 0 ? ": " + Why : ""); }
        }

        readonly Dictionary<string, Pending> _pending = new Dictionary<string, Pending>(StringComparer.Ordinal);
        readonly Dictionary<string, long> _lastDone = new Dictionary<string, long>(StringComparer.Ordinal);   // joined copy: last .done applied per key
        readonly Dictionary<string, long> _nextDone = new Dictionary<string, long>(StringComparer.Ordinal);   // host: next .done number per key
        int _counter;

        public int Epoch { get; private set; }
        public int Count { get { return _pending.Count; } }
        public bool IsPending(string key) { return key != null && _pending.ContainsKey(key); }
        public Pending Get(string key) { Pending p; return key != null && _pending.TryGetValue(key, out p) ? p : null; }
        public IEnumerable<Pending> All { get { return _pending.Values.OrderBy(p => p.SentAt).ToList(); } }

        /// <summary>True while a pending request will change this state-check key (the check leaves it out meanwhile).</summary>
        public bool Touches(string digestKey) { return digestKey != null && _pending.Values.Any(p => p.Touches.Contains(digestKey)); }

        /// <summary>
        /// Joined copy: a new request. Returns the values to send (the caller's values plus req, ep, key), or null when
        /// one for this key is still pending (the same request is never sent twice while it waits).
        /// </summary>
        public Dictionary<string, string> Ask(string key, string what, double now, double seconds, Dictionary<string, string> values, params string[] touches)
        {
            if (string.IsNullOrEmpty(key) || _pending.ContainsKey(key)) return null;
            string req = (++_counter).ToString(CultureInfo.InvariantCulture);
            _pending[key] = new Pending { Key = key, What = what ?? key, Req = req, Epoch = Epoch, SentAt = now, Deadline = now + Math.Max(0.5, seconds), Touches = touches ?? new string[0] };
            var v = values != null ? new Dictionary<string, string>(values) : new Dictionary<string, string>();
            v[ReqField] = req; v[EpochField] = Epoch.ToString(CultureInfo.InvariantCulture); v[KeyField] = key;
            return v;
        }

        /// <summary>Joined copy: the host's answer. Ignored unless it is for the pending request of its key in this epoch.</summary>
        public Outcome OnAnswer(Dictionary<string, string> v)
        {
            string key = Value(v, KeyField), req = Value(v, ReqField), ep = Value(v, EpochField);
            Pending p;
            if (!_pending.TryGetValue(key, out p)) return new Outcome { Verdict = Verdict.Ignored, Why = "no request pending for '" + key + "'" };
            if (ep != p.Epoch.ToString(CultureInfo.InvariantCulture)) return new Outcome { Verdict = Verdict.Ignored, Why = "answer from an older epoch (" + ep + ", now " + Epoch + ")" };
            if (req != p.Req) return new Outcome { Verdict = Verdict.Ignored, Why = "answer to an older request (" + req + ", waiting for " + p.Req + ")" };
            _pending.Remove(key);
            if (Value(v, OkField) == "1") return new Outcome { Verdict = Verdict.Taken, Request = p };
            string why = Value(v, WhyField);
            return new Outcome { Verdict = Verdict.Refused, Request = p, Why = why, Line = RefusedLine(p.What, why) };
        }

        /// <summary>Joined copy: the host holds this request (it is saving). The deadline moves out; nothing else changes. False when it is not the pending one.</summary>
        public bool OnHeld(Dictionary<string, string> v, double now, double seconds)
        {
            Pending p;
            if (!_pending.TryGetValue(Value(v, KeyField), out p)) return false;
            if (Value(v, ReqField) != p.Req || Value(v, EpochField) != p.Epoch.ToString(CultureInfo.InvariantCulture)) return false;
            p.Deadline = Math.Max(p.Deadline, now + Math.Max(0.5, seconds));
            return true;
        }

        /// <summary>Joined copy: the host said it is loading, so it cannot answer yet. Every pending deadline is at least now + seconds
        /// (run D: a host load of more than 10 s outlasted the wait; the answer then found no request and was ignored).</summary>
        public void KeepWaiting(double now, double seconds)
        {
            foreach (Pending p in _pending.Values) p.Deadline = Math.Max(p.Deadline, now + Math.Max(0.5, seconds));
        }

        /// <summary>Joined copy, each frame or check: requests past their deadline, dropped. Nothing was changed here for them.</summary>
        public List<Pending> Expire(double now)
        {
            var gone = _pending.Values.Where(p => now >= p.Deadline).OrderBy(p => p.SentAt).ToList();
            foreach (Pending p in gone) _pending.Remove(p.Key);
            return gone;
        }

        /// <summary>Joined copy: its world was replaced (a load, a rejoin). Every pending request is dropped; late answers are ignored.</summary>
        public List<Pending> NewEpoch()
        {
            var dropped = _pending.Values.OrderBy(p => p.SentAt).ToList();
            _pending.Clear();
            Epoch++;
            return dropped;
        }

        /// <summary>A new session: nothing pending, no .done remembered (the host's numbers start again).</summary>
        public void Clear() { _pending.Clear(); _lastDone.Clear(); _nextDone.Clear(); Epoch++; }

        // ---- the host's side

        /// <summary>Host: the answer to a request (to the asker only). why null: taken.</summary>
        public static Dictionary<string, string> MakeAnswer(Dictionary<string, string> ask, string why)
        {
            var a = new Dictionary<string, string>
            {
                { KeyField, Value(ask, KeyField) }, { ReqField, Value(ask, ReqField) }, { EpochField, Value(ask, EpochField) }, { OkField, why == null ? "1" : "0" },
            };
            if (why != null) a[WhyField] = why;
            return a;
        }

        /// <summary>Host: stamps a .done for this key with the next number (the target state is the caller's values).</summary>
        public Dictionary<string, string> MakeDone(string key, Dictionary<string, string> target)
        {
            long n; _nextDone.TryGetValue(key ?? "", out n); n++; _nextDone[key ?? ""] = n;
            var v = target != null ? new Dictionary<string, string>(target) : new Dictionary<string, string>();
            v[KeyField] = key ?? ""; v[SeqField] = n.ToString(CultureInfo.InvariantCulture);
            return v;
        }

        /// <summary>
        /// Joined copy: whether to apply a .done. Every .done is the host's truth and is applied whatever the epoch,
        /// unless an equal or newer one for the same key was applied already (a repeat, or one overtaken). A .done
        /// without a number (an older host) is applied.
        /// </summary>
        public bool TakeDone(Dictionary<string, string> v)
        {
            string key = Value(v, KeyField);
            long seq;
            if (!long.TryParse(Value(v, SeqField), NumberStyles.Integer, CultureInfo.InvariantCulture, out seq)) return true;
            long last;
            if (_lastDone.TryGetValue(key, out last) && seq <= last) return false;
            _lastDone[key] = seq;
            return true;
        }

        // ---- wording (one line each; shown with LocalRefuseShow)

        public static string AskedLine(string what) { return "asked the host: " + what; }
        public static string RefusedLine(string what, string why) { return "the host did not take " + what + (string.IsNullOrEmpty(why) ? "" : " (" + why + ")") + "; nothing changed here"; }
        public static string NoAnswerLine(string what) { return "the host did not answer about " + what + "; nothing changed here"; }

        static string Value(Dictionary<string, string> v, string k) { string s; return v != null && v.TryGetValue(k, out s) && s != null ? s : ""; }
    }
}
