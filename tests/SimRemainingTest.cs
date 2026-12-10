using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;

/// <summary>Second sim-authority wave (src/Core/SimRemaining.cs): routing mirror, field snapshots (month stats, challenge counters),
/// ambulance loads, pending statistics, edit locks over several rooms.</summary>
static class SimRemainingTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[simrest] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        try { Routes(); Blobs(); Sent(); Loads(); Pending(); Locks(); RoutedWorld(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "SIMREST PASSED" : "SIMREST: " + failed + " FAILED");
        return failed;
    }

    static void Routes()
    {
        var b = new RouteBook { Settle = 1.5, SettleIdle = 4, Cooldown = 6 };
        Check(!b.ShouldRedirect(1, 10, 20, true, 0), "a new host target is not followed at once");
        Check(!b.ShouldRedirect(1, 10, 20, true, 1.0), "still settling");
        Check(b.ShouldRedirect(1, 10, 20, true, 1.6), "stable host target, other local target: redirect");
        Check(!b.ShouldRedirect(1, 10, 20, true, 2.0), "cooldown after a redirect");
        Check(!b.ShouldRedirect(1, 10, 10, true, 3.0) && b.Agreed == 1, "same target: nothing to do");
        Check(!b.ShouldRedirect(1, 11, 10, true, 8.0), "the host changed its mind: settle again");
        Check(b.ShouldRedirect(1, 11, 10, true, 9.6), "then redirect (cooldown over)");
        Check(!b.ShouldRedirect(2, 10, 20, false, 0) && !b.ShouldRedirect(2, 10, 20, false, 5), "a busy patient is never redirected");
        Check(b.ShouldRedirect(2, 10, 20, true, 5), "once free, it is");
        b.ShouldRedirect(3, 10, 0, true, 0);
        Check(!b.ShouldRedirect(3, 10, 0, true, 2), "no local target: wait longer (it may pick one itself)");
        Check(b.ShouldRedirect(3, 10, 0, true, 4.1), "no local target after the idle settle: redirect");
        Check(!b.ShouldRedirect(4, 0, 20, true, 100) && b.Count == 3, "no host target: nothing kept");
        b.ShouldRedirect(1, 0, 0, true, 50);
        Check(b.Count == 2, "a host target that ended is forgotten");
        Check(b.Redirected == 4 && b.Report().Contains("4"), "counted");
        int room, reason;
        Check(RouteBook.Decode(RouteBook.Encode(17, 1), out room, out reason) && room == 17 && reason == 1, "prop round trip");
        Check(!RouteBook.Decode("", out room, out reason) && !RouteBook.Decode("x:1", out room, out reason) && !RouteBook.Decode("0:1", out room, out reason), "bad props rejected");
    }

    class Month
    {
        public int Revenue, NetProfit; public float Morale; public double Time; public bool Flag; public string Note = "";
        public int[] Trained = new int[4];
        public int[,] Reached = new int[2, 3];
        public double[,] Times = new double[2, 2];
        public object Date = new object();          // skipped (not a simple type)
        public List<int> Months = new List<int>();  // skipped
        public readonly int Fixed = 5;              // skipped (readonly scalar)
        int _secret = 3;
        public int Secret { get { return _secret; } }
    }

    static void Blobs()
    {
        var h = new Month { Revenue = 1200, NetProfit = -50, Morale = 0.731f, Time = 1e-9, Flag = true, Note = "a,b|c\nd\\" };
        h.Trained[2] = 7; h.Reached[1, 2] = 4; h.Times[0, 1] = 2.5;
        string blob = FieldBlob.Encode(h);
        Check(blob.Contains("Revenue=1200") && !blob.Contains("Date=") && !blob.Contains("Months=") && !blob.Contains("Fixed="), "public simple fields only");
        var c = new Month();
        int n = FieldBlob.Apply(c, blob);
        Check(c.Revenue == 1200 && c.NetProfit == -50 && c.Morale == 0.731f && c.Time == 1e-9 && c.Flag && c.Note == "a,b|c\nd\\", "scalars copied exactly");
        Check(c.Trained[2] == 7 && c.Reached[1, 2] == 4 && c.Times[0, 1] == 2.5, "arrays copied");
        Check(n == 9, "nine fields changed (" + n + ")");
        Check(FieldBlob.Apply(c, blob) == 0, "applying again changes nothing");
        var arr = c.Trained;
        h.Trained[0] = 1; FieldBlob.Apply(c, FieldBlob.Encode(h));
        Check(ReferenceEquals(arr, c.Trained) && c.Trained[0] == 1, "an array of the same size is written in place");
        h.Trained = new int[6]; h.Trained[5] = 9; FieldBlob.Apply(c, FieldBlob.Encode(h));
        Check(c.Trained.Length == 6 && c.Trained[5] == 9, "an array of another size is replaced");
        // named private fields (challenge counters)
        string pb = FieldBlob.Encode(new Month(), new[] { "_secret", "Revenue", "Missing" });
        Check(pb.Contains("_secret=3") && !pb.Contains("Missing"), "named private fields, unknown names skipped");
        var d = new Month();
        FieldBlob.Apply(d, "_secret=11\nRevenue=x\nNope=1\nFlag=1\n\ngarbage");
        Check(d.Secret == 11 && d.Revenue == 0 && d.Flag, "bad values and unknown names are skipped, the rest applied");
        Check(FieldBlob.Apply(null, blob) == 0 && FieldBlob.Apply(d, "") == 0 && FieldBlob.Encode(null) == "", "null and empty");
    }

    static void Sent()
    {
        var s = new SentBook();
        Check(s.Changed("e1", "a") && !s.Changed("e1", "a") && s.Changed("e1", "b"), "only changes go out");
        s.Changed("e2", "x");
        s.Keep(new HashSet<string> { "e2" });
        Check(s.Count == 1 && s.Changed("e1", "b"), "ended keys are dropped (a new challenge with the same key is sent again)");
    }

    static void Loads()
    {
        var l = new AmbulanceLoads { MaxWaitSeconds = 100 };
        l.Add(5, new[] { 1, 2 }, 0); l.Add(5, new[] { 2, 3, 0 }, 10);
        Check(l.Waiting(5) == 3 && l.Waiting(6) == 0, "patients wait per ambulance item, no duplicates, no zero ids");
        var t = l.Take(5);
        Check(t.SequenceEqual(new[] { 1, 2, 3 }) && l.Waiting(5) == 0 && l.Boarded == 3, "taken in order once");
        Check(l.Take(5).Count == 0, "nothing left");
        l.Add(7, new[] { 9 }, 0); l.Add(8, new[] { 10 }, 50);
        var ex = l.Expired(120);
        Check(ex.Count == 1 && ex.ContainsKey(7) && l.Count == 1 && l.GivenUp == 1, "a load that waited too long is given up");
        l.Clear();
        Check(l.Count == 0 && l.Report().Contains("boarded 3"), "clear and report");
    }

    static void Pending()
    {
        var p = new PendingStats { Cap = 2 };
        p.Put(PendingStats.Key("m", 1, 2, 0), "A"); p.Put(PendingStats.Key("m", 1, 3, 0), "B"); p.Put(PendingStats.Key("m", 1, 2, 0), "A2");
        Check(p.Count == 2, "same key replaced");
        p.Put(PendingStats.Key("y", 1, 0, 0), "C");
        Check(p.Count == 2, "capped");
        var got = new List<string>();
        int n = p.Drain((k, v) => { if (k.StartsWith("m|1|2")) { got.Add(v); return true; } return false; });
        Check(n == 1 && got[0] == "A2" && p.Count == 1, "only what applies is taken");
    }

    static void Locks()
    {
        var l = new EditLocks();
        int h;
        l.TryAcquire(10, 0, out h);
        Func<int, string> nameOf = p => p == 0 ? "Host" : null;
        Check(l.CheckAny(new[] { 3, 10 }, 1, nameOf) == "Host is editing this room", "an action touching a room the host edits is refused (any of its rooms)");
        Check(l.CheckAny(new[] { 3, 4 }, 1, nameOf) == null && l.CheckAny(new[] { 10 }, 0, nameOf) == null, "other rooms, or the holder itself: allowed");
        Check(l.CheckAny(null, 1, nameOf) == null && l.Rooms.SequenceEqual(new[] { 10 }), "null list; rooms listed");
    }

    /// <summary>Two copies route the same patients with their own shuffle; the client follows the host's targets through the book and ends
    /// on the host's room for every patient that is free to walk.</summary>
    static void RoutedWorld()
    {
        var hostRng = new Random(1); var cliRng = new Random(2);
        var book = new RouteBook { Settle = 1, SettleIdle = 3, Cooldown = 5 };
        int[] rooms = { 101, 102, 103 };
        var host = new Dictionary<int, int>(); var cli = new Dictionary<int, int>();
        for (int p = 1; p <= 40; p++) { host[p] = rooms[hostRng.Next(3)]; cli[p] = rooms[cliRng.Next(3)]; }
        int differ0 = host.Count(kv => cli[kv.Key] != kv.Value);
        for (double t = 0; t <= 12; t += 0.5)
            foreach (int p in host.Keys)
            {
                bool busy = p % 10 == 0;   // in a room being treated
                if (book.ShouldRedirect(p, host[p], cli[p], !busy, t)) cli[p] = host[p];
            }
        int differ = host.Count(kv => cli[kv.Key] != kv.Value);
        int busyDiffer = host.Count(kv => kv.Key % 10 == 0 && cli[kv.Key] != kv.Value);
        Check(differ0 > 10, "the two shuffles disagree at first (" + differ0 + " of 40)");
        Check(differ == busyDiffer, "after the mirror only busy patients still differ (" + differ + ")");
        Check(book.Redirected == differ0 - busyDiffer, "one redirect per differing free patient (" + book.Redirected + ")");
    }
}
