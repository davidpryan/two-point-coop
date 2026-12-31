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
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[p2p] " + Label + what); if (!ok) failed++; }

    public static int Run()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            FourPlayers(); HostStopsHosting(); ClientLeaves(); HostRemovesPlayer(); CrashAndRejoin(); SessionLost(); SlowUpload(); HostLosesLobby(); HostRestarts();
            int n; if (!int.TryParse(Environment.GetEnvironmentVariable("COOP_P2P_SEEDS"), out n) || n <= 0) n = 6;
            int from = TestSeeds.From("COOP_P2P_FROM");
            for (int s = from; s < from + n; s++) Fuzz(s);
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "P2P PASSED (" + sw.Elapsed.TotalSeconds.ToString("0.0") + " s)" : "P2P: " + failed + " FAILED");
        return failed;
    }

    const string Tag = "tpc-test";

    /// <summary>The Steam backend the transports use: FakeSteam itself, or (RunFlat) the flat-API backend over a FakeFlatSteam.</summary>
    static Func<FakeSteam, IP2PBackend> Wrap = s => s;
    static string Label = "";

    /// <summary>The same scenarios through FlatSteamBackend + IFlatSteam (Museum and Campus's Steam path).</summary>
    public static int RunFlat()
    {
        var flat = new Dictionary<FakeSteam, IP2PBackend>();
        Wrap = s => { IP2PBackend b; if (!flat.TryGetValue(s, out b)) flat[s] = b = new FlatSteamBackend(new FakeFlatSteam(s.Net, s, 1), () => s.Net.Now); return b; };
        Label = "flat ";
        failed = 0;
        try { FakeFlatSteam.Reset(); return Run(); }
        finally { Wrap = s => s; Label = ""; FakeFlatSteam.Reset(); }
    }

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
            Host.T = P2PTransport.Host(Wrap(Host.Steam), Tag, "0.1.0", false, Clock);
            Host.Session = new CoopSession(Host.Game, Host.T, Role.Host, Opts(Host), Clock);
            Host.Game.Session = Host.Session;
            Hook(Host);
            RunUntil(() => Host.T.LobbyReady, 5);
            Lobby = Host.T.LobbyId;
        }

        int _runs;   // every start of the game is another run, as in play
        SessionOptions Opts(Member m)
        {
            return new SessionOptions { Name = m.Name, RunId = "run" + ++_runs, ModVersion = "0.1.0", Os = "windows", PlayerKey = m.Key ?? "", Log = s => m.Log.Add(s) };
        }

        void Hook(Member m)
        {
            m.Session.ActionRefused += (a, why) => m.Refused.Add(a.Kind + ":" + why);
            m.Session.Closed += why => m.ClosedWith = why;
            m.Session.Rejected += why => m.RejectedWith = why;
        }

        /// <summary>A player joins the host's lobby (a returning player keeps their Steam account; their game is a new run).</summary>
        public Member Join(string name, string key, Action<FakeHospital> game = null, Func<FakeSteam, P2PTransport> transport = null)
        {
            var old = Clients.LastOrDefault(c => c.Name == name);
            var m = new Member { Name = name, Key = key, Steam = old != null ? old.Steam : Net.NewUser(name) };
            m.Steam.Offline = false;
            m.Game = new FakeHospital(name, _seed * 31 + 100 + Clients.Count) { InLevelFlag = false };
            if (game != null) game(m.Game);
            m.T = transport != null ? transport(m.Steam) : P2PTransport.Join(Wrap(m.Steam), Lobby, Tag, "0.1.0", 0, Clock);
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

    static void HostRemovesPlayer()
    {
        var w = new World(9);
        var a = w.Join("A", "ka"); var b = w.Join("B", "kb");
        w.RunUntil(() => w.Active(a) && w.Active(b), 30);
        Check(w.Host.Session.RemovePlayer(a.Session.LocalIndex), "the host removes a player");
        w.Run(4);
        Check(a.RejectedWith == CoopSession.RemovedText && a.ClosedWith == null, "they read why over Steam: " + a.RejectedWith);
        w.Leave(a);
        w.Run(1);
        var again = w.Join("A", "another-key");   // the same Steam account, another key and a new run of the game
        w.RunUntil(() => again.RejectedWith != null || w.Active(again), 20);
        Check(again.RejectedWith == CoopSession.RemovedRejoinText && w.Active(b), "the Steam account is known again whatever key it sends");
        w.Leave(again); w.Run(1);
        w.Host.Session.AllowBack(w.Host.Session.Removed[0].Id);
        var back = w.Join("A", "ka");
        Check(w.RunUntil(() => w.Active(back), 30), "allowed back, they join");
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

    /// <summary>
    /// S34-N1: Steam's session to a player fails mid-game and throws away what it held (orders, part of a snapshot), with no
    /// callback. The numbering shows the hole: the player is dropped without a goodbye, rejoins and agrees with the host.
    /// </summary>
    static void SessionLost()
    {
        var w = new World(5);
        var a = w.Join("A", "ka"); var b = w.Join("B", "kb");
        w.RunUntil(() => w.Active(a) && w.Active(b), 30);
        w.Net.BytesPerSecond = 40 * 1024;   // so something is still queued when the session goes
        w.Host.Game.Local(Act(ActionKind.HireStaff, "kind", "nurse"));
        w.Host.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Step();
        w.Host.Steam.LoseSession(a.Steam.MyId, false);
        w.Net.BytesPerSecond = 0;
        bool dropped = w.RunUntil(() => a.Session.State == ClientState.Closed, 20);
        Check(dropped && !a.Session.HostSaidBye, "a lost Steam session ends the player's session without a goodbye, so it reconnects (" + a.Session.State + ", lost " + w.Host.Steam.Lost + " packets)");
        Check(w.Active(b), "the other player plays on");
        w.Clients.Remove(a); a.Gone = true;
        var a2 = w.Join("A", "ka");
        bool back = w.RunUntil(() => w.Active(a2) && w.Host.Session.ActivePlayers.Count == 2, 30);
        string d = w.Settle();
        Check(back && d == "" && a2.Game.Staff.Count == w.Host.Game.Staff.Count && a2.Game.Rooms.Count == w.Host.Game.Rooms.Count && a2.Game.Loads == 1, "they rejoin with a fresh save and agree with the host (" + back + ", " + d + ", staff " + a2.Game.Staff.Count + "/" + w.Host.Game.Staff.Count + ", rooms " + a2.Game.Rooms.Count + "/" + w.Host.Game.Rooms.Count + ", active " + w.Host.Session.ActivePlayers.Count + ")");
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

    /// <summary>#256/#257 end to end: Steam takes the host out of its own lobby (a lost connection to Steam) and hands the lobby to a
    /// player. The host opens a new lobby; the players' reconnect (P2PRejoin) finds it through the host's presence, never takes the
    /// player who now owns the old lobby for the host, and gets back in with the same slots.</summary>
    static void HostLosesLobby()
    {
        var w = new World(6);
        ulong oldLobby = w.Lobby;
        // presence ("Join Game" in the friends list): the lobby the host owns now
        Func<ulong, ulong> presence = id => w.Net.Lobbies.Values.Where(l => l.Members.Contains(id) && l.Owner == id).Select(l => l.Id).FirstOrDefault();
        var rejoins = new Dictionary<Member, P2PRejoin>();
        Func<string, string, Member> join = (name, key) =>
        {
            P2PRejoin r = null;
            // B is not the host's Steam friend: it never sees the host's presence, and finds the new lobby by a lobby search (#327)
            bool friend = name != "B";
            Func<ulong, string, ulong> search = (host, tag) => w.Net.Lobbies.Values.Where(l => l.Data.ContainsKey(P2PTransport.LobbyHostKey) && l.Data[P2PTransport.LobbyHostKey] == host.ToString() && l.Data["mod"] == tag).Select(l => l.Id).LastOrDefault();
            var m = w.Join(name, key, null, steam => { r = new P2PRejoin(() => Wrap(steam), friend ? presence : (id => 0UL), Tag, "0.1.0", oldLobby) { Clock = w.Clock, SearchLobby = search }; return r.First(); });
            rejoins[m] = r;
            return m;
        };
        var a = join("A", "ka"); var b = join("B", "kb");
        w.RunUntil(() => w.Active(a) && w.Active(b), 30);
        int ia = a.Session.LocalIndex, ib = b.Session.LocalIndex;
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(1);
        w.Net.Leave(oldLobby, w.Host.Steam.MyId);   // Steam drops the host from its lobby: A owns it now
        bool relobbied = w.RunUntil(() => w.Host.T.Relobbies == 1 && w.Host.T.LobbyReady && w.Host.T.LobbyId != oldLobby, 20);
        Check(relobbied, "the host notices it lost its lobby and opens a new one (" + w.Host.T.Relobbies + ")");
        w.RunUntil(() => a.Session.State == ClientState.Closed && b.Session.State == ClientState.Closed, 20);
        Check(a.Session.State == ClientState.Closed && !a.Session.HostSaidBye, "the players' sessions end without a goodbye, so they reconnect");
        // each player's runner reconnects through P2PRejoin.Next: the host's presence names the new lobby
        var again = new List<Member>();
        foreach (var m in new[] { a, b })
        {
            m.T.Dispose(); m.Gone = true;
            var t = rejoins[m].Next();
            var n = new Member { Name = m.Name, Key = m.Key, Steam = m.Steam, T = t };
            n.Game = new FakeHospital(m.Name, 900 + again.Count) { InLevelFlag = false };
            n.Session = new CoopSession(n.Game, t, Role.Client, new SessionOptions { Name = n.Name, ModVersion = "0.1.0", Os = "windows", PlayerKey = n.Key, Log = s => n.Log.Add(s) }, w.Clock);
            n.Game.Session = n.Session;
            n.Session.Closed += why => n.ClosedWith = why;
            w.Clients.Add(n); again.Add(n);
        }
        Check(rejoins[a].FoundBy == "presence" && rejoins[a].Lobby == w.Host.T.LobbyId && rejoins[a].Host == w.Host.Steam.MyId, "a friend's reconnect goes to the host's new lobby, found by its presence (" + rejoins[a].FoundBy + ")");
        Check(rejoins[b].FoundBy == "search" && rejoins[b].Lobby == w.Host.T.LobbyId, "a player who is not the host's friend finds it by a lobby search (" + rejoins[b].FoundBy + ")");
        bool back = w.RunUntil(() => again.All(n => w.Active(n)) && w.Host.Session.ActivePlayers.Count == 2, 40);
        Check(back && again[0].Session.LocalIndex == ia && again[1].Session.LocalIndex == ib, "both players are back in the same slots (" + string.Join(",", again.Select(n => n.Session.State + "/" + n.Session.LocalIndex).ToArray()) + ")");
        Check(w.Settle() == "" && again.All(n => n.Game.Rooms.Count == 1), "with the hospital as it was");
    }

    /// <summary>The host's game crashes and they start it again (a new run, a new lobby, the hospital from their save). The players'
    /// reconnects keep trying, skip the old lobby (a player owns it now), find the new one through the host's presence and get in.</summary>
    static void HostRestarts()
    {
        var w = new World(7);
        ulong oldLobby = w.Lobby;
        Func<ulong, ulong> presence = id => w.Net.Lobbies.Values.Where(l => l.Members.Contains(id) && l.Owner == id).Select(l => l.Id).FirstOrDefault();
        var rejoins = new Dictionary<string, P2PRejoin>();
        var a = w.Join("A", "ka", null, s => (rejoins["A"] = new P2PRejoin(() => Wrap(s), presence, Tag, "0.1.0", oldLobby) { Clock = w.Clock }).First());
        var b = w.Join("B", "kb", null, s => (rejoins["B"] = new P2PRejoin(() => Wrap(s), presence, Tag, "0.1.0", oldLobby) { Clock = w.Clock }).First());
        w.RunUntil(() => w.Active(a) && w.Active(b), 30);
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp")); b.Game.Local(Act(ActionKind.HireStaff, "kind", "nurse"));
        w.Run(2);
        var saved = w.Host.Game.SaveSnapshot();
        w.Crash(w.Host);
        w.RunUntil(() => a.Session.State == ClientState.Closed && b.Session.State == ClientState.Closed, 20);
        Check(a.Session.State == ClientState.Closed && !a.Session.HostSaidBye, "the host's crash ends the players' sessions without a goodbye");
        // the players' runners: try again every 3 s through P2PRejoin.Next (an attempt into the old lobby fails: a player owns it)
        var cur = new Dictionary<string, Member> { { "A", a }, { "B", b } };
        double nextTry = w.Net.Now + 3; int tries = 0, wrongHost = 0; bool hostBack = false;
        Func<bool> loop = () =>
        {
            if (!hostBack && w.Net.Now > 12)
            {
                // the host's game is running again, with the hospital from its save
                hostBack = true;
                var h = new Member { Name = "host", Steam = w.Host.Steam };
                h.Steam.Offline = false;
                h.Game = new FakeHospital("host", 77) { SpawnPatients = false };
                h.Game.LoadSnapshot(saved, ok => { });
                h.T = P2PTransport.Host(Wrap(h.Steam), Tag, "0.1.0", false, w.Clock);
                h.Session = new CoopSession(h.Game, h.T, Role.Host, new SessionOptions { Name = "host", ModVersion = "0.1.0", Os = "windows", Log = s => h.Log.Add(s) }, w.Clock);
                h.Game.Session = h.Session;
                w.Host = h;
            }
            if (w.Net.Now >= nextTry)
            {
                nextTry = w.Net.Now + 3;
                foreach (var k in cur.Keys.ToList())
                {
                    var m = cur[k];
                    if (m.Session.State != ClientState.Closed && !m.Log.Any(l => l.Contains("not in that Steam lobby")) && m.Session.State != ClientState.Connecting) continue;
                    if (m.Log.Any(l => l.Contains("not in that Steam lobby"))) wrongHost++;
                    m.T.Dispose(); m.Gone = true; tries++;
                    cur[k] = w.Join(k, m.Key, null, s => rejoins[k].Next());
                    cur[k].Session.Update();
                }
            }
            return hostBack && cur.Values.All(m => w.Active(m)) && w.Host.Session.ActivePlayers.Count == 2;
        };
        bool back = w.RunUntil(loop, 60);
        Check(back, "after the host is back both players are in its new game (" + tries + " tries, " + string.Join(",", cur.Values.Select(m => m.Session.State.ToString()).ToArray()) + ")");
        Check(rejoins["A"].Lobby == w.Host.T.LobbyId && rejoins["A"].Lobby != oldLobby, "through the host's new lobby, not the old one a player owns now");
        Check(w.Settle() == "" && cur.Values.All(m => m.Game.Rooms.Count == 1 && m.Game.Staff.Count == 1), "with the hospital from the host's save");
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
