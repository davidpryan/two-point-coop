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

        // 9. Applicant data, plots and kudosh ride in the manifest tail; a v1 manifest (keys only) still decodes.
        var ad = new ApplicantData { Def = "Doctor", Sex = 1, Rank = 2, Happiness = 77.5f, Experience = 123.456f, FeePct = 10f, First = "Name_F_12", Last = "Name_L_3", User = "Dr Who", Flavour = "4,7" };
        ad.Traits.Add("Lazy"); ad.Traits.Add("Tidy");
        ad.Quals.Add(new ApplicantData.Qual { Def = "GP1", Complete = true, Points = 0f }); ad.Quals.Add(new ApplicantData.Qual { Def = "Psych2", Complete = false, Points = 12.5f });
        var m9 = new BindManifest { Epoch = 3, HostSilver = 2500 };
        m9.Entries.Add(E(1, "room", 10, "GP", 5, 5));
        m9.Applicants.Add(new BindApplicant { Type = "Doctor", Index = 0, Key = "h3.1", Data = ad });
        m9.Applicants.Add(new BindApplicant { Type = "Nurse", Index = 0, Key = "h3.2" });   // no data
        m9.Plots.Add(new BindPlot { Index = 0, Bought = true, Built = true }); m9.Plots.Add(new BindPlot { Index = 1, Bought = true, Built = true }); m9.Plots.Add(new BindPlot { Index = 2, Bought = false, Built = false });
        var b9 = BindManifest.Decode(m9.Encode());
        var d9 = b9.Applicants[0].Data;
        Check(b9.Entries.Count == 1 && b9.HostSilver == 2500 && b9.Applicants.Count == 2 && b9.Applicants[1].Data == null && d9 != null
            && d9.Def == "Doctor" && d9.Sex == 1 && d9.Rank == 2 && d9.Happiness == 77.5f && d9.Experience == 123.456f && d9.FeePct == 10f
            && d9.First == "Name_F_12" && d9.Last == "Name_L_3" && d9.User == "Dr Who" && d9.Flavour == "4,7"
            && d9.Traits.SequenceEqual(new[] { "Lazy", "Tidy" }) && d9.Quals.Count == 2 && d9.Quals[1].Def == "Psych2" && !d9.Quals[1].Complete && d9.Quals[1].Points == 12.5f && d9.Quals[0].Complete,
            "applicant data, plots and kudosh round trip in the manifest");
        Check(b9.ClosedInEdit.Count == 0, "no room closed in edit: empty list round trips");
        m9.ClosedInEdit.Add(7); m9.ClosedInEdit.Add(12);
        var b9c = BindManifest.Decode(m9.Encode());
        Check(b9c.ClosedInEdit.Count == 2 && b9c.ClosedInEdit[0] == 7 && b9c.ClosedInEdit[1] == 12 && b9c.HostSilver == 2500, "rooms closed before the host's blueprint edit round trip (S38-J1)");
        var old9 = m9.Encode(); Array.Resize(ref old9, old9.Length - 4 - 2 * 4);
        Check(BindManifest.Decode(old9).ClosedInEdit.Count == 0 && BindManifest.Decode(old9).HostSilver == 2500, "a manifest from before S38-J1 (ends at kudosh) still decodes");
        m9.ClosedInEdit.Clear();
        Check(b9.Plots.Count == 3 && b9.Plots[1].Bought && !b9.Plots[2].Bought && PlotDiff.Owned(b9.Plots) == "0,1", "plot ownership round trips");
        Check(ad.Fingerprint() == ApplicantData.Decode(ad.Encode()).Fingerprint(), "applicant data round trips on its own (HireStaff blob, applicant decision)");
        // a v1 manifest: keys only, no tail
        var v1 = new System.IO.MemoryStream(); var w1 = new System.IO.BinaryWriter(v1);
        w1.Write(4); w1.Write(0); w1.Write(1); w1.Write("Doctor"); w1.Write(2); w1.Write("h4.9"); w1.Flush();
        var b1 = BindManifest.Decode(v1.ToArray());
        Check(b1.Applicants.Count == 1 && b1.Applicants[0].Key == "h4.9" && b1.Applicants[0].Data == null && b1.Plots.Count == 0 && b1.HostSilver == -1, "a v1 manifest (keys only) still decodes");
        bool threw9 = false; try { var junk = m9.Encode(); Array.Resize(ref junk, junk.Length - 3); BindManifest.Decode(junk); } catch (Exception) { threw9 = true; }
        Check(threw9, "a truncated tail throws");

        // 10. Applicant matching: by pool index when the data agrees, else by data; leftovers reported both ways.
        Func<string, int, string, ApplicantData> AD = (def, rank, first) => new ApplicantData { Def = def, Rank = rank, First = first, Last = "L", Experience = 10f };
        var hostApps = new List<BindApplicant> {
            new BindApplicant { Type = "Doctor", Index = 0, Key = "h1.1", Data = AD("Doctor", 0, "A") },
            new BindApplicant { Type = "Doctor", Index = 1, Key = "h1.2", Data = AD("Doctor", 1, "B") },
            new BindApplicant { Type = "Nurse", Index = 0, Key = "h1.3", Data = AD("Nurse", 0, "C") },
            new BindApplicant { Type = "Janitor", Index = 0, Key = "h1.4", Data = AD("Janitor", 0, "D") } };
        Func<string, int, ApplicantData, ApplicantCandidate<Obj>> AC = (type, ix, d) => new ApplicantCandidate<Obj> { Obj = new Obj { Name = d.First }, Type = type, Index = ix, Fingerprint = d.Fingerprint() };
        // the loaded pool: Doctor B moved to index 0, Doctor A missing, Nurse C at its index, an extra local janitor E
        var localApps = new List<ApplicantCandidate<Obj>> { AC("Doctor", 0, AD("Doctor", 1, "B")), AC("Nurse", 0, AD("Nurse", 0, "C")), AC("Janitor", 0, AD("Janitor", 0, "E")) };
        var am = ApplicantMatcher.Match(hostApps, localApps);
        Check(am.ByIndex == 1 && am.ByFingerprint == 1 && am.Matched.Single(k => k.Key.Key == "h1.2").Value.Name == "B" && am.Matched.Single(k => k.Key.Key == "h1.3").Value.Name == "C",
            "applicants match by index when the data agrees, else by data");
        Check(am.MissingLocal.Select(h => h.Key).OrderBy(k => k).SequenceEqual(new[] { "h1.1", "h1.4" }) && am.Extra.Count == 1 && am.Extra[0].Obj.Name == "E",
            "host-only applicants (to create) and client-only (to remove) are reported, never bound to a different person");
        var amOld = ApplicantMatcher.Match(new List<BindApplicant> { new BindApplicant { Type = "Doctor", Index = 0, Key = "h1.1" } }, new List<ApplicantCandidate<Obj>> { AC("Doctor", 0, AD("Doctor", 1, "B")) });
        Check(amOld.Matched.Count == 1 && amOld.ByIndex == 1, "an old manifest without data keys by pool index");
        Check(am.Summary(4).Contains("matched 2") && am.Summary(4).Contains("host-only 2"), "applicant summary for the bind log: " + am.Summary(4));

        // 11. Plot diff: what the client must buy, what is only here, build state.
        var hp = new List<BindPlot> { new BindPlot { Index = 0, Bought = true, Built = true }, new BindPlot { Index = 1, Bought = true, Built = true }, new BindPlot { Index = 2, Bought = false }, new BindPlot { Index = 3, Bought = true, Built = true } };
        var lp = new List<BindPlot> { new BindPlot { Index = 0, Bought = true, Built = true }, new BindPlot { Index = 1, Bought = false, Built = true }, new BindPlot { Index = 2, Bought = true, Built = true }, new BindPlot { Index = 3, Bought = true, Built = false } };
        var pd = PlotDiff.Compare(hp, lp);
        Check(pd.BuyHere.SequenceEqual(new[] { 1 }) && pd.OnlyHere.SequenceEqual(new[] { 2 }) && pd.BuildState.SequenceEqual(new[] { 3 }) && !pd.Clean, "plot diff: buy here, only here, build state");
        Check(PlotDiff.Compare(hp, hp).Clean, "same plots: clean");

        Console.WriteLine(failed == 0 ? "NETBIND PASSED" : "NETBIND: " + failed + " FAILED");
        return failed;
    }
}
