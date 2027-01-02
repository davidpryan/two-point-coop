using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;

/// <summary>Host-authoritative sim outcomes (src/Core/SimAuthority.cs): the client books, and two FakeHospital worlds whose clients run
/// their own patient sim: without authority they drift (forced resyncs), with it they stay on the host's digest.</summary>
static class SimAuthorityTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[simauth] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        try { Treatments(); Departures(); StreamCount(); Mirror(); Research(); Keys(); Worlds(); SendHome(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "SIMAUTH PASSED" : "SIMAUTH: " + failed + " FAILED");
        return failed;
    }

    static void StreamCount()
    {
        var frameMade = new HashSet<int> { 9 };
        var returning = new HashSet<int>();
        Check(StreamPatients.Count(new[] { 1, 2, 9, 0 }, frameMade, returning) == 2, "frame-made and unbound patients are not counted");
        // run 320: B released parked net=205 (the host still had it) and recreated it one frame later; the digest in between said 28 vs 29
        returning.Add(205);
        Check(StreamPatients.Count(new[] { 1, 2 }, frameMade, returning) == 3, "a released patient the host still has counts until it is back");
        Check(StreamPatients.Count(new[] { 1, 2, 205 }, frameMade, returning) == 3, "not counted twice while recreated and still marked returning");
        returning.Remove(205);
        Check(StreamPatients.Count(new[] { 1, 2, 205 }, frameMade, returning) == 3, "back from the host's frames: counted once");
        Check(StreamPatients.Count(new[] { 1, 1, 2 }, null, null) == 2, "duplicate ids count once");
    }

    static void Treatments()
    {
        var b = new TreatmentBook();
        // host first: the outcome becomes the patient's pending outcome, the local end then uses it
        Check(b.OnHost(1, TreatOutcome.Death) == TreatFix.SetPending && b.HostOutcome(1) == TreatOutcome.Death, "host first: set pending");
        Check(b.Treated(1, TreatOutcome.Death) == TreatFix.None && b.HostFirst == 1, "local end with the host's outcome: nothing to fix");
        // local first, same result
        b.Rolled(2, TreatOutcome.Cured);
        Check(b.HostOutcome(2) == -1 && b.RolledOutcome(2) == TreatOutcome.Cured, "a provisional roll is not the host's");
        Check(b.Treated(2, TreatOutcome.Cured) == TreatFix.None && b.LocalFirst == 1, "local end before the host's: no fix yet");
        Check(b.OnHost(2, TreatOutcome.Cured) == TreatFix.None && b.Agreed == 1, "the host's arrives and agrees");
        // local first, different results
        b.Treated(3, TreatOutcome.Cured);
        Check(b.OnHost(3, TreatOutcome.Death) == TreatFix.Kill, "host death after a local cure: kill");
        Check(b.TreatedOutcome(3) == TreatOutcome.Death, "the book now holds the host's outcome");
        b.Treated(4, TreatOutcome.Death);
        Check(b.OnHost(4, TreatOutcome.Ineffective) == TreatFix.Survive, "host survival after a local death: survive");
        b.Treated(5, TreatOutcome.Ineffective);
        Check(b.OnHost(5, TreatOutcome.Cured) == TreatFix.Relabel, "cured vs ineffective: relabel only");
        Check(b.Corrected == 3, "three corrections counted (" + b.Corrected + ")");
        // a stale pending value: host known, the game still applied another outcome
        b.OnHost(6, TreatOutcome.Cured);
        Check(b.Treated(6, TreatOutcome.Death) == TreatFix.Survive, "local end differing from a known host outcome is corrected at once");
        // re-treatment: the latest host outcome wins
        b.OnHost(7, TreatOutcome.Ineffective); b.OnHost(7, TreatOutcome.Cured);
        Check(b.HostOutcome(7) == TreatOutcome.Cured, "latest host outcome wins");
        b.Forget(7);
        Check(b.HostOutcome(7) == -1 && b.TreatedOutcome(7) == -1, "forget drops a despawned patient");
        // a re-treatment: the host's outcome counts only when it arrived after the earlier session ended (sweep 32, S32-1)
        b.OnHost(8, TreatOutcome.Cured, 10.0);
        Check(b.HostAt(8) == 10.0 && b.HostOutcomeSince(8, -1) == TreatOutcome.Cured && b.HostOutcomeSince(8, 5.0) == TreatOutcome.Cured, "host outcome after the session end counts");
        Check(b.HostOutcomeSince(8, 12.0) == -1, "host outcome from an earlier session does not count");
        b.OnHost(8, TreatOutcome.Death, 15.0);
        Check(b.HostOutcomeSince(8, 12.0) == TreatOutcome.Death, "the new host outcome counts");
        b.OnHost(8, TreatOutcome.Cured);
        Check(b.HostAt(8) == -1 && b.HostOutcomeSince(8, 12.0) == TreatOutcome.Cured, "an outcome without a time always counts");
        b.Forget(8); Check(b.HostAt(8) == -1, "forget drops the arrival time");
        // sweep 35 (S35-T1): a session made due because the host's ended first counts as caught up, not host first
        int hf = b.HostFirst;
        b.OnHost(9, TreatOutcome.Cured); b.MarkCaughtUp(9);
        Check(b.Treated(9, TreatOutcome.Cured) == TreatFix.None && b.CaughtUp == 1 && b.HostFirst == hf, "caught-up end counted as caught up");
        b.OnHost(10, TreatOutcome.Cured);
        Check(b.Treated(10, TreatOutcome.Cured) == TreatFix.None && b.HostFirst == hf + 1 && b.CaughtUp == 1, "the caught-up mark is used once");
        b.EndedByHost(11);
        Check(b.HostEnded == 1 && b.Report().Contains("caught up 1") && b.Report().Contains("ended by the host first 1"), "report lists caught up and ended by the host first: " + b.Report());
        // S36-R1: once the host's frames show the patient treated, its outcome counts for any session here (a session that restarted
        // after the host's ptreat came would otherwise roll its own and need a correction)
        b.OnHost(12, TreatOutcome.Death, 10.0);
        Check(b.HostOutcomeSince(12, 12.0) == -1, "before the host's treatment ended: an earlier session's outcome does not count");
        b.HostDone(12, TreatOutcome.Death);
        Check(b.HostOutcomeSince(12, 12.0) == TreatOutcome.Death && b.HostDoneOutcome(12) == TreatOutcome.Death, "after it ended, the host's outcome counts for a restarted session");
        b.HostDone(13, TreatOutcome.Cured);
        Check(b.HostOutcomeSince(13, -1) == TreatOutcome.Cured, "the frame's outcome counts even before the ptreat decision came");
        b.HostDone(14, TreatOutcome.Unknown);
        Check(b.HostDoneOutcome(14) == -1, "an unknown outcome is not a treatment end");
        b.Forget(12); Check(b.HostDoneOutcome(12) == -1 && b.HostOutcomeSince(12, -1) == -1, "forget drops the host's treatment end");
        b.Clear();
        Check(b.Count == 0 && b.Report().Contains("corrected") && b.HostDoneOutcome(13) == -1, "clear and report");
        TreatedDigestRule();
    }

    /// <summary>S51-1: the client's slow.treated row for one patient, in both orders and without a session here.</summary>
    static void TreatedDigestRule()
    {
        int U = TreatOutcome.Unknown, C = TreatOutcome.Cured, D = TreatOutcome.Death;
        // nothing shown by the host: left out, whatever happened here (never ahead of the host)
        Check(TreatmentBook.DigestOutcome(U, -1) == -1 && TreatmentBook.DigestOutcome(C, -1) == -1, "not counted by the host: no row");
        // host's treatment ended first, no session here (the PC case): the host's outcome is listed at once
        Check(TreatmentBook.DigestOutcome(U, C) == C, "never treated here: the host's outcome");
        // ... and this copy's session ends later with the host's outcome: same single row
        Check(TreatmentBook.DigestOutcome(C, C) == C, "local session ends later: same row, not two");
        // local first, host shown later: this copy's outcome
        Check(TreatmentBook.DigestOutcome(C, -1) == -1 && TreatmentBook.DigestOutcome(C, C) == C, "treated here first: listed once the host counts it");
        // a local outcome that differs stays visible (the correction fixes it, a digest must not hide it)
        Check(TreatmentBook.DigestOutcome(D, C) == D, "a different local outcome reads as different");
        // rows per patient: both orders end in the same list
        var hostFirst = new System.Collections.Generic.List<string>(); var localFirst = new System.Collections.Generic.List<string>();
        foreach (int local in new[] { U, C }) { int o = TreatmentBook.DigestOutcome(local, C); if (o >= 0 && !hostFirst.Contains("7:" + o)) hostFirst.Add("7:" + o); }
        foreach (int shown in new[] { -1, C }) { int o = TreatmentBook.DigestOutcome(C, shown); if (o >= 0 && !localFirst.Contains("7:" + o)) localFirst.Add("7:" + o); }
        Check(hostFirst.Count == 1 && localFirst.Count == 1 && hostFirst[0] == localFirst[0] && hostFirst[0] == "7:" + C, "both orders give one row with the host's outcome");
    }

    static void Departures()
    {
        var d = new DepartureBook { AbsentFrames = 3, MaxParkSeconds = 100 };
        Check(d.Park(10, 0, "left") && d.IsParked(10) && !d.Park(10, 1, "again"), "park once");
        Check(!d.Park(0, 0, "x"), "no NetId: not parked");
        var frame = new HashSet<int> { 10, 11 };
        Check(d.HostFrame(frame, 1).Count == 0, "the host still has it: stays parked");
        d.Despawn(10);
        Check(!d.IsParked(10) && d.IsTombstoned(10) && d.Despawned == 1, "host despawn: unparked, tombstoned");
        Check(!d.Park(10, 2, "late"), "a tombstoned id is never parked (remove it now)");
        // the despawn got lost: the host's frames stop listing it
        d.Park(11, 2, "left");
        Check(d.HostFrame(new HashSet<int>(), 3).Count == 0 && d.HostFrame(new HashSet<int>(), 4).Count == 0, "absent twice: still waits");
        var rel = d.HostFrame(new HashSet<int>(), 5);
        Check(rel.Count == 1 && rel[0] == 11 && !d.IsParked(11) && d.ReleasedAbsent == 1, "absent three frames in a row: released");
        // listed again resets the count
        d.Park(12, 10, "left");
        d.HostFrame(new HashSet<int>(), 11); d.HostFrame(new HashSet<int>(), 12); d.HostFrame(new HashSet<int> { 12 }, 13); d.HostFrame(new HashSet<int>(), 14);
        Check(d.IsParked(12), "a frame that lists it again resets the absence count");
        // the host keeps it far longer than this copy did
        rel = d.HostFrame(new HashSet<int> { 12 }, 200);
        Check(rel.Count == 1 && d.ReleasedTimeout == 1, "parked longer than the limit: released");
        d.Park(13, 300, "ghost");
        Check(d.Expired(350).Count == 0 && d.Expired(401).Count == 1, "expiry without frames");
        // tombstones are bounded
        var t = new DepartureBook { TombCap = 3 };
        for (int i = 1; i <= 5; i++) t.Despawn(i);
        Check(!t.IsTombstoned(1) && !t.IsTombstoned(2) && t.IsTombstoned(5), "tombstones keep only the newest");
        Check(d.Report().Contains("parked"), "report");
    }

    static void Mirror()
    {
        Check(StatMirror.Q(52.4f, 1f) == "52" && StatMirror.Q(52.6f, 1f) == "53" && StatMirror.Q(0.1234f, 0.01f) == "0.12", "quantised for the wire");
        Check(StatMirror.Q(-3.5f, 0f) == "-4" || StatMirror.Q(-3.5f, 0f) == "-3", "step 0 means 1");
        float v; Check(StatMirror.TryParse("12.5", out v) && v == 12.5f && !StatMirror.TryParse("x", out v), "parse invariant");
        Check(StatMirror.Delta(50f, 51f, 2f) == 0f, "within tolerance: no correction");
        Check(StatMirror.Delta(50f, 60f, 2f) == 10f, "outside: the difference");
        Check(StatMirror.Delta(10f, 0f, 2f, 1f) == -9f, "floor: a mirror never pushes to 0 (the host decides death/rage quit)");
        Check(StatMirror.Delta(1f, 0f, 2f, 1f) == 0f, "already at the floor");
        Check(StatMirror.Delta(5f, float.NaN, 1f) == 0f, "NaN is ignored");
    }

    static void Research()
    {
        bool held;
        float a = ResearchHold.Add(10f, 5f, 100f, out held);
        Check(a == 15f && !held, "points add normally under the cap");
        a = ResearchHold.Add(99f, 5f, 100f, out held);
        Check(a < 100f && a >= 99.8f && held, "never reaches the total on a client (" + a + ")");
        Check(ResearchHold.Add(99.95f, 1f, 100f, out held) == 99.95f && held, "never goes down when already past the cap");
        Check(ResearchHold.Add(10f, -3f, 100f, out held) == 10f, "negative points are ignored");
        var c = new SimCounters();
        c.Blocked("research"); c.Blocked("research"); c.Applied("research"); c.Emitted("star");
        Check(c.Count("research", 0) == 2 && c.Count("research", 1) == 1 && c.Report().Contains("research blocked 2/applied 1") && c.Report().Contains("star sent 1"), "counters: " + c.Report());

        // S54-1: the host's completed research set, for this session only
        List<string> plus, minus;
        ResearchSync.Plan(new[] { "B", "A", "C" }, new[] { "C", "D", "E" }, null, out plus, out minus);
        Check(string.Join(",", plus.ToArray()) == "A,B" && string.Join(",", minus.ToArray()) == "D,E", "research sync: the host's extra done, this copy's extra taken back (" + string.Join(",", plus.ToArray()) + " / " + string.Join(",", minus.ToArray()) + ")");
        ResearchSync.Plan(new[] { "A" }, new[] { "A", "X" }, new HashSet<string> { "X" }, out plus, out minus);
        Check(plus.Count == 0 && minus.Count == 0, "research sync: a project a host decision completed here is never taken back");
        ResearchSync.Plan(new[] { "A", "" }, new[] { "A", null }, null, out plus, out minus);
        Check(plus.Count == 0 && minus.Count == 0, "research sync: equal sets (empty names ignored) change nothing");
        ResearchSync.Plan(null, new[] { "A" }, null, out plus, out minus);
        Check(plus.Count == 0 && minus.Count == 1, "research sync: a host with nothing done takes everything back");
    }

    static void SendHome()
    {
        Check(SendHomeRule.Refusal(0, null) == null, "send home: a normal patient with nothing pending takes it");
        Check(SendHomeRule.Refusal(3, "") == null, "send home: a patient leaving after treatment takes it (game rule)");
        Check(SendHomeRule.Refusal(0, "SendToTreatmentRoomModeChange") == null, "send home: a pending send-for-treatment (priority 0) is overridden");
        Check(SendHomeRule.Refusal(2, null) == null, "send home: rage-quit mode with nothing pending takes it (ChangeMode compares only the pending change)");
        Check(SendHomeRule.Refusal(1, null) != null, "send home: refused for a dead patient");
        Check(SendHomeRule.Refusal(4, null) != null, "send home: refused when already sent home");
        Check(SendHomeRule.Refusal(0, "DeathModeChange") == "the patient is dying", "send home: refused while dying is pending");
        Check(SendHomeRule.Refusal(0, "RageQuitModeChange") != null, "send home: refused while a rage quit is pending");
        Check(SendHomeRule.Refusal(0, "SendHomeModeChange") != null, "send home: a second send-home is refused");
    }

    static void Keys()
    {
        Check(ObjectiveKey.Make(true, 7, false, null, "x", "d") == "s7", "staff challenge by staff NetId");
        Check(ObjectiveKey.Make(true, 0, false, null, "x", "d") == null, "staff challenge without NetId: unnamed");
        Check(ObjectiveKey.Make(false, 0, true, "VIPConfig", "x", "d") == "cVIPConfig", "challenge by config");
        Check(ObjectiveKey.Make(false, 0, true, "", "x", "d") == null, "challenge without config: unnamed");
        Check(ObjectiveKey.Make(false, 0, false, null, "goal1", "d") == "ugoal1" && ObjectiveKey.Make(false, 0, false, null, "", "def") == "ddef", "objective by unique reference, else definition");
        Check(ObjectiveKey.Make(false, 0, false, null, null, null) == null, "nothing names it");
    }

    static SimWorld World(int seed, bool authority)
    {
        var w = new SimWorld("good-wifi", seed);
        var c = w.AddClient("Ann", game: g => { g.LocalSim = true; g.Authority = authority; });
        w.RunUntil(() => c.Session.State == ClientState.Active, 30);
        return w;
    }

    static void Worlds()
    {
        // without authority: the client's own departures and outcomes stand, digests differ and force resyncs
        var w = World(5, false);
        var c = w.Clients[0];
        w.Run(30);
        Check(c.Game.LocalDepartures > 0, "the client's own sim removed patients (" + c.Game.LocalDepartures + ")");
        bool drift = c.Game.Loads > 1 || w.Differences() != "" || c.Game.Orphans > 0;
        Check(drift, "without authority the copies drift (loads " + c.Game.Loads + ", orphans " + c.Game.Orphans + ")");

        // with authority: same local sim, the client parks its departures and takes the host's outcomes; no resync needed
        for (int seed = 5; seed < 8; seed++)
        {
            w = World(seed, true);
            c = w.Clients[0];
            w.Run(30);
            c.Game.Frozen = true;
            string diff = w.Settled();
            Check(diff == "", "seed " + seed + ": with authority the client stays on the host's digest: " + diff);
            Check(c.Game.Loads == 1, "seed " + seed + ": no resync was needed (loads " + c.Game.Loads + ")");
            Check(c.Game.LocalDepartures > 0 && c.Game.Departures.ParkedTotal > 0 && c.Game.Departures.Despawned > 0, "seed " + seed + ": local departures were parked and the host's despawns released them (" + c.Game.Departures.Report() + ")");
            Check(c.Game.LocalOutcomes > 0 && c.Game.Orphans == 0, "seed " + seed + ": local rolls happened (" + c.Game.LocalOutcomes + "), no orphan decisions");
            Check(c.Game.Patients.Values.All(p => p.Outcome == 0 || w.Host.Game.Patients.ContainsKey(p.Id) && w.Host.Game.Patients[p.Id].Outcome == p.Outcome), "seed " + seed + ": every outcome on the client is the host's");
        }
    }
}
