using System;
using System.Collections.Generic;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;

/// <summary>Game-free parts of the open-items fixes: refused slider drags (OptimisticChain), two clients holding one item (ItemHolds),
/// emergency challenge keys (ObjectiveKey.WithInstance/Base) and parked patients the host still lists (DepartureBook).</summary>
static class OpenItemsTest {
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[openitems] " + what); if (!ok) failed++; }

    public static int Run() {
        try { Chain(); } catch (Exception ex) { Check(false, "chain threw " + ex); }
        try { Holds(); } catch (Exception ex) { Check(false, "holds threw " + ex); }
        try { Keys(); } catch (Exception ex) { Check(false, "keys threw " + ex); }
        try { Parked(); } catch (Exception ex) { Check(false, "parked threw " + ex); }
        try { LevelMessageCloses(); } catch (Exception ex) { Check(false, "message closes threw " + ex); }
        Console.WriteLine(failed == 0 ? "OPENITEMS PASSED" : "OPENITEMS: " + failed + " FAILED");
        return failed;
    }

    static void Chain() {
        var c = new OptimisticChain();
        // a drag 50 -> 55 in five steps, every step refused (host away): the last refusal puts back 50, not 54
        for (int v = 50; v < 55; v++) c.Sent("pol|name=DiagnosisCertainty", v.ToString(), 0);
        string back = null;
        for (int v = 51; v <= 55; v++) back = c.Refused("pol|name=DiagnosisCertainty", (v - 1).ToString());
        Check(back == "50" && c.Count == 0, "a whole refused drag goes back to where it began (" + back + ")");
        // the first three steps accepted, the last two refused: back to the last accepted value
        for (int v = 50; v < 55; v++) c.Sent("k", v.ToString(), 1);
        c.Accepted("k", "51"); c.Accepted("k", "52"); c.Accepted("k", "53");
        c.Refused("k", "53"); back = c.Refused("k", "54");
        Check(back == "53" && c.Count == 0, "accepted steps move the base: a later refusal goes back to the last accepted (" + back + ")");
        Check(c.Refused("unknown", "7") == "7", "no chain: the request's own was");
        c.Sent("s", "1", 10); c.Sent("s", "2", 100);
        Check(c.Refused("s", "2") == "2", "a chain with no answer for long is started again by the next request");
        c.Sent("j", "a|b", 0);
        Check(c.ConfirmedWhileOpen("j", 1) == "a|b" && c.ConfirmedWhileOpen("other", 1) == null, "a digest meanwhile compares the confirmed value");
        c.Accepted("j", "a|b|c");
        Check(c.ConfirmedWhileOpen("j", 1) == null, "closed chain: the local value counts");
        c.Sent("j", "z", 0); Check(c.ConfirmedWhileOpen("j", 100) == null, "stale chain is ignored");
        // S25-P3: my drag 50 -> 52 is open, another player's 70 is accepted, my drag goes on from 70 and is refused: back to 70, not 50
        c.Clear();
        c.Sent("p", "50", 0); c.Sent("p", "51", 0);
        c.OtherAccepted("p", "70");
        c.Sent("p", "70", 0);
        c.Refused("p", "50"); c.Refused("p", "51"); back = c.Refused("p", "70");
        Check(back == "70" && c.Count == 0, "another player's accepted change becomes the base of my open drag (" + back + ")");
        c.OtherAccepted("none", "1");
        Check(c.Count == 0, "another player's change with no open chain starts none");
        c.Clear(); c.Sent("x", "1", 0); c.Clear();
        Check(c.Count == 0 && c.Refused(null, "3") == "3", "clear empties; a null key passes was");
    }

