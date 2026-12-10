using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core;

/// <summary>NetBinder: binding the client's loaded entities to the host's NetIds.</summary>
static class NetBindTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[netbind] " + what); if (!ok) failed++; }
    class Obj { public string Name; }

    static BindEntry E(int net, string kind, int gid, string def, float x = 0, float z = 0) { return new BindEntry { NetId = net, Kind = kind, GameId = gid, Def = def, X = x, Z = z }; }
    static BindCandidate<Obj> C(string kind, int gid, string def, float x = 0, float z = 0) { return new BindCandidate<Obj> { Obj = new Obj { Name = kind + gid }, Kind = kind, GameId = gid, Def = def, X = x, Z = z }; }

    public static int Run()
    {
        var m = new BindManifest { Epoch = 7 };
        m.Entries.Add(E(1, "room", 10, "GP", 5, 5)); m.Entries.Add(E(2, "item", 11, "Desk", 6, 5)); m.Entries.Add(E(3, "patient", 12, "Pat", 1, 1));
        var back = BindManifest.Decode(m.Encode());
        Check(back.Epoch == 7 && back.Entries.Count == 3 && back.Entries[1].Def == "Desk" && back.Entries[2].GameId == 12 && back.Entries[0].X == 5f, "manifest round trip");
        bool threw = false; try { BindManifest.Decode(new byte[] { 1, 0, 0, 0, 5 }); } catch (Exception) { threw = true; }
        Check(threw, "a truncated manifest throws");

        // 1. Same save: game ids agree, list order is irrelevant.
        var cands = new List<BindCandidate<Obj>> { C("patient", 12, "Pat", 1, 1), C("item", 11, "Desk", 6, 5), C("room", 10, "GP", 5, 5) };
        var r = NetBinder.Resolve(m, cands);
        Check(r.Clean && r.ById == 3 && r.ByPosition == 0 && r.Matched.Single(k => k.Key == 2).Value.Name == "item11", "game ids bind regardless of list order");

        // 2. Lists diverge: the client has an extra patient and lacks a host room item. Nothing is mismatched.
        var m2 = new BindManifest();
        m2.Entries.Add(E(1, "patient", 20, "Pat")); m2.Entries.Add(E(2, "patient", 21, "Pat")); m2.Entries.Add(E(3, "patient", 22, "Pat"));
        var c2 = new List<BindCandidate<Obj>> { C("patient", 21, "Pat"), C("patient", 99, "Pat", 50, 50), C("patient", 22, "Pat") };
        var r2 = NetBinder.Resolve(m2, c2);
        Check(r2.Matched.Count == 2 && r2.Matched.Single(k => k.Key == 2).Value.Name == "patient21" && r2.MissingLocal.Count == 1 && r2.MissingLocal[0].NetId == 1 && r2.Extra.Count == 1 && r2.Extra[0].GameId == 99, "diverged lists: matches by id, reports host-only and client-only");

        // 3. Kind or definition mismatch on the same game id is never bound.
        var m3 = new BindManifest(); m3.Entries.Add(E(1, "item", 5, "Desk", 3, 3));
        var r3 = NetBinder.Resolve(m3, new List<BindCandidate<Obj>> { C("room", 5, "Desk", 3, 3), C("item", 5, "Chair", 30, 30) });
        Check(r3.Matched.Count == 0 && r3.MissingLocal.Count == 1 && r3.Extra.Count == 2, "same id but other kind or definition is not bound");

        // 4. Ids renumbered: fall back to position, nearest first, no crossing.
        var m4 = new BindManifest(); m4.Entries.Add(E(1, "item", 1, "Chair", 10, 10)); m4.Entries.Add(E(2, "item", 2, "Chair", 10.5f, 10));
        var near2 = C("item", 77, "Chair", 10.45f, 10); var near1 = C("item", 78, "Chair", 10.05f, 10);
        var r4 = NetBinder.Resolve(m4, new List<BindCandidate<Obj>> { near2, near1 });
        Check(r4.ByPosition == 2 && r4.Matched.Single(k => k.Key == 1).Value == near1.Obj && r4.Matched.Single(k => k.Key == 2).Value == near2.Obj, "position fallback pairs the nearest, no crossover");
        var r4b = NetBinder.Resolve(m4, new List<BindCandidate<Obj>> { C("item", 77, "Chair", 40, 40) });
        Check(r4b.Matched.Count == 0 && r4b.MissingLocal.Count == 2 && r4b.Extra.Count == 1, "too far apart: not bound");

        // 5. Duplicates and bad ids in the manifest, and a candidate is used once.
        var m5 = new BindManifest(); m5.Entries.Add(E(1, "staff", 3, "Doc")); m5.Entries.Add(E(1, "staff", 3, "Doc")); m5.Entries.Add(E(0, "staff", 4, "Doc")); m5.Entries.Add(E(2, "staff", 3, "Doc"));
        var r5 = NetBinder.Resolve(m5, new List<BindCandidate<Obj>> { C("staff", 3, "Doc") });
        Check(r5.Matched.Count == 1 && r5.Matched[0].Key == 1 && r5.MissingLocal.Count == 1 && r5.MissingLocal[0].NetId == 2, "duplicate or zero NetIds ignored; a candidate binds once");

        // 6. Feeds NetIds: a client binds the result.
        var ids = new NetIds<Obj>(); ids.NewEpoch(m.Epoch);
        foreach (var kv in r.Matched) ids.Bind(kv.Key, kv.Value);
        Obj o; Check(ids.Epoch == 7 && ids.Count == 3 && ids.TryGet(3, out o) && o.Name == "patient12", "result binds into NetIds under the host's epoch");

        // 7. Host side: ids are assigned once for the whole session (H1). A second snapshot (join or resync) renumbers nothing.
        var hostIds = new NetIds<Obj>(); hostIds.NewEpoch();
        var room = C("room", 1, "GP", 5, 5); var item = C("item", 2, "Desk", 6, 5); var pat = C("patient", 3, "Pat", 1, 1);
        var snap1 = NetBinder.HostSync(hostIds, new List<BindCandidate<Obj>> { room, item, pat });
        int epoch1 = hostIds.Epoch;
        var late = C("staff", 4, "Doc", 2, 2);
        var snap2 = NetBinder.HostSync(hostIds, new List<BindCandidate<Obj>> { pat, late, room, item });   // another order, a new hire
        Check(snap1.Select(e => e.NetId).SequenceEqual(new[] { 1, 2, 3 }), "first snapshot numbers 1..3");
        Check(snap2.Single(e => e.Kind == "room").NetId == 1 && snap2.Single(e => e.Kind == "item").NetId == 2 && snap2.Single(e => e.Kind == "patient").NetId == 3 && snap2.Single(e => e.Kind == "staff").NetId == 4, "second snapshot keeps every id and numbers only the new object");
        Check(hostIds.Epoch == epoch1, "a join or resync does not change the epoch");
        var snap3 = NetBinder.HostSync(hostIds, new List<BindCandidate<Obj>> { room, late });   // item and patient gone, then a new one
        var fresh = C("item", 9, "Desk", 7, 7);
        var snap4 = NetBinder.HostSync(hostIds, new List<BindCandidate<Obj>> { room, late, fresh });
        Check(snap3.Count == 2 && hostIds.IdOf(item.Obj) == 0 && snap4.Single(e => e.Kind == "item").NetId == 5, "gone objects are dropped and their ids never reused");
        // an existing client (bound from snapshot 1) and a late joiner (from snapshot 2) agree on every shared id
        var mA = new BindManifest { Epoch = epoch1 }; mA.Entries.AddRange(snap1);
        var mB = new BindManifest { Epoch = epoch1 }; mB.Entries.AddRange(snap2);
        var cb = new List<BindCandidate<Obj>> { C("room", 1, "GP", 5, 5), C("item", 2, "Desk", 6, 5), C("patient", 3, "Pat", 1, 1), C("staff", 4, "Doc", 2, 2) };
        var rb = NetBinder.Resolve(mB, cb);
        Check(rb.Clean && rb.Matched.Single(k => k.Key == 1).Value.Name == "room1" && rb.Matched.Single(k => k.Key == 4).Value.Name == "staff4", "late joiner binds to the same ids");

        // 8. Applicant keys travel in the manifest.
        var m8 = new BindManifest { Epoch = 2 }; m8.Applicants.Add(new BindApplicant { Type = "Doctor", Index = 3, Key = "h2.17" });
        var b8 = BindManifest.Decode(m8.Encode());
        Check(b8.Applicants.Count == 1 && b8.Applicants[0].Key == "h2.17" && b8.Applicants[0].Index == 3 && b8.Applicants[0].Type == "Doctor", "applicant keys round trip in the manifest");

        Console.WriteLine(failed == 0 ? "NETBIND PASSED" : "NETBIND: " + failed + " FAILED");
        return failed;
    }
}
