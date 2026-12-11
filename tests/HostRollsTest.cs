using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core;

/// <summary>Host rolls that used to stay local: raccoon raids, alien flashes, low-hygiene effects (src/Core/HostRolls.cs).</summary>
static class HostRollsTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[rolls] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        try { Queue(); QueueOrderAndCap(); Bins(); DigestLine(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "ROLLS PASSED" : "ROLLS: " + failed + " FAILED");
        return failed;
    }

    static void Queue()
    {
        var q = new RollQueue { Ttl = 10 };
        var here = new HashSet<int>();
        q.Add(5, new byte[] { 1 }, 0);
        q.Add(0, new byte[] { 9 }, 0);
        Check(q.Count == 1, "an event for an unnumbered character is not kept");
        Check(q.Take(here.Contains, 1).Count == 0 && q.Count == 1, "character not here yet: the event waits");
        here.Add(5);
        var r = q.Take(here.Contains, 2);
        Check(r.Count == 1 && r[0].Key == 5 && r[0].Value[0] == 1 && q.Count == 0, "character arrived: handed out once and removed");
        Check(q.Take(here.Contains, 3).Count == 0, "one-shot: not handed out again");
        q.Add(6, new byte[] { 2 }, 3);
        Check(q.Take(here.Contains, 12).Count == 0 && q.Count == 1, "within the TTL: kept");
        Check(q.Take(here.Contains, 14).Count == 0 && q.Count == 0 && q.Expired == 1, "past the TTL: dropped and counted");
    }

    static void QueueOrderAndCap()
    {
        var q = new RollQueue { Ttl = 100, Max = 3 };
        q.Add(1, new byte[] { 1 }, 0); q.Add(2, new byte[] { 2 }, 0); q.Add(1, new byte[] { 3 }, 0);
        var r = q.Take(id => id == 1, 1);
        Check(r.Count == 2 && r[0].Value[0] == 1 && r[1].Value[0] == 3, "on then off for one character: kept in arrival order");
        Check(q.Count == 1, "the other character's event still waits");
        q.Add(3, new byte[] { 4 }, 1); q.Add(4, new byte[] { 5 }, 1); q.Add(5, new byte[] { 6 }, 1);
        Check(q.Count == 3 && q.Dropped == 1, "over the cap: the oldest goes");
        var q2 = new RollQueue();
        q2.Add(7, new byte[] { 7 }, 1); q2.Add(7, new byte[] { 8 }, 1); q2.Add(8, new byte[] { 9 }, 1);
        int calls = 0;
        q2.Take(id => { calls++; return false; }, 2);
        Check(calls == 2 && q2.Count == 3, "each id is looked up once per take (" + calls + ")");
    }

    static void Bins()
    {
        var here = new HashSet<int> { 10, 11, 12, 13 };
        var l = RaccoonBins.Merge(11, new[] { 12, 10, 12, 99, 11, 0, 13 }, here.Contains);
        Check(l.SequenceEqual(new[] { 12, 10, 13 }), "host order kept; attacked bin, repeats, unknown and unnumbered bins left out (" + string.Join(",", l.Select(x => x.ToString()).ToArray()) + ")");
        Check(RaccoonBins.Merge(10, new int[0], here.Contains).Count == 0, "the host's last attack: nothing left here either (the raid can end)");
        Check(RaccoonBins.Merge(10, null, null).Count == 0, "no list: empty");
        Check(RaccoonBins.Merge(0, new[] { 5, 6 }, null).SequenceEqual(new[] { 5, 6 }), "no lookup: every numbered bin kept");
    }

    static void DigestLine()
    {
        string a = RollDigest.Line(new[] { new KeyValuePair<int, string>(7, "fx"), new KeyValuePair<int, string>(3, "1"), new KeyValuePair<int, string>(0, "x") });
        string b = RollDigest.Line(new[] { new KeyValuePair<int, string>(3, "1"), new KeyValuePair<int, string>(7, "fx") });
        Check(a == b && a == "3:1;7:fx", "order-free, unnumbered left out (" + a + ")");
        Check(RollDigest.Line(null) == "", "nothing: empty line");
    }
}
