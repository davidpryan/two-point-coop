using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// One ordered channel for the host's decisions (design docs/design/host-decisions.md, #433), free of game types.
    /// A decision is something the host decides once per game event (a scripted check, a pick, a pit save, a trigger
    /// firing) and a joined copy must use for the SAME event. Each result is keyed by (domain, subject, occurrence):
    /// the occurrence is how many times this subject has decided, counted on each copy separately. The host also numbers
    /// every result it sends ("seq", only for duplicates, gaps and the log, never for pairing) and stamps it with its
    /// epoch, which it raises on its own load and on each save it sends for loading; with the epoch it sends its
    /// occurrence table, which a joined copy that loads that save takes over.
    /// Step 1 of the design: the store, the wire format and the counters. Nothing in the mod uses it yet.
    /// </summary>
    public static class Decisions
    {
        public const string Topic = "host.decide", EpochTopic = "host.decide.epoch";
        public const int Format = 1;
        /// <summary>Items in one message; a longer batch is split.</summary>
        public const int MaxItems = 64;
        public const int MaxDomain = 16, MaxSubject = 200, MaxValue = 64;
        /// <summary>Subjects in one epoch table; a larger table is cut and marked "cut" (the joined copy then keeps its own count for the rest).</summary>
        public const int MaxTable = 4096;
        /// <summary>The host's default byte budget for one frame's batch (values and keys; a skip item is not counted).</summary>
        public const int DefaultFrameBytes = 4096;
        /// <summary>An item that has not fit into a frame's budget for this long is sent as a skip, so no copy waits for it.</summary>
        public const double MaxDelaySeconds = 1.0;

        public const string Script = "script", DlgCheck = "dlgcheck", Pit = "pit", Confuse = "confuse", Trigger = "trigger";

        /// <summary>The one log format: "Co-op: host decision &lt;domain&gt; &lt;subject&gt;#&lt;occ&gt;: &lt;what&gt;".</summary>
        public static string Line(string domain, string subject, long occ, string what)
        {
            return "Co-op: host decision " + domain + " " + subject + "#" + occ.ToString(CultureInfo.InvariantCulture) + ": " + what;
        }

        static string I(long n) { return n.ToString(CultureInfo.InvariantCulture); }
        static bool L(Dictionary<string, string> v, string k, out long n)
        {
            string s; n = 0;
            return v.TryGetValue(k, out s) && long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n);
        }

        /// <summary>One message of a batch: items must have consecutive seq numbers, at most <see cref="MaxItems"/>.</summary>
        public static Dictionary<string, string> Encode(long epoch, IList<DecisionItem> items, int start, int count)
        {
            var v = new Dictionary<string, string> { { "v", I(Format) }, { "e", I(epoch) }, { "s", I(items[start].Seq) }, { "n", I(count) } };
            for (int i = 0; i < count; i++)
            {
                DecisionItem x = items[start + i];
                string n = I(i);
                v["d" + n] = x.Domain; v["k" + n] = x.Subject; v["o" + n] = I(x.Occ);
                if (x.Skip) v["z" + n] = "1"; else v["x" + n] = x.Value;
            }
            return v;
        }

        /// <summary>A message's items, or false (another format, a bad field, too many items). Each item gets its seq and the epoch.</summary>
        public static bool Decode(Dictionary<string, string> v, out long epoch, out List<DecisionItem> items)
        {
            epoch = 0; items = null;
            if (v == null) return false;
            long f, s, n;
            if (!L(v, "v", out f) || f != Format || !L(v, "e", out epoch) || epoch < 0 || !L(v, "s", out s) || s < 0 || !L(v, "n", out n) || n < 1 || n > MaxItems) return false;
            var list = new List<DecisionItem>((int)n);
            for (int i = 0; i < n; i++)
            {
                string k = I(i), d, subj, val; long o;
                if (!v.TryGetValue("d" + k, out d) || string.IsNullOrEmpty(d) || d.Length > MaxDomain) return false;
                if (!v.TryGetValue("k" + k, out subj) || string.IsNullOrEmpty(subj) || subj.Length > MaxSubject) return false;
                if (!L(v, "o" + k, out o) || o < 0) return false;
                bool skip = v.ContainsKey("z" + k);
                if (skip) val = null;
                else if (!v.TryGetValue("x" + k, out val) || val == null || val.Length > MaxValue) return false;
                list.Add(new DecisionItem { Domain = d, Subject = subj, Occ = o, Value = val, Skip = skip, Seq = s + i, Epoch = epoch });
            }
            items = list;
            return true;
        }

        /// <summary>The epoch message: epoch, the host's next seq, who loads the save it goes with ("all", a player id, or "" for none), and the occurrence table.</summary>
        public static Dictionary<string, string> EncodeEpoch(long epoch, long nextSeq, string loads, IDictionary<string, long> table)
        {
            var v = new Dictionary<string, string> { { "v", I(Format) }, { "e", I(epoch) }, { "s", I(nextSeq) }, { "for", loads ?? "" } };
            int i = 0;
            if (table != null)
                foreach (var kv in table)
                {
                    if (i >= MaxTable) { v["cut"] = "1"; break; }
                    v["t" + I(i)] = kv.Key; v["c" + I(i)] = I(kv.Value); i++;
                }
            v["n"] = I(i);
            return v;
        }

        /// <summary>
        /// An epoch message whose save's occurrence table is not known (an older save sent because the game would not
        /// save now, made before this host kept its table): it carries no table, and the joined copy that loads it rolls
        /// its own for every event until a save with a table comes (see DecisionStore.Unsynced).
        /// </summary>
        public static bool EpochUnknown(Dictionary<string, string> v) { return v != null && v.ContainsKey("u"); }

        public static bool DecodeEpoch(Dictionary<string, string> v, out long epoch, out long nextSeq, out string loads, out Dictionary<string, long> table, out bool cut)
        {
            epoch = 0; nextSeq = 0; loads = null; table = null; cut = false;
            if (v == null) return false;
            long f, n;
            if (!L(v, "v", out f) || f != Format || !L(v, "e", out epoch) || epoch < 0 || !L(v, "s", out nextSeq) || nextSeq < 0 || !L(v, "n", out n) || n < 0 || n > MaxTable) return false;
            if (!v.TryGetValue("for", out loads)) loads = "";
            cut = v.ContainsKey("cut");
            table = new Dictionary<string, long>();
            for (int i = 0; i < n; i++)
            {
                string k; long c;
                if (!v.TryGetValue("t" + I(i), out k) || string.IsNullOrEmpty(k) || k.Length > MaxDomain + 1 + MaxSubject || !L(v, "c" + I(i), out c) || c < 0) return false;
                table[k] = c;
            }
            return true;
        }

        /// <summary>
        /// Domain "dlgcheck" (#433 step 4): a skill check in a conversation is the same event on both copies when it is in
        /// the same conversation, at the same cue, for the same skill. Empty parts stay empty (no conversation or cue known).
        /// </summary>
        public static string DialogSubject(string dialogGuid, string cueGuid, string stat)
        {
            string s = (dialogGuid ?? "") + "|" + (cueGuid ?? "") + "|" + (stat ?? "");
            return s.Length > MaxSubject ? s.Substring(0, MaxSubject) : s;
        }

        /// <summary>The table key of a subject in a domain.</summary>
        public static string TableKey(string domain, string subject) { return domain + "|" + subject; }

        /// <summary>Roughly what an item costs on the wire (for the host's byte budget).</summary>
        public static int Bytes(DecisionItem x) { return 16 + (x.Domain ?? "").Length + (x.Subject ?? "").Length + (x.Value ?? "").Length; }
    }

    /// <summary>One result of the host.</summary>
    public sealed class DecisionItem
    {
        public string Domain, Subject, Value;
        public long Occ, Seq, Epoch;
        /// <summary>The host decided this one but could not send its value: the joined copy rolls its own at once.</summary>
        public bool Skip;
        public double At;
    }

    /// <summary>The counters of one domain (both sides; the host fills only Sent and Skipped).</summary>
    public sealed class DecisionCounters
    {
        public int Sent, Skipped, Refused, Received, Used, Held, Own, TimedOut, LateSame, LateDiffers, LateUnseen, Early, Expired, Evicted, Stale, Dup, Gaps, HostSkipped, Unforced, Rebased, DriftSeen, Unsynced;
        /// <summary>The bot's answer: "name value" pairs.</summary>
        public string Report()
        {
            return "sent " + Sent + " skipped " + Skipped + " refused " + Refused + " received " + Received + " used " + Used + " held " + Held + " own " + Own + " timedOut " + TimedOut
                + " lateSame " + LateSame + " lateDiffers " + LateDiffers + " lateUnseen " + LateUnseen + " early " + Early + " expired " + Expired + " evicted " + Evicted
                + " stale " + Stale + " dup " + Dup + " gaps " + Gaps + " hostSkipped " + HostSkipped + " unforced " + Unforced + " rebased " + Rebased + " driftSeen " + DriftSeen + " unsynced " + Unsynced;
        }
    }

    /// <summary>Log gate: each domain logs its first 20 lines and then every 100th.</summary>
    public sealed class DecisionLog
    {
        readonly Dictionary<string, int> _n = new Dictionary<string, int>();
        public bool Should(string domain)
        {
            int n; _n.TryGetValue(domain ?? "", out n); n++; _n[domain ?? ""] = n;
            return n <= 20 || n % 100 == 0;
        }
    }

    /// <summary>
    /// The host's side: counts the occurrences of each subject, numbers the results, and hands out one frame's batch
    /// within a byte budget. An item that waited longer than <see cref="Decisions.MaxDelaySeconds"/> without fitting goes
    /// as a skip, so the joined copy never waits for a result that will not come and no item is dropped unsaid.
    /// </summary>
    public sealed class DecisionHost
    {
        readonly Dictionary<string, long> _occ = new Dictionary<string, long>();
        readonly List<DecisionItem> _pending = new List<DecisionItem>();
        readonly Dictionary<string, DecisionCounters> _c = new Dictionary<string, DecisionCounters>();
        public long Epoch = 1;
        public long NextSeq;
        public int MaxPending = 4096;

        public DecisionCounters Counters(string domain)
        {
            DecisionCounters c;
            if (!_c.TryGetValue(domain ?? "", out c)) _c[domain ?? ""] = c = new DecisionCounters();
            return c;
        }
        public IEnumerable<string> Domains { get { return _c.Keys; } }

        long NextOcc(string domain, string subject)
        {
            string k = Decisions.TableKey(domain, subject);
            long n; _occ.TryGetValue(k, out n); _occ[k] = n + 1;
            return n;
        }

        /// <summary>The host decided <paramref name="value"/> for the next occurrence of a subject; returns the occurrence.</summary>
        public long Decide(string domain, string subject, string value, double now)
        {
            long occ = NextOcc(domain, subject);
            var x = new DecisionItem { Domain = domain, Subject = subject, Occ = occ, Value = value ?? "", Seq = NextSeq++, Epoch = Epoch, At = now };
            if (x.Value.Length > Decisions.MaxValue || _pending.Count >= MaxPending) { x.Skip = true; x.Value = null; }
            _pending.Add(x);
            return occ;
        }

        /// <summary>
        /// The host ran an event of a subject without deciding for the others (its feature switch is off): the occurrence is
        /// counted all the same, so a copy that counts its own runs stays in step when the switch is turned on.
        /// </summary>
        public long Count(string domain, string subject) { return NextOcc(domain, subject); }

        /// <summary>The host decided but will not send a value (its site could not read it): a skip, so the joined copy rolls its own at once.</summary>
        public long DecideSkip(string domain, string subject, double now)
        {
            long occ = NextOcc(domain, subject);
            _pending.Add(new DecisionItem { Domain = domain, Subject = subject, Occ = occ, Skip = true, Seq = NextSeq++, Epoch = Epoch, At = now });
            return occ;
        }

        /// <summary>
        /// One frame's messages (none when nothing is pending). Items go in order; once the budget is spent, the rest
        /// waits for the next frame, except items older than <see cref="Decisions.MaxDelaySeconds"/>, which go as skips.
        /// </summary>
        public List<Dictionary<string, string>> Flush(double now, int budget)
        {
            var batch = new List<DecisionItem>();
            int used = 0, i = 0;
            for (; i < _pending.Count; i++)
            {
                DecisionItem x = _pending[i];
                int b = x.Skip ? 0 : Decisions.Bytes(x);
                if (!x.Skip && used + b > budget && batch.Count > 0)
                {
                    if (now - x.At < Decisions.MaxDelaySeconds) break;
                    x.Skip = true; x.Value = null; b = 0;
                }
                used += b;
                batch.Add(x);
            }
            _pending.RemoveRange(0, i);
            var msgs = new List<Dictionary<string, string>>();
            for (int s = 0; s < batch.Count; s += Decisions.MaxItems)
                msgs.Add(Decisions.Encode(Epoch, batch, s, System.Math.Min(Decisions.MaxItems, batch.Count - s)));
            foreach (var x in batch) { var c = Counters(x.Domain); c.Sent++; if (x.Skip) c.Skipped++; }
            return msgs;
        }

        public int Pending { get { return _pending.Count; } }

        /// <summary>
        /// The host loads, or sends a save for loading: the epoch goes up and the message carries the occurrence table.
        /// Items not yet sent keep the epoch they were decided in (they belong to the world before).
        /// </summary>
        public Dictionary<string, string> NewEpoch(string loads)
        {
            Epoch++;
            return EpochMessage(loads);
        }

        /// <summary>The current epoch and table (on Welcome: loads = "").</summary>
        public Dictionary<string, string> EpochMessage(string loads)
        {
            // Pending items get their seq already; the joined copy's seq check expects the first one not yet sent.
            long next = _pending.Count > 0 ? _pending[0].Seq : NextSeq;
            return Decisions.EncodeEpoch(Epoch, next, loads, _occ);
        }

        public long Occurrences(string domain, string subject) { long n; _occ.TryGetValue(Decisions.TableKey(domain, subject), out n); return n; }

        /// <summary>A copy of the occurrence table as it is now (kept with a save made now).</summary>
        public Dictionary<string, long> Table() { return new Dictionary<string, long>(_occ); }

        readonly Dictionary<string, Dictionary<string, long>> _saveTables = new Dictionary<string, Dictionary<string, long>>();
        readonly List<string> _saveOrder = new List<string>();
        public const int MaxSaveTables = 16;

        /// <summary>
        /// The occurrence table of a save file as it was when that save was made (key: the file and its write time). An
        /// older save sent later (a fallback, the save kept ready) goes with this table, not with the host's count now:
        /// the joined copy that loads it runs again the events since, and counts them from the save's table.
        /// </summary>
        public void NoteSave(string key, Dictionary<string, long> table)
        {
            if (string.IsNullOrEmpty(key) || table == null) return;
            if (!_saveTables.ContainsKey(key)) _saveOrder.Add(key);
            _saveTables[key] = new Dictionary<string, long>(table);
            while (_saveOrder.Count > MaxSaveTables) { _saveTables.Remove(_saveOrder[0]); _saveOrder.RemoveAt(0); }
        }

        /// <summary>The table kept for a save file, or null when none was kept.</summary>
        public Dictionary<string, long> SavedTable(string key)
        {
            Dictionary<string, long> t;
            return key != null && _saveTables.TryGetValue(key, out t) ? t : null;
        }

        /// <summary>
        /// A save goes out for loading: the epoch goes up and the message carries <paramref name="table"/> (the save's
        /// own table). Null: the save's table is not known; the message says so ("u") and carries none, so the joined copy
        /// does not take a table that does not belong to the save it loads.
        /// </summary>
        public Dictionary<string, string> NewEpochFor(Dictionary<string, long> table, string loads)
        {
            Epoch++;
            long next = _pending.Count > 0 ? _pending[0].Seq : NextSeq;
            Dictionary<string, string> v = Decisions.EncodeEpoch(Epoch, next, loads, table);
            if (table == null) v["u"] = "1";
            return v;
        }
    }

    /// <summary>What a joined copy does with an event it reached.</summary>
    public enum DecisionVerdict { Use, Hold, RollOwn }

    public struct DecisionAnswer
    {
        public DecisionVerdict Verdict;
        public string Value;
        public long Occ;
        /// <summary>Why this copy rolls its own: "cannot wait", "waited", "host skipped".</summary>
        public string Why;
    }

    /// <summary>Test self-checks only (the fuzz case's planted bugs); nothing in the mod sets it.</summary>
    internal enum DecisionMutant { None, Fifo, EvictOldest, LateReused }

    /// <summary>
    /// A joined copy's side: host results by (domain, subject, occurrence), this copy's own count of each subject, its
    /// own rolls (to compare a late host result with), and one wait-or-roll-own policy for every call site (design 3.2).
    /// A result is used only for its own occurrence, never for the next one; a late result is compared and dropped.
    /// When a domain's store is full, the result furthest ahead goes, so nothing shifts.
    /// </summary>
    public sealed class DecisionStore
    {
        sealed class Res { public string Value; public bool Skip; public long Epoch, Seq; }
        sealed class Subj
        {
            public string Domain, Subject;
            public long Next;
            public long HeldOcc = -1; public double HeldSince, HeldLast;
            public int LateDiffRun;
            public long LastLateOcc = -1;
            public readonly SortedDictionary<long, Res> Early = new SortedDictionary<long, Res>();
            public readonly SortedDictionary<long, string> Own = new SortedDictionary<long, string>();   // null: rolled own, value not told
        }
        readonly Dictionary<string, Subj> _s = new Dictionary<string, Subj>();
        readonly Dictionary<string, DecisionCounters> _c = new Dictionary<string, DecisionCounters>();
        readonly Dictionary<string, int> _waiting = new Dictionary<string, int>(), _owns = new Dictionary<string, int>();
        readonly int _cap;
        long _lastSeq = -1;
        bool _seqKnown;

        /// <summary>The epoch this copy is in: results from before it are stale.</summary>
        public long Epoch { get; private set; }
        /// <summary>An epoch announced for a save this copy will load: results from it wait until <see cref="Loaded"/>.</summary>
        public long PendingEpoch { get; private set; }
        Dictionary<string, long> _pendingTable;
        bool _pendingCut, _pendingUnknown;
        /// <summary>
        /// This copy loaded a save whose occurrence table the host did not know (an older save sent as a fallback): its
        /// counts cannot be paired with the host's, so until a save with a table is loaded every event rolls its own at
        /// once and the host's results are dropped (counted as unsynced, not as late or drift).
        /// </summary>
        public bool Unsynced { get; private set; }

        /// <summary>
        /// Drift rule (design 3.2): this many late-differs in a row for a subject make the copy take the host's count.
        /// 0 = off (counted in DriftSeen only). The value is an open question for the owner: a copy that legitimately
        /// runs ahead of the host also gets late results that differ, and rebasing it would shift it.
        /// </summary>
        public int DriftThreshold;
        public const int DefaultCap = 512, MaxOwnPerDomain = 512;
        internal DecisionMutant Mutant;
        /// <summary>Test hook: (domain, evicted distance ahead, furthest distance kept) on each eviction.</summary>
        public System.Action<string, long, long> OnEvict;
        /// <summary>Log lines (gated per domain).</summary>
        public System.Action<string> Log;
        readonly DecisionLog _log = new DecisionLog();

        public DecisionStore() : this(DefaultCap) { }
        public DecisionStore(int capPerDomain) { _cap = capPerDomain < 1 ? 1 : capPerDomain; Epoch = 0; PendingEpoch = -1; }

        public DecisionCounters Counters(string domain)
        {
            DecisionCounters c;
            if (!_c.TryGetValue(domain ?? "", out c)) _c[domain ?? ""] = c = new DecisionCounters();
            return c;
        }
        public IEnumerable<string> Domains { get { return _c.Keys; } }

        Subj Get(string domain, string subject)
        {
            string k = Decisions.TableKey(domain, subject);
            Subj s;
            if (!_s.TryGetValue(k, out s)) _s[k] = s = new Subj { Domain = domain, Subject = subject };
            return s;
        }
        void Say(string domain, string subject, long occ, string what)
        {
            if (Log != null && _log.Should(domain)) Log(Decisions.Line(domain, subject, occ, what));
        }
        static void Add(Dictionary<string, int> d, string k, int n) { int x; d.TryGetValue(k, out x); d[k] = x + n; }

        /// <summary>Results waiting in a domain (all domains with null).</summary>
        public int Waiting(string domain)
        {
            int n = 0;
            if (domain != null) { _waiting.TryGetValue(domain, out n); return n; }
            foreach (int x in _waiting.Values) n += x;
            return n;
        }
        public int OwnKept(string domain) { int n; _owns.TryGetValue(domain ?? "", out n); return n; }
        /// <summary>This copy's next occurrence of a subject.</summary>
        public long Next(string domain, string subject) { Subj s; return _s.TryGetValue(Decisions.TableKey(domain, subject), out s) ? s.Next : 0; }

        /// <summary>A message's items arrived (in the host's order).</summary>
        public void Arrive(long epoch, List<DecisionItem> items)
        {
            if (items == null) return;
            foreach (var x in items) Arrive(x);
        }

        public void Arrive(DecisionItem x)
        {
            if (x == null || string.IsNullOrEmpty(x.Domain) || string.IsNullOrEmpty(x.Subject)) return;
            DecisionCounters c = Counters(x.Domain);
            if (_seqKnown && x.Seq <= _lastSeq) { c.Dup++; return; }
            if (_seqKnown && x.Seq > _lastSeq + 1) c.Gaps += (int)System.Math.Min(int.MaxValue, x.Seq - _lastSeq - 1);
            _lastSeq = x.Seq; _seqKnown = true;
            c.Received++;
            if (x.Epoch < Epoch) { c.Stale++; Say(x.Domain, x.Subject, x.Occ, "from epoch " + x.Epoch + " (this copy is in " + Epoch + "): dropped"); return; }
            if (Unsynced && (PendingEpoch < 0 || x.Epoch < PendingEpoch)) { c.Unsynced++; return; }
            Subj s = Get(x.Domain, x.Subject);
            if (x.Occ < s.Next && (PendingEpoch < 0 || x.Epoch < PendingEpoch))
            {
                string mine;
                if (s.Own.TryGetValue(x.Occ, out mine))
                {
                    s.Own.Remove(x.Occ); Add(_owns, x.Domain, -1);
                    if (Mutant == DecisionMutant.LateReused && !x.Skip) { Keep(s, c, s.Next, x); return; }
                    if (x.Skip) { c.HostSkipped++; return; }
                    if (mine == null) { c.LateUnseen++; Say(x.Domain, x.Subject, x.Occ, "came after this copy rolled its own: dropped"); return; }
                    if (mine == x.Value) { c.LateSame++; s.LateDiffRun = 0; Say(x.Domain, x.Subject, x.Occ, "came after this copy rolled its own (same " + mine + "): dropped"); return; }
                    c.LateDiffers++;
                    Say(x.Domain, x.Subject, x.Occ, "came after this copy rolled its own: host " + x.Value + ", here " + mine + ": dropped");
                    s.LateDiffRun = s.LastLateOcc == x.Occ - 1 || s.LateDiffRun == 0 ? s.LateDiffRun + 1 : 1;
                    s.LastLateOcc = x.Occ;
                    if (DriftThreshold > 0 ? s.LateDiffRun >= DriftThreshold : s.LateDiffRun == 3) Drift(s, c, x.Occ + 1);
                    return;
                }
                c.Expired++;
                return;
            }
            Keep(s, c, x.Occ, x);
        }

        void Drift(Subj s, DecisionCounters c, long hostNext)
        {
            if (DriftThreshold <= 0) { c.DriftSeen++; s.LateDiffRun = 0; Say(s.Domain, s.Subject, s.Next, "late results differ " + 3 + " times in a row (drift rule off: counted only)"); return; }
            List<long> drop = null;
            foreach (long o in s.Own.Keys) if (o >= hostNext) (drop ?? (drop = new List<long>())).Add(o);
            if (drop != null) foreach (long o in drop) { s.Own.Remove(o); Add(_owns, s.Domain, -1); }
            Say(s.Domain, s.Subject, s.Next, "takes the host's count " + hostNext + " (" + DriftThreshold + " late results in a row differed)");
            s.Next = hostNext; s.LateDiffRun = 0; s.HeldOcc = -1;
            c.Rebased++;
        }

        void Keep(Subj s, DecisionCounters c, long occ, DecisionItem x)
        {
            if (s.Early.ContainsKey(occ)) { c.Dup++; return; }
            s.Early[occ] = new Res { Value = x.Value, Skip = x.Skip, Epoch = x.Epoch, Seq = x.Seq };
            Add(_waiting, s.Domain, 1);
            c.Early++;
            if (Waiting(s.Domain) > _cap) Evict(s.Domain, c);
        }

        /// <summary>The domain is full: the result furthest ahead of its subject's count goes (never the next one needed).</summary>
        void Evict(string domain, DecisionCounters c)
        {
            Subj far = null; long farOcc = -1, farDist = long.MinValue, near = long.MaxValue; Subj nearS = null; long nearOcc = -1;
            foreach (var s in _s.Values)
            {
                if (s.Domain != domain) continue;
                foreach (long o in s.Early.Keys)
                {
                    long d = o - s.Next;
                    if (d > farDist) { farDist = d; far = s; farOcc = o; }
                    if (d < near) { near = d; nearS = s; nearOcc = o; }
                }
            }
            if (far == null) return;
            bool oldest = Mutant == DecisionMutant.EvictOldest;
            Subj vs = oldest ? nearS : far; long vo = oldest ? nearOcc : farOcc; long vd = oldest ? near : farDist;
            vs.Early.Remove(vo); Add(_waiting, domain, -1);
            c.Evicted++;
            Say(domain, vs.Subject, vo, "store full (" + _cap + "): the result furthest ahead is dropped");
            if (OnEvict != null) OnEvict(domain, vd, farDist);
        }

        /// <summary>
        /// This copy reached an event of a subject. <paramref name="canWait"/>: the call site can hold the event (and asks
        /// again next frame) for up to <paramref name="waitSeconds"/>. A RollOwn answer has used the occurrence: the site
        /// rolls and tells the value with <see cref="Own"/>.
        /// </summary>
        public DecisionAnswer Ask(string domain, string subject, bool canWait, double waitSeconds, double now)
        {
            Subj s = Get(domain, subject);
            DecisionCounters c = Counters(domain);
            long occ = s.Next;
            Res r = null;
            bool fifo = Mutant == DecisionMutant.Fifo;
            if (Unsynced)
            {
                s.Next++; s.HeldOcc = -1;
                c.Own++;   // Unsynced counts the host's results dropped (it stays in the sent-ledger)
                Say(domain, subject, occ, "this copy loaded a save without the host's table: it rolls its own until the next save with one");
                return new DecisionAnswer { Verdict = DecisionVerdict.RollOwn, Occ = occ, Why = "unsynced" };
            }
            long at = occ;
            if (fifo) { foreach (var kv in s.Early) if (Usable(kv.Value)) { at = kv.Key; break; } }
            if (s.Early.TryGetValue(at, out r) && !Usable(r)) r = null;
            if (r != null)
            {
                s.Early.Remove(at); Add(_waiting, domain, -1);
                s.Next++; s.HeldOcc = -1;
                if (r.Skip)
                {
                    c.HostSkipped++; c.Own++;
                    KeepOwn(s, occ, null, true);
                    Say(domain, subject, occ, "the host could not send it: this copy rolls its own");
                    return new DecisionAnswer { Verdict = DecisionVerdict.RollOwn, Occ = occ, Why = "host skipped" };
                }
                c.Used++;
                return new DecisionAnswer { Verdict = DecisionVerdict.Use, Value = r.Value, Occ = occ };
            }
            if (canWait && waitSeconds > 0)
            {
                // A hold whose site stopped asking for longer than the wait (the event went away and came back) starts afresh.
                if (s.HeldOcc != occ || now - s.HeldLast > waitSeconds || now < s.HeldLast) { s.HeldOcc = occ; s.HeldSince = now; }
                s.HeldLast = now;
                if (now - s.HeldSince < waitSeconds) { c.Held++; return new DecisionAnswer { Verdict = DecisionVerdict.Hold, Occ = occ }; }
                c.TimedOut++;
            }
            s.Next++; s.HeldOcc = -1;
            c.Own++;
            KeepOwn(s, occ, null, false);
            Say(domain, subject, occ, canWait ? "no host result after " + waitSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " s: this copy rolls its own" : "no host result yet: this copy rolls its own");
            return new DecisionAnswer { Verdict = DecisionVerdict.RollOwn, Occ = occ, Why = canWait ? "waited" : "cannot wait" };
        }

        /// <summary>
        /// This copy ran an event of a subject without asking (its feature switch is off): the occurrence is counted, and a
        /// host result for it is dropped unused (counted as expired). No log line, no own roll kept.
        /// </summary>
        public void Pass(string domain, string subject)
        {
            Subj s = Get(domain, subject);
            Res r;
            if (s.Early.TryGetValue(s.Next, out r)) { s.Early.Remove(s.Next); Add(_waiting, domain, -1); Counters(domain).Expired++; }
            s.Next++; s.HeldOcc = -1;
        }

        /// <summary>
        /// Subjects of a domain whose next occurrence has its host result here and usable (design step 6: a domain whose
        /// events happen on the host only, such as "trigger", is drained by the joined copy as results arrive, instead
        /// of asked at an event of its own). In the order the subjects were first seen.
        /// </summary>
        public List<string> ReadySubjects(string domain) { return ReadySubjects(domain, new List<string>()); }

        /// <summary>The same into a list the caller keeps (cleared first), so a check every frame allocates nothing
        /// (design docs/design/efficiency.md stage 3).</summary>
        public List<string> ReadySubjects(string domain, List<string> ready)
        {
            ready.Clear();
            Res r;
            foreach (var s in _s.Values)
                if (s.Domain == domain && s.Early.TryGetValue(s.Next, out r) && Usable(r)) ready.Add(s.Subject);
            return ready;
        }

        /// <summary>How many of this copy's next runs of a subject have their host result here, in a row (a skip ends the row).</summary>
        public int ReadyFor(string domain, string subject)
        {
            Subj s;
            if (!_s.TryGetValue(Decisions.TableKey(domain, subject), out s)) return 0;
            int n = 0; Res r;
            for (long o = s.Next; s.Early.TryGetValue(o, out r) && Usable(r) && !r.Skip; o++) n++;
            return n;
        }

        /// <summary>
        /// This copy loaded a save no epoch was announced for (not the host's save sent for loading): results waiting from
        /// before and its own rolls belong to the world before, so they go (#429: cleared on load). Counts stay: there is
        /// no table to take; the next save from the host brings one.
        /// </summary>
        public void LoadedUnannounced()
        {
            foreach (var s in _s.Values)
            {
                Add(_owns, s.Domain, -s.Own.Count); s.Own.Clear(); s.HeldOcc = -1; s.LateDiffRun = 0;
                if (s.Early.Count == 0) continue;
                Counters(s.Domain).Expired += s.Early.Count; Add(_waiting, s.Domain, -s.Early.Count); s.Early.Clear();
            }
        }

        bool Usable(Res r) { return PendingEpoch < 0 || r.Epoch < PendingEpoch; }

        void KeepOwn(Subj s, long occ, string value, bool skipped)
        {
            if (skipped) return;   // the host has nothing more to send for it
            if (OwnKept(s.Domain) >= MaxOwnPerDomain)
            {
                // Comparisons only: the oldest own roll of the domain goes (its host result, if it comes, counts as expired).
                Subj os = null; long oo = 0, od = long.MaxValue;
                foreach (var x in _s.Values)
                    if (x.Domain == s.Domain)
                        foreach (long k in x.Own.Keys) { if (k - x.Next < od) { os = x; oo = k; od = k - x.Next; } break; }
                if (os != null) { os.Own.Remove(oo); Add(_owns, s.Domain, -1); }
            }
            if (!s.Own.ContainsKey(occ)) Add(_owns, s.Domain, 1);
            s.Own[occ] = value;
        }

        /// <summary>The value this copy rolled for an occurrence it rolled its own (compared when the host's comes late).</summary>
        public void Own(string domain, string subject, long occ, string value)
        {
            Subj s;
            if (!_s.TryGetValue(Decisions.TableKey(domain, subject), out s) || !s.Own.ContainsKey(occ)) return;
            s.Own[occ] = value;
        }

        /// <summary>The host's result could not be applied here (a natural 1 or 20, the unit is not a candidate): kept own, counted.</summary>
        public void Unforced(string domain, string subject, long occ, string why)
        {
            Counters(domain).Unforced++;
            Say(domain, subject, occ, "the host's result cannot be used here (" + why + "): this copy keeps its own");
        }

        /// <summary>
        /// The host's epoch message. <paramref name="willLoad"/>: this copy will load the save it goes with; until
        /// <see cref="Loaded"/>, results of that epoch wait. Otherwise nothing changes (occurrence counts go on across
        /// epochs, so results stay paired); on a Welcome in the same epoch the table is compared for the report only.
        /// </summary>
        public void Announce(long epoch, long nextSeq, Dictionary<string, long> table, bool cut, bool willLoad, bool welcome, bool unknown = false)
        {
            if (welcome)
            {
                // A new link: a save that was on its way with the old one will not be loaded.
                PendingEpoch = -1; _pendingTable = null; _pendingUnknown = false;
                // A new link: results sent while there was none are gaps; the host's seq goes on from here.
                if (_seqKnown && nextSeq > _lastSeq + 1) Counters("").Gaps += (int)System.Math.Min(int.MaxValue, nextSeq - _lastSeq - 1);
                _lastSeq = nextSeq - 1; _seqKnown = true;
            }
            if (willLoad) { PendingEpoch = epoch; _pendingTable = unknown ? null : table; _pendingCut = cut; _pendingUnknown = unknown; return; }
            // Not loading: occurrence counts go on across epochs and this copy's world did not change, so its waiting
            // results stay good; the epoch is taken when it loads one.
            if (table != null && welcome && epoch == Epoch && !Unsynced)
                foreach (var kv in table)
                {
                    Subj s;
                    if (_s.TryGetValue(kv.Key, out s) && s.Next > kv.Value) { Counters(s.Domain).DriftSeen++; Say(s.Domain, s.Subject, s.Next, "this copy counts more than the host (" + kv.Value + ") on joining again: counted only"); }
                }
        }

        void Raise(long epoch)
        {
            Epoch = epoch;
            foreach (var s in _s.Values)
            {
                List<long> old = null;
                foreach (var kv in s.Early) if (kv.Value.Epoch < epoch) (old ?? (old = new List<long>())).Add(kv.Key);
                if (old == null) continue;
                foreach (long o in old) { s.Early.Remove(o); Add(_waiting, s.Domain, -1); Counters(s.Domain).Expired++; }
            }
        }

        /// <summary>
        /// This copy loaded the save of the epoch announced last: it takes over the host's table, drops results from
        /// before that epoch and results for occurrences now passed, and forgets its own rolls (their results are of the
        /// world before the load). Without an announcement it only forgets its own rolls and holds.
        /// </summary>
        public void Loaded()
        {
            foreach (var s in _s.Values) { Add(_owns, s.Domain, -s.Own.Count); s.Own.Clear(); s.HeldOcc = -1; s.LateDiffRun = 0; }
            if (PendingEpoch < 0) return;
            long e = PendingEpoch; var table = _pendingTable; bool cut = _pendingCut, unknown = _pendingUnknown;
            PendingEpoch = -1; _pendingTable = null; _pendingUnknown = false;
            Raise(e);
            if (unknown)
            {
                // The save's table is not known: no count here can be paired with the host's. Results waiting go
                // (expired); every event rolls its own until a save with a table is loaded.
                foreach (var s in _s.Values)
                {
                    if (s.Early.Count == 0) continue;
                    Counters(s.Domain).Expired += s.Early.Count; Add(_waiting, s.Domain, -s.Early.Count); s.Early.Clear();
                }
                if (!Unsynced && Log != null) Log("Co-op: host decisions: the save of epoch " + e + " came without its table (an older save): this copy rolls its own until the next save with one");
                Unsynced = true;
                return;
            }
            if (Unsynced && Log != null) Log("Co-op: host decisions: the save of epoch " + e + " brings the host's table: results are paired again");
            Unsynced = false;
            if (table != null)
            {
                foreach (var kv in table)
                {
                    int bar = kv.Key.IndexOf('|');
                    if (bar <= 0) continue;
                    Get(kv.Key.Substring(0, bar), kv.Key.Substring(bar + 1)).Next = kv.Value;
                }
                if (!cut) foreach (var kv in _s) if (!table.ContainsKey(kv.Key)) kv.Value.Next = 0;
            }
            foreach (var s in _s.Values)
            {
                List<long> old = null;
                foreach (long o in s.Early.Keys) { if (o >= s.Next) break; (old ?? (old = new List<long>())).Add(o); }
                if (old == null) continue;
                foreach (long o in old) { s.Early.Remove(o); Add(_waiting, s.Domain, -1); Counters(s.Domain).Expired++; }
            }
        }

        /// <summary>The save announced for loading will not be loaded now: results of its epoch are no longer held back.</summary>
        public void CancelLoad()
        {
            if (PendingEpoch < 0) return;
            if (Log != null) Log("Co-op: host decisions: the save of epoch " + PendingEpoch + " is not loaded now; this copy stays in epoch " + Epoch);
            PendingEpoch = -1; _pendingTable = null; _pendingUnknown = false;
        }

        /// <summary>Session stopped: everything goes, counters too.</summary>
        public void Forget()
        {
            _s.Clear(); _c.Clear(); _waiting.Clear(); _owns.Clear();
            _seqKnown = false; _lastSeq = -1; Epoch = 0; PendingEpoch = -1; _pendingTable = null; _pendingUnknown = false; Unsynced = false;
        }

        /// <summary>The summary line when lateDiffers, rebased, stale or gaps grew since the last call (once a minute by the caller), else null.</summary>
        public string Summary(Dictionary<string, int> last)
        {
            var b = new StringBuilder();
            foreach (var kv in _c)
            {
                DecisionCounters c = kv.Value;
                int sig = c.LateDiffers + c.Rebased + c.Stale + c.Gaps, was;
                last.TryGetValue(kv.Key, out was);
                if (sig == was) continue;
                last[kv.Key] = sig;
                b.Append(b.Length == 0 ? "" : "; ").Append(kv.Key == "" ? "link" : kv.Key).Append(": used ").Append(c.Used).Append(", own ").Append(c.Own)
                 .Append(", lateDiffers ").Append(c.LateDiffers).Append(", rebased ").Append(c.Rebased).Append(", stale ").Append(c.Stale).Append(", gaps ").Append(c.Gaps);
            }
            return b.Length == 0 ? null : "Co-op: host decisions: " + b;
        }
    }
}
