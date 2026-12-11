using System;
using TwoPointCoop.Core.Coop;

/// <summary>Quick +1/-1 clicks on a client (src/Core/Coop/PendingTargets.cs).</summary>
static class PendingTargetsTest {
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[pendingtargets] " + what); if (!ok) failed++; }

    public static int Run() {
        try {
            var p = new PendingTargets(2.0);
            Check(p.Base("speed", 1, 0) == 1, "nothing sent: the current value is the base");
            int t = p.Base("speed", 1, 0) + 1; p.Note("speed", t, 0);
            Check(p.Base("speed", 1, 0.1) == 2, "a second click before the replay builds on the target already sent");
            t = p.Base("speed", 1, 0.1) + 1; p.Note("speed", t, 0.1);
            Check(t == 3 && p.Base("speed", 1, 0.2) == 3, "three quick clicks ask for three steps, not one");
            Check(p.Base("speed", 3, 0.5) == 3 && p.Count == 0, "the local value caught up: the entry goes");
            p.Note("elec.Applicants", 4, 1.0);
            Check(p.Base("elec.Applicants", 3, 3.5) == 3 && p.Count == 0, "a target never reached (refused, lost) goes stale after the hold");
            p.Note("extra.7", 2, 5.0);
            Check(p.Base("extra.8", 0, 5.1) == 0 && p.Base("extra.7", 1, 5.1) == 2, "keys are independent");
            p.Forget("extra.7");
            Check(p.Base("extra.7", 1, 5.2) == 1, "a refusal forgets the target");
            p.Note("x", 5, 10.0);
            Check(p.Base("x", 4, 9.0) == 4, "a clock that went backwards (new session) does not keep an old target");
            p.Clear(); p.Note("a", 1, 20.0); p.Note("b", 1, 21.5);
            Check(p.Expire(21.9) == 0 && p.Count == 2, "expire: nothing stale yet");
            Check(p.Expire(22.1) == 1 && p.Count == 1 && p.Base("b", 0, 22.1) == 1, "expire: only the stale mark goes (the hire row comes back)");
            Check(p.Expire(10.0) == 1 && p.Count == 0, "expire: a clock that went backwards drops the rest");
            p.Note("y", 1, 0); p.Clear();
            Check(p.Count == 0 && p.Base(null, 7, 0) == 7, "clear empties; a null key passes the current value");
        } catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "PENDINGTARGETS PASSED" : "PENDINGTARGETS: " + failed + " FAILED");
        return failed;
    }
}
