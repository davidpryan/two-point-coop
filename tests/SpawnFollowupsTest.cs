using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core;

/// <summary>Post-spawn follow-ups, time tunnel era mirror, research reward picks (src/Core/SpawnFollowups.cs).</summary>
static class SpawnFollowupsTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[pspawn] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        try { Book(); Tunnel(); Picks(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "PSPAWN PASSED" : "PSPAWN: " + failed + " FAILED");
        return failed;
    }

    static void Book()
    {
        var b = new FollowupBook { PendingTtl = 10, GoneTtl = 5 };
        var objs = new Dictionary<int, object>();
        Func<int, object> cur = id => { object o; return objs.TryGetValue(id, out o) ? o : null; };
        b.Add(1, new byte[] { 1 }, 0);
        b.Add(2, new byte[] { 2 }, 0);
        Check(b.Due(cur, 1).Count == 0 && b.PendingCount == 2, "decision before the patient: kept pending");
        var p1 = new object(); objs[1] = p1;
        var due = b.Due(cur, 2);
        Check(due.Count == 1 && due[0].Key == 1 && due[0].Value[0] == 1, "patient arrived: due once");
        b.MarkApplied(1, p1);
        Check(b.Due(cur, 3).Count == 0 && b.IsAppliedTo(1, p1), "applied: not due again for the same object");
        Check(b.Due(cur, 11).Count == 0 && b.Count == 1 && b.Expired == 1, "a pending one whose patient never came expires");
        var p1b = new object(); objs[1] = p1b;
        Check(b.Due(cur, 12).Count == 1, "patient recreated (another object): due again");
        b.MarkApplied(1, p1b);
        objs.Remove(1);
        b.Due(cur, 13);
        Check(b.Count == 1, "gone for a moment: kept");
        b.Due(cur, 19);
        Check(b.Count == 0, "gone for good: dropped");
        b.Add(0, new byte[0], 0);
        Check(b.Count == 0, "NetId 0 is ignored");
    }

    static void Tunnel()
    {
        int era; float t;
        Check(TunnelMirror.Key(2, 0f) == "2" && TunnelMirror.Key(2, 3f) == "2s", "change key: era and switching, not the timer");
        Check(TunnelMirror.Merge(1, 0f, 2, 0f, out era, out t) && era == 2 && t == 0f, "other era, host not switching");
        Check(TunnelMirror.Merge(1, 0f, 3, 4.5f, out era, out t) && era == 3 && t == 4.5f, "other era, host switching: host's timer");
        Check(!TunnelMirror.Merge(2, 1.2f, 2, 4f, out era, out t) && t == 1.2f, "same era, both switching: local timer kept");
        Check(TunnelMirror.Merge(2, 1.2f, 2, 0f, out era, out t) && t == 0f, "host finished the switch: local ends too");
        Check(TunnelMirror.Merge(2, 0f, 2, 3f, out era, out t) && t == 3f, "host switching, local not: host's timer");
        Check(!TunnelMirror.Merge(2, 0f, 2, 0f, out era, out t), "same: nothing to do");
    }

    static void Picks()
    {
        var q = new ResearchPicks { Max = 2 };
        float pts;
        Check(q.Take(out pts) == null, "nothing queued: null (vanilla pick)");
        q.Add("A", 10); q.Add("B", 20); q.Add("C", 30);
        Check(q.Count == 2, "capped");
        Check(q.Take(out pts) == "B" && pts == 20 && q.Take(out pts) == "C" && q.Count == 0, "oldest first");
    }
}
