using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TwoPointCoop.Core;

/// <summary>
/// One ordered channel for the host's decisions (#433, docs/design/host-decisions.md), step 1: the store, the wire
/// format, the counters, and a fuzz case of the store between a host and one joined copy (an in-order link with lag,
/// cuts, loads and drift). The fuzz case does not run Sessions yet: the store is not on the wire before step 2.
/// COOP_FUZZ_DECIDE=1 with COOP_FUZZ_RUNS / COOP_FUZZ_SEED runs a longer campaign; COOP_FUZZ_MUTANT=decide_fifo,
/// decide_evict_oldest or decide_late_reused plants a bug that must be caught.
/// </summary>
static class DecisionsTest {
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[decisions] " + what); if (!ok) failed++; }

    public static int Run() {
        try { Wire(); HostBatch(); Pairing(); Issue429(); Late(); Waits(); Epochs(); OlderSave(); SeqCheck(); Drift(); Logs(); Dialog(); Drain(); Fuzz(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "DECISIONS PASSED" : "DECISIONS: " + failed + " FAILED");
        return failed;
    }

    static DecisionItem It(string d, string k, long occ, string v, long seq, long epoch = 1, bool skip = false)
    { return new DecisionItem { Domain = d, Subject = k, Occ = occ, Value = skip ? null : v, Skip = skip, Seq = seq, Epoch = epoch }; }

    static void Wire()
    {
        var items = new List<DecisionItem> { It("script", "pick|$RandomAction$1", 3, "2", 10), It("pit", "u1|evade", 0, null, 11, 1, true) };
        long e; List<DecisionItem> got;
        Check(Decisions.Decode(Decisions.Encode(4, items, 0, 2), out e, out got) && e == 4 && got.Count == 2 && got[0].Subject == "pick|$RandomAction$1" && got[0].Occ == 3 && got[0].Value == "2"
            && got[0].Seq == 10 && got[1].Seq == 11 && got[1].Skip && got[1].Value == null && got[1].Epoch == 4, "a batch goes through: keys, occurrences, values, seq numbers, a skip");
        var bad = Decisions.Encode(4, items, 0, 2); bad["v"] = "2";
        Check(!Decisions.Decode(bad, out e, out got), "another format number: refused");
        bad = Decisions.Encode(4, items, 0, 2); bad["n"] = "65";
        Check(!Decisions.Decode(bad, out e, out got), "more than 64 items in one message: refused");
        bad = Decisions.Encode(4, items, 0, 1); bad["o0"] = "-1";
        Check(!Decisions.Decode(bad, out e, out got), "a negative occurrence: refused");
        bad = Decisions.Encode(4, items, 0, 1); bad["x0"] = new string('x', Decisions.MaxValue + 1);
        Check(!Decisions.Decode(bad, out e, out got) && !Decisions.Decode(null, out e, out got), "an overlong value or no message: refused");
        var table = new Dictionary<string, long> { { "script|a", 5 }, { "pit|u|evade", 2 } };
        long ne, ns; string loads; Dictionary<string, long> t; bool cut;
        Check(Decisions.DecodeEpoch(Decisions.EncodeEpoch(3, 77, "2", table), out ne, out ns, out loads, out t, out cut) && ne == 3 && ns == 77 && loads == "2" && t.Count == 2 && t["script|a"] == 5 && !cut,
            "the epoch message carries the epoch, the next seq, who loads, and the occurrence table");
        var big = new Dictionary<string, long>();
        for (int i = 0; i < Decisions.MaxTable + 5; i++) big["script|s" + i] = i;
        Check(Decisions.DecodeEpoch(Decisions.EncodeEpoch(1, 0, "", big), out ne, out ns, out loads, out t, out cut) && cut && t.Count == Decisions.MaxTable, "a table too large is cut and says so");
        Check(Decisions.Line("script", "pick|x", 4, "used") == "Co-op: host decision script pick|x#4: used", "the one log line format");
    }

    static void HostBatch()
    {
        var h = new DecisionHost();
        for (int i = 0; i < 150; i++) h.Decide("script", "a", "v" + i, 0);
        var msgs = h.Flush(0, int.MaxValue);
        long e; List<DecisionItem> got; var all = new List<DecisionItem>();
        foreach (var m in msgs) { Check(Decisions.Decode(m, out e, out got), "a split message decodes"); all.AddRange(got); }
        Check(msgs.Count == 3 && all.Count == 150 && all.Select(x => x.Seq).SequenceEqual(Enumerable.Range(0, 150).Select(x => (long)x)) && all.Select(x => x.Occ).SequenceEqual(Enumerable.Range(0, 150).Select(x => (long)x)),
            "150 results in one frame: three messages of at most 64, seq and occurrence in order");
        Check(h.Counters("script").Sent == 150 && h.Pending == 0, "the host counts what it sent");
        for (int i = 0; i < 40; i++) h.Decide("script", "b", "value-" + i, 10);
        var first = h.Flush(10, 200);
        Decisions.Decode(first[0], out e, out got);
        Check(got.Count > 0 && got.Count < 40 && got.All(x => !x.Skip) && h.Pending == 40 - got.Count, "a small budget sends a part; the rest waits for the next frame");
        var later = h.Flush(10 + Decisions.MaxDelaySeconds + 0.1, 200);
        var rest = new List<DecisionItem>(); foreach (var m in later) { Decisions.Decode(m, out e, out got); rest.AddRange(got); }
        Check(h.Pending == 0 && rest.Any(x => x.Skip) && rest.Any(x => !x.Skip) && h.Counters("script").Skipped == rest.Count(x => x.Skip), "items that waited too long go as skips (no silent drop), counted");
        Check(rest.First().Seq == 150 + (40 - rest.Count) && rest.Zip(rest.Skip(1), (a, b) => b.Seq - a.Seq).All(d => d == 1), "seq numbers stay consecutive across frames");
        var ep = h.NewEpoch("all");
        long ne, ns; string loads; Dictionary<string, long> t; bool cut;
        Check(Decisions.DecodeEpoch(ep, out ne, out ns, out loads, out t, out cut) && ne == 2 && ns == h.NextSeq && t["script|a"] == 150 && t["script|b"] == 40 && loads == "all", "a new epoch carries the host's counts");
        long o = h.DecideSkip("pit", "u|evade", 20);
        Check(o == 0 && h.Pending == 1, "a skip takes an occurrence too");
    }

    static DecisionStore Fed(DecisionHost h, DecisionStore s, double now)
    {
        long e; List<DecisionItem> got;
        foreach (var m in h.Flush(now, int.MaxValue)) { Decisions.Decode(m, out e, out got); s.Arrive(e, got); }
        return s;
    }

    static void Pairing()
    {
        var h = new DecisionHost(); var s = new DecisionStore();
        h.Decide("script", "a", "a0", 0); h.Decide("script", "b", "b0", 0); h.Decide("script", "a", "a1", 0);
        Fed(h, s, 0);
        var x = s.Ask("script", "a", false, 0, 1); var y = s.Ask("script", "b", false, 0, 1); var z = s.Ask("script", "a", false, 0, 1);
        Check(x.Verdict == DecisionVerdict.Use && x.Value == "a0" && y.Value == "b0" && z.Value == "a1" && x.Occ == 0 && z.Occ == 1, "each subject pairs by its own occurrence");
        var w = s.Ask("script", "a", false, 0, 1);
        Check(w.Verdict == DecisionVerdict.RollOwn && w.Occ == 2 && s.Counters("script").Own == 1 && s.Counters("script").Used == 3, "no result: this copy rolls its own (counted)");
        h.DecideSkip("script", "c", 2); Fed(h, s, 2);
        var k = s.Ask("script", "c", true, 3, 2);
        Check(k.Verdict == DecisionVerdict.RollOwn && k.Why == "host skipped" && s.Counters("script").HostSkipped == 1, "a skip from the host: roll own at once, no wait");
        s.Unforced("script", "a", 0, "natural 20");
        Check(s.Counters("script").Unforced == 1, "a result that cannot be applied is counted");
    }

    static void Issue429()
    {
        // #429: 20 checks and 20 picks decided on the host first; the joined copy's store holds 16 per domain.
        var h = new DecisionHost(); var s = new DecisionStore(16);
        for (int i = 0; i < 20; i++) { h.Decide("script", "check|e", "c" + i, 0); }
        Fed(h, s, 0);
        var used = new List<string>(); int own = 0;
        for (int i = 0; i < 20; i++) { var a = s.Ask("script", "check|e", false, 0, 1); if (a.Verdict == DecisionVerdict.Use) used.Add(a.Value + "@" + a.Occ); else own++; }
        Check(used.Count == 16 && used.All(u => u.Split('@')[0] == "c" + u.Split('@')[1]) && own == 4 && s.Counters("script").Evicted == 4,
            "#429 with a store of 16: the 4 results furthest ahead are dropped; runs 1..16 get their own results, the last 4 roll their own: nothing shifts");
    }

    static void Late()
    {
        var h = new DecisionHost(); var s = new DecisionStore();
        var a = s.Ask("script", "p", false, 0, 0); s.Own("script", "p", a.Occ, "1");
        var b = s.Ask("script", "p", false, 0, 0); s.Own("script", "p", b.Occ, "0");
        var c = s.Ask("script", "p", false, 0, 0);   // value never told
        h.Decide("script", "p", "1", 1); h.Decide("script", "p", "1", 1); h.Decide("script", "p", "0", 1); h.Decide("script", "p", "fresh", 1);
        Fed(h, s, 1);
        var n = s.Ask("script", "p", false, 0, 2);
        var k = s.Counters("script");
        Check(k.LateSame == 1 && k.LateDiffers == 1 && k.LateUnseen == 1 && n.Verdict == DecisionVerdict.Use && n.Value == "fresh" && n.Occ == 3,
            "late results are compared and dropped, never used for the next run; the next run gets its own result");
    }

    static void Waits()
    {
        var h = new DecisionHost(); var s = new DecisionStore();
        var a = s.Ask("pit", "u|evade", true, 3, 0);
        var b = s.Ask("pit", "u|evade", true, 3, 2.9);
        Check(a.Verdict == DecisionVerdict.Hold && b.Verdict == DecisionVerdict.Hold && a.Occ == 0 && b.Occ == 0, "a site that can wait holds its event (same occurrence)");
        h.Decide("pit", "u|evade", "ok", 2.95); Fed(h, s, 2.95);
        var c = s.Ask("pit", "u|evade", true, 3, 2.96);
        Check(c.Verdict == DecisionVerdict.Use && c.Value == "ok", "the result that comes during the hold is used");
        var d = s.Ask("pit", "u|evade", true, 3, 5); var e = s.Ask("pit", "u|evade", true, 3, 8.0);
        Check(d.Verdict == DecisionVerdict.Hold && e.Verdict == DecisionVerdict.RollOwn && e.Why == "waited" && s.Counters("pit").TimedOut == 1, "after the wait it rolls its own (timed out counted)");
        var g1 = s.Ask("pit", "v|evade", true, 3, 10);
        var g2 = s.Ask("pit", "v|evade", true, 3, 20);   // the event went away and came back 10 s later
        Check(g1.Verdict == DecisionVerdict.Hold && g2.Verdict == DecisionVerdict.Hold && g2.Occ == g1.Occ, "a site that stopped asking for longer than the wait holds afresh when it asks again (not rolled at once)");
        var f = s.Ask("script", "x", false, 3, 0);
        Check(f.Verdict == DecisionVerdict.RollOwn && f.Why == "cannot wait", "a site that cannot wait rolls its own at once");
    }

    /// <summary>Step 6 (#433): a domain whose events happen on the host only ("trigger") is drained as results arrive.</summary>
    static void Drain()
    {
        var h = new DecisionHost(); var s = new DecisionStore();
        long e, ns; string loads; Dictionary<string, long> t; bool cut;
        Decisions.DecodeEpoch(h.EpochMessage(""), out e, out ns, out loads, out t, out cut);
        s.Announce(e, ns, t, cut, true, true); s.Loaded();
        Check(s.ReadySubjects(Decisions.Trigger).Count == 0, "nothing arrived: nothing to drain");
        h.Decide(Decisions.Trigger, "unit|g|1|", "a", 0); h.Decide(Decisions.Trigger, "unit|g|2|", "b", 0); h.Decide(Decisions.Trigger, "unit|g|1|", "a", 0);
        h.Decide(Decisions.Script, "pick|e", "1", 0);
        Fed(h, s, 0);
        var first = s.ReadySubjects(Decisions.Trigger);
        Check(first.Count == 2 && first.Contains("unit|g|1|") && first.Contains("unit|g|2|"), "each subject with its next firing here is ready, other domains are not listed (" + string.Join(",", first.ToArray()) + ")");
        int used = 0;
        for (int frame = 0; frame < 3; frame++)
            foreach (string k in s.ReadySubjects(Decisions.Trigger)) if (s.Ask(Decisions.Trigger, k, false, 0, 1).Verdict == DecisionVerdict.Use) used++;
        Check(used == 3 && s.ReadySubjects(Decisions.Trigger).Count == 0 && s.Waiting(Decisions.Trigger) == 0, "draining every frame runs each firing once (" + used + ")");
        h.Decide(Decisions.Trigger, "unit|g|1|", "a", 0);
        var dupItems = new List<DecisionItem>();
        foreach (var v in h.Flush(1, 100000)) { long ep; List<DecisionItem> its; Decisions.Decode(v, out ep, out its); dupItems.AddRange(its); }
        s.Arrive(dupItems[0]); s.Arrive(dupItems[0]);
        Check(s.ReadySubjects(Decisions.Trigger).Count == 1 && s.Counters(Decisions.Trigger).Dup == 1, "a firing sent twice is ready once");
        s.Ask(Decisions.Trigger, "unit|g|1|", false, 0, 2);
        // A save sent for loading: firings decided after it wait for the load; a firing from before the copy's load is stale.
        Decisions.DecodeEpoch(h.NewEpoch("1"), out e, out ns, out loads, out t, out cut);
        s.Announce(e, ns, t, cut, true, false);
        h.Decide(Decisions.Trigger, "unit|g|2|", "b", 3); Fed(h, s, 3);
        Check(s.ReadySubjects(Decisions.Trigger).Count == 0, "a firing from after a save this copy is about to load waits for the load");
        s.Loaded();
        Check(s.ReadySubjects(Decisions.Trigger).Count == 1, "after the load it is ready");
        s.Ask(Decisions.Trigger, "unit|g|2|", false, 0, 4);
        s.Arrive(It(Decisions.Trigger, "unit|g|9|", 0, "z", h.NextSeq++, 1));
        Check(s.ReadySubjects(Decisions.Trigger).Count == 0 && s.Counters(Decisions.Trigger).Stale == 1, "a firing from before this copy's load is stale: never run");
    }

    static void Epochs()
    {
        var h = new DecisionHost(); var s = new DecisionStore();
        long e, ns; string loads; Dictionary<string, long> t; bool cut;
        Decisions.DecodeEpoch(h.EpochMessage(""), out e, out ns, out loads, out t, out cut);
        s.Announce(e, ns, t, cut, true, true); s.Loaded();
        Check(s.Epoch == 1, "joining: the copy loads the host's save and takes its epoch");
        for (int i = 0; i < 5; i++) h.Decide("script", "a", "old" + i, 0);
        Fed(h, s, 0);
        s.Ask("script", "a", false, 0, 0);   // uses old0
        Decisions.DecodeEpoch(h.NewEpoch("1"), out e, out ns, out loads, out t, out cut);   // the host sends a save for loading at count 5
        s.Announce(e, ns, t, cut, true, false);
        for (int i = 5; i < 8; i++) h.Decide("script", "a", "new" + i, 1);
        Fed(h, s, 1);
        var pre = s.Ask("script", "a", false, 0, 1.5);
        Check(pre.Verdict == DecisionVerdict.Use && pre.Value == "old1", "before the load, results of the old epoch are still used for their runs");
        s.Ask("script", "a", false, 0, 1.6); s.Ask("script", "a", false, 0, 1.6); s.Ask("script", "a", false, 0, 1.6);   // old2..old4
        var blocked = s.Ask("script", "a", false, 0, 1.7);
        Check(blocked.Verdict == DecisionVerdict.RollOwn, "a result of the epoch being loaded is not used before the load");
        s.Loaded();
        var post = s.Ask("script", "a", false, 0, 3);
        Check(s.Epoch == 2 && post.Verdict == DecisionVerdict.Use && post.Value == "new5" && post.Occ == 5, "after the load the copy takes the host's table: its next run is the host's run after the save");
        var stale = It("script", "a", 9, "zzz", h.NextSeq++, 1);   // as if sent by the host before its new epoch
        s.Arrive(stale);
        Check(s.Counters("script").Stale == 1, "a result from an older epoch is dropped as stale");
        // the host's own load: everything waiting from before goes.
        h.Decide("script", "b", "b0", 4); Fed(h, s, 4);
        Decisions.DecodeEpoch(h.NewEpoch("all"), out e, out ns, out loads, out t, out cut);
        s.Announce(e, ns, t, cut, true, false); s.Loaded();
        Check(s.Waiting(null) == 0 && s.Next("script", "b") == 1 && s.Counters("script").Expired == 3, "the host's own load: results from before it (new6, new7, b0) go as expired, and the copy takes the host's counts (" + s.Counters("script").Report() + ", waiting " + s.Waiting(null) + ", next b " + s.Next("script", "b") + ")");
        s.Forget();
        Check(s.Waiting(null) == 0 && s.Epoch == 0 && !s.Domains.Any(), "Forget clears everything");
    }

    /// <summary>
    /// An older save sent because the game would not save now (a fallback, the save kept ready) goes with the table
    /// kept when it was made; when none was kept it says the table is unknown and the joined copy rolls its own,
    /// without counting drift, until a save with a table is loaded.
    /// </summary>
    static void OlderSave()
    {
        var h = new DecisionHost(); var s = new DecisionStore();
        long e, ns; string loads; Dictionary<string, long> t; bool cut;
        Decisions.DecodeEpoch(h.EpochMessage(""), out e, out ns, out loads, out t, out cut);
        s.Announce(e, ns, t, cut, true, true); s.Loaded();
        for (int i = 0; i < 3; i++) h.Decide("script", "a", "x" + i, 0);
        h.NoteSave("old.zks|1", h.Table());   // a co-op save made at count 3
        for (int i = 3; i < 7; i++) h.Decide("script", "a", "x" + i, 0);
        Fed(h, s, 0);
        for (int i = 0; i < 7; i++) s.Ask("script", "a", false, 0, 0.5);
        // that older save is sent now (the game will not save): its own table goes with it, not the count now (7)
        var v = h.NewEpochFor(h.SavedTable("old.zks|1"), "1");
        Check(!Decisions.EpochUnknown(v), "an older save whose table was kept: the epoch carries it");
        Decisions.DecodeEpoch(v, out e, out ns, out loads, out t, out cut);
        s.Announce(e, ns, t, cut, true, false, Decisions.EpochUnknown(v)); s.Loaded();
        Check(s.Next("script", "a") == 3 && !s.Unsynced, "the joined copy that loads it counts from the save's table (3), not from the host's count now (7): next " + s.Next("script", "a"));
        // it runs again the 4 events since the save (no host result comes for those) and then is in step with the host
        for (int i = 3; i < 7; i++) s.Ask("script", "a", false, 0, 1);
        h.Decide("script", "a", "x7", 1); Fed(h, s, 1);
        var a = s.Ask("script", "a", false, 0, 1.5);
        Check(a.Verdict == DecisionVerdict.Use && a.Value == "x7" && a.Occ == 7, "after running the events since the save again, the host's next result pairs (" + a.Verdict + " " + a.Value + " #" + a.Occ + ")");
        Check(s.Counters("script").DriftSeen == 0 && s.Counters("script").Rebased == 0, "no drift counted");

        // an older save whose table was not kept: the epoch says so and carries none
        h.Decide("script", "a", "x8", 2); Fed(h, s, 2);
        v = h.NewEpochFor(h.SavedTable("never-noted"), "1");
        Check(Decisions.EpochUnknown(v) && v["n"] == "0", "an older save with no table kept: the epoch says 'unknown' and carries no table");
        Decisions.DecodeEpoch(v, out e, out ns, out loads, out t, out cut);
        s.Announce(e, ns, t, cut, true, false, Decisions.EpochUnknown(v)); s.Loaded();
        Check(s.Unsynced && s.Waiting("script") == 0 && s.Epoch == e, "loaded: this copy is unsynced and drops what waited (" + s.Counters("script").Report() + ")");
        for (int i = 0; i < 4; i++) h.Decide("script", "a", "y" + i, 3);
        Fed(h, s, 3);
        int usedBefore = s.Counters("script").Used;
        var own = s.Ask("script", "a", true, 30, 3.5);
        Check(own.Verdict == DecisionVerdict.RollOwn && own.Why == "unsynced", "unsynced: an event rolls its own at once, even where the site could wait");
        var c = s.Counters("script");
        Check(c.Unsynced == 4 && c.Used == usedBefore && c.LateDiffers == 0 && c.DriftSeen == 0 && c.Rebased == 0 && s.Waiting("script") == 0, "unsynced: the host's results are dropped and counted as unsynced, never as late or drift (" + c.Report() + ")");
        // the next save with a table pairs again
        v = h.NewEpoch("1");
        Decisions.DecodeEpoch(v, out e, out ns, out loads, out t, out cut);
        s.Announce(e, ns, t, cut, true, false, Decisions.EpochUnknown(v)); s.Loaded();
        h.Decide("script", "a", "z", 4); Fed(h, s, 4);
        a = s.Ask("script", "a", false, 0, 4.5);
        Check(!s.Unsynced && a.Verdict == DecisionVerdict.Use && a.Value == "z" && a.Occ == h.Occurrences("script", "a") - 1, "a save with a table: in step again (" + a.Verdict + " " + a.Value + " #" + a.Occ + ")");
        // a cancelled load of an unknown-table save leaves the copy as it was
        v = h.NewEpochFor(null, "1");
        Decisions.DecodeEpoch(v, out e, out ns, out loads, out t, out cut);
        s.Announce(e, ns, t, cut, true, false, true); s.CancelLoad();
        Check(!s.Unsynced, "an unknown-table save that is not loaded changes nothing");
        // the host keeps at most MaxSaveTables tables
        var h2 = new DecisionHost();
        for (int i = 0; i < DecisionHost.MaxSaveTables + 3; i++) h2.NoteSave("s" + i, h2.Table());
        Check(h2.SavedTable("s0") == null && h2.SavedTable("s" + (DecisionHost.MaxSaveTables + 2)) != null, "the host keeps the newest " + DecisionHost.MaxSaveTables + " save tables");
        s.Forget();
        Check(!s.Unsynced, "Forget clears unsynced");
    }

    static void SeqCheck()
    {
        var s = new DecisionStore();
        s.Arrive(It("script", "a", 0, "x", 0)); s.Arrive(It("script", "a", 1, "x", 1)); s.Arrive(It("script", "a", 1, "x", 1));
        s.Arrive(It("script", "a", 4, "x", 4));
        Check(s.Counters("script").Dup == 1 && s.Counters("script").Gaps == 2, "a repeated seq is a duplicate (dropped); a jump in seq is counted as a gap");
        {
            var u = new DecisionStore();
            u.Arrive(It("script", "q", 0, "first", 0));
            var used = u.Ask("script", "q", false, 0, 0);
            u.Arrive(It("script", "q", 0, "first", 0));   // the same item again (a resend) after it was used
            Check(used.Verdict == DecisionVerdict.Use && u.Counters("script").Dup == 1 && u.Counters("script").Expired == 0 && u.Counters("script").Received == 1,
                "a result repeated after it was used is a duplicate by its seq (not received twice, not counted as expired)");
        }
        s.Announce(1, 10, null, false, false, true);
        s.Arrive(It("script", "a", 5, "x", 10));
        Check(s.Counters("").Gaps == 5 && s.Counters("script").Dup == 1, "a new link: the host's next seq tells how many results went with the old one");
    }

    static void Drift()
    {
        foreach (int th in new[] { 0, 3 })
        {
            var h = new DecisionHost(); var s = new DecisionStore { DriftThreshold = th };
            // This copy ran 3 extra events: its runs 0..2 got no result, then the host's results for 0..2 come late and differ.
            for (int i = 0; i < 3; i++) { var a = s.Ask("script", "d", false, 0, 0); s.Own("script", "d", a.Occ, "own" + i); }
            for (int i = 0; i < 3; i++) h.Decide("script", "d", "host" + i, 1);
            Fed(h, s, 1);
            if (th == 0) Check(s.Counters("script").DriftSeen == 1 && s.Counters("script").Rebased == 0 && s.Next("script", "d") == 3, "drift rule off (default): three late results that differ are only counted");
            else Check(s.Counters("script").Rebased == 1 && s.Next("script", "d") == 3, "drift rule on (3): the copy takes the host's count");
        }
        var s2 = new DecisionStore { DriftThreshold = 3 };
        for (int i = 0; i < 6; i++) { var a = s2.Ask("script", "d", false, 0, 0); s2.Own("script", "d", a.Occ, "own" + i); }
        s2.Arrive(It("script", "d", 0, "h0", 0)); s2.Arrive(It("script", "d", 1, "h1", 1)); s2.Arrive(It("script", "d", 2, "h2", 2));
        Check(s2.Counters("script").Rebased == 1 && s2.Next("script", "d") == 3, "drift rule on: this copy 6 ahead, three differ in a row: it goes back to the host's next run (3)");
        var s3 = new DecisionStore();
        s3.Ask("script", "q", false, 0, 0); s3.Ask("script", "q", false, 0, 0);
        s3.Announce(0, 0, new Dictionary<string, long> { { "script|q", 1 } }, false, false, true);
        Check(s3.Counters("script").DriftSeen == 1 && s3.Next("script", "q") == 2, "joining again in the same epoch: a count above the host's is reported, not changed");
    }

    static void Logs()
    {
        var lines = new List<string>();
        var s = new DecisionStore { Log = lines.Add };
        for (int i = 0; i < 250; i++) s.Ask("script", "z", false, 0, 0);
        Check(lines.Count == 22 && lines[0].StartsWith("Co-op: host decision script z#0: "), "a domain logs its first 20 lines, then every 100th");
        var last = new Dictionary<string, int>();
        Check(s.Summary(last) == null, "no summary while nothing that matters grew");
        s.Arrive(It("script", "z", 0, "x", 0, 0));
        Check(s.Summary(last) == null, "a late result that matches is not news");
        s.Own("script", "z", 1, "mine"); s.Arrive(It("script", "z", 1, "other", 1, 0));
        string line = s.Summary(last);
        Check(line != null && line.Contains("lateDiffers 1") && s.Summary(last) == null, "a summary when lateDiffers grew, once");
        Check(new DecisionCounters().Report().Contains("lateDiffers 0") && new DecisionCounters().Report().Contains("rebased 0"), "the report names every counter");
    }

    /// <summary>Step 4 (#433, switch "dlgdecide"): conversation checks keyed by conversation, cue and skill.</summary>
    static void Dialog()
    {
        string a = Decisions.DialogSubject("dlg1", "cueA", "SkillPersuasion"), b = Decisions.DialogSubject("dlg1", "cueB", "SkillPersuasion"), c = Decisions.DialogSubject("dlg1", "cueA", "SkillDiplomacy");
        Check(a != b && a != c && a == "dlg1|cueA|SkillPersuasion" && Decisions.DialogSubject(null, null, null) == "||", "a conversation check's subject: conversation, cue, skill");
        Check(Decisions.DialogSubject(new string('d', 150), new string('c', 150), "x").Length == Decisions.MaxSubject, "an overlong subject is cut to fit the wire");
        // The old FIFO: the host's result for cue A is late, this copy rolled its own for A; A's result then answers B.
        var fifo = new Queue<string>();
        string ownA = null;                          // cue A: nothing there yet, rolled its own
        fifo.Enqueue("A:pass");                      // A's result comes late
        string usedForB = fifo.Count > 0 ? fifo.Dequeue() : null;
        Check(ownA == null && usedForB == "A:pass", "the old FIFO reproduced: a late result for cue A is used for cue B");
        var h = new DecisionHost(); var st = new DecisionStore();
        var askA = st.Ask(Decisions.DlgCheck, a, false, 0, 0); st.Own(Decisions.DlgCheck, a, askA.Occ, "0");
        h.Decide(Decisions.DlgCheck, a, "1", 0); h.Decide(Decisions.DlgCheck, b, "0", 0);
        foreach (var m in h.Flush(0, int.MaxValue)) { long e; List<DecisionItem> got; Decisions.Decode(m, out e, out got); st.Arrive(e, got); }
        var askB = st.Ask(Decisions.DlgCheck, b, false, 0, 1);
        Check(askA.Verdict == DecisionVerdict.RollOwn && st.Counters(Decisions.DlgCheck).LateDiffers == 1 && askB.Verdict == DecisionVerdict.Use && askB.Value == "0" && st.Counters(Decisions.DlgCheck).Own == 1,
            "on the channel: A's late result is compared and dropped, B gets B's result, and the own roll is counted (it was silent before)");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Fuzz case (design 3.6, store level).

    sealed class Pos { public int Subj; public bool HostOnly, JoinedOnly; }
    sealed class Msg { public double At; public Dictionary<string, string> Body; public bool IsEpoch; public bool Welcome; public bool ForMe; }

    public static string FuzzRun(int seed, string mutant, out string coverage)
    {
        var r = new Random(seed);
        coverage = "";
        int nSubj = 1 + r.Next(6), cap = 8 + r.Next(40);
        string[] dom = new string[nSubj]; string[] subj = new string[nSubj]; bool[] wait = new bool[nSubj];
        for (int i = 0; i < nSubj; i++) { dom[i] = i % 2 == 0 ? Decisions.Script : Decisions.Pit; subj[i] = (dom[i] == Decisions.Pit ? "unit" : "$RandomAction$") + i; wait[i] = dom[i] == Decisions.Pit && r.Next(2) == 0; }
        var script = new List<Pos>();
        double driftP = r.Next(3) == 0 ? 0 : 0.01;
        for (int i = 0; i < 6000; i++) script.Add(new Pos { Subj = r.Next(nSubj), HostOnly = r.NextDouble() < driftP, JoinedOnly = r.NextDouble() < driftP });

        var host = new DecisionHost();
        var store = new DecisionStore(cap);
        store.Mutant = mutant == "decide_fifo" ? DecisionMutant.Fifo : mutant == "decide_evict_oldest" ? DecisionMutant.EvictOldest : mutant == "decide_late_reused" ? DecisionMutant.LateReused : DecisionMutant.None;
        string fail = null;
        store.OnEvict = (d, dist, far) => { if (dist < far && fail == null) fail = "bounded: evicted a result " + dist + " ahead while one " + far + " ahead was kept"; };

        var truth = new Dictionary<string, string>();       // "w.p" -> host value
        var ownRolled = new HashSet<string>();               // "w.p" this copy rolled own since its last load
        int hc = 0, jc = 0, w = 0, wj = 0, lastSave = 0, startJ = 0, lead = -r.Next(30);
        double lat = 0.02 + r.NextDouble() * 0.4, now = 0, dt = 0.05, lastAt = 0;
        int budget = r.Next(2) == 0 ? Decisions.DefaultFrameBytes : 150 + r.Next(600);
        var link = new Queue<Msg>();
        bool up = true; double upAt = 0, loadStart = -1, loadEnd = -1; int loadTo = 0;
        var lost = new Dictionary<string, int>();
        double holdSince = -1, holdLast = -1; string holdKey = null;
        int uses = 0, owns = 0, holds = 0, cuts = 0, loads = 0, hostLoads = 0, drifts = 0, mended = 0;
        var driftAt = new Dictionary<int, List<int>>();     // subject -> drift positions on the current world line
        bool quietPhase = false;
        double end = 120, heal = 60;

        Action<Dictionary<string, string>, bool, bool, bool> send = (body, isEpoch, welcome, forMe) =>
        {
            if (!up)
            {
                long e; List<DecisionItem> got;
                if (!isEpoch && Decisions.Decode(body, out e, out got)) foreach (var x in got) { int n; lost.TryGetValue(x.Domain, out n); lost[x.Domain] = n + 1; }
                return;
            }
            lastAt = Math.Max(lastAt, now + lat * (0.5 + r.NextDouble()));
            link.Enqueue(new Msg { At = lastAt, Body = body, IsEpoch = isEpoch, Welcome = welcome, ForMe = forMe });
        };
        // joining: load the host's save
        {
            long e, ns; string ld; Dictionary<string, long> t; bool ct;
            Decisions.DecodeEpoch(host.EpochMessage(""), out e, out ns, out ld, out t, out ct);
            store.Announce(e, ns, t, ct, true, true); store.Loaded();
        }

        for (int step = 0; now < end + heal && fail == null; step++, now += dt)
        {
            quietPhase = now >= end;
            // host
            if (!quietPhase && r.NextDouble() < 0.06)
            {
                int k = r.Next(4) == 0 ? 1 + r.Next(25) : 1 + r.Next(3);
                for (int i = 0; i < k && hc < script.Count; i++, hc++)
                {
                    Pos p = script[hc];
                    if (p.JoinedOnly) continue;
                    if (p.HostOnly) { List<int> l; if (!driftAt.TryGetValue(p.Subj, out l)) driftAt[p.Subj] = l = new List<int>(); l.Add(hc); }
                    string key = w + "." + hc;
                    if (r.Next(50) == 0) { host.DecideSkip(dom[p.Subj], subj[p.Subj], now); truth[key] = null; }
                    else { string v = "v" + key + "." + r.Next(1000); host.Decide(dom[p.Subj], subj[p.Subj], v, now); truth[key] = v; }
                }
            }
            foreach (var m in host.Flush(now, budget)) send(m, false, false, false);
            // events
            if (!quietPhase && up && loadStart < 0 && loadEnd < 0)
            {
                double x = r.NextDouble();
                if (x < 0.0015)
                {   // save sent for loading
                    lastSave = hc; loadTo = hc;
                    send(host.NewEpoch("1"), true, false, true);
                    loadStart = now + 0.5 + r.NextDouble() * 3; loads++;
                }
                else if (x < 0.0025 && hc > lastSave)
                {   // the host loads its last save
                    w++; hc = lastSave; loadTo = hc; driftAt.Clear();
                    send(host.NewEpoch("all"), true, false, true);
                    loadStart = now + 0.5 + r.NextDouble() * 3; loads++; hostLoads++;
                }
                else if (x < 0.004)
                {   // cut
                    up = false; upAt = now + 0.5 + r.NextDouble() * 5; cuts++;
                    foreach (var m in link) { long e; List<DecisionItem> got; if (!m.IsEpoch && Decisions.Decode(m.Body, out e, out got)) foreach (var it in got) { int n; lost.TryGetValue(it.Domain, out n); lost[it.Domain] = n + 1; } }
                    link.Clear();
                }
                else if (x < 0.01) lead = Math.Max(-40, Math.Min(5, lead + r.Next(11) - 5));
            }
            if (!up && now >= upAt)
            {
                up = true; lastAt = now;
                send(host.EpochMessage(""), true, true, false);
            }
            // delivery
            while (link.Count > 0 && link.Peek().At <= now)
            {
                Msg m = link.Dequeue();
                if (m.IsEpoch)
                {
                    long e, ns; string ld; Dictionary<string, long> t; bool ct;
                    if (Decisions.DecodeEpoch(m.Body, out e, out ns, out ld, out t, out ct)) store.Announce(e, ns, t, ct, m.ForMe, m.Welcome);
                }
                else { long e; List<DecisionItem> got; if (Decisions.Decode(m.Body, out e, out got)) store.Arrive(e, got); }
            }
            // a load of this copy
            if (loadStart >= 0 && now >= loadStart)
            {
                if (!up) { loadStart = -1; continue; }   // the save did not come: no load
                loadStart = -1; loadEnd = now + 1 + r.NextDouble() * 7;
            }
            if (loadEnd >= 0)
            {
                if (now < loadEnd) continue;
                loadEnd = -1; store.Loaded(); jc = loadTo; startJ = loadTo; wj = w; ownRolled.Clear(); holdKey = null;
                if (driftAt.Count > 0) mended++;
            }
            // joined copy
            int target = quietPhase ? hc : Math.Min(script.Count, hc + lead);
            int steps = 1 + r.Next(30);
            while (jc < target && steps-- > 0 && fail == null)
            {
                Pos p = script[jc];
                if (p.HostOnly) { jc++; continue; }
                if (p.JoinedOnly) { List<int> l; if (!driftAt.TryGetValue(p.Subj, out l)) driftAt[p.Subj] = l = new List<int>(); l.Add(jc); drifts++; }
                string key = wj + "." + jc;
                var a = store.Ask(dom[p.Subj], subj[p.Subj], wait[p.Subj], 3, now);
                if (a.Verdict == DecisionVerdict.Hold)
                {
                    if (holdKey != key || now - holdLast > 3) { holdKey = key; holdSince = now; }   // the store's rule: a gap longer than the wait starts afresh
                    holdLast = now;
                    if (now - holdSince > 3 + 1e-6) fail = "waitcap: " + key + " held " + (now - holdSince).ToString("0.00") + " s";
                    holds++;
                    break;
                }
                holdKey = null;
                if (a.Verdict == DecisionVerdict.Use)
                {
                    uses++;
                    string exp; truth.TryGetValue(key, out exp);
                    if (a.Value != exp)
                    {
                        bool drifted = false;
                        List<int> l;
                        if (driftAt.TryGetValue(p.Subj, out l)) foreach (int dp in l) if (dp >= startJ && dp < jc) drifted = true;
                        if (p.JoinedOnly) drifted = true;
                        string src = a.Value != null && a.Value.StartsWith("v") ? a.Value.Substring(1, a.Value.LastIndexOf('.') - 1) : null;
                        if (drifted) { }
                        else if (src != null && ownRolled.Contains(src)) fail = "nolate: run " + key + " used the host's value for run " + src + ", which this copy had rolled its own for";
                        else fail = (mended > 0 ? "noshift" : "paired") + ": run " + key + " of " + subj[p.Subj] + " used " + a.Value + ", expected " + (exp ?? "(none)");
                    }
                }
                else { owns++; ownRolled.Add(key); store.Own(dom[p.Subj], subj[p.Subj], a.Occ, "o" + key); }
                jc++;
            }
            foreach (string d in new[] { Decisions.Script, Decisions.Pit })
            {
                if (store.Waiting(d) > cap && fail == null) fail = "bounded: " + d + " holds " + store.Waiting(d) + " results, cap " + cap;
                if (store.OwnKept(d) > DecisionStore.MaxOwnPerDomain && fail == null) fail = "bounded: " + d + " keeps " + store.OwnKept(d) + " own rolls";
            }
        }
        // ledger: everything the host sent is accounted for once the link is quiet
        if (fail == null && link.Count == 0 && host.Pending == 0)
            foreach (string d in host.Domains)
            {
                var hc_ = host.Counters(d); var c = store.Counters(d); int l; lost.TryGetValue(d, out l);
                int sum = c.Used + c.LateSame + c.LateDiffers + c.LateUnseen + c.HostSkipped + c.Expired + c.Evicted + c.Stale + c.Dup + c.Unsynced + store.Waiting(d) + l;
                if (hc_.Sent != sum) { fail = "ledger: " + d + " sent " + hc_.Sent + " but " + sum + " accounted (" + c.Report() + ", lost " + l + ", waiting " + store.Waiting(d) + ")"; break; }
            }
        coverage = "uses " + uses + " own " + owns + " holds " + holds + " cuts " + cuts + " loads " + loads + " hostLoads " + hostLoads + " drifts " + drifts;
        foreach (string d in store.Domains) if (d != "") coverage += " | " + d + ": " + store.Counters(d).Report();
        return fail;
    }

    static int EnvInt(string n, int def) { int v; return int.TryParse(Environment.GetEnvironmentVariable(n), out v) ? v : def; }

    static void Fuzz()
    {
        bool campaign = Environment.GetEnvironmentVariable("COOP_FUZZ_DECIDE") == "1";
        int runs = campaign ? EnvInt("COOP_FUZZ_RUNS", 500) : 40, first = campaign ? EnvInt("COOP_FUZZ_SEED", 1) : 1;
        string mutant = campaign ? Environment.GetEnvironmentVariable("COOP_FUZZ_MUTANT") : null;
        int bad = 0; string cov = null; int used = 0, late = 0, evicted = 0, stale = 0, skipped = 0, held = 0, expired = 0;
        for (int seed = first; seed < first + runs; seed++)
        {
            string c, f = FuzzRun(seed, mutant, out c);
            if (f != null) { bad++; if (bad <= 5) Console.WriteLine("      [decisions fuzz] seed " + seed + ": " + f + "\n      [decisions fuzz] replay: COOP_FUZZ_DECIDE=1 COOP_FUZZ_SEED=" + seed + " COOP_FUZZ_RUNS=1" + (mutant != null ? " COOP_FUZZ_MUTANT=" + mutant : "")); }
            if (cov == null) cov = c;
            foreach (string part in c.Split('|'))
            {
                used += Count(part, "used"); late += Count(part, "lateDiffers") + Count(part, "lateSame"); evicted += Count(part, "evicted");
                stale += Count(part, "stale"); skipped += Count(part, "hostSkipped"); held += Count(part, "held"); expired += Count(part, "expired");
            }
        }
        Console.WriteLine("info [decisions fuzz] coverage over " + runs + " runs: used " + used + " late " + late + " held " + held + " evicted " + evicted + " stale " + stale + " expired " + expired + " hostSkipped " + skipped);
        if (mutant != null) Check(bad > 0, "planted '" + mutant + "' is caught (" + bad + " of " + runs + " seeds)");
        else Check(bad == 0, "fuzz: " + runs + " seeds from " + first + " pass paired, nolate, noshift, ledger, bounded, waitcap (" + bad + " failed)");
        Check(used > 0 && late > 0 && evicted > 0 && stale + expired > 0 && skipped > 0 && held > 0, "fuzz coverage: results used, late, evicted, stale or expired, skipped, held all happened");
        if (campaign) return;
        foreach (var m in new[] { "decide_fifo", "decide_evict_oldest", "decide_late_reused" })
        {
            int caught = 0; string what = null;
            for (int seed = 1; seed <= 20; seed++) { string c, f = FuzzRun(seed, m, out c); if (f != null) { caught++; if (what == null) what = f.Split(':')[0]; } }
            Check(caught > 0, "self-check: the planted '" + m + "' bug is caught (" + caught + " of 20 seeds, first by '" + what + "')");
        }
    }

    static int Count(string s, string name)
    {
        string[] w = s.Split(' ');
        for (int i = 0; i + 1 < w.Length; i++) if (w[i] == name) { int n; if (int.TryParse(w[i + 1], out n)) return n; }
        return 0;
    }
}
