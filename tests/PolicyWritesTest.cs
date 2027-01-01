using System;
using TwoPointCoop.Core.Coop;

/// <summary>S44-1: policy-menu writes while the panel populates itself are not forwarded (src/Core/Coop/PolicyWrites.cs).</summary>
static class PolicyWritesTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[policywrites] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        try
        {
            PolicyWrites.Reset();
            Check(PolicyWrites.ShouldForward(true), "a player's change outside the menu setup: forwarded");
            Check(!PolicyWrites.ShouldForward(false), "a no-change write: not forwarded");
            // The run312 sequence: open (min clamp 7 -> 1, then 1 -> 7), then the player's drag 7 -> 9.
            int sent = 0; int last = 7;
            PolicyWrites.BeginPopulate();
            foreach (int v in new[] { 1, 7 }) { if (PolicyWrites.ShouldForward(v != last)) sent++; last = v; }
            PolicyWrites.EndPopulate();
            if (PolicyWrites.ShouldForward(9 != last)) sent++;
            Check(sent == 1, "menu open then one drag: exactly one request (got " + sent + ")");
            PolicyWrites.BeginPopulate(); PolicyWrites.BeginPopulate(); PolicyWrites.EndPopulate();
            Check(PolicyWrites.Populating && !PolicyWrites.ShouldForward(true), "nested setup (Reset inside Setup): still populating after one end");
            PolicyWrites.EndPopulate(); PolicyWrites.EndPopulate();
            Check(!PolicyWrites.Populating && PolicyWrites.ShouldForward(true), "extra end does not go negative; writes forwarded again");
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        PolicyWrites.Reset();
        Console.WriteLine(failed == 0 ? "POLICYWRITES PASSED" : "POLICYWRITES: " + failed + " FAILED");
        return failed;
    }
}