    // S25-P4/P5: the host's rule for a client's close of a level message (seen, host closes, the player's baseline, host closed it)
    static void LevelMessageCloses() {
        var V = typeof(MessageCloses.Verdict);
        Check(MessageCloses.Judge(0, 0, 0, false) == MessageCloses.Verdict.Take, "first showing, nothing closed yet: taken");
        Check(MessageCloses.Judge(0, 1, 0, false) == MessageCloses.Verdict.Stale, "seen 0 (none) under host close 1 and no baseline: a close of the earlier showing, ignored");
        Check(MessageCloses.Judge(0, 1, 1, true) == MessageCloses.Verdict.Resend, "player loaded after close 1 and the host has it closed: decision sent again");
        Check(MessageCloses.Judge(0, 1, 1, false) == MessageCloses.Verdict.Take, "loaded after close 1 and the host shows it again: taken");
        Check(MessageCloses.Judge(1, 1, 0, true) == MessageCloses.Verdict.Later, "saw close 1 and closes again while the host has it closed: a newer showing, later");
        Check(MessageCloses.Judge(1, 1, 0, false) == MessageCloses.Verdict.Take, "saw close 1, host shows it again: taken");
        Check(MessageCloses.Judge(1, 2, 1, false) == MessageCloses.Verdict.Stale, "baseline older than the host's last close: still stale");
        Check(MessageCloses.IsRepeat(2, 2) && !MessageCloses.IsRepeat(2, 1) && !MessageCloses.IsRepeat(2, -1) && !MessageCloses.IsRepeat(0, 0), "client: a resent decision it already had is a repeat; unnumbered never");
        var b = new System.Collections.Generic.Dictionary<string, int> { { "k", 3 } };
        Check(MessageCloses.BaselineOf(b, "k") == 3 && MessageCloses.BaselineOf(b, "x") == 0 && MessageCloses.BaselineOf(null, "k") == 0, "baseline lookup");
        Check(V.IsEnum, "verdict enum");
    }

    static void Holds() {
        var h = new ItemHolds();
        int who;
        Check(h.TryAcquire(10, 1, 0, out who) && who == 1, "client 1 picks up item 10");
        Check(!h.TryAcquire(10, 2, 1, out who) && who == 1, "client 2 cannot pick up the same item (holder 1)");
        Check(h.HolderOf(10, 2) == 1, "holder known");
        Check(h.TryAcquire(11, 1, 3, out who) && h.HolderOf(10, 3) == -1, "a player holds one item: a new pickup releases the old");
        Check(!h.Release(11, 2) && h.HolderOf(11, 4) == 1, "only the holder releases");
        Check(h.Release(11, 1) && h.Count == 0, "the holder's move/sell/let-go releases");
        h.TryAcquire(12, 3, 10, out who);
        Check(h.HolderOf(12, 10 + h.MaxSeconds + 1) == -1 && h.Count == 0, "a lost release expires");
        h.TryAcquire(13, 2, 0, out who); h.TryAcquire(14, 3, 0, out who);
        var freed = h.ReleaseAll(2);
        Check(freed.Count == 1 && freed[0] == 13 && h.HolderOf(14, 1) == 3, "a player leaving frees only their hold");
        Check(h.HolderOf(14, -5) == -1, "a clock that went backwards (new session) drops the hold");
    }

    static void Keys() {
        string k = ObjectiveKey.Make(false, 0, true, "AmbulanceEmergencyFire", "x", "d");
        Check(k == "cAmbulanceEmergencyFire", "a challenge key is its config");
        string k3 = ObjectiveKey.WithInstance(k, "3"), k4 = ObjectiveKey.WithInstance(k, "4");
        Check(k3 != k4 && k3 == "cAmbulanceEmergencyFire#3", "two live emergencies of one config get different keys");
        Check(ObjectiveKey.Base(k3) == k && ObjectiveKey.Base(k) == k, "the base key drops the instance only");
        Check(ObjectiveKey.WithInstance(k, null) == k && ObjectiveKey.WithInstance("s12", "3") == "s12" && ObjectiveKey.WithInstance(null, "1") == null, "no instance or not a challenge: unchanged");
        Check(ObjectiveKey.Base("uPlot_ab#c") == "uPlot_ab#c", "only challenge keys have an instance part");
    }

    static void Parked() {
        var d = new DepartureBook();
        d.Park(5, 0, "left"); d.Park(6, 0, "ghost");
        d.HostFrame(new HashSet<int> { 5 }, 1);   // 5 is in the host's frames, 6 is a kind frames do not carry
        var ex = d.Expired(d.MaxParkSeconds + 10);
        Check(ex.Count == 1 && ex[0] == 6, "the timer without frames releases only what frames never listed");
        var rel = d.HostFrame(new HashSet<int> { 5 }, d.MaxParkSeconds + 20);
        Check(rel.Count == 1 && rel[0] == 5, "a framed patient is released by the frame path, which knows the host still has it");
    }
}
