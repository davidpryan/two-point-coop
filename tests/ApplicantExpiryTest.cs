using System;
using TwoPointCoop.Core;

/// <summary>Host: applicants the game's expiry timer dropped stay hireable for a few seconds (src/Core/ApplicantExpiry.cs, S61-1).</summary>
static class ApplicantExpiryTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[expiry] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        try { Run379(); Window(); OneShotAndCap(); Edges(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "APPLICANT EXPIRY PASSED" : "APPLICANT EXPIRY: " + failed + " FAILED");
        return failed;
    }

    /// <summary>PC run 379: the host's timer dropped h1.13 (and h1.6) while the client's hire of h1.13 was on the way.</summary>
    static void Run379()
    {
        var x = new ApplicantExpiry<object>();
        object h13 = new object(), h6 = new object();
        x.Note("h1.13", h13, 100.0); x.Note("h1.6", h6, 100.0);
        Check(ReferenceEquals(x.Take("h1.13", 100.4), h13), "hire 0.4 s after the drop: the host still has the applicant");
        Check(x.Take("h1.13", 100.5) == null, "and hires it only once");
        Check(x.Has("h1.6", 101) && !x.Has("h1.13", 101), "the other dropped applicant is still kept");
        Check(x.Take("h1.14", 101) == null, "an applicant that was never dropped is not invented");
    }

    static void Window()
    {
        var x = new ApplicantExpiry<object> { Window = 10 };
        object a = new object();
        x.Note("h1.1", a, 0);
        Check(ReferenceEquals(x.Take("h1.1", 10), a), "exactly at the window: still hireable");
        x.Note("h1.2", a, 0);
        Check(x.Take("h1.2", 10.01) == null && x.Count == 0, "past the window: gone and pruned");
        x.Note("h1.3", a, 50);
        Check(x.Take("h1.3", 49) == null, "a clock that went back drops the entry");
    }

    static void OneShotAndCap()
    {
        var x = new ApplicantExpiry<object> { Max = 3 };
        for (int i = 1; i <= 5; i++) x.Note("h1." + i, new object(), i * 0.1);
        Check(x.Count == 3 && !x.Has("h1.1", 1) && !x.Has("h1.2", 1) && x.Has("h1.5", 1), "cap keeps the newest drops");
        object again = new object();
        x.Note("h1.5", again, 1);
        Check(x.Count == 3 && ReferenceEquals(x.Take("h1.5", 1), again), "a key noted twice keeps the latest object once");
        x.Clear();
        Check(x.Count == 0 && x.Take("h1.4", 1) == null, "Clear (new level, resync) forgets everything");
    }

    static void Edges()
    {
        var x = new ApplicantExpiry<object>();
        x.Note(null, new object(), 0); x.Note("", new object(), 0); x.Note("h1.9", null, 0);
        Check(x.Count == 0, "no key or no applicant: nothing kept");
        Check(x.Take(null, 0) == null && x.Take("", 0) == null, "Take with no key is null");
        x.Note("h1.9", new object(), 0); x.Forget("h1.9");
        Check(x.Count == 0, "Forget removes the entry");
    }
}
