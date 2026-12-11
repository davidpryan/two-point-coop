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
        try { Book(); Tunnel(); Picks(); Recreate(); }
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
        var q = new ResearchPicks { Max = 3 };
        float pts;
        Check(q.Take("c:a", out pts) == null, "nothing queued: null (vanilla pick)");
        q.Add("c:a", "A", 10); q.Add("c:b", "B", 20); q.Add("c:a", "A2", 11);
        Check(q.Take("c:b", out pts) == "B" && pts == 20, "a reward takes its own scope's pick, not the oldest of all");
        Check(q.Take("c:x", out pts) == null && q.Count == 2, "a scope with no pick: null, others untouched");
        Check(q.Take("c:a", out pts) == "A" && pts == 10, "oldest first within a scope");
        Check(q.Drop("c:a") == 1 && q.Count == 0, "scope ended: its unused picks are dropped");
        // a pick for an end this copy never replays (objective not active here) must not shift the next end's reward
        q.Add("c:skipped", "S", 5); q.Add("o:next", "N", 7);
        q.Drop("c:skipped");   // the skipped replay ends its scope
        Check(q.Take("o:next", out pts) == "N" && pts == 7 && q.Count == 0, "a stale pick of a skipped end is not taken by the next end");
        q.Add("", "U", 1); q.Add(null, "U2", 2);
        Check(q.CountOf("") == 2 && q.Take(null, out pts) == "U", "untagged picks: null and \"\" are the same scope");
        q.Clear();
        q.Add("a", "1", 1); q.Add("b", "2", 2); q.Add("c", "3", 3); q.Add("d", "4", 4);
        Check(q.Count == 3 && q.Take("a", out pts) == null && q.Dropped >= 1, "capped: the oldest goes first");
    }

    static void Recreate()
    {
        var b = new FollowupBook();
        var objs = new Dictionary<int, object>();
        Func<int, object> cur = id => { object o; return objs.TryGetValue(id, out o) ? o : null; };
        b.Add(7, new byte[] { 7 }, 0);
        var first = new object(); objs[7] = first;
        Check(!b.IsRecreate(7, first) && b.Previous(7) == null, "first patient object: a full follow-up (setup rolls, owner side effects)");
        b.MarkApplied(7, first);
        Check(!b.IsRecreate(7, first) && b.IsAppliedTo(7, first), "same object again: nothing to do");
        var again = new object(); objs[7] = again;
        Check(b.Due(cur, 1).Count == 1, "recreated by the entity frames: due again");
        Check(b.IsRecreate(7, again) && ReferenceEquals(b.Previous(7), first), "recreated: register only, the old object's state is readable");
        b.MarkApplied(7, again);
        Check(!b.IsRecreate(7, again) && b.Due(cur, 2).Count == 0, "after re-registering: not due, not a recreation");
        Check(!b.IsRecreate(99, again) && b.Previous(99) == null, "unknown NetId: no recreation");
    }
}
