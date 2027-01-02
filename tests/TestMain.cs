using System;
using System.Collections.Generic;

/// <summary>Runs every game-free test class. Each Run() prints "ok"/"FAIL" lines and returns its failure count.</summary>
static class TestMain
{
    static int Main(string[] args)
    {
        var suites = new List<KeyValuePair<string, Func<int>>>
        {
            new KeyValuePair<string, Func<int>>("Hostask", HostaskTest.Run),
            new KeyValuePair<string, Func<int>>("Decisions", DecisionsTest.Run),
            new KeyValuePair<string, Func<int>>("Snapdelta", SnapdeltaTest.Run),
            new KeyValuePair<string, Func<int>>("StateHash", StateHashTest.Run),
            new KeyValuePair<string, Func<int>>("Digestbuckets", DigestbucketsTest.Run),
            new KeyValuePair<string, Func<int>>("Joincheck", JoincheckTest.Run),
            new KeyValuePair<string, Func<int>>("Pairing", PairingTest.Run),
            new KeyValuePair<string, Func<int>>("Netprofile", NetprofileTest.Run),
            new KeyValuePair<string, Func<int>>("Internet", InternetTest.Run),
            new KeyValuePair<string, Func<int>>("Upnp", UpnpTest.Run),
            new KeyValuePair<string, Func<int>>("Transport", TransportTest.Run),
            new KeyValuePair<string, Func<int>>("Connect", ConnectTest.Run),
            new KeyValuePair<string, Func<int>>("LanDiscovery", LanDiscoveryTest.Run),
            new KeyValuePair<string, Func<int>>("BigJoin", BigJoinTest.Run),
            new KeyValuePair<string, Func<int>>("Security", SecurityTest.Run),
            new KeyValuePair<string, Func<int>>("WireFuzz", WireFuzzTest.Run),
            new KeyValuePair<string, Func<int>>("Loadlimit", LoadlimitTest.Run),
            new KeyValuePair<string, Func<int>>("Logfile", LogfileTest.Run),
            new KeyValuePair<string, Func<int>>("DesyncReport", DesyncReportTest.Run),
            new KeyValuePair<string, Func<int>>("NetIds", NetIdsTest.Run),
            new KeyValuePair<string, Func<int>>("NetBind", NetBindTest.Run),
            new KeyValuePair<string, Func<int>>("CoopSession", CoopSessionTest.Run),
            new KeyValuePair<string, Func<int>>("CoopHarden", CoopHardenTest.Run),
            new KeyValuePair<string, Func<int>>("CoopSoak", CoopSoakTest.Run),
            new KeyValuePair<string, Func<int>>("SessionStress", SessionStressTest.Run),
            new KeyValuePair<string, Func<int>>("TcpChaos", TcpChaosTest.Run),
            new KeyValuePair<string, Func<int>>("P2PSession", P2PSessionTest.Run),
            new KeyValuePair<string, Func<int>>("P2PFrame", P2PFrameTest.Run),
            new KeyValuePair<string, Func<int>>("SteamFlat", SteamFlatTest.Run),
            new KeyValuePair<string, Func<int>>("Leave", LeaveTest.Run),
            new KeyValuePair<string, Func<int>>("CoopFour", CoopFourTest.Run),
            new KeyValuePair<string, Func<int>>("CoopUi", CoopUiTest.Run),
            new KeyValuePair<string, Func<int>>("Ux", UxTest.Run),
            new KeyValuePair<string, Func<int>>("Presence", PresenceTest.Run),
            new KeyValuePair<string, Func<int>>("WorldMarks", WorldMarksTest.Run),
            new KeyValuePair<string, Func<int>>("WindowLogic", WindowLogicTest.Run),
            new KeyValuePair<string, Func<int>>("Settings", SettingsTest.Run),
            new KeyValuePair<string, Func<int>>("UiCheck", UiCheckTest.Run),
            new KeyValuePair<string, Func<int>>("MuseumOps", MuseumOpsTest.Run),
            new KeyValuePair<string, Func<int>>("SimAuthority", SimAuthorityTest.Run),
            new KeyValuePair<string, Func<int>>("ItemCond", ItemCondTest.Run),
            new KeyValuePair<string, Func<int>>("Lifecycle", LifecycleTest.Run),
            new KeyValuePair<string, Func<int>>("SnapSeq", SnapSeqTest.Run),
            new KeyValuePair<string, Func<int>>("EditLocks", EditLocksTest.Run),
            new KeyValuePair<string, Func<int>>("PendingTargets", PendingTargetsTest.Run),
            new KeyValuePair<string, Func<int>>("OpenItems", OpenItemsTest.Run),
            new KeyValuePair<string, Func<int>>("SimRemaining", SimRemainingTest.Run),
            new KeyValuePair<string, Func<int>>("SpawnFollowups", SpawnFollowupsTest.Run),
            new KeyValuePair<string, Func<int>>("HostRolls", HostRollsTest.Run),
            new KeyValuePair<string, Func<int>>("SharedRoll", SharedRollTest.Run),
            new KeyValuePair<string, Func<int>>("Pack", PackTest.Run),
            new KeyValuePair<string, Func<int>>("WirePack", WirePackTest.Run),
            new KeyValuePair<string, Func<int>>("SnapChain", SnapChainTest.Run),
            new KeyValuePair<string, Func<int>>("LoadGuard", LoadGuardTest.Run),
            new KeyValuePair<string, Func<int>>("PolicyWrites", PolicyWritesTest.Run),
            new KeyValuePair<string, Func<int>>("DigestLines", DigestLinesTest.Run),
            new KeyValuePair<string, Func<int>>("ApplicantExpiry", ApplicantExpiryTest.Run),
            new KeyValuePair<string, Func<int>>("PerfBench", PerfBench.Run),
        };
        int failed = 0;
        var bad = new List<string>();
        foreach (var s in suites)
        {
            if (args.Length > 0 && Array.IndexOf(args, s.Key) < 0) continue;   // mono bin/test.exe CoopHarden: only the named suites
            int f;
            try { f = s.Value(); }
            catch (Exception ex) { Console.WriteLine("FAIL suite " + s.Key + " threw " + ex); f = 1; }
            if (f != 0) { failed += f; bad.Add(s.Key + " (" + f + ")"); }
        }
        Console.WriteLine(failed == 0 ? "ALL SUITES PASSED (" + suites.Count + ")" : "FAILED: " + string.Join(", ", bad.ToArray()));
        return failed == 0 ? 0 : 1;
    }
}
