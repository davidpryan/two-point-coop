using System;
using System.Collections.Generic;
using TwoPointCoop.Core;

/// <summary>Order-free digest hashes and the loose pest binding (src/Core/DigestLines.cs).</summary>
static class DigestLinesTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[digestlines] " + what); if (!ok) failed++; }

    sealed class Obj { public int Gid; public Obj(int g) { Gid = g; } }

    public static int Run()
    {
        failed = 0;
        string a = DigestLines.Hash(new List<string> { "b", "a", "c" }), b = DigestLines.Hash(new List<string> { "c", "b", "a" });
        Check(a == b && a.EndsWith("/3"), "same lines in another order give the same hash");
        Check(DigestLines.Hash(new List<string> { "a", "b" }) != DigestLines.Hash(new List<string> { "ab" }), "line breaks count");
        Check(DigestLines.Hash(new List<string>()) == "811c9dc5/0", "empty set");
        Check(DigestLines.HalfTile(3.5f) == 7 && DigestLines.HalfTile(3.4999f) == 7 && DigestLines.HalfTile(3.9999f) == 8 && DigestLines.HalfTile(4.0001f) == 8, "half-tile grid absorbs float noise at x.0 and x.5");
        Check(DigestLines.HalfTile(-0.0001f) == 0 && DigestLines.HalfTile(-2.5f) == -5, "negative coordinates");
        Check(DigestLines.Degrees(-90f) == 270 && DigestLines.Degrees(359.9996f) == 0 && DigestLines.Degrees(90.0002f) == 90 && DigestLines.Degrees(720f) == 0, "rotations in whole degrees 0..359");
        Check(DigestLines.Item("Bench", 3.5f, 4.0001f, -90f) == DigestLines.Item("Bench", 3.50001f, 3.9999f, 270f), "an item replayed with float noise has the same line");
        Check(DigestLines.Item("Bench", 3.5f, 4f, 0f) != DigestLines.Item("Bench", 4f, 4f, 0f), "half a tile apart is different");
        Check(DigestLines.Flags(new[] { true, false, true }) == "101", "flags");

        // loose binding
        var ids = new NetIds<Obj>();
        var o1 = new Obj(10); var o2 = new Obj(11); var mine = new Obj(10);   // mine: made from a host decision, local counter clashes with 10
        ids.Bind(5, mine);
        var live = new List<Obj> { o1, o2, mine };
        Check(ReferenceEquals(LooseBind.Resolve(ids, 5, 99, live, x => x.Gid, true), mine), "a bound key wins");
        Check(ReferenceEquals(LooseBind.Resolve(ids, 7, 10, live, x => x.Gid, true), o1), "client: an unbound save object is found by the host's game id, bound objects are skipped");
        Check(ids.IdOf(o1) == 7, "and bound to the key");
        Check(LooseBind.Resolve(ids, 0, 12, live, x => x.Gid, true) == null, "unknown game id: nothing");
        live.Remove(o1);
        Check(LooseBind.Resolve(ids, 7, 0, live, x => x.Gid, true) == null && ids.IdOf(o1) == 0, "a stale binding is dropped");
        var host = new NetIds<Obj>(); var h1 = new Obj(20); host.Assign(h1);
        Check(ReferenceEquals(LooseBind.Resolve(host, 0, 20, new[] { h1 }, x => x.Gid, false), h1), "host: found by game id even when numbered");
        Check(LooseBind.Resolve(new NetIds<Obj>(), 0, 30, new[] { new Obj(30), new Obj(30) }, x => x.Gid, true) == null, "two with one game id: no guess");
        Console.WriteLine(failed == 0 ? "DIGESTLINES PASSED" : "DIGESTLINES: " + failed + " FAILED");
        return failed;
    }
}
