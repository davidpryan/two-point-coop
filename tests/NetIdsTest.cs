using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core;

/// <summary>NetIds: host-assigned ids per epoch, client bindings, stale epochs.</summary>
static class NetIdsTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[netids] " + what); if (!ok) failed++; }

    class Thing { public string Name; public bool Dead; public override bool Equals(object o) { return true; } public override int GetHashCode() { return 1; } }

    public static int Run()
    {
        var host = new NetIds<Thing>();
        host.NewEpoch();
        var a = new Thing { Name = "a" }; var b = new Thing { Name = "b" };
        int ia = host.Assign(a), ib = host.Assign(b);
        Check(ia == 1 && ib == 2 && host.Assign(a) == 1, "host: ids count from 1, the same object keeps its id");
        Check(host.IdOf(a) == 1 && host.IdOf(new Thing()) == 0 && host.IdOf(null) == 0, "IdOf: unknown or null object is 0");
        Check(host.Count == 2, "reference identity: two objects that Equals() each other still get two ids");

        var client = new NetIds<Thing>();
        client.NewEpoch(host.Epoch);
        var la = new Thing { Name = "local-a" };
        client.Bind(ia, la);
        Thing got;
        Check(client.TryGet(1, out got) && got == la && client.IdOf(la) == 1, "client: a bound id finds its local object and back");
        Check(client.TryGet(client.Epoch, 1, out got) && !client.TryGet(client.Epoch + 1, 1, out got) && got == null, "an id of another epoch is refused");
        var lb = new Thing { Name = "local-b" };
        client.Bind(1, lb);
        Check(client.IdOf(la) == 0 && client.IdOf(lb) == 1 && client.Count == 1, "rebinding an id replaces the older object");
        client.Bind(2, lb);
        Check(!client.TryGet(1, out got) && client.TryGet(2, out got) && got == lb, "binding an object to a new id moves it");
        bool threw = false; try { client.Bind(0, la); } catch (ArgumentOutOfRangeException) { threw = true; }
        Check(threw, "id 0 cannot be bound");

        host.NewEpoch();
        Check(host.Epoch == 2 && host.Count == 0 && host.IdOf(a) == 0 && host.Assign(b) == 1, "a new epoch forgets everything and counts from 1");

        var m = new NetIds<Thing>(); m.NewEpoch();
        var t1 = new Thing(); var t2 = new Thing(); var t3 = new Thing();
        m.Assign(t1); m.Assign(t2); m.Assign(t3);
        t2.Dead = true;
        List<int> gone = m.Prune(t => t.Dead);
        Check(gone.Count == 1 && gone[0] == 2 && m.Count == 2 && !m.TryGet(2, out got), "Prune forgets destroyed objects");
        Check(m.Remove(t1) && !m.Remove(t1) && m.Remove(3) && m.Count == 0, "Remove by object or id");
        Check(m.Assign(new Thing()) == 4, "ids are not reused within an epoch");

        // S33-6: Prune(id, obj) sees every binding once with its id, removes the chosen ones, returns them in id order
        var p = new NetIds<Thing>(); p.NewEpoch();
        var ps = new List<Thing>(); for (int i = 0; i < 20; i++) { var t = new Thing { Name = "p" + i, Dead = i % 3 == 0 }; ps.Add(t); p.Assign(t); }
        var seen = new HashSet<int>(); bool idsMatch = true;
        List<int> pg = p.Prune((id, t) => { seen.Add(id); if (p.IdOf(t) != id) idsMatch = false; return t.Dead; });
        var want = Enumerable.Range(0, 20).Where(i => ps[i].Dead).Select(i => i + 1).ToList();   // Thing.Equals is always true: no IndexOf
        Check(seen.Count == 20 && idsMatch, "Prune(id, obj): every binding seen once with its own id");
        Check(pg.SequenceEqual(want) && p.Count == 20 - want.Count && ps.All(t => (p.IdOf(t) == 0) == t.Dead), "Prune(id, obj): removes the chosen ids, returned in id order");
        Check(p.Prune((id, t) => false).Count == 0 && p.Count == 20 - want.Count, "Prune(id, obj): nothing chosen, nothing removed");

        Console.WriteLine(failed == 0 ? "NETIDS PASSED" : "NETIDS: " + failed + " FAILED");
        return failed;
    }
}
