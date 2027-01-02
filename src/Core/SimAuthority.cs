using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TwoPointCoop.Core
{
    // Game-free bookkeeping for host-authoritative simulation outcomes (docs/BRIDGE.md, "Sim outcomes"). Every copy runs its own
    // simulation; the host decides each outcome that changes what exists or what is counted (treatment result, death, rage quit,
    // departure, resignation, research completion, objective/challenge end, stars). A client blocks its own outcome and takes the
    // host's. These classes hold the client-side state that decides WHAT to do when the host's outcome and the local sim meet in
    // either order; the bridge (src/Mod/Bridge/Sim) only reads and writes the game. Tests: tests/SimAuthorityTest.cs.

    /// <summary>Treatment outcome values (same numbers as the game's Treatment.Outcome).</summary>
    public static class TreatOutcome
    {
        public const int Unknown = 0, Cured = 1, Ineffective = 2, Death = 3;
        public static string Name(int o) { switch (o) { case Cured: return "cured"; case Ineffective: return "ineffective"; case Death: return "death"; default: return "unknown"; } }
    }

    /// <summary>What the client must do when the host's treatment outcome arrives.</summary>
    public enum TreatFix
    {
        /// <summary>Nothing: the local treatment already used the host's outcome.</summary>
        None,
        /// <summary>The patient has not been treated here yet: set its pending outcome to the host's (the game then uses it).</summary>
        SetPending,
        /// <summary>Treated here with a survivable outcome, the host's patient died: kill it here.</summary>
        Kill,
        /// <summary>Treated here with death, the host's patient survived: cancel the dying here (if it is not dead yet) and send it out.</summary>
        Survive,
        /// <summary>Both survived but with different results (cured vs ineffective): only the labels change.</summary>
        Relabel,
    }

    /// <summary>
    /// Client: the host's treatment outcomes per patient NetId, and what the local sim did. The host rolls the outcome early, while its
    /// doctor runs the treatment (src/Mod/Bridge/Sim/SimTreatFlow.cs; the game itself rolls only at the end), and sends it; a client's
    /// treatment end waits a bounded time for it, and the outcome that the game applies at the end of the treatment is the host's when
    /// it has arrived by then (Patient.PendingTreatmentOutcome); otherwise the client's own roll is applied and corrected. When the host's arrives after the local end, <see cref="OnHost"/> says how
    /// to correct. The latest host outcome for a patient wins (a re-treatment after an interruption rolls again).
    /// </summary>
    public sealed class TreatmentBook
    {
        readonly Dictionary<int, int> _host = new Dictionary<int, int>();
        readonly Dictionary<int, int> _rolled = new Dictionary<int, int>();
        readonly Dictionary<int, int> _treated = new Dictionary<int, int>();
        readonly Dictionary<int, double> _hostAt = new Dictionary<int, double>();
        readonly HashSet<int> _caughtUp = new HashSet<int>();
        readonly Dictionary<int, int> _hostDone = new Dictionary<int, int>();
        public int HostFirst, LocalFirst, Corrected, Agreed;
        /// <summary>Sweep 35 (S35-T1): treatments that ended here early because the host's had ended first (the client's session was
        /// made due when the host's frames showed the patient treated), and patients the host despawned after its treatment ended
        /// while this copy had not treated them (still queuing, walking or waiting here: the host's departure came first).</summary>
        public int CaughtUp, HostEnded;

        /// <summary>The host's outcome for this patient, or -1 when none has arrived.</summary>
        public int HostOutcome(int patient) { int o; return _host.TryGetValue(patient, out o) ? o : -1; }

        /// <summary>When the host's outcome arrived (the caller's clock, e.g. game time), or -1 when none has, or it came without a time.</summary>
        public double HostAt(int patient) { double t; return _hostAt.TryGetValue(patient, out t) ? t : -1; }

        /// <summary>The host's outcome, but only when it arrived after <paramref name="since"/> (a re-treatment must not reuse the
        /// outcome of an earlier session); -1 otherwise.</summary>
        public int HostOutcomeSince(int patient, double since)
        {
            // S36-R1: once the host's frames showed the patient treated ("tdn"), its treatment is over for good (Patient.Treated runs
            // once), so that outcome is the one for every session here, also one that restarted after the host's outcome arrived
            int done;
            if (_hostDone.TryGetValue(patient, out done)) return done;
            int o = HostOutcome(patient);
            double at;
            if (o < 0 || since < 0 || !_hostAt.TryGetValue(patient, out at)) return o;   // no session end, or no arrival time: it counts
            return at > since ? o : -1;
        }

        /// <summary>The client's own roll at treatment start (used only until the host's arrives).</summary>
        public void Rolled(int patient, int outcome) { _rolled[patient] = outcome; }
        public int RolledOutcome(int patient) { int o; return _rolled.TryGetValue(patient, out o) ? o : -1; }

        /// <summary>The client's game applied this outcome (Patient.Treated ran). Returns the correction needed right away when the
        /// host's outcome was already known and differs (it should not, the game used it; a stale pending value can still slip through).</summary>
        public TreatFix Treated(int patient, int outcome)
        {
            _treated[patient] = outcome;
            bool caughtUp = _caughtUp.Remove(patient);
            int h = HostOutcome(patient);
            if (h < 0) { LocalFirst++; return TreatFix.None; }
            if (h == outcome) { if (caughtUp) CaughtUp++; else HostFirst++; return TreatFix.None; }
            Corrected++;
            return Fix(outcome, h);
        }

        public int TreatedOutcome(int patient) { int o; return _treated.TryGetValue(patient, out o) ? o : -1; }

        /// <summary>This copy's treatment session of the patient was made due now because the host's treatment had ended (S35-T1);
        /// the coming <see cref="Treated"/> counts as "caught up" instead of "host first".</summary>
        public void MarkCaughtUp(int patient) { _caughtUp.Add(patient); }

        /// <summary>The host's frames show the patient treated with this outcome (its "tdn", S35-T1): final, see <see cref="HostOutcomeSince"/>.</summary>
        public void HostDone(int patient, int outcome) { if (outcome > 0) _hostDone[patient] = outcome; }

        /// <summary>The outcome the host's frames showed for the patient, or -1.</summary>
        public int HostDoneOutcome(int patient) { int o; return _hostDone.TryGetValue(patient, out o) ? o : -1; }

        /// <summary>The host despawned a patient whose treatment had ended on the host while it was never treated here (S35-T1).</summary>
        public void EndedByHost(int patient) { HostEnded++; }

        /// <summary>The host's outcome arrived.</summary>
        public TreatFix OnHost(int patient, int hostOutcome, double at)
        {
            TreatFix f = OnHost(patient, hostOutcome);
            _hostAt[patient] = at;
            return f;
        }

        public TreatFix OnHost(int patient, int hostOutcome)
        {
            _host[patient] = hostOutcome;
            _hostAt.Remove(patient);
            int local;
            if (!_treated.TryGetValue(patient, out local)) return TreatFix.SetPending;
            if (local == hostOutcome) { Agreed++; return TreatFix.None; }
            Corrected++;
            _treated[patient] = hostOutcome;
            return Fix(local, hostOutcome);
        }

        static TreatFix Fix(int local, int host)
        {
            if (host == TreatOutcome.Death) return TreatFix.Kill;
            if (local == TreatOutcome.Death) return TreatFix.Survive;
            return TreatFix.Relabel;
        }

        /// <summary>S51-1, client slow.treated: the outcome to list for a patient, or -1 to leave it out. <paramref name="hostShown"/> is
        /// the outcome the host's frames show as counted in its own digest ("tx", sent only once settled there), or -1. Not shown by the
        /// host: left out (a client never runs ahead). Treated here: this copy's outcome (a different one reads as different until the
        /// correction lands). Not treated here (no session here yet, or the host's treatment ended first and this copy's session never
        /// ran or has not ended): the host's outcome, so the digest agrees; when this copy's session ends later it lists the same patient
        /// once, with its own (the host's) outcome, never twice.</summary>
        public static int DigestOutcome(int local, int hostShown)
        {
            if (hostShown <= TreatOutcome.Unknown) return -1;
            return local > TreatOutcome.Unknown ? local : hostShown;
        }

        /// <summary>The patient is gone (despawned): drop everything about it.</summary>
        public void Forget(int patient) { _host.Remove(patient); _hostAt.Remove(patient); _rolled.Remove(patient); _treated.Remove(patient); _caughtUp.Remove(patient); _hostDone.Remove(patient); }
        public void Clear() { _host.Clear(); _hostAt.Clear(); _rolled.Clear(); _treated.Clear(); _caughtUp.Clear(); _hostDone.Clear(); }
        public int Count { get { return Math.Max(_host.Count, Math.Max(_rolled.Count, _treated.Count)); } }
        public string Report() { return "treatments: host first " + HostFirst + ", caught up " + CaughtUp + ", local first " + LocalFirst + ", agreed late " + Agreed + ", corrected " + Corrected + ", ended by the host first " + HostEnded; }
    }

    /// <summary>
    /// Client: characters whose local sim tried to remove them (left the map, died, tunnelled) while the host still has them. They are
    /// parked (hidden, behaviour stopped) until the host's despawn arrives. Fallbacks, so nothing stays parked forever: a parked id the
    /// host's entity frames have not listed for <see cref="AbsentFrames"/> frames in a row is released for local removal (the despawn was
    /// missed), and one parked for longer than <see cref="MaxParkSeconds"/> is released too (logged: the host kept it much longer).
    /// Ids the host despawned are remembered (bounded) so a late entity frame cannot recreate them.
    /// </summary>
    public sealed class DepartureBook
    {
        sealed class Entry { public double Since; public int Absent; public string Why; public bool Framed; }
        readonly Dictionary<int, Entry> _parked = new Dictionary<int, Entry>();
        readonly HashSet<int> _tomb = new HashSet<int>();
        readonly Queue<int> _tombOrder = new Queue<int>();
        public int AbsentFrames = 3;
        public double MaxParkSeconds = 180;
        public int TombCap = 4096;
        public int ParkedTotal, ReleasedAbsent, ReleasedTimeout, Despawned;

        /// <summary>Park a character; false when it is already parked or the host already despawned it (then remove it now).</summary>
        public bool Park(int id, double now, string why)
        {
            if (id <= 0 || _tomb.Contains(id)) return false;
            if (_parked.ContainsKey(id)) return false;
            _parked[id] = new Entry { Since = now, Why = why ?? "" };
            ParkedTotal++;
            return true;
        }

        public bool IsParked(int id) { return _parked.ContainsKey(id); }
        public string ParkReason(int id) { Entry p; return _parked.TryGetValue(id, out p) ? p.Why : null; }
        public int ParkedCount { get { return _parked.Count; } }
        public IEnumerable<int> ParkedIds { get { return _parked.Keys; } }

        /// <summary>The host despawned this id: it is no longer parked and may never be recreated by an entity frame.</summary>
        public void Despawn(int id)
        {
            if (id <= 0) return;
            if (_parked.Remove(id)) Despawned++;
            if (_tomb.Add(id))
            {
                _tombOrder.Enqueue(id);
                while (_tombOrder.Count > TombCap) _tomb.Remove(_tombOrder.Dequeue());
            }
        }

        public bool IsTombstoned(int id) { return _tomb.Contains(id); }

        /// <summary>A full host entity frame (all NetIds of the kinds that frames carry). Returns parked ids to remove locally now.</summary>
        public List<int> HostFrame(ICollection<int> hostIds, double now)
        {
            var release = new List<int>();
            foreach (var kv in _parked)
            {
                if (hostIds != null && hostIds.Contains(kv.Key)) { kv.Value.Absent = 0; kv.Value.Framed = true; }
                else if (++kv.Value.Absent >= AbsentFrames) { release.Add(kv.Key); ReleasedAbsent++; continue; }
                if (now - kv.Value.Since > MaxParkSeconds) { release.Add(kv.Key); ReleasedTimeout++; }
            }
            foreach (int id in release) _parked.Remove(id);
            return release;
        }

        /// <summary>Without entity frames (characters frames do not carry, e.g. ghosts): release what waited too long. Ids a host frame
        /// has listed are left to <see cref="HostFrame"/>, which knows whether the host still has them.</summary>
        public List<int> Expired(double now)
        {
            var release = _parked.Where(kv => !kv.Value.Framed && now - kv.Value.Since > MaxParkSeconds).Select(kv => kv.Key).ToList();
            foreach (int id in release) { _parked.Remove(id); ReleasedTimeout++; }
            return release;
        }

        public void Clear() { _parked.Clear(); _tomb.Clear(); _tombOrder.Clear(); }
        public string Report() { return "departures: parked " + ParkedTotal + " (now " + _parked.Count + "), host despawned " + Despawned + ", released (host frames lost it) " + ReleasedAbsent + ", released (timeout) " + ReleasedTimeout; }
    }

    /// <summary>The people.patients digest count of stream patients (spawned by host decisions), the same on every copy at the same
    /// applied decision. A client that released a parked patient the host still has (park limit) destroys it and recreates it from the
    /// next host frame; until then it is "returning" and still counted, as the host still counts it (PC marathon run 320: one strike,
    /// host=29 here=28, in that gap). Patients made from frames alone (no spawn decision seen) are not counted.</summary>
    public static class StreamPatients
    {
        public static int Count(IEnumerable<int> liveIds, ICollection<int> frameMade, ICollection<int> returning)
        {
            int n = 0;
            var live = new HashSet<int>();
            foreach (int id in liveIds)
            {
                if (id == 0 || !live.Add(id)) continue;
                if (frameMade != null && frameMade.Contains(id) && (returning == null || !returning.Contains(id))) continue;
                n++;
            }
            if (returning != null) foreach (int id in returning) if (id != 0 && !live.Contains(id)) n++;
            return n;
        }
    }

    /// <summary>Mirroring of slowly drifting numbers (staff happiness/energy/xp, patient health/happiness, reputation, hospital level
    /// points): quantised on the host, applied on a client only when the difference is worth a correction.</summary>
    public static class StatMirror
    {
        /// <summary>The value as sent: rounded to <paramref name="step"/>.</summary>
        public static string Q(float v, float step)
        {
            if (step <= 0f) step = 1f;
            double q = Math.Round(v / step) * step;
            return q.ToString("0.###", CultureInfo.InvariantCulture);
        }

        public static bool TryParse(string s, out float v) { return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v); }

        /// <summary>The amount to add to <paramref name="local"/> to reach the host's value, or 0 when within tolerance. With
        /// <paramref name="floor"/> the target never goes below it (a mirror must not trigger an outcome the host decides itself, such as
        /// a patient's health reaching 0).</summary>
        public static float Delta(float local, float host, float tolerance, float floor = float.NegativeInfinity)
        {
            if (float.IsNaN(host) || float.IsInfinity(host)) return 0f;
            float target = host < floor ? floor : host;
            float d = target - local;
            return Math.Abs(d) < tolerance ? 0f : d;
        }
    }

    /// <summary>
    /// Client research: points still come from this copy's own sim (the bar moves), but the completion is the host's. Points are held
    /// just under the project's total until the host's completion arrives (then the game's own completion runs, and a repeatable
    /// project restarts from 0 on every copy at the same moment).
    /// </summary>
    public static class ResearchHold
    {
        /// <summary>Fraction of a project's total a client may reach on its own.</summary>
        public const float Cap = 0.999f;

        /// <summary>New point total after adding <paramref name="add"/> on a client; never past the cap, never down.</summary>
        public static float Add(float before, float add, float total, out bool held)
        {
            float cap = total * Cap;
            float after = before + (add > 0f ? add : 0f);
            held = after >= cap;
            if (after > cap) after = before > cap ? before : cap;
            return after;
        }
    }

    /// <summary>
    /// Client, S54-1: completed research follows the host's career, not this player's. The level's projects are built from each copy's
    /// own metagame when the level loads (ResearchManager.AddAllProjects), so a client that researched more or less in its own career
    /// had other cures and diagnoses. Given the host's completed set, this copy's, and the projects a host "research" decision completed
    /// here this session: what to mark complete and what to take back. A project a host decision completed is never taken back (a
    /// progress message built before that completion could still be on its way). Names are compared ordinally; both lists sorted.
    /// </summary>
    public static class ResearchSync
    {
        public static void Plan(IEnumerable<string> host, IEnumerable<string> mine, ICollection<string> decidedHere, out List<string> complete, out List<string> uncomplete)
        {
            var h = new HashSet<string>(host ?? new string[0], StringComparer.Ordinal);
            var m = new HashSet<string>(mine ?? new string[0], StringComparer.Ordinal);
            h.Remove(""); m.Remove(""); h.Remove(null); m.Remove(null);
            complete = h.Where(n => !m.Contains(n)).ToList();
            uncomplete = m.Where(n => !h.Contains(n) && (decidedHere == null || !decidedHere.Contains(n))).ToList();
            complete.Sort(StringComparer.Ordinal); uncomplete.Sort(StringComparer.Ordinal);
        }
    }

    /// <summary>Counters for blocked local outcomes and applied host outcomes, per domain, for one summary log line.</summary>
    public sealed class SimCounters
    {
        readonly SortedDictionary<string, int[]> _c = new SortedDictionary<string, int[]>(StringComparer.Ordinal);
        /// <summary>A local sim outcome the client did not run (waits for the host's).</summary>
        public void Blocked(string domain) { Get(domain)[0]++; }
        /// <summary>A host outcome this copy applied.</summary>
        public void Applied(string domain) { Get(domain)[1]++; }
        /// <summary>A host outcome this copy could not apply (object unknown, already in that state).</summary>
        public void Skipped(string domain) { Get(domain)[2]++; }
        /// <summary>The host emitted an outcome.</summary>
        public void Emitted(string domain) { Get(domain)[3]++; }
        public int Count(string domain, int which) { int[] a; return _c.TryGetValue(domain ?? "", out a) ? a[which] : 0; }
        int[] Get(string d) { int[] a; if (!_c.TryGetValue(d ?? "", out a)) _c[d ?? ""] = a = new int[4]; return a; }
        public string Report()
        {
            return string.Join(", ", _c.Select(kv => kv.Key + " " + (kv.Value[3] > 0 ? "sent " + kv.Value[3] : "blocked " + kv.Value[0] + "/applied " + kv.Value[1] + (kv.Value[2] > 0 ? "/skipped " + kv.Value[2] : ""))).ToArray());
        }
    }

    /// <summary>A key that names the same objective/challenge on every copy: staff challenge "s&lt;staff NetId&gt;", challenge
    /// "c&lt;config&gt;", other objectives "u&lt;unique reference&gt;" or "d&lt;definition&gt;". Null when nothing names it.</summary>
    public static class ObjectiveKey
    {
        public static string Make(bool staffChallenge, int staffNetId, bool challenge, string config, string uniqueRef, string def)
        {
            if (staffChallenge) return staffNetId > 0 ? "s" + staffNetId.ToString(CultureInfo.InvariantCulture) : null;
            if (challenge) return string.IsNullOrEmpty(config) ? null : "c" + config;
            if (!string.IsNullOrEmpty(uniqueRef)) return "u" + uniqueRef;
            return string.IsNullOrEmpty(def) ? null : "d" + def;
        }

        /// <summary>A challenge key for one of several live challenges of the same config: "c&lt;config&gt;#&lt;instance&gt;" (an emergency's
        /// ChallengeManager suffix, the same on every copy). Null or empty instance: the key unchanged.</summary>
        public static string WithInstance(string key, string instance)
        {
            if (key == null || string.IsNullOrEmpty(instance) || !key.StartsWith("c", StringComparison.Ordinal)) return key;
            return key + "#" + instance;
        }

        /// <summary>The key without its instance part ("c&lt;config&gt;#3" -> "c&lt;config&gt;").</summary>
        public static string Base(string key)
        {
            if (key == null || !key.StartsWith("c", StringComparison.Ordinal)) return key;
            int h = key.LastIndexOf('#');
            return h > 0 ? key.Substring(0, h) : key;
        }
    }
    /// <summary>Whether the game's Patient.SendHome would do anything (S39-I1). SendHome only queues a SendHomeModeChange (priority 1)
    /// when the patient is not dead or already sent home and no mode change of the same type or of a higher priority is pending
    /// (death 3, rage quit 2; Character.ChangeMode). The host refuses a send-home the game would ignore instead of broadcasting it,
    /// because a client whose patient is not (yet) dying or storming out would then send it home on that copy only.</summary>
    public static class SendHomeRule
    {
        /// <summary>Patient.Mode numbers: Normal 0, Dead 1, RageQuit 2, LeavingHospital 3, SentHome 4.</summary>
        public const int Dead = 1, SentHome = 4;

        /// <summary>Null when the send-home takes; otherwise why not. pending = the class name of the patient's pending mode change
        /// ("" or null when none).</summary>
        public static string Refusal(int mode, string pending)
        {
            if (mode == Dead) return "the patient has died";
            if (mode == SentHome) return "the patient was already sent home";
            switch (pending ?? "")
            {
                case "DeathModeChange": return "the patient is dying";
                case "RageQuitModeChange": return "the patient is storming out";
                case "SendHomeModeChange": return "the patient is already being sent home";
                default: return null;
            }
        }
    }
}
