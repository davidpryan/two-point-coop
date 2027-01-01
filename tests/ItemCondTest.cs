using System;
using System.Collections.Generic;
using TwoPointCoop.Core;

/// <summary>Item condition mirror and the digest rule for transient clutter (src/Core/ItemCond.cs).</summary>
static class ItemCondTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[itemcond] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        var b = new ItemCondBook();
        Check(b.Changed(1, 10f), "first sight is sent");
        Check(!b.Changed(1, 10.4f), "same quantised value is not re-sent");
        Check(b.Changed(1, 14f), "a moved value is sent");
        Check(ItemCondBook.Decode(ItemCondBook.Encode(13.1f)) == 14f, "quantised to steps of 2");
        b.Keep(new HashSet<int>());
        Check(b.Count == 0 && b.Changed(1, 14f), "a forgotten id is sent again");
        Check(ItemCondBook.Delta(50f, 51f) == 0f, "within tolerance: no correction");
        Check(ItemCondBook.Delta(50f, 60f) == 10f, "correct up to the host's value");
        Check(ItemCondBook.Delta(80f, 20f) == -60f, "repaired on the host: correct down");
        Check(ItemCondBook.Delta(50f, 100f) == 49f, "a host value at 100 is capped, the explosion is a decision");
        Check(ItemCondBook.Delta(99.5f, 100f) == 0f, "already at the cap: nothing");
        Check(ItemCondBook.Delta(50f, 100f, false) == 50f, "an item that cannot explode follows the host to 100 (breakdown)");
        Check(ItemCondBook.Delta(99f, 100f, false) == 1f, "a breakdown at 100 is never left to the tolerance");
        Check(ItemCondBook.Delta(100f, 100f, false) == 0f, "already broken down: nothing");
        Check(ItemCondBook.Delta(100f, 20f, false) == -80f, "repaired on the host: the breakdown is undone");
        Check(ItemCondBook.Delta(50f, 51f, false) == 0f, "uncapped: tolerance still applies under 100");
        Check(ItemRules.CountsInDigest("None", false, 500, false) && ItemRules.CountsInDigest("BrokenMachine", false, 3000, false), "bought items count in the digest");
        Check(!ItemRules.CountsInDigest("Litter", false, 0, false) && !ItemRules.CountsInDigest("MedicalWaste", false, 0, false) && !ItemRules.CountsInDigest("Ghost", false, 0, false), "janitor clutter does not count");
        Check(!ItemRules.CountsInDigest("Litter", false, 100, false), "clutter does not count even with a price");
        Check(!ItemRules.CountsInDigest("None", true, 100, false), "spawn-limited items do not count");
        Check(!ItemRules.CountsInDigest("None", false, 0, false), "unpriced items (animation props, debris, splats, wreckage) do not count");
        Check(!ItemRules.CountsInDigest("None", false, 250, true), "a priced definition SpawnItem produced does not count");
        Check(ItemRules.SamePlace(true, 0f, 0f, 0.01f, 0f, 0f) && ItemRules.SamePlace(true, 0f, 0f, 0f, -90f, 270f) && ItemRules.SamePlace(true, 0f, 0f, 0f, 359.8f, 0.1f), "a move back to the item's own spot and facing is a no-op");
        Check(!ItemRules.SamePlace(false, 0f, 0f, 0f, 0f, 0f) && !ItemRules.SamePlace(true, 1f, 0f, 0f, 0f, 0f) && !ItemRules.SamePlace(true, 0f, 0f, 0f, 0f, 90f), "another map, spot or facing is a real move");
        Check(ItemRules.Persistent("None", false) && ItemRules.Persistent("BrokenMachine", false) && !ItemRules.Persistent("Litter", false) && !ItemRules.Persistent("None", true), "the condition mirror skips only clutter");

        // learned SpawnItem definitions: host set merged into a client's, survives (process-wide), deterministic text
        var host = new SpawnedDefs(); var client = new SpawnedDefs();
        Check(host.Add("PropMug") && !host.Add("PropMug") && !host.Add("") && !host.Add(null), "a key is new once; empty keys ignored");
        host.Add("DebrisChunk"); client.Add("Vomit");
        Check(host.Pack() == "DebrisChunk\nPropMug", "packed sorted, one per line");
        var added = client.Merge(host.Pack());
        Check(added.Count == 2 && client.Contains("PropMug") && client.Contains("DebrisChunk") && client.Contains("Vomit") && client.Count == 3, "client merges the host's set and keeps its own");
        Check(client.Merge(host.Pack()).Count == 0, "merging the same set again adds nothing");
        Check(client.Merge("").Count == 0 && client.Merge(null).Count == 0, "empty payload is harmless");
        var a = new SpawnedDefs(); a.Add("b"); a.Add("a"); var b2 = new SpawnedDefs(); b2.Add("a"); b2.Add("b");
        Check(a.Pack() == b2.Pack(), "the same set gives the same text whatever the order learned");
        Console.WriteLine(failed == 0 ? "ITEMCOND PASSED" : "ITEMCOND: " + failed + " FAILED");
        return failed;
    }
}
