using System;
using System.Collections.Generic;
using TwoPointCoop.Core;

/// <summary>Gap 11: digest buckets name where a state check's differences are.</summary>
static class DigestbucketsTest {
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[digestbuckets] " + what); if (!ok) failed++; }

    public static int Run() {
        try { Rules(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "DIGESTBUCKETS PASSED" : "DIGESTBUCKETS: " + failed + " FAILED");
        return failed;
    }

    static void Rules() {
        Check(Digestbuckets.BucketOf("story.quest.a") == "story" && Digestbuckets.BucketOf("gold") == Digestbuckets.NoBucket && Digestbuckets.BucketOf(null) == Digestbuckets.NoBucket, "bucket is the part before the first dot");
        var host = new Dictionary<string, string> { { "story.q1", "1" }, { "story.q2", "2" }, { "party.n", "6" }, { "gold", "5" } };
        var same = new Dictionary<string, string>(host);
        Check(Digestbuckets.DifferingBuckets(host, same).Count == 0, "equal digests: no differing bucket");
        Check(Digestbuckets.Fingerprint(host, "story") == Digestbuckets.Fingerprint(same, "story") && Digestbuckets.Fingerprint(host, "story") != 0, "same values: same fingerprint");
        var mine = new Dictionary<string, string>(host); mine["story.q2"] = "3";
        var d = Digestbuckets.DifferingBuckets(host, mine);
        Check(d.Count == 1 && d[0] == "story", "one changed value names its bucket only");
        mine.Remove("party.n");
        d = Digestbuckets.DifferingBuckets(host, mine);
        Check(d.Count == 2 && d[0] == "party" && d[1] == "story", "a bucket one side lacks counts, sorted");
        mine["extra.k"] = "1";
        Check(Digestbuckets.DifferingBuckets(host, mine).Contains("extra"), "a bucket only this side has counts");
        Check(Digestbuckets.Fingerprint(host, "nothing") == 0 && Digestbuckets.DifferingBuckets(null, null).Count == 0, "empty and null are safe");
        var swap = new Dictionary<string, string> { { "a.x", "1" }, { "a.y", "2" } }; var swap2 = new Dictionary<string, string> { { "a.x", "2" }, { "a.y", "1" } };
        Check(Digestbuckets.Fingerprint(swap, "a") != Digestbuckets.Fingerprint(swap2, "a"), "swapped values change the fingerprint");
        Check(Digestbuckets.Summary(new[] { "story.q1: host=1 here=2", "story.q2: host=1 here=(none)", "party.n: host=6 here=5" }) == "party 1, story 2", "summary counts per bucket");
        Check(Digestbuckets.Summary(new string[0]) == "", "no differences: empty summary");
    }
}
