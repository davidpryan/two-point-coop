// Thread "pairclosest" (game data scan row 4, late-chapter clones): look-alike units paired closest pairs first
// (src/Pairing.cs), and ScriptMatch using it (src/Campwire.cs). No sockets.
using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core;

static class PairingTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[pairing] " + what); if (!ok) failed++; }

    static Pairing.Spot S(string id, string kind, float x, float z = 0) { return new Pairing.Spot(id, kind, x, 0, z); }

    static string Show(List<Pairing.Match> pairs, IList<Pairing.Spot> h, IList<Pairing.Spot> l)
    {
        return string.Join(",", pairs.Select(m => h[m.Host].Id + "=" + l[m.Local].Id).ToArray());
    }

    public static int Run()
    {
        failed = 0;

        // The crossing case: host A at 0, host B at 2; local a at 1.2 (A's twin, a little off), local b at 2.1.
        // One by one, A takes b? No: A's nearest is a (1.2) - build the case where it is not: A at 1.0, B at 2.0,
        // locals at 1.6 (B's twin, 0.4 from B, 0.6 from A) and 0.0 (A's twin, 1.0 from A).
        var host = new List<Pairing.Spot> { S("A", "janitor", 1.0f), S("B", "janitor", 2.0f) };
        var local = new List<Pairing.Spot> { S("a", "janitor", 0.0f), S("b", "janitor", 1.6f) };
        List<Pairing.Match> old = Pairing.Pair(host, local, 40f, false);
        List<Pairing.Match> best = Pairing.Pair(host, local, 40f, true);
        Check(Show(old, host, local) == "A=b,B=a", "one by one: the first host unit takes the second's twin (the old rule, kept with the switch off): " + Show(old, host, local));
        Check(Show(best, host, local) == "A=a,B=b", "closest first: each takes its own twin: " + Show(best, host, local));
        Check(Pairing.Total(best) < Pairing.Total(old), "closest first moves less in total (" + Pairing.Total(best) + " < " + Pairing.Total(old) + ")");

        // Five staff of one kind in a ring, each copy's a little shifted; listed in another order here.
        host = new List<Pairing.Spot>();
        local = new List<Pairing.Spot>();
        for (int i = 0; i < 5; i++)
        {
            double a = i * 2 * Math.PI / 5;
            host.Add(S("H" + i, "Janitor", (float)(3 * Math.Cos(a)), (float)(3 * Math.Sin(a))));
        }
        int[] order = { 3, 0, 4, 1, 2 };
        foreach (int i in order)
        {
            double a = i * 2 * Math.PI / 5 + 0.25;   // turned a little: each local is still nearest its own host unit
            local.Add(S("L" + i, "janitor", (float)(3 * Math.Cos(a)), (float)(3 * Math.Sin(a))));
        }
        best = Pairing.Pair(host, local, 40f, true);
        Check(best.Count == 5 && best.All(m => host[m.Host].Id.Substring(1) == local[m.Local].Id.Substring(1)), "five look-alike staff in a ring: each paired with its own (kind compared without case): " + Show(best, host, local));
        Check(best.Select(m => m.Host).SequenceEqual(new[] { 0, 1, 2, 3, 4 }), "the pairs come in the host's order");

        // Kinds, radius, leftovers.
        host = new List<Pairing.Spot> { S("A", "doctor", 0), S("B", "nurse", 0), S("C", "doctor", 100) };
        local = new List<Pairing.Spot> { S("x", "nurse", 0.1f), S("y", "doctor", 0.2f), S("z", "doctor", 0.3f) };
        best = Pairing.Pair(host, local, 20f, true);
        Check(Show(best, host, local) == "A=y,B=x", "another kind is never paired, a unit beyond the radius is left out, a spare local unit stays unpaired: " + Show(best, host, local));
        Check(Pairing.Pair(host, new List<Pairing.Spot>(), 20f, true).Count == 0 && Pairing.Pair(null, local, 20f, true).Count == 0, "nothing to pair: no pairs");

        // Ties: equal distances keep the host's order, then the local one (both copies log the same).
        host = new List<Pairing.Spot> { S("A", "k", 0), S("B", "k", 0) };
        local = new List<Pairing.Spot> { S("a", "k", 1), S("b", "k", -1) };
        Check(Show(Pairing.Pair(host, local, 5f, true), host, local) == "A=a,B=b", "a tie: the host's first unit takes the first local unit");

        return failed;
    }
}
