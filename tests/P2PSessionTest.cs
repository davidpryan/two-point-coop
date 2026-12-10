using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>The co-op session over the Steam transport (P2PTransport) and a pretend Steam (tests/FakeSteam.cs) on a simulated clock:
/// lobby joins of up to four players, saves through the bulk lane, leaving on purpose, crashes and rejoins, a slow upload, and a
/// randomized run. The real Steam path has not been run between two accounts yet; this is the closest the tests get.</summary>
static class P2PSessionTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[p2p] " + what); if (!ok) failed++; }

    public static int Run()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            FourPlayers(); HostStopsHosting(); ClientLeaves(); CrashAndRejoin(); SlowUpload();
            int n; if (!int.TryParse(Environment.GetEnvironmentVariable("COOP_P2P_SEEDS"), out n) || n <= 0) n = 6;
            for (int s = 1; s <= n; s++) Fuzz(s);
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "P2P PASSED (" + sw.Elapsed.TotalSeconds.ToString("0.0") + " s)" : "P2P: " + failed + " FAILED");
        return failed;
    }

    const string Tag = "tpc-test";

    sealed class Member
    {
        public string Name, Key; public FakeHospital Game; public CoopSession Session; public FakeSteam Steam; public P2PTransport T;
        public readonly List<string> Log = new List<string>(), Refused = new List<string>();
        public string ClosedWith, RejectedWith; public bool Gone;
    }

    sealed class World
    {
        public readonly FakeSteamNet Net = new FakeSteamNet();
        public Member Host;
        public readonly List<Member> Clients = new List<Member>();
        public double Dt = 0.05;
        public ulong Lobby;
        readonly int _seed;
        public Func<double> Clock { get { return () => Net.Now; } }

        public World(int seed, int hostPad = 0)
        {
            _seed = seed;
            Host = new Member { Name = "host", Steam = Net.NewUser("host") };
            Host.Game = new FakeHospital("host", seed * 31 + 1) { PadBytes = hostPad };
            Host.T = P2PTransport.Host(Host.Steam, Tag, "0.1.0", false, Clock);
            Host.Session = new CoopSession(Host.Game, Host.T, Role.Host, Opts(Host), Clock);
            Host.Game.Session = Host.Session;
            Hook(Host);
            RunUntil(() => Host.T.LobbyReady, 5);
            Lobby = Host.T.LobbyId;
        }

        SessionOptions Opts(Member m)
        {
            return new SessionOptions { Name = m.Name, ModVersion = "0.1.0", Os = "windows", PlayerKey = m.Key ?? "", Log = s => m.Log.Add(s) };
        }

        void Hook(Member m)
        {
            m.Session.ActionRefused += (a, why) => m.Refused.Add(a.Kind + ":" + why);
            m.Session.Closed += why => m.ClosedWith = why;
            m.Session.Rejected += why => m.RejectedWith = why;
        }

        /// <summary>A player joins the host's lobby (a returning player keeps their Steam account; their game is a new run).</summary>
        public Member Join(string name, string key, Action<FakeHospital> game = null)
        {
            var old = Clients.LastOrDefault(c => c.Name == name);
            var m = new Member { Name = name, Key = key, Steam = old != null ? old.Steam : Net.NewUser(name) };
            m.Steam.Offline = false;
            m.Game = new FakeHospital(name, _seed * 31 + 100 + Clients.Count) { InLevelFlag = false };
            if (game != null) game(m.Game);
            m.T = P2PTransport.Join(m.Steam, Lobby, Tag, "0.1.0", 0, Clock);
            m.Session = new CoopSession(m.Game, m.T, Role.Client, Opts(m), Clock);
            m.Game.Session = m.Session;
            Hook(m);
            Clients.Add(m);
            return m;
        }

        public IEnumerable<Member> All { get { if (!Host.Gone) yield return Host; foreach (var c in Clients) if (!c.Gone) yield return c; } }

        public void Step()
        {
            Net.Step(Dt);
            foreach (var m in All.ToList()) { m.Game.Tick(Dt); m.Session.Update(); }
        }

        public void Run(double s) { double end = Net.Now + s; while (Net.Now < end) Step(); }
        public bool RunUntil(Func<bool> c, double max) { double end = Net.Now + max; while (Net.Now < end) { if (c()) return true; Step(); } return c(); }

        /// <summary>Leaving on purpose, the way the mod's runner does it: the session says goodbye, then the transport is disposed.</summary>
        public void Leave(Member m) { m.Session.Dispose(); m.T.Dispose(); m.Gone = true; }

        /// <summary>A crash: no goodbye, the computer is off the network.</summary>
        public void Crash(Member m) { m.Steam.GoOffline(); m.Gone = true; }

        public bool Active(Member m) { return !m.Gone && m.Session.State == ClientState.Active; }

        public IEnumerable<Member> Live { get { return Clients.Where(c => !c.Gone && c.Session.State != ClientState.Closed); } }

        public string Differences()
        {
            var l = new List<string>();
            string hd = Host.Game.DigestText();
            foreach (var c in Clients.Where(x => Active(x)))
            {
                if (c.Game.DigestText() != hd) l.Add(c.Name + " digest differs");
                if (c.Game.Money != Host.Game.Money || c.Game.Loans != Host.Game.Loans || c.Game.Paused != Host.Game.Paused || c.Game.Speed != Host.Game.Speed) l.Add(c.Name + " host state differs (money " + c.Game.Money + "/" + Host.Game.Money + ")");
            }
            return string.Join("; ", l.ToArray());
        }

        public string Settle(double max = 30)
        {
            Host.Game.Frozen = true; Host.Game.SpawnPatients = false;
            RunUntil(() => Live.All(c => Active(c)) && Differences() == "", max);
            Run(2);
            return Differences();
        }
    }

    static PlayerAction Act(ActionKind k, params string[] kv)
    {
        var a = new PlayerAction { Kind = k };
        for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
        return a;
    }

    static void FourPlayers()
    {
        var w = new World(1, 2 * 1024 * 1024);
        w.Host.Game.Rooms[1] = "gp"; w.Host.Game.NextId = 2;
        var cs = new[] { w.Join("A", "ka"), w.Join("B", "kb"), w.Join("C", "kc") };
        bool ok = w.RunUntil(() => cs.All(c => w.Active(c)) && w.Host.Session.ActivePlayers.Count == 3, 60);
        Check(ok && cs.All(c => c.Game.Loads == 1 && c.Game.Rooms.Count == 1), "three players join through the Steam lobby and load a 2 MB save (" + string.Join(",", cs.Select(c => c.Session.State.ToString()).ToArray()) + ")");
        Check(cs.Select(c => c.Session.LocalIndex).OrderBy(i => i).SequenceEqual(new[] { 1, 2, 3 }), "they are players 1, 2 and 3");
        cs[0].Game.Local(Act(ActionKind.BuildRoom, "kind", "lab"));
        cs[1].Game.Local(Act(ActionKind.HireStaff, "kind", "doctor"));
        cs[2].Game.Local(Act(ActionKind.SetPrice, "illness", "flu", "price", "90"));
        w.Host.Game.Local(Act(ActionKind.BuildRoom, "kind", "ward"));
        w.Run(3);
        string d = w.Settle();
        Check(d == "" && w.Host.Game.Rooms.Count == 3 && cs.All(c => c.Game.Staff.Count == 1 && c.Game.Prices["flu"] == 90), "actions from all four reach everyone and the copies agree (" + d + ")");
        var fifth = w.Join("E", "ke");
        w.Run(5);
        Check(fifth.RejectedWith != null && fifth.RejectedWith.Contains("full"), "a fifth is refused: " + fifth.RejectedWith);
    }

    static void HostStopsHosting()
    {
        var w = new World(2);
        var a = w.Join("A", "ka"); var b = w.Join("B", "kb");
        w.RunUntil(() => w.Active(a) && w.Active(b), 30);
        w.Leave(w.Host);
        w.Run(3);
        Check(a.Session.State == ClientState.Closed && b.Session.State == ClientState.Closed, "the host stops hosting: both clients' sessions end");
        Check(a.Session.HostSaidBye && b.Session.HostSaidBye, "and they hear the host's goodbye, not a lost connection (so they do not try to reconnect): " + a.ClosedWith + " / " + b.ClosedWith);
    }

    static void ClientLeaves()
    {
        var w = new World(3);
        var a = w.Join("A", "ka"); var b = w.Join("B", "kb");
        w.RunUntil(() => w.Active(a) && w.Active(b), 30);
        var left = new List<string>(); w.Host.Session.PlayerLeft += (i, n) => left.Add(n);
        w.Leave(a);
        w.Run(2);
        Check(left.SequenceEqual(new[] { "A" }) && w.Host.Session.ActivePlayers.Count == 1, "a player who leaves is gone from the host at once");
        Check(w.Host.Log.Any(l => l.Contains("(A) left: left")), "and the host knows it was on purpose: " + w.Host.Log.LastOrDefault(l => l.Contains("(A) left")));
        Check(w.Active(b) && w.Settle() == "", "the other player plays on");
    }

    static void CrashAndRejoin()
    {
        var w = new World(4);
        var a = w.Join("A", "ka"); var b = w.Join("B", "kb");
        w.RunUntil(() => w.Active(a) && w.Active(b), 30);
        int index = a.Session.LocalIndex;
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(1);
        w.Crash(a);
        double t0 = w.Net.Now;
        bool noticed = w.RunUntil(() => w.Host.Session.ActivePlayers.Count == 1, 10);
        Check(noticed, "a crashed player is noticed through the lobby in " + (w.Net.Now - t0).ToString("0.0") + " s");
        w.Host.Game.Local(Act(ActionKind.HireStaff, "kind", "nurse"));
        b.Game.Local(Act(ActionKind.BuildRoom, "kind", "lab"));
        w.Run(2);
        var a2 = w.Join("A", "ka");
        bool back = w.RunUntil(() => w.Active(a2) && w.Host.Session.ActivePlayers.Count == 2, 30);
        Check(back && a2.Session.LocalIndex == index, "they rejoin with their game restarted and get their slot back (" + a2.Session.LocalIndex + ")");
        Check(w.Settle() == "" && a2.Game.Rooms.Count == 2 && a2.Game.Staff.Count == 1, "and see what happened while they were away");
    }

    static void SlowUpload()
    {
        var w = new World(5, 3 * 1024 * 1024);
        w.Net.BytesPerSecond = 400 * 1024; w.Net.SendBufferBytes = 256 * 1024; w.Net.Latency = 0.12;
        var a = w.Join("A", "ka");
        w.RunUntil(() => w.Active(a), 60);
        var b = w.Join("B", "kb");
        // A plays while B is loading a 3 MB save over a 400 KB/s upload: A's actions are not stuck behind B's save
        double worst = 0;
        for (int i = 0; i < 20; i++)
        {
            double t0 = w.Net.Now; int before = a.Game.Staff.Count;
            a.Game.Local(Act(ActionKind.HireStaff, "kind", "nurse"));
            w.RunUntil(() => a.Game.Staff.Count > before, 10);
            worst = Math.Max(worst, w.Net.Now - t0);
            if (w.Active(b)) break;
        }
        bool joined = w.RunUntil(() => w.Active(b), 60);
        Check(joined && b.Game.Loads == 1, "B loads a 3 MB save over a 400 KB/s upload (" + w.Host.Steam.Refused + " sends Steam refused for now)");
        Check(worst < 2.5, "meanwhile A's requests come back in at most " + worst.ToString("0.00") + " s (the save is on the bulk lane)");
        Check(w.Settle(60) == "", "everyone agrees afterwards");
    }

    static void Fuzz(int seed)
    {
        var rng = new Random(seed * 7907 + 5);
        var w = new World(seed + 100, rng.Next(3) == 0 ? 600 * 1024 : 32 * 1024);
        w.Host.Game.Money = 300000;
        if (seed % 2 == 0) { w.Net.BytesPerSecond = 256 * 1024 + rng.Next(512 * 1024); w.Net.SendBufferBytes = 128 * 1024; }
        w.Net.Latency = 0.02 + rng.NextDouble() * 0.15;
        int players = 2 + rng.Next(3);
        for (int i = 1; i < players; i++) w.Join("P" + i, "k" + i);
        var kinds = new[] { ActionKind.BuildRoom, ActionKind.PlaceItem, ActionKind.SellItem, ActionKind.HireStaff, ActionKind.FireStaff, ActionKind.DeleteRoom, ActionKind.SetPrice, ActionKind.TakeLoan, ActionKind.RepayLoan, ActionKind.SetSpeed };
        var away = new Dictionary<string, double>();
        int sent = 0, crashes = 0, leaves = 0;
        while (w.Net.Now < 70)
        {
            w.Step();
            if (rng.NextDouble() < 0.004)
            {
                var c = w.Clients.Where(x => w.Active(x)).OrderBy(x => rng.Next()).FirstOrDefault();
                if (c != null) { if (rng.Next(2) == 0) { w.Crash(c); crashes++; } else { w.Leave(c); leaves++; } away[c.Name] = w.Net.Now + 1 + rng.Next(5); }
            }
            // a closed session (refused while the host was busy, or its link lost) tries again like the runner does
            foreach (var c in w.Clients.Where(x => !x.Gone && x.Session.State == ClientState.Closed).ToList()) { w.Leave(c); away[c.Name] = w.Net.Now + 2; }
            foreach (var k in away.Where(kv => w.Net.Now > kv.Value).Select(kv => kv.Key).ToList()) { away.Remove(k); w.Join(k, "k" + k.Substring(1)); }
            if (rng.NextDouble() < 0.4)
            {
                var all = w.All.Where(m => m == w.Host || w.Active(m)).ToList();
                var who = all[rng.Next(all.Count)];
                var k = kinds[rng.Next(kinds.Length)];
                var a = new PlayerAction { Kind = k };
                Func<IEnumerable<int>, string> pick = keys => { var l = keys.ToList(); return l.Count == 0 || rng.Next(10) == 0 ? "424242" : l[rng.Next(l.Count)].ToString(); };
                switch (k)
                {
                    case ActionKind.BuildRoom: a.Args["kind"] = "r" + rng.Next(4); if (rng.Next(3) == 0) a.Args["at"] = rng.Next(4) + "," + rng.Next(4); break;
                    case ActionKind.PlaceItem: a.Args["room"] = pick(w.Host.Game.Rooms.Keys); a.Args["kind"] = "i"; break;
                    case ActionKind.SellItem: a.Args["id"] = pick(w.Host.Game.Items.Keys); break;
                    case ActionKind.HireStaff: a.Args["kind"] = "s" + rng.Next(3); break;
                    case ActionKind.FireStaff: a.Args["id"] = pick(w.Host.Game.Staff.Keys); break;
                    case ActionKind.DeleteRoom: a.Args["id"] = pick(w.Host.Game.Rooms.Keys); break;
                    case ActionKind.SetPrice: a.Args["illness"] = "ill" + rng.Next(4); a.Args["price"] = rng.Next(0, 10200).ToString(); break;
                    case ActionKind.SetSpeed: a.Args["speed"] = rng.Next(0, 5).ToString(); break;
                }
                who.Game.Local(a); sent++;
            }
        }
        foreach (var k in away.Keys.ToList()) w.Join(k, "k" + k.Substring(1));
        w.Host.Session.RequestPause(false);
        string d = w.Settle(60);
        int live = w.Live.Count(), active = w.Clients.Count(c => w.Active(c));
        bool clean = w.Clients.Where(c => w.Active(c)).All(c => c.Session.ReplayFailures == 0 && c.Game.Orphans == 0);
        Check(d == "" && live == players - 1 && active == live && clean, "fuzz seed " + seed + ": " + players + " players over Steam, " + sent + " actions, " + crashes + " crashes, " + leaves + " leaves, " + w.Host.Steam.Refused + " sends refused for now: converged (" + d + ", " + active + "/" + live + " active)");
        if (d != "" || active != live || live != players - 1)
            foreach (var c in w.Clients) Console.WriteLine("     " + c.Name + " " + c.Session.State + " gone=" + c.Gone + " closed=" + c.ClosedWith + " rejected=" + c.RejectedWith + " | " + string.Join(" / ", c.Log.Skip(Math.Max(0, c.Log.Count - 3)).ToArray()));
    }
}
