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
        Check(ItemRules.CountsInDigest("None", false) && ItemRules.CountsInDigest("BrokenDown", false), "bought and pre-placed items count in the digest");
            Check(!ItemRules.CountsInDigest("Litter", false) && !ItemRules.CountsInDigest("MedicalWaste", false) && !ItemRules.CountsInDigest("Ghost", false), "janitor clutter does not count");
            Check(!ItemRules.CountsInDigest("None", true), "spawn-limited items do not count");
        Console.WriteLine(failed == 0 ? "ITEMCOND PASSED" : "ITEMCOND: " + failed + " FAILED");
        return failed;
    }
}
