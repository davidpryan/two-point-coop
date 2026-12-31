using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>Session robustness on the simulated network: four players, hostile links (loss, jitter, caps, even repeated and reordered messages),
/// conflicting requests, churn (leave, rejoin, late join, host leaving), forced desyncs, and a many-seed fuzz that checks one invariant:
/// after quiescence every client that is in step has the host's digest and host-owned numbers.</summary>
static class CoopHardenTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[harden] " + what); if (!ok) failed++; }

    public static int Run()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            int only; if (int.TryParse(Environment.GetEnvironmentVariable("COOP_FUZZ_ONLY"), out only)) { Fuzz(only); return failed; }
            ConflictingBuilds(); Overspend(); RetriesUnderLatency(); PendingOnDisconnect(); HostLeaves(); HostTransportDies(); ChaosFourPlayers(); TightBandwidth();
            LeaveDuringLoad(); BigSaveUnderLoad(); ConcurrentResyncs(); ResyncDuringLoad(); RejoinKeepsSlot(); LateJoinersUnderLoad(); StalledClientIsDropped();
            int seeds = FuzzSeeds();
            int from = TestSeeds.From("COOP_FUZZ_FROM");
            for (int s = from; s < from + seeds; s++) Fuzz(s);
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "HARDEN PASSED (" + sw.Elapsed.TotalSeconds.ToString("0.0") + " s)" : "HARDEN: " + failed + " FAILED");
        return failed;
    }

    /// <summary>COOP_FUZZ_SEEDS overrides the number of fuzz seeds (default 12; a soak uses hundreds).</summary>
    static int FuzzSeeds() { int n; return int.TryParse(Environment.GetEnvironmentVariable("COOP_FUZZ_SEEDS"), out n) && n > 0 ? n : 12; }

    static PlayerAction Act(ActionKind k, params string[] kv)
    {
        var a = new PlayerAction { Kind = k };
        for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
        return a;
    }

    static SimWorld.Member Join(SimWorld w, string name, string key = "", double max = 60)
    {
        var c = w.AddClient(name, key);
        w.RunUntil(() => c.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Contains(c.Session.LocalIndex), max);
        return c;
    }

    static SimWorld Four(string profile, int seed, int pad = 0, Action<SessionOptions> tune = null)
    {
        var w = new SimWorld(profile, seed, pad, tune);
        w.Host.Game.SpawnPatients = false;
        for (int i = 0; i < 3; i++) w.AddClient("P" + (i + 1), "key" + (i + 1));
        w.RunUntil(() => w.Clients.All(c => w.Active(c)) && w.Host.Session.ActivePlayers.Count == 3, 120);
        return w;
    }

    static string Settle(SimWorld w, double max = 40)
    {
        w.Host.Game.Frozen = true; w.Host.Game.SpawnPatients = false;
        w.RunUntil(() => w.Clients.All(c => w.Active(c)) && w.Differences() == "", max);
        w.Run(2);
        string d = w.Differences();
        w.Host.Game.Frozen = false;
        return d;
    }

    // ------------------------------------------------------------ conflicts

    static void ConflictingBuilds()
    {
        var w = Four("good-wifi", 101);
        w.Host.Game.Money = 100000;
        foreach (var c in w.Clients) c.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp", "at", "5,5"));
        w.Host.Game.Local(Act(ActionKind.BuildRoom, "kind", "lab", "at", "5,5"));
        w.Run(4);
        int taken = w.Host.Game.Rooms.Values.Count(v => v.EndsWith("@5,5"));
        int refused = w.Clients.Sum(c => c.Refused.Count(r => r.Contains("tile is taken"))) + w.Host.Refused.Count(r => r.Contains("tile is taken"));
        Check(taken == 1 && refused == 3, "four players build on the same tile at once: one wins, three are refused (" + taken + " built, " + refused + " refused)");
        Check(w.Clients.All(c => c.Game.Rooms.Count == 1 && c.Game.ReplayRefused == 0) && Settle(w) == "", "and every copy holds the one room: " + Settle(w));
    }

    static void Overspend()
    {
        var w = Four("good-wifi", 102);
        w.Host.Game.Money = 2500; w.Host.Session.NotifyHostStateChanged();
        w.Run(1);
        foreach (var c in w.Clients) { c.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp")); c.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp")); }
        w.Run(5);
        int built = w.Host.Game.Rooms.Count;
        int refused = w.Clients.Sum(c => c.Refused.Count(r => r.Contains("not enough money")));
        Check(built == 2 && refused == 4 && w.Host.Game.Money == 500, "six requests against a balance of 2500: two built, four refused, never negative (" + built + " built, " + refused + " refused, balance " + w.Host.Game.Money + ")");
        Check(Settle(w) == "" && w.Clients.All(c => c.Game.Money == 500), "all copies show the same balance: " + Settle(w));
    }

    static void RetriesUnderLatency()
    {
        // round trip 1.6 s, answers due in 0.5 s: every request is asked twice; a burst of 30 from three clients
        var w = Four("none", 103, 0, o => o.ActionSeconds = 0.5);
        w.Host.Game.Money = 10000000;
        w.SetNet(0.8, 0.2, 0, 0);
        int n = 0;
        foreach (var c in w.Clients) for (int i = 0; i < 10; i++) { c.Game.Local(Act(ActionKind.SetPrice, "illness", "p" + c.Session.LocalIndex + "_" + i, "price", i.ToString())); n++; }
        foreach (var c in w.Clients) for (int i = 0; i < 5; i++) { c.Game.Local(Act(ActionKind.HireStaff, "kind", "nurse")); n++; }
        w.Run(20);
        int applied = w.Host.Game.HostApplied.Count;
        Check(applied == n && w.Host.Game.HostApplied.Distinct().Count() == n, "every request is applied exactly once though each was repeated (" + applied + " of " + n + ", " + w.Host.Game.HostApplied.Distinct().Count() + " distinct)");
        w.SetNet(0, 0, 0, 0);
        Check(Settle(w) == "" && w.Host.Game.Staff.Count == 15, "converged: " + Settle(w));
    }

    static void PendingOnDisconnect()
    {
        var w = Four("none", 104);
        var a = w.Clients[0];
        w.SetNet(5, 0, 0, 0);   // a long way: the request is still in flight when the link dies
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(0.5);
        w.Hub.Drop(a.End);
        w.Run(1);
        Check(a.Session.State == ClientState.Closed && a.Refused.Count == 1 && a.Refused[0].Contains("connection"), "a request in flight when the link dies is reported as not done: " + string.Join(",", a.Refused.ToArray()));
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        Check(a.Refused.Count == 2, "and a closed session refuses new ones");
    }

    static void HostLeaves()
    {
        var w = Four("good-wifi", 105);
        w.Host.Session.Dispose();
        w.Host.Lag.FlushAll();
        w.Run(2);
        Check(w.Clients.All(c => c.Session.State == ClientState.Closed && c.ClosedWith != null && c.ClosedWith.Contains("host left")), "when the host leaves every client is told and closes cleanly: " + string.Join("|", w.Clients.Select(c => c.ClosedWith).ToArray()));
        var a = w.Clients[0];
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        Check(a.Refused.Count == 1 && a.Game.Rooms.Count == 0, "and nothing more can be asked of a gone host");
    }

    static void LeaveDuringLoad()
    {
        var w = new SimWorld("bad-link", 115, 2 * 1024 * 1024);
        var a = w.AddClient("A", "ka"); var b = w.AddClient("B", "kb");
        w.RunUntil(() => a.ProgressEvents > 2 && b.ProgressEvents > 2, 30);
        Check(w.Host.Game.Paused && w.Host.Session.LoadingCount == 2, "two clients are loading and the host is paused");
        a.Session.Dispose(); a.Lag.FlushAll();
        w.Run(2);
        Check(w.Host.Session.LoadingCount == 1 && w.Host.Game.Paused, "one leaves mid-load: the other keeps loading, the game stays paused");
        w.Hub.Drop(b.End);
        w.Run(2);
        Check(w.Host.Session.LoadingCount == 0 && !w.Host.Game.Paused && w.Host.Session.ActivePlayers.Count == 0, "the last one drops mid-load: the host resumes (" + string.Join(",", w.Host.Game.PauseLog.ToArray()) + ")");
        var c = w.AddClient("C", "kc");
        w.RunUntil(() => w.Active(c), 100);
        w.Run(2);
        var d = w.AddClient("D", "kd");
        w.Run(3);
        w.Host.Session.Dispose(); w.Host.Lag.FlushAll();
        w.Run(2);
        Check(d.Session.State == ClientState.Closed && c.Session.State == ClientState.Closed, "the host leaving while one client is loading closes both cleanly");
    }

    static void HostTransportDies()
    {
        var w = Four("none", 106);
        foreach (var c in w.Clients) w.Hub.Drop(c.End);   // the host vanishes without a goodbye
        w.Run(1);
        Check(w.Clients.All(c => c.Session.State == ClientState.Closed && c.ClosedWith != null), "a host that vanishes closes the clients' sessions");
        Check(w.Host.Session.ActivePlayers.Count == 0 && !w.Host.Game.Paused, "and the host sees nobody left");
    }

    // ------------------------------------------------------------ hostile links

    static void ChaosFourPlayers()
    {
        var w = Four("bad-link", 107, 30 * 1024);
        w.Chaos(0.08, 0.1);   // beyond TCP: repeats and reordering
        var rng = new Random(7);
        w.Host.Game.Money = 500000;
        for (int i = 0; i < 400; i++)
        {
            var who = w.All.ElementAt(rng.Next(4));
            switch (rng.Next(5))
            {
                case 0: who.Game.Local(Act(ActionKind.BuildRoom, "kind", "r" + rng.Next(3))); break;
                case 1: who.Game.Local(Act(ActionKind.HireStaff, "kind", "s")); break;
                case 2: who.Game.Local(Act(ActionKind.SetPrice, "illness", "i" + rng.Next(5), "price", rng.Next(100).ToString())); break;
                case 3: who.Game.Local(Act(ActionKind.PlaceItem, "room", w.Host.Game.Rooms.Keys.DefaultIfEmpty(0).First().ToString(), "kind", "d")); break;
                case 4: who.Game.Local(Act(ActionKind.SetSpeed, "speed", rng.Next(4).ToString())); break;
            }
            w.Run(0.1);
        }
        w.Chaos(0, 0);
        w.Run(1);
        w.Host.Session.RequestPause(false);
        string d = Settle(w, 60);
        Check(d == "" && w.Clients.All(c => w.Active(c)), "four players on a bad link with repeated and reordered messages converge (" + w.Host.Session.Seq + " stream numbers, " + w.Host.Session.Resyncs + " resyncs): " + d);
        Check(w.Clients.All(c => c.Game.ReplayRefused == 0 && c.Game.Orphans == 0), "no replay refused, no decision orphaned");
    }

    static void TightBandwidth()
    {
        // 512 B/s up on every link with 4 players, a live hospital: steady-state traffic alone is more than that (the compact entity frames and
        // idle-cursor thinning of protocol 2 brought it under 2 KB/s), so the host must thin it
        var w = Four("none", 108, 0, o => o.MaxBacklogBytes = 0);
        w.SetNet(0.05, 0.01, 0, 512);
        w.Host.Game.SpawnPatients = true;
        long worst = 0;
        for (int i = 0; i < 600; i++) { w.Run(0.1); foreach (var c in w.Clients) worst = Math.Max(worst, w.Host.Lag.PriorityBytesWaiting(HostConnOf(w, c))); }
        Check(worst > 64 * 1024 && worst < 256 * 1024, "state traffic is thinned on a slow link: the backlog is capped by skipping, not unbounded (" + worst + " bytes)");
        w.SetNet(0.05, 0.01, 0, 0);
        string d = Settle(w, 60);
        Check(d == "" && w.Clients.All(c => w.Active(c)), "and the copies converge once the link recovers: " + d);
    }

    static int HostConnOf(SimWorld w, SimWorld.Member c)
    {
        foreach (var kv in w.Hub.HostEnd.Links) if (kv.Value.Key == c.End) return kv.Key;
        return -1;
    }

    static void BigSaveUnderLoad()
    {
        var w = new SimWorld("bad-link", 109, 3 * 1024 * 1024);
        w.Host.Game.SpawnPatients = true;
        var a = Join(w, "A", "ka", 200);
        var rng = new Random(3);
        for (int i = 0; i < 6; i++) a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(5);
        // two more join while the host keeps playing and A keeps acting: a 3 MB save each, over 256 KB/s
        var b = w.AddClient("B", "kb"); var c = w.AddClient("C", "kc");
        long maxBacklog = 0; int steps = 0;
        w.RunUntil(() =>
        {
            if (++steps % 5 == 0) a.Game.Local(Act(ActionKind.SetPrice, "illness", "x" + rng.Next(5), "price", rng.Next(100).ToString()));
            foreach (var m in new[] { b, c }) maxBacklog = Math.Max(maxBacklog, w.Host.Lag.BulkBytesWaiting(HostConnOf(w, m)));
            return w.Active(b) && w.Active(c);
        }, 400);
        Check(w.Active(b) && w.Active(c), "two late joiners load a 3 MB save over a bad link while the game runs");
        Check(maxBacklog <= 6L * SessionOptions.Protocol_ChunkBytes + 256 * 1024, "the save is paced: the bulk backlog stays small (" + maxBacklog + " bytes)");
        string d = Settle(w, 60);
        Check(d == "" && b.Game.Rooms.Count == 6, "and they converge with the host: " + d);
        Check(!w.Host.Game.Paused, "the host is not left paused");
    }

    static void ConcurrentResyncs()
    {
        var w = Four("good-wifi", 110, 50 * 1024);
        foreach (var c in w.Clients) for (int i = 0; i < 3; i++) c.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(5);
        int before = w.Host.Session.Resyncs;
        foreach (var c in w.Clients) { c.Game.Rooms.Clear(); c.Game.Staff[999] = "ghost"; }   // all three drift at once
        w.Run(30);
        Check(w.Host.Session.Resyncs >= before + 3, "three clients that drift at once are all resynced (" + (w.Host.Session.Resyncs - before) + " resyncs)");
        string d = Settle(w, 30);
        Check(d == "" && w.Clients.All(c => c.Game.Rooms.Count == 9 && !c.Game.Staff.ContainsKey(999)), "and converge: " + d);
        Check(w.Clients.Select(c => c.Session.Epoch).Distinct().Count() == 1 && w.Clients[0].Session.Epoch == w.Host.Session.Epoch, "on one epoch (" + w.Host.Session.Epoch + ")");
        w.Clients[0].Game.Local(Act(ActionKind.BuildRoom, "kind", "gp")); w.Run(3);
        Check(w.Host.Game.Rooms.Count == 10 && Settle(w) == "", "actions work afterwards");
    }

    static void ResyncDuringLoad()
    {
        // a second save sent while the first is still in the pipe would be mixed into it: the host refuses until the first has left the queue
        var w = new SimWorld("bad-link", 111, 2 * 1024 * 1024, o => o.MinResyncSeconds = 0);
        var a = w.AddClient("A", "ka");
        w.RunUntil(() => a.Session.State == ClientState.Loading && a.ProgressEvents > 0, 20);
        w.Run(3);
        Check(a.LastProgressDone > 0 && a.LastProgressDone < a.LastProgressTotal, "the first save is half way (" + a.LastProgressDone + "/" + a.LastProgressTotal + ")");
        Check(!w.Host.Session.Resync(a.Session.LocalIndex), "a restart while the save is on the way is refused");
        bool ok = w.RunUntil(() => w.Active(a), 300);
        Check(ok && w.Host.Session.Resyncs == 0, "and the load finishes with the first save (" + a.Session.State + ")");
        // a client that got a broken save asks again and gets a new one
        var b = w.AddClient("B", "kb");
        w.RunUntil(() => w.Active(b), 300);
        w.Host.Game.Rooms[500] = "late";
        Check(w.Host.Session.Resync(b.Session.LocalIndex), "an active client can be resynced");
        w.RunUntil(() => b.Game.Rooms.ContainsKey(500) && w.Active(b), 300);
        Check(b.Game.Rooms.ContainsKey(500) && w.Active(b), "with the newer save");
        Check(Settle(w, 60) == "", "and everyone is in step: " + Settle(w, 1));
    }

    static void RejoinKeepsSlot()
    {
        var w = Four("good-wifi", 112);
        var idx = w.Clients.ToDictionary(c => c.Name, c => c.Session.LocalIndex);
        w.Hub.Drop(w.Clients[1].End); w.Run(2); w.Hub.Drop(w.Clients[0].End);
        w.Run(1);
        // two strangers arrive while the two are away: the free slots are taken by key holders first, a stranger gets what is left only when full
        var s1 = w.AddClient("Stranger");   // P2 (slot 2) left first, so its slot is the one a stranger may take
        w.RunUntil(() => w.Active(s1), 60);
        Check(w.Active(s1) && s1.Session.LocalIndex == idx["P2"], "when only reserved slots are free a stranger takes the one whose player has been away longest (got " + s1.Session.LocalIndex + ", P1 " + idx["P1"] + ", P2 " + idx["P2"] + ")");
        var a2 = w.AddClient("P1x", "key1");
        w.RunUntil(() => w.Active(a2), 60);
        Check(w.Active(a2) && a2.Session.LocalIndex == idx["P1"], "the same player key gets the same slot back even under another name");
        var p2 = w.AddClient("P2", "key2");
        w.Run(3);
        Check(p2.RejectedWith != null && p2.RejectedWith.Contains("full"), "and the player who was away longest finds the game full: " + Trunc(p2.RejectedWith));
        Check(Settle(w, 30) == "", "converged: " + Settle(w, 1));
        Check(w.Host.Session.Players.Count <= 4, "never more than four players");
    }

    static void LateJoinersUnderLoad()
    {
        var w = new SimWorld("good-wifi", 113, 200 * 1024);
        var rng = new Random(5);
        w.Host.Game.Money = 1000000;
        var a = Join(w, "A", "ka");
        var joined = new List<SimWorld.Member>();
        for (int round = 0; round < 2; round++)
        {
            for (int i = 0; i < 60; i++)
            {
                var who = w.All.Where(m => w.Active(m) || m == w.Host).ElementAt(0);
                foreach (var m in w.All.Where(m => m == w.Host || w.Active(m))) if (rng.Next(3) == 0) m.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
                w.Run(0.1);
            }
            var late = w.AddClient("L" + round, "kl" + round);
            joined.Add(late);
            for (int i = 0; i < 80 && !w.Active(late); i++)
            {
                foreach (var m in w.All.Where(m => m == w.Host || w.Active(m))) if (rng.Next(4) == 0) m.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
                w.Run(0.1);
            }
            w.RunUntil(() => w.Active(late), 60);
        }
        Check(joined.All(m => w.Active(m)) , "clients join mid-game one after another while everyone builds");
        string d = Settle(w, 60);
        Check(d == "" && w.Clients.All(c => c.Game.ReplayRefused == 0), "all converge, nothing applied twice or lost: " + d + " (" + w.Host.Game.Rooms.Count + " rooms)");
        Check(w.Host.Game.HostApplied.Distinct().Count() == w.Host.Game.HostApplied.Count, "no request applied twice");
    }

    static void StalledClientIsDropped()
    {
        // a link that moves 100 bytes a second while the host keeps playing: steady-state traffic is thinned (bounded backlog), and once
        // the essential stream (actions, decisions) alone has queued more than MaxBacklogBytes the peer is dropped, not queued for forever
        var w = Four("none", 114, 0, o => { o.MaxBacklogBytes = 96 * 1024; });
        w.Host.Game.Money = 100000000;
        var lefts = new List<string>(); w.Host.Session.PlayerLeft += (i, n) => lefts.Add(n);
        w.Host.Lag.BytesPerSecond = 100;
        long worst = 0;
        for (int i = 0; i < 1200 && lefts.Count < 3; i++)
        {
            if (i % 2 == 0) w.Host.Game.Local(Act(ActionKind.SetPrice, "illness", "x" + (i % 50), "price", (i % 100).ToString()));
            w.Run(0.1);
            foreach (var c in w.Clients) worst = Math.Max(worst, w.Host.Lag.PriorityBytesWaiting(HostConnOf(w, c)));
        }
        Check(lefts.Count == 3, "clients whose link cannot keep up are dropped instead of queueing without bound (" + string.Join(",", lefts.ToArray()) + ")");
        Check(worst < 96 * 1024 + 64 * 1024, "and the backlog stayed bounded (" + worst + " bytes)");
        w.Host.Lag.BytesPerSecond = 0; w.Host.Lag.FlushAll();
        Check(!w.Host.Game.Paused, "the host is not left waiting");
    }

    // ------------------------------------------------------------ fuzz

    static void Fuzz(int seed)
    {
        var rng = new Random(seed * 7919);
        string profile = new[] { "none", "good-wifi", "bad-link" }[seed % 3];
        int pad = rng.Next(4) == 0 ? 400 * 1024 : 10 * 1024;
        var w = new SimWorld(profile, seed + 1000, pad, o => o.ActionSeconds = new[] { 0.4, 2.0, 10.0 }[seed % 3 == 0 ? rng.Next(3) : 2]);
        w.Host.Game.Money = 400000;
        bool chaos = seed % 2 == 0;
        int players = 2 + rng.Next(3);
        var keys = new List<string>();
        for (int i = 1; i < players; i++) { keys.Add("fz" + i); w.AddClient("F" + i, "fz" + i); }
        var kinds = new[] { ActionKind.BuildRoom, ActionKind.PlaceItem, ActionKind.SellItem, ActionKind.HireStaff, ActionKind.FireStaff, ActionKind.DeleteRoom, ActionKind.SetPrice, ActionKind.TakeLoan, ActionKind.RepayLoan, ActionKind.SetPause, ActionKind.SetSpeed };
        double seconds = 70, chaosFrom = 20;
        int sent = 0, drops = 0, forced = 0, corrupt = 0; var down = new Dictionary<string, double>();
        while (w.Hub.Now < seconds)
        {
            w.Step();
            if (chaos && w.Hub.Now > chaosFrom && Math.Abs(w.Hub.Now - chaosFrom) < w.Dt) w.Chaos(0.05, 0.08);
            // the network changes under the players now and then
            if (rng.NextDouble() < 0.003) w.SetNet(rng.NextDouble() * 0.3, rng.NextDouble() * 0.1, rng.NextDouble() * 0.15, rng.Next(3) == 0 ? 48 * 1024 : 0);
            // churn
            if (rng.NextDouble() < 0.004 && w.Clients.Count(c => w.Active(c)) > 0)
            {
                var c = w.Clients.Where(x => w.Active(x)).OrderBy(x => rng.Next()).First();
                w.Hub.Drop(c.End); drops++; down[c.Session.LocalIndex == -1 ? c.Name : "fz" + c.Name.Substring(1)] = w.Hub.Now;
            }
            foreach (var k in down.Keys.ToList())
                if (w.Hub.Now - down[k] > 1 + rng.Next(5))
                {
                    down.Remove(k);
                    var nc = w.AddClient("F" + k.Substring(2), k);
                    if (chaos && w.Hub.Now > chaosFrom) { nc.End.DupProb = 0.05; nc.End.ReorderProb = 0.08; }
                }
            if (rng.NextDouble() < 0.002) { var c = w.Clients.Where(x => w.Active(x)).OrderBy(x => rng.Next()).FirstOrDefault(); if (c != null) { w.Host.Session.Resync(c.Session.LocalIndex); forced++; } }
            if (rng.NextDouble() < 0.002) { var c = w.Clients.Where(x => w.Active(x)).OrderBy(x => rng.Next()).FirstOrDefault(); if (c != null && c.Game.Rooms.Count > 0) { c.Game.Rooms.Remove(c.Game.Rooms.Keys.First()); corrupt++; } }
            if (rng.NextDouble() < 0.5)
            {
                var m = rng.Next(w.Clients.Count + 1);
                var who = m == 0 ? w.Host : w.Clients[m - 1];
                if (who.Session.State != ClientState.Active) continue;
                var k = kinds[rng.Next(kinds.Length)];
                var a = new PlayerAction { Kind = k };
                switch (k)
                {
                    case ActionKind.BuildRoom: a.Args["kind"] = "r" + rng.Next(4); if (rng.Next(2) == 0) a.Args["at"] = rng.Next(4) + "," + rng.Next(4); break;
                    case ActionKind.PlaceItem: a.Args["room"] = Pick(w.Host.Game.Rooms.Keys, rng); a.Args["kind"] = "i" + rng.Next(3); break;
                    case ActionKind.SellItem: a.Args["id"] = Pick(w.Host.Game.Items.Keys, rng); break;
                    case ActionKind.HireStaff: a.Args["kind"] = "s" + rng.Next(3); break;
                    case ActionKind.FireStaff: a.Args["id"] = Pick(w.Host.Game.Staff.Keys, rng); break;
                    case ActionKind.DeleteRoom: a.Args["id"] = Pick(w.Host.Game.Rooms.Keys, rng); break;
                    case ActionKind.SetPrice: a.Args["illness"] = "ill" + rng.Next(4); a.Args["price"] = rng.Next(0, 10200).ToString(); break;
                    case ActionKind.SetPause: a.Args["paused"] = rng.Next(4) == 0 ? "1" : "0"; break;
                    case ActionKind.SetSpeed: a.Args["speed"] = rng.Next(0, 5).ToString(); break;
                }
                who.Game.Local(a); sent++;
            }
        }
        // quiescence: no chaos, everyone back, host frozen
        w.Chaos(0, 0);
        foreach (var c in w.Clients) { c.End.DupProb = 0; c.End.ReorderProb = 0; }
        foreach (var k in down.Keys.ToList()) { w.AddClient("F" + k.Substring(2), k); }
        w.SetNet(0.05, 0.01, 0, 0);
        w.Host.Session.RequestPause(false);
        w.Run(0.5);
        var live = w.Clients.Where(c => c.Session.State != ClientState.Closed).ToList();
        w.Host.Game.SpawnPatients = false; w.Host.Game.Frozen = true;
        bool settled = w.RunUntil(() => live.All(c => w.Active(c)) && w.Differences() == "", 60);
        // a copy broken on purpose the same way several times is resynced only after the repeat-resync hold (seed 900333); it must be by then
        if (!settled && corrupt > 0 && w.Host.Log.Any(l => l.Contains("did not help"))) w.RunUntil(() => live.All(c => w.Active(c)) && w.Differences() == "", new SessionOptions().RepeatResyncMaxWait + 30);
        w.Run(2);
        string diff = w.Differences();
        int active = live.Count(c => w.Active(c));
        string tag = "fuzz seed " + seed + " " + profile + (chaos ? "+chaos" : "") + ": " + sent + " actions, " + players + " players, " + drops + " drops, " + forced + " forced and " + corrupt + " corrupted resyncs (" + w.Host.Session.Resyncs + " total), " + w.Host.Session.Seq + " stream numbers";
        Check(diff == "" && active == live.Count && live.Count >= players - 1, tag + ": converged (" + diff + ")");
        // a copy that was corrupted on purpose may legitimately fail to replay until its resync
        bool clean = live.All(c => c.Game.Orphans == 0) && w.Host.Game.Orphans == 0 && (corrupt > 0 || live.All(c => c.Session.ReplayFailures == 0));
        if (!clean) Check(false, "fuzz seed " + seed + ": replay failures " + string.Join(",", live.Select(c => c.Session.ReplayFailures + "/" + c.Game.Orphans).ToArray()));
        if (diff != "") { Console.WriteLine("     host tail: " + string.Join(" ", w.Host.Game.HostApplied.Skip(Math.Max(0, w.Host.Game.HostApplied.Count - 5)).ToArray()) + " now " + w.Hub.Now); foreach (var c in live) { var bf = typeof(CoopSession).GetField("_buffer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(c.Session) as System.Collections.IDictionary; Console.WriteLine("     " + c.Name + " buffered " + bf.Count + " keys " + string.Join(",", bf.Keys.Cast<object>().Select(x => x.ToString()).ToArray())); } }
        if (diff != "") foreach (var c in live) Console.WriteLine("     " + c.Name + " " + c.Session.State + " applied " + c.Session.Seq + " host " + w.Host.Session.Seq + " loads " + c.Game.Loads + " digest " + c.Session.LastDigestStatus + " paused " + w.Host.Game.Paused + " | " + string.Join(" / ", c.Log.Skip(Math.Max(0, c.Log.Count - 4)).ToArray()));
        if (diff != "" || active != live.Count || live.Count < players - 1) foreach (var c in w.Clients) Console.WriteLine("     " + c.Name + " key " + c.Session.LocalIndex + " " + c.Session.State + " rejected=" + c.RejectedWith + " closed=" + c.ClosedWith);
        if (diff != "" || !clean) foreach (var l in w.Host.Log.Where(x => x.Contains("desync") || x.Contains("threw")).Take(8)) Console.WriteLine("     " + l);
        if (!clean) foreach (var c in live) foreach (var l in c.Log.Where(x => x.Contains("failed") || x.Contains("threw")).Take(5)) Console.WriteLine("     " + c.Name + ": " + l);
    }

    static string Trunc(string s) { s = s ?? "(null)"; return s.Length > 90 ? s.Substring(0, 90) + "..." : s; }

    static string Pick(IEnumerable<int> keys, Random rng)
    {
        var l = keys.ToList();
        return l.Count == 0 || rng.Next(10) == 0 ? "424242" : l[rng.Next(l.Count)].ToString();
    }
}
