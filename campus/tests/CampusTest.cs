using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using TpcCoop;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>Game-free tests of the Campus bridge: the gate rules, and a host with three clients over real loopback TCP
/// (join by save, requests, refusals, host-owned values, host-only outcomes, digest).</summary>
static class CampusTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[campus] " + what); if (!ok) failed++; }

    static int Main(string[] args)
    {
        var sw = Stopwatch.StartNew();
        var log = new List<string>();
        CampusLog.Sink = s => { lock (log) log.Add(s); };
        try { Solo(); GateRules(); Unsupported(); NotInStepYet(); Tcp(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        if (failed > 0) { lock (log) foreach (var l in log.Skip(Math.Max(0, log.Count - 40))) Console.WriteLine("  log: " + l); }
        Console.WriteLine(failed == 0 ? "CAMPUS PASSED (" + sw.Elapsed.TotalSeconds.ToString("0.0") + " s)" : "CAMPUS: " + failed + " FAILED");
        int more = 0;
        foreach (var suite in new Func<int>[] { RunnerTest.Run, WindowTest.Run, JoinTest.Run, IdsTest.Run, SeededTest.Run, SteamTest.Run })
        {
            int f = suite();
            if (f > 0) { lock (log) foreach (var l in log.Skip(Math.Max(0, log.Count - 40))) Console.WriteLine("  log: " + l); }
            more += f;
        }
        return failed + more == 0 ? 0 : 1;
    }

    static void Solo()
    {
        var g = new FakeCampus("solo", 1);
        bool raised = false; g.Bridge.LocalAction += a => raised = true;
        g.PlayerTogglePause(); g.PlayerSetTuition(12000); g.PlayerAddCourse("Knight School");
        Check(g.Paused && g.Fee == 12000 && g.Courses.Count == 1 && !raised, "solo: the game runs as vanilla, nothing is raised");
        g.NewYear();
        Check(g.Students > 0, "solo: the yearly intake rolls locally");
    }

    static void GateRules()
    {
        var g = new FakeCampus("client", 2);
        var sent = new List<PlayerAction>();
        g.Bridge.LocalAction += sent.Add;
        g.Bridge.Role = CampusRole.Client; g.Bridge.LocalPlayer = 2;
        g.PlayerSetTuition(1); g.PlayerAddCourse("Gastronomy");
        Check(g.Fee == 9000 && g.Courses.Count == 0 && g.Money == 50000, "client: a local action changes nothing");
        Check(sent.Count == 2 && sent[0].Get("op") == "set.tuition" && sent[0].Player == 2 && !sent[0].Args.ContainsKey("done"), "client: actions go out as requests from this player");
        g.NewYear();
        Check(g.Students == 0, "client: the local intake roll is blocked");
        string why;
        Check(g.Bridge.Apply(sent[1], true, out why) && g.Courses.Count == 1, "client: a replay applies through the handler");
        Check(!g.Bridge.Applying, "Applying is cleared after a replay");

        var h = new FakeCampus("host", 3);
        var hs = new List<PlayerAction>();
        h.Bridge.LocalAction += hs.Add;
        h.Bridge.Role = CampusRole.Host;
        h.PlayerSetTuition(15000);
        Check(h.Fee == 15000 && hs.Count == 1 && hs[0].Get("done") == "1", "host: the game runs natively and the action is broadcast as done");
        Check(h.Bridge.Apply(hs[0], false, out why) && h.Fee == 15000, "host: its own done action is not applied twice");
        Check(!h.Bridge.Apply(ActionTable.Op("set.tuition", "value", "999999"), false, out why) && why.Contains("between") && h.Fee == 15000, "host: an out-of-range value is refused and changes nothing");
        h.InLevelFlag = false;
        h.PlayerTogglePause();
        Check(hs.Count == 1 && h.Paused, "host outside a level: no broadcast");
    }

    static void Unsupported()
    {
        var h = new FakeCampus("host", 4);
        h.Bridge.Role = CampusRole.Host;
        string why;
        bool ok = h.Bridge.Apply(new PlayerAction { Kind = ActionKind.HireStaff }, false, out why);
        Check(!ok && why.Contains("not supported"), "an action without a handler is refused: " + why);
        ok = h.Bridge.Apply(ActionTable.Op("club.start"), false, out why);
        Check(!ok && why.Contains("club.start"), "an op without a handler is refused by name: " + why);
        var bad = new FakeCampus("bad", 5);
        bool added = bad.Bridge.Add(new Throwing());
        Check(!added && bad.Bridge.FeatureNames.All(n => n != "throwing"), "a feature that throws while registering is left out");
    }

    static void NotInStepYet()
    {
        var g = new FakeCampus("connecting", 7);
        var t = new Transport(); t.Connect("127.0.0.1", 1);   // nothing listens there
        var l = CampusLink.Client(g.Bridge, t, new SessionOptions { Name = "C", ModVersion = "0.1.0", Os = "windows" });
        try
        {
            l.Update();
            g.PlayerTogglePause(); g.PlayerSetTuition(1234);
            Check(g.Paused && g.Fee == 1234, "a client still connecting plays its own game as vanilla (no swallowed keys)");
            g.NewYear();
            Check(g.Students > 0, "and its own yearly intake is not blocked");
        }
        finally { l.Dispose(); }
        Check(g.Bridge.ClientInStep == null, "dispose clears the in-step check");
    }

    sealed class Throwing : ICampusFeature
    {
        public string Name { get { return "throwing"; } }
        public void Register(ActionTable t) { throw new InvalidOperationException("renamed by a game update"); }
        public void ReadMirror(IDictionary<string, string> e) { }
        public void ApplyMirror(IDictionary<string, string> e) { }
        public void Digest(IDictionary<string, string> d) { }
    }

    static void Pump(List<CampusLink> links, Func<bool> until, double seconds)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            foreach (var l in links) l.Update();
            if (until()) return;
            Thread.Sleep(5);
        }
    }

    static void Tcp()
    {
        const int port = 12997;
        var ht = new Transport(); ht.Listen(port);
        var links = new List<CampusLink>();
        var games = new List<FakeCampus>();
        try
        {
            var hg = new FakeCampus("host", 10);
            hg.Courses.Add("Scientography"); hg.Fee = 11000; hg.Money = 80000;
            games.Add(hg);
            var host = CampusLink.Host(hg.Bridge, ht, new SessionOptions { Name = "host", ModVersion = "0.1.0", Os = "windows", DigestSeconds = 0.2, DesyncLimit = 2, MinResyncSeconds = 0.5 });
            links.Add(host);
            var refused = new List<string>();
            for (int i = 0; i < 3; i++)
            {
                var t = new Transport(); t.Connect("127.0.0.1", port);
                var g = new FakeCampus("c" + i, 20 + i) { InLevelFlag = false, Money = 1, Fee = 1 };
                games.Add(g);
                var l = CampusLink.Client(g.Bridge, t, new SessionOptions { Name = "P" + (i + 1), ModVersion = "0.1.0", Os = "windows" });
                l.Session.ActionRefused += (a, r) => { lock (refused) refused.Add(r); };
                links.Add(l);
            }
            var clients = links.Skip(1).ToList();
            Pump(links, () => clients.All(c => c.Session.State == ClientState.Active) && host.Session.ActivePlayers.Count == 3, 30);
            Check(clients.All(c => c.Session.State == ClientState.Active), "tcp: three clients join the host's campus");
            Check(games.Skip(1).All(g => g.Loads == 1 && g.Courses.SequenceEqual(hg.Courses) && g.Fee == 11000), "tcp: every client loaded the host's save");
            Check(clients.Select(c => c.Bridge.LocalPlayer).OrderBy(x => x).SequenceEqual(new[] { 1, 2, 3 }), "tcp: clients know their player index");

            games[1].PlayerAddCourse("Gastronomy");
            games[2].PlayerSetTuition(14000);
            hg.PlayerAddCourse("Archaeology");
            games[3].PlayerSetSpeed(3);
            Pump(links, () => games.All(g => g.Courses.Count == 3 && g.Fee == 14000 && g.Speed == 3), 10);
            Check(games.All(g => g.Courses.Count == 3 && g.Fee == 14000 && g.Speed == 3), "tcp: actions from all four players reach everyone");
            Check(hg.Money == 70000, "tcp: the host charged both new courses once (" + hg.Money + ")");

            games[3].PlayerAddCourse("Gastronomy");
            games[2].PlayerSetTuition(-5);
            Pump(links, () => { lock (refused) return refused.Count >= 2; }, 10);
            lock (refused) Check(refused.Count == 2 && refused.Any(r => r.Contains("already")) && refused.Any(r => r.Contains("between")), "tcp: the host refuses a duplicate course and a bad fee: " + string.Join(" / ", refused.ToArray()));

            hg.NewYear(); hg.NewYear();
            foreach (var g in games.Skip(1)) { g.NewYear(); g.NewYear(); }
            Pump(links, () => games.Skip(1).All(g => g.Students == hg.Students && g.Money == hg.Money), 10);
            Check(hg.Students > 0 && games.Skip(1).All(g => g.Students == hg.Students), "tcp: the host's intake reaches every client (" + hg.Students + " students)");

            games[1].PlayerTogglePause();
            Pump(links, () => games.All(g => g.Paused), 10);
            Check(games.All(g => g.Paused), "tcp: a client's pause request pauses everyone");
            hg.Money = 123456;
            Pump(links, () => games.All(g => g.Money == 123456), 10);
            Check(games.All(g => g.Money == 123456), "tcp: the host's balance is mirrored");
            Check(games.Skip(1).All(g => g.DigestText() == hg.DigestText()), "tcp: digests match: " + hg.DigestText());

            // the host's balance moves every frame (income, wages) between host-state ticks: that alone is not a desync
            int loads0 = games[1].Loads;
            var drift = Stopwatch.StartNew();
            Pump(links, () => { hg.Money += 13; return drift.Elapsed.TotalSeconds > 1.5; }, 3);
            Check(games.Skip(1).All(g => g.Loads == loads0), "tcp: a host balance that changes every frame causes no resync");

            // desync: a client's state drifts behind the bridge's back; the digest sees it and the host resyncs that client
            int loadsBefore = games[3].Loads;
            games[3].Students += 7;
            games[3].Courses.Add("Knight School");
            Pump(links, () => games[3].Loads > loadsBefore && games[3].Students == hg.Students, 15);
            Check(games[3].Loads == loadsBefore + 1, "tcp: a drifted client is resynced automatically (loads " + loadsBefore + " -> " + games[3].Loads + ")");
            Check(games[3].Students == hg.Students && games[3].Courses.SequenceEqual(hg.Courses), "tcp: after the resync it matches the host again");
            Check(games[1].Loads == loadsBefore && games[2].Loads == loadsBefore, "tcp: clients in step are not reloaded");
            Pump(links, () => false, 1);
            Check(games[3].Loads == loadsBefore + 1, "tcp: and no resync loop follows");
            games[3].PlayerAddCourse("Knight School");
            Pump(links, () => games.All(g => g.Courses.Contains("Knight School")), 10);
            Check(games.All(g => g.Courses.Contains("Knight School")), "tcp: the resynced client's actions still reach everyone");

            links[2].Dispose();
            Check(games[2].Bridge.Role == CampusRole.Solo, "leaving puts the bridge back to solo");
            games[2].PlayerSetTuition(7);
            Check(games[2].Fee == 7, "after leaving, the game runs as vanilla again");
        }
        finally
        {
            foreach (var l in links) l.Dispose();
            Thread.Sleep(50);
        }
    }
}
