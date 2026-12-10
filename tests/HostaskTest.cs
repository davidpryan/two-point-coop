using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TwoPointCoop.Core;

/// <summary>#430 step 1: the joined copy's table of requests to the host (src/Hostask.cs). A fake host and a fake joined
/// copy hold a party list each and pass the real ask, answer and .done values. No network, no game.</summary>
static class HostaskTest {
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[hostask] " + what); if (!ok) failed++; }

    public static int Run() {
        try { OnePerKey(); Answers(); Epoch(); Timeout(); Done(); Crossing(); RefusalChangesNothing(); Held(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "HOSTASK PASSED" : "HOSTASK: " + failed + " FAILED");
        return failed;
    }

    static Dictionary<string, string> V(params string[] kv) {
        var v = new Dictionary<string, string>();
        for (int i = 0; i + 1 < kv.Length; i += 2) v[kv[i]] = kv[i + 1];
        return v;
    }

    static void OnePerKey() {
        var t = new Hostask();
        var a = t.Ask("build", "your build", 0, 10, V("ids", "a,b"), "story.party");
        Check(a != null && a["ids"] == "a,b" && a[Hostask.KeyField] == "build" && a[Hostask.ReqField] != "" && a[Hostask.EpochField] == t.Epoch.ToString(), "an ask carries the caller's values, its key, number and epoch");
        Check(t.Ask("build", "your build", 1, 10, V("ids", "a,c")) == null, "the same key is not asked again while it waits");
        Check(t.Ask("levelup:u1", "a level-up", 1, 30, null) != null && t.Count == 2, "another key may be asked at the same time");
        Check(t.Touches("story.party") && !t.Touches("story.levels"), "a pending request names the state-check keys it will change");
    }

    static void Answers() {
        var t = new Hostask();
        var a = t.Ask("build", "your build", 0, 10, null);
        var wrong = Hostask.MakeAnswer(a, null); wrong[Hostask.ReqField] = "999";
        Check(t.OnAnswer(wrong).Verdict == Hostask.Verdict.Ignored && t.IsPending("build"), "an answer to another request number is ignored and the request still waits");
        var o = t.OnAnswer(Hostask.MakeAnswer(a, null));
        Check(o.Verdict == Hostask.Verdict.Taken && !t.IsPending("build") && o.Request.Key == "build", "a taken answer ends the request");
        Check(t.OnAnswer(Hostask.MakeAnswer(a, null)).Verdict == Hostask.Verdict.Ignored, "a second (late) answer is ignored");
        a = t.Ask("build", "your build", 1, 10, null);
        o = t.OnAnswer(Hostask.MakeAnswer(a, "the host has the party screen open itself"));
        Check(o.Verdict == Hostask.Verdict.Refused && o.Why == "the host has the party screen open itself" && o.Line.Contains("nothing changed here") && o.Line.Contains("your build"), "a refusal ends it with the host's reason in one line (" + o.Line + ")");
        Check(t.OnAnswer(V(Hostask.KeyField, "nothing")).Verdict == Hostask.Verdict.Ignored, "an answer for a key nobody asked is ignored");
    }

    static void Epoch() {
        var t = new Hostask();
        var a = t.Ask("build", "your build", 0, 10, null);
        var dropped = t.NewEpoch();
        Check(dropped.Count == 1 && t.Count == 0, "a load drops every pending request");
        Check(t.OnAnswer(Hostask.MakeAnswer(a, null)).Verdict == Hostask.Verdict.Ignored, "an answer from before the load is ignored");
        var b = t.Ask("build", "your build", 1, 10, null);
        Check(b != null && b[Hostask.EpochField] != a[Hostask.EpochField], "after a load the same key can be asked again, in the new epoch");
        var old = Hostask.MakeAnswer(a, null); old[Hostask.ReqField] = b[Hostask.ReqField];
        Check(t.OnAnswer(old).Verdict == Hostask.Verdict.Ignored && t.IsPending("build"), "an old-epoch answer does not end a new request even with the same number");
    }

    static void Timeout() {
        var t = new Hostask();
        t.Ask("build", "your build", 0, 10, null);
        t.Ask("levelup:u1", "a level-up", 0, 30, null);
        Check(t.Expire(9.9).Count == 0, "nothing expires before its deadline");
        var gone = t.Expire(10);
        Check(gone.Count == 1 && gone[0].Key == "build" && t.IsPending("levelup:u1"), "each kind has its own deadline");
        Check(Hostask.NoAnswerLine("your build").Contains("did not answer") && Hostask.NoAnswerLine("your build").Contains("nothing changed here"), "the timeout line says nothing changed");
        Check(t.Ask("build", "your build", 11, 10, null) != null, "an expired key may be asked again");
    }

    static void Done() {
        var host = new Hostask(); var joined = new Hostask();
        var d1 = host.MakeDone("build", V("ids", "a,b"));
        var d2 = host.MakeDone("build", V("ids", "a,c"));
        Check(d1[Hostask.SeqField] == "1" && d2[Hostask.SeqField] == "2", "the host numbers its .done per key");
        Check(joined.TakeDone(d1) && !joined.TakeDone(d1), "a repeated .done is not applied twice");
        Check(joined.TakeDone(d2) && !joined.TakeDone(d1), "an older .done after a newer one is not applied");
        joined.NewEpoch();
        Check(joined.TakeDone(host.MakeDone("build", V("ids", "a"))), "a .done is applied after a load too (it is the host's truth)");
        Check(joined.TakeDone(V(Hostask.KeyField, "build", "ids", "x")), "a .done without a number (older host) is applied");
        Check(joined.TakeDone(host.MakeDone("levelup:u1", null)), "keys are numbered apart");
    }

    /// <summary>The host's own change and a joined player's request cross: the last .done wins on every copy.</summary>
    static void Crossing() {
        var hostT = new Hostask(); var joinedT = new Hostask();
        string hostParty = "a,b", joinedParty = "a,b";
        var ask = joinedT.Ask("build", "your build", 0, 10, V("ids", "a,c"));
        hostParty = "a,d"; var own = hostT.MakeDone("build", V("ids", hostParty));   // the host's own screen first
        string why = "the host chose the party itself moments ago";
        var answer = Hostask.MakeAnswer(ask, why);
        if (joinedT.TakeDone(own)) joinedParty = own["ids"];
        var o = joinedT.OnAnswer(answer);
        Check(o.Verdict == Hostask.Verdict.Refused && joinedParty == hostParty, "crossing: the request is refused and the joined copy has the host's party from its .done");
    }

    /// <summary>Oracle "a refused request changes nothing on the asker", with its twin: a copy that applies before the answer fails it.</summary>
    static void RefusalChangesNothing() {
        Check(Asker(false) == "a,b", "a refused request changes nothing on the asker");
        Check(Asker(true) != "a,b", "twin: a copy that applies its pick before the answer is caught by the same oracle");
    }

    static string Asker(bool applyFirst) {
        var t = new Hostask();
        string party = "a,b";
        var ask = t.Ask("build", "your build", 0, 10, V("ids", "a,c"));
        if (applyFirst) party = ask["ids"];
        var o = t.OnAnswer(Hostask.MakeAnswer(ask, "the host is busy"));
        if (o.Verdict == Hostask.Verdict.Taken) party = ask["ids"];
        return party;
    }

    /// <summary>Run D: the host holds a request while it saves and says so; the asker's deadline moves out (an 11 s save outlasted the 10 s wait).</summary>
    static void Held() {
        var t = new Hostask();
        var ask = t.Ask("build", "your build", 0, 10, V("ids", "a,c"));
        Check(t.OnHeld(Hostask.MakeAnswer(ask, null), 8, Hostask.HeldSeconds), "held: the notice for the pending request is taken");
        Check(t.Expire(11).Count == 0 && t.IsPending("build"), "held: still waiting after the old deadline (10 s)");
        var answer = t.OnAnswer(Hostask.MakeAnswer(ask, null));
        Check(answer.Verdict == Hostask.Verdict.Taken, "held: the late answer is taken, not ignored");
        var t2 = new Hostask();
        var ask2 = t2.Ask("build", "your build", 0, 10, V("ids", "a,c"));
        Check(t2.Expire(11).Count == 1, "held: without the notice the request expires at its deadline (as before)");
        var t3 = new Hostask();
        var ask3 = t3.Ask("build", "your build", 0, 10, V("ids", "a,c"));
        var other = Hostask.MakeAnswer(ask3, null); other["req"] = "99";
        Check(!t3.OnHeld(other, 5, 60) && t3.Expire(11).Count == 1, "held: a notice for another request is ignored");
        var t4 = new Hostask();
        t4.Ask("build", "your build", 0, 10, V("ids", "a,c"));
        t4.KeepWaiting(9, 30);
        Check(t4.Expire(20).Count == 0 && t4.Expire(40).Count == 1, "held: while the host loads the wait goes on, then ends 30 s after the last word");
    }
}
