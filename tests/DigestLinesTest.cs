using System;
using System.Collections.Generic;
using TwoPointCoop.Core;

/// <summary>Order-free digest hashes and the loose pest binding (src/Core/DigestLines.cs).</summary>
static class DigestLinesTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[digestlines] " + what); if (!ok) failed++; }

    sealed class Obj { public int Gid; public Obj(int g) { Gid = g; } }

    /// <summary>Sweep 11: the per-item line cache and the hash memory give exactly the plain values, pass after pass, while items
    /// move by float noise, move for real, turn, change definition, come and go, and the walk order changes.</summary>
    static void CachedSameAsPlain()
    {
        var rnd = new Random(11);
        var items = new List<Obj>(); var def = new List<string>(); var x = new List<float>(); var z = new List<float>(); var rot = new List<float>();
        for (int i = 0; i < 300; i++) { items.Add(new Obj(i)); def.Add("Def" + rnd.Next(20)); x.Add(rnd.Next(-200, 200) * 0.5f); z.Add(rnd.Next(-200, 200) * 0.5f); rot.Add(rnd.Next(4) * 90f); }
        var cache = new ItemLineCache(); var hasher = new LineHasher();
        bool linesSame = true, hashSame = true; int reused = 0;
        for (int pass = 0; pass < 60; pass++)
        {
            int op = pass % 6;
            for (int k = 0; k < 5; k++)
            {
                int i = rnd.Next(items.Count);
                if (op == 1) x[i] += (float)(rnd.NextDouble() - 0.5) * 0.0004f;   // replay noise: same line
                else if (op == 2) z[i] += 0.5f;
                else if (op == 3) rot[i] = rot[i] - 360f + (float)(rnd.NextDouble() - 0.5) * 0.0004f;
                else if (op == 4) def[i] = "Def" + rnd.Next(20);
                else if (op == 5) { items.RemoveAt(i); def.RemoveAt(i); x.RemoveAt(i); z.RemoveAt(i); rot.RemoveAt(i); items.Add(new Obj(1000 + pass)); def.Add("New"); x.Add(1f); z.Add(2f); rot.Add(0f); }
            }
            if (pass == 30) { items.Reverse(); def.Reverse(); x.Reverse(); z.Reverse(); rot.Reverse(); }
            var cached = new List<string>(); var plain = new List<string>();
            int before = cache.Built;
            for (int i = 0; i < items.Count; i++)
            {
                if (pass == 40 && i % 7 == 0) continue;   // a pass that skips some items (they are built again later)
                string a = cache.Line(items[i], def[i], x[i], z[i], rot[i]), b = DigestLines.Item(def[i], x[i], z[i], rot[i]);
                if (a != b) linesSame = false;
                cached.Add(a); plain.Add(b);
            }
            cache.EndPass();
            reused += cached.Count - (cache.Built - before);
            var again = new List<string>(cached);
            string want = DigestLines.Hash(plain);
            if (hasher.Hash(cached) != want) hashSame = false;
            if (hasher.Hash(again) != want) hashSame = false;   // asked again unchanged: the remembered value
        }
        Check(linesSame, "cached item lines are the same text as DigestLines.Item (60 passes of moves, turns, noise, swaps)");
        Check(hashSame, "LineHasher gives the same value as DigestLines.Hash, changed or not");
        Check(reused > 60 * 250, "unchanged items reuse their line (" + reused + " reused)");
    }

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
        Check(DigestLines.Groups(new List<bool[]> { new[] { true, false }, new[] { true } }) == "10|1" && DigestLines.Groups(new List<bool[]>()) == "" && DigestLines.Groups(null) == "", "who-can-use groups");
        Check(DigestLines.Groups(new List<bool[]> { new[] { true }, new[] { false, true } }) != DigestLines.Groups(new List<bool[]> { new[] { true, false }, new[] { true } }), "who-can-use group boundaries count");
        Check(DigestLines.ReportedOpen(false, true, true) && !DigestLines.ReportedOpen(true, true, false) && DigestLines.ReportedOpen(true, false, false) && !DigestLines.ReportedOpen(false, false, true), "a room in local blueprint edit reports its open state from before the edit");
        // Sweep 37 (S37-S1): slow.applicants lines hash order-free; a keyless applicant or another type never matches
        var poolA = new List<string> { DigestLines.Applicant("Doctor", "h1.3"), DigestLines.Applicant("Doctor", "h1.5"), DigestLines.Applicant("Nurse", "h1.4") };
        var poolB = new List<string> { DigestLines.Applicant("Nurse", "h1.4"), DigestLines.Applicant("Doctor", "h1.5"), DigestLines.Applicant("Doctor", "h1.3") };
        Check(DigestLines.Hash(poolA) == DigestLines.Hash(poolB), "applicant pools in another order hash the same");
        var poolC = new List<string> { DigestLines.Applicant("Doctor", "h1.3"), DigestLines.Applicant("Doctor", "h1.5") };
        Check(DigestLines.Hash(poolA) != DigestLines.Hash(poolC), "an applicant one copy kept (lost removal) changes the hash");
        Check(DigestLines.Applicant("Doctor", null) == "Doctor:?" && DigestLines.Applicant("Doctor", "") == "Doctor:?", "an applicant without a key is '?'");
        Check(DigestLines.Applicant("Doctor", "h1.3") != DigestLines.Applicant("Nurse", "h1.3"), "the staff type is part of the line");
        Check(DigestLines.CloseAfterEditCancel(false, true) && !DigestLines.CloseAfterEditCancel(true, true) && !DigestLines.CloseAfterEditCancel(false, false), "a cancelled edit closes again only a room that was closed before it");

        // Sweep 53 (S53-1): world.prices lines
        Check(DigestLines.Price("RoomDefinition", "GPOffice", 0) == null, "a price at 0 has no line (no entry and 0 are the same price)");
        Check(DigestLines.Price("RoomDefinition", "GPOffice", 10) == "RoomDefinition/GPOffice=10" && DigestLines.Price("RoomDefinition", "GPOffice", -5) == "RoomDefinition/GPOffice=-5", "price line");
        Check(DigestLines.Price("RoomDefinition", "X", 10) != DigestLines.Price("IllnessDefinition", "X", 10), "the modifier type is part of the price line");

        // Sweep 56 (S56-1): slow.policy lines
        Check(DigestLines.Setting("StaffPromotion", "1") == "StaffPromotion=1", "setting line");
        Check(DigestLines.Setting("DiagnosisCertainty", "87.5", "90") == "DiagnosisCertainty=90", "an open request compares the host's last confirmed value");
        Check(DigestLines.Setting("QueueWarningLength", null) == "QueueWarningLength=", "no value: empty");
        Check(DigestLines.WorkLife(1, -1, "0.5") == "wlb/1/-1=0.5" && DigestLines.WorkLife(1, 0, "0.5") != DigestLines.WorkLife(2, 0, "0.5"), "work-life line keyed by type and rank");
        Check(DigestLines.WorkLife(0, 2, "0.8", "0.3") == "wlb/0/2=0.3", "work-life: confirmed value while open");
        Check(DigestLines.Hash(new List<string> { DigestLines.Setting("a", "1"), DigestLines.WorkLife(0, 0, "0.5") }) == DigestLines.Hash(new List<string> { DigestLines.WorkLife(0, 0, "0.5"), DigestLines.Setting("a", "1") }), "order-free hash");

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
        CachedSameAsPlain();
        Console.WriteLine(failed == 0 ? "DIGESTLINES PASSED" : "DIGESTLINES: " + failed + " FAILED");
        return failed;
    }
}
