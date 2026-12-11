using System;
using System.Collections.Generic;
using TwoPointCoop.Core;

/// <summary>Shared rolls for the level script's random timers (src/Core/SharedRoll.cs).</summary>
static class SharedRollTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[roll] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        try
        {
            float a = SharedRoll.Next("Timer_A", 0f, 30f, 90f), b = SharedRoll.Next("Timer_A", 0f, 30f, 90f);
            Check(a == b, "same key and previous value: same length on every copy");
            Check(a >= 30f && a < 90f, "inside [min, max)");
            Check(SharedRoll.Next("Timer_B", 0f, 30f, 90f) != a, "another timer name: another length");
            Check(SharedRoll.Next("Timer_A", a, 30f, 90f) != a, "the next reset follows from the previous length");
            Check(SharedRoll.Next("x", 1f, 5f, 5f) == 5f && SharedRoll.Next("x", 1f, 7f, 3f) == 7f, "empty or reversed range gives min");

            // a copy that loaded the save mid-chain (it has the host's current length) continues the same chain
            float host = SharedRoll.Next("Loop", 0f, 10f, 20f);
            for (int i = 0; i < 5; i++) host = SharedRoll.Next("Loop", host, 10f, 20f);
            float joined = host;
            float hostNext = SharedRoll.Next("Loop", host, 10f, 20f), joinedNext = SharedRoll.Next("Loop", joined, 10f, 20f);
            Check(hostNext == joinedNext, "a joined copy continues the host's chain from the saved length");

            // spread: 2000 rolls fill every tenth of the range, none outside it
            var buckets = new int[10]; bool inside = true; float prev = 0f;
            for (int i = 0; i < 2000; i++)
            {
                float v = SharedRoll.Next("Spread", prev, 0f, 1f);
                if (v < 0f || v >= 1f) inside = false; else buckets[(int)(v * 10)]++;
                prev = v;
            }
            int min = int.MaxValue; foreach (int n in buckets) min = Math.Min(min, n);
            Check(inside && min > 120, "rolls spread over the range (fewest per tenth " + min + " of 2000)");
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "ROLL PASSED" : "ROLL: " + failed + " FAILED");
        return failed;
    }
}
