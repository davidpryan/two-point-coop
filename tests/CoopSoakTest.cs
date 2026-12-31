using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>Long randomized 2-4 player sessions over the fake hospital, on top of what CoopHarden's fuzz already mixes (churn, chaos,
/// network changes, forced and corrupted resyncs). Added here: the host saving and changing level mid-game, clients running their own
/// patient sim under host authority, one player on a much worse link than the others, bursts where every player goes for the same
/// object in the same tick, players who drop while still loading, and request bookkeeping (every request a player makes ends exactly
/// once: accepted or refused, never both, never silently lost).
///
///   COOP_SOAK_SEEDS=N   number of seeds (default 10; a soak uses hundreds)
///   COOP_SOAK_ONLY=S    run only seed S, with its log tail on failure
///   COOP_SOAK_FROM=S    first seed (default 1)</summary>
static class CoopSoakTest
{
    static int failed;
    static bool verbose;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[soak] " + what); if (!ok) failed++; }

    public static int Run()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            HostStateWaitsForStream(); HostStateBehindStreamDropped(); ReplayFailureAsksResync(); StaleHostStateIgnored(); LoadFinishedAfterLinkLost(); NamesakesBothPlay(); NamesakeReconnects(); RejectRetryOnWire(); OneSavePerFrame(); PauseDuringJoin(); HostStopsDuringJoin(); JoinPauseGrace(); DropsSayWhy();
            int only;
            if (int.TryParse(Environment.GetEnvironmentVariable("COOP_SOAK_ONLY"), out only)) { verbose = true; Soak(only); }
            else
            {
                int n, from;
                if (!int.TryParse(Environment.GetEnvironmentVariable("COOP_SOAK_SEEDS"), out n) || n <= 0) n = 10;
                if (!int.TryParse(Environment.GetEnvironmentVariable("COOP_SOAK_FROM"), out from) || from <= 0) from = 1;
                for (int s = from; s < from + n; s++) Soak(s);
            }
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "SOAK PASSED (" + sw.Elapsed.TotalSeconds.ToString("0.0") + " s)" : "SOAK: " + failed + " FAILED");
        return failed;
    }

    /// <summary>Every request a member made, and how it ended. A request is one PlayerAction object; the session raises Accepted or
    /// Refused with that same object.</summary>
    sealed class Ledger
    {
        public readonly Dictionary<PlayerAction, int> Ends = new Dictionary<PlayerAction, int>();
        public readonly HashSet<PlayerAction> Sent = new HashSet<PlayerAction>();
        public readonly Dictionary<PlayerAction, double> SentAt = new Dictionary<PlayerAction, double>();
        public int Accepted, Refused, Twice, Unknown;
        public void Hook(CoopSession s)
        {
            s.ActionAccepted += a => End(a, true);
            s.ActionRefused += (a, why) => End(a, false);
        }
        void End(PlayerAction a, bool ok)
        {
            if (ok) Accepted++; else Refused++;
            if (!Sent.Contains(a)) { if (a.Kind != ActionKind.SetPause) Unknown++; return; }   // the session's own pause/resume requests are not ours
            int n; Ends.TryGetValue(a, out n); Ends[a] = n + 1;
            if (n > 0) Twice++;
        }
        public int Open { get { return Sent.Count(a => !Ends.ContainsKey(a)); } }
    }

    static readonly ActionKind[] Kinds = { ActionKind.BuildRoom, ActionKind.PlaceItem, ActionKind.SellItem, ActionKind.HireStaff, ActionKind.FireStaff, ActionKind.DeleteRoom, ActionKind.SetPrice, ActionKind.TakeLoan, ActionKind.RepayLoan, ActionKind.SetPause, ActionKind.SetSpeed };

    static void Soak(int seed)
    {
        var rng = new Random(seed * 6151 + 17);
        string profile = new[] { "none", "good-wifi", "bad-link", "far-away", "mobile", "slow-upload" }[seed % 6];
        bool chaos = seed % 4 == 1, authority = seed % 2 == 0, lifecycle = seed % 5 != 4;
        int players = 2 + rng.Next(3);
        var w = new SimWorld(profile, seed + 5000, rng.Next(5) == 0 ? 300 * 1024 : 16 * 1024);
        w.Host.Game.Money = 300000;
        var ledgers = new Dictionary<SimWorld.Member, Ledger>();
        Func<string, string, SimWorld.Member> add = (name, key) =>
        {
            bool slow = rng.Next(6) == 0;
            var m = w.AddClient(name, key, g => { g.LocalSim = authority; g.Authority = authority; g.DeferLoads = slow; });
            var l = new Ledger(); l.Hook(m.Session); ledgers[m] = l;
            return m;
        };
        for (int i = 1; i < players; i++) add("S" + i, "k" + i);

        double seconds = 80, chaosFrom = 15;
        int sent = 0, drops = 0, loadDrops = 0, levelChanges = 0, sameLevel = 0, saves = 0, bursts = 0, spikes = 0;
        var down = new Dictionary<string, double>();
        double awayUntil = -1; bool newLevel = false; double busyUntil = -1; int levelNo = 1;
        SimWorld.Member slowLink = null; double slowUntil = -1;

        while (w.Hub.Now < seconds)
        {
            w.Step(); Now = w.Hub.Now;
            // a deferred load finishes after a while (a slow PC)
            foreach (var c in w.Clients) if (c.Game.PendingLoad != null && rng.NextDouble() < 0.05) c.Game.CompleteLoad();
            if (chaos && Math.Abs(w.Hub.Now - chaosFrom) < w.Dt / 2) w.Chaos(0.04, 0.06);

            // the whole network changes now and then
            if (rng.NextDouble() < 0.002) w.SetNet(rng.NextDouble() * 0.25, rng.NextDouble() * 0.08, rng.NextDouble() * 0.1, 0);
            // one player alone on a much worse link for a few seconds (the others are fine)
            if (slowLink == null && rng.NextDouble() < 0.003)
            {
                slowLink = w.Clients.Where(c => w.Active(c)).OrderBy(x => rng.Next()).FirstOrDefault();
                if (slowLink != null) { slowLink.Lag.SetProfile(0.6 + rng.NextDouble(), 0.3, 0.2); slowUntil = w.Hub.Now + 2 + rng.Next(5); spikes++; }
            }
            if (slowLink != null && w.Hub.Now > slowUntil) { slowLink.Lag.SetProfile(0.05, 0.01, 0); slowLink = null; }

            // churn: an active player drops, or one drops while still loading the save
            if (rng.NextDouble() < 0.003)
            {
                var c = w.Clients.Where(x => w.Active(x)).OrderBy(x => rng.Next()).FirstOrDefault();
                if (c != null) { w.Hub.Drop(c.End); drops++; down["k" + c.Name.Substring(1)] = w.Hub.Now; }
            }
            if (rng.NextDouble() < 0.002)
            {
                var c = w.Clients.Where(x => x.Session.State == ClientState.Loading && x.End.ConnectionCount > 0).OrderBy(x => rng.Next()).FirstOrDefault();
                if (c != null) { w.Hub.Drop(c.End); loadDrops++; down["k" + c.Name.Substring(1)] = w.Hub.Now; }
            }
            // a refused join (the host was away from its level) or a link lost while loading: that player tries again shortly
            foreach (var c in w.Clients.Where(x => x.Session.State == ClientState.Closed).ToList())
            {
                string k = "k" + c.Name.Substring(1);
                if (!down.ContainsKey(k) && !w.Clients.Any(x => x.Name == c.Name && x.Session.State != ClientState.Closed)) down[k] = w.Hub.Now;
            }
            foreach (var k in down.Keys.ToList())
                if (w.Hub.Now - down[k] > 1 + rng.Next(4))
                {
                    down.Remove(k);
                    var nc = add("S" + k.Substring(1), k);
                    if (chaos && w.Hub.Now > chaosFrom) { nc.End.DupProb = 0.04; nc.End.ReorderProb = 0.06; }
                }

            // the host's lifecycle: saving (a short stall), a screen over the level, or a new level
            if (lifecycle && awayUntil < 0 && busyUntil < 0 && rng.NextDouble() < 0.003)
            {
                int r = rng.Next(3);
                if (r == 0) { w.Host.Session.HostBusy(true, "autosave"); busyUntil = w.Hub.Now + 0.2 + rng.NextDouble(); saves++; }
                else
                {
                    newLevel = r == 2;
                    w.Host.Game.InLevelFlag = false;
                    w.Host.Session.HostLevelChanging(newLevel ? "loading" : "menu");
                    awayUntil = w.Hub.Now + 0.5 + rng.NextDouble() * 3;
                }
            }
            if (busyUntil >= 0 && w.Hub.Now > busyUntil) { w.Host.Session.HostBusy(false, ""); busyUntil = -1; }
            if (awayUntil >= 0 && w.Hub.Now > awayUntil)
            {
                var g = w.Host.Game;
                if (newLevel)
                {
                    g.Rooms.Clear(); g.Items.Clear(); g.Staff.Clear(); g.Patients.Clear();
                    for (int i = 0; i < 3; i++) g.Rooms[g.NextId++] = "lvl" + levelNo;
                    g.Level = "hospital-" + (++levelNo); levelChanges++;
                }
                else sameLevel++;
                g.InLevelFlag = true;
                w.Host.Session.HostLevelReady(!newLevel);
                awayUntil = -1;
            }

            // everyone goes for the same object in the same tick
            if (rng.NextDouble() < 0.01 && awayUntil < 0)
            {
                var who = w.All.Where(m => m == w.Host || w.Active(m)).ToList();
                var k = new[] { ActionKind.DeleteRoom, ActionKind.SellItem, ActionKind.FireStaff, ActionKind.BuildRoom }[rng.Next(4)];
                string target = k == ActionKind.DeleteRoom ? Pick(w.Host.Game.Rooms.Keys, rng) : k == ActionKind.SellItem ? Pick(w.Host.Game.Items.Keys, rng) : k == ActionKind.FireStaff ? Pick(w.Host.Game.Staff.Keys, rng) : rng.Next(3) + "," + rng.Next(3);
                foreach (var m in who)
                {
                    var a = new PlayerAction { Kind = k };
                    if (k == ActionKind.BuildRoom) { a.Args["kind"] = "b"; a.Args["at"] = target; } else a.Args["id"] = target;
                    Send(m, a, ledgers); sent++;
                }
                bursts++;
            }

            // ordinary play
            if (rng.NextDouble() < 0.45 && awayUntil < 0)
            {
                int pick = rng.Next(w.Clients.Count + 1);
                var who = pick == 0 ? w.Host : w.Clients[pick - 1];
                if (who.Session.State != ClientState.Active) continue;
                var k = Kinds[rng.Next(Kinds.Length)];
                var a = new PlayerAction { Kind = k };
                switch (k)
                {
                    case ActionKind.BuildRoom: a.Args["kind"] = "r" + rng.Next(4); if (rng.Next(3) == 0) a.Args["at"] = rng.Next(5) + "," + rng.Next(5); break;
                    case ActionKind.PlaceItem: a.Args["room"] = Pick(w.Host.Game.Rooms.Keys, rng); a.Args["kind"] = "i" + rng.Next(3); break;
                    case ActionKind.SellItem: a.Args["id"] = Pick(w.Host.Game.Items.Keys, rng); break;
                    case ActionKind.HireStaff: a.Args["kind"] = "s" + rng.Next(3); break;
                    case ActionKind.FireStaff: a.Args["id"] = Pick(w.Host.Game.Staff.Keys, rng); break;
                    case ActionKind.DeleteRoom: a.Args["id"] = Pick(w.Host.Game.Rooms.Keys, rng); break;
                    case ActionKind.SetPrice: a.Args["illness"] = "ill" + rng.Next(4); a.Args["price"] = rng.Next(0, 10200).ToString(); break;
                    case ActionKind.SetPause: a.Args["paused"] = rng.Next(5) == 0 ? "1" : "0"; break;
                    case ActionKind.SetSpeed: a.Args["speed"] = rng.Next(0, 5).ToString(); break;
                }
                Send(who, a, ledgers); sent++;
            }
        }

        // quiescence: the host back in its level and idle, no chaos, everyone back, every load finished, host frozen
        if (busyUntil >= 0) w.Host.Session.HostBusy(false, "");
        if (awayUntil >= 0) { w.Host.Game.InLevelFlag = true; w.Host.Session.HostLevelReady(!newLevel); }
        w.Chaos(0, 0);
        foreach (var c in w.Clients) { c.End.DupProb = 0; c.End.ReorderProb = 0; }
        foreach (var k in down.Keys.ToList()) add("S" + k.Substring(1), k);
        // a join the host refused while it was away from its level, or that lost its link while loading: that player tries again
        for (int i = 1; i < players; i++)
            if (!w.Clients.Any(c => c.Name == "S" + i && c.Session.State != ClientState.Closed)) add("S" + i, "k" + i);
        w.SetNet(0.05, 0.01, 0, 0);
        w.Host.Session.RequestPause(false);
        // each player's newest session (an older one may still be closing: its link was cut in the last step)
        var live = w.Clients.GroupBy(c => c.Name).Select(g => g.Last()).ToList();
        w.Host.Game.SpawnPatients = false; w.Host.Game.Frozen = true;
        Func<bool> finishLoads = () => { foreach (var c in w.Clients) if (c.Game.PendingLoad != null) c.Game.CompleteLoad(); return false; };
        w.Run(1);
        // a player whose last try was refused for now (the host was still away) or lost its link tries again, as the runners do
        Func<bool> retry = () =>
        {
            for (int i = 0; i < live.Count; i++)
                if (live[i].Session.State == ClientState.Closed) live[i] = add(live[i].Name, "k" + live[i].Name.Substring(1));
            return false;
        };
        w.RunUntil(() => { finishLoads(); retry(); return w.Host.Session.LoadingCount == 0 && live.All(c => w.Active(c)) && w.Differences() == ""; }, 60);
        // every request still waiting gets its answer or its timeout: two tries of ActionSeconds (10 s), plus a slow link's resends
        w.RunUntil(finishLoads, 26);
        string diff = w.Differences();
        int active = live.Count(c => w.Active(c));
        string tag = "seed " + seed + " " + profile + (chaos ? "+chaos" : "") + (authority ? " +authority" : "") + ": " + players + " players, " + sent + " requests, " + bursts + " bursts, "
            + drops + "+" + loadDrops + " drops, " + levelChanges + " new levels, " + sameLevel + " menus, " + saves + " saves, " + spikes + " bad-link spells, " + w.Host.Session.Resyncs + " resyncs";
        Check(diff == "" && active == live.Count && live.Count >= players - 1, tag + ": converged (" + diff + (active != live.Count || live.Count < players - 1 ? " active " + active + " of " + live.Count + " live: " + string.Join(",", live.Select(c => c.Name + " " + c.Session.State + " " + c.ClosedWith).ToArray()) : "") + ")");

        // request bookkeeping, every client session (the closed ones too)
        var bad = new List<string>();
        foreach (var kv in ledgers)
        {
            var l = kv.Value;
            if (verbose) foreach (var a in l.Sent.Where(x => !l.Ends.ContainsKey(x))) Console.WriteLine("     open: " + kv.Key.Name + " " + a.Kind + " rid " + a.RequestId + " sent at " + l.SentAt[a].ToString("0.00") + " (now " + w.Hub.Now.ToString("0.00") + ")");
            if (l.Twice > 0 || l.Unknown > 0 || l.Open > 0) bad.Add(kv.Key.Name + (kv.Key.Session.State == ClientState.Closed ? "(closed)" : "") + ": " + l.Open + " never answered, " + l.Twice + " answered twice, " + l.Unknown + " unknown");
        }
        Check(bad.Count == 0, "seed " + seed + ": every request ended exactly once (" + string.Join("; ", bad.ToArray()) + ")");

        bool clean = live.All(c => c.Game.Orphans == 0 && c.Session.ReplayFailures == 0) && w.Host.Game.Orphans == 0;
        Check(clean, "seed " + seed + ": no confirmed action failed to replay and no decision was orphaned (" + string.Join(",", live.Select(c => c.Name + " " + c.Session.ReplayFailures + "/" + c.Game.Orphans).ToArray()) + ")");

        if (diff != "" || !clean || bad.Count > 0 || active != live.Count || live.Count < players - 1)
        {
            Console.WriteLine("     rerun: COOP_SOAK_ONLY=" + seed + " mono bin/test.exe CoopSoak");
            foreach (var c in w.Clients) Console.WriteLine("     " + c.Name + " key " + c.Session.LocalIndex + " " + c.Session.State + " applied " + c.Session.Seq + "/" + w.Host.Session.Seq + " loads " + c.Game.Loads + " rejected=" + c.RejectedWith + " closed=" + c.ClosedWith);
            int tail = verbose ? 40 : 6;
            if (verbose) foreach (var c in w.Clients.Skip(Math.Max(0, w.Clients.Count - players + 1))) { Console.WriteLine("     --- " + c.Name + " log tail"); foreach (var l in c.Log.Skip(Math.Max(0, c.Log.Count - (Environment.GetEnvironmentVariable("COOP_SOAK_TAIL") != null ? int.Parse(Environment.GetEnvironmentVariable("COOP_SOAK_TAIL")) : 15)))) Console.WriteLine("       " + l); }
            if (verbose) foreach (var c in w.Clients.Where(x => x.Session.State == ClientState.Loading))
            {
                var f = typeof(CoopSession).GetField("_save", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var at = typeof(CoopSession).GetField("_saveAt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var b = f.GetValue(c.Session) as byte[];
                Console.WriteLine("     " + c.Name + " loading: save " + (b == null ? "null" : at.GetValue(c.Session) + "/" + b.Length) + " pending load " + (c.Game.PendingLoad != null) + " events queued " + c.End.Events.Count + " links " + c.End.ConnectionCount + " lag queued " + c.Lag.PriorityBytesWaiting(1) + " host lag queued " + w.Host.Lag.PriorityBytesWaiting(1));
            }
            if (verbose) { Console.WriteLine("     --- host log tail"); foreach (var l in w.Host.Log.Skip(Math.Max(0, w.Host.Log.Count - 25))) Console.WriteLine("       " + l); }
            foreach (var c in live) foreach (var l in c.Log.Where(x => x.Contains("failed") || x.Contains("threw") || x.Contains("gap") || x.Contains("resync")).Take(tail)) Console.WriteLine("     " + c.Name + ": " + l);
            foreach (var l in w.Host.Log.Where(x => x.Contains("desync") || x.Contains("threw") || x.Contains("drop")).Take(tail)) Console.WriteLine("     host: " + l);
        }
    }

    // ------------------------------------------------------------ regressions found by the soak

    /// <summary>A message to the client as if from the host (connection 1), processed on the client's next Update.</summary>
    static void FromHost(SimWorld.Member c, string topic, Dictionary<string, string> v)
    {
        c.End.Events.Enqueue(new NetEvent { Kind = NetEventKind.Data, ConnId = 1, Data = Wire.Encode(topic, v) });
    }

    static Dictionary<string, string> State(SimWorld.Member c, long money, int loans, long n, long sq)
    {
        var v = Wire.WriteState(new HostState { Epoch = c.Session.Epoch, LevelId = c.Game.Level, Balance = money, Day = c.Game.Day, SpeedIndex = c.Game.Speed, Extra = { { "loans", loans.ToString() } } });
        v["n"] = n.ToString(); v["sq"] = sq.ToString();
        return v;
    }

    static SimWorld.Member Joined(SimWorld w)
    {
        w.Host.Game.SpawnPatients = false; w.Host.Game.Frozen = true;
        var c = w.AddClient("A");
        w.RunUntil(() => w.Active(c) && w.Host.Session.ActivePlayers.Count == 1, 30);
        w.Run(1);
        return c;
    }

    /// <summary>Seed 276 of the CoopHarden fuzz: a host state that already includes a loan reached the client before the confirmed loan
    /// did, so the client counted the loan twice (or, with a repay, replayed the repay against no loan: "no loan"). The state now
    /// carries the stream number it includes, and waits for the stream.</summary>
    static void HostStateWaitsForStream()
    {
        var w = new SimWorld("none", 4001);
        var c = Joined(w);
        long at = c.Session.Seq;
        var take = new PlayerAction { Player = 0, RequestId = 99, Kind = ActionKind.TakeLoan };
        var done = new Dictionary<string, string>(); Wire.WriteAction(take, done); done["seq"] = (at + 1).ToString();
        long money = c.Game.Money;
        FromHost(c, Wire.HostStateTopic, State(c, money + 5000, 1, 1000000, at + 1));   // the state after the loan, first
        c.Session.Update();
        Check(c.Game.Loans == 0 && c.Game.Money == money, "a host state ahead of the client's stream waits (loans " + c.Game.Loans + ")");
        FromHost(c, Wire.ActDone, done);
        c.Session.Update();
        Check(c.Game.Loans == 1 && c.Game.Money == money + 5000 && c.Session.ReplayFailures == 0, "the loan is replayed once, then the held state lands: one loan, not two (loans " + c.Game.Loans + ", money " + c.Game.Money + ")");
    }

    /// <summary>Seed 9309 of the CoopSoak fuzz (S26-K1): the opposite of HostStateWaitsForStream. A host state from before a confirmed
    /// loan was held back behind it on the way and arrived after the client had replayed the loan; applying it put the loan count back
    /// to 0, and the host's repay that followed failed to replay with "no loan". A state behind the client's stream is now dropped.</summary>
    static void HostStateBehindStreamDropped()
    {
        var w = new SimWorld("none", 4004);
        var c = Joined(w);
        long at = c.Session.Seq;
        Func<ActionKind, long, Dictionary<string, string>> act = (k, sq) =>
        {
            var a = new PlayerAction { Player = 0, RequestId = 800 + (int)sq, Kind = k };
            var v = new Dictionary<string, string>(); Wire.WriteAction(a, v); v["seq"] = sq.ToString(); return v;
        };
        long money = c.Game.Money; int loans = c.Game.Loans;
        FromHost(c, Wire.ActDone, act(ActionKind.TakeLoan, at + 1));
        FromHost(c, Wire.HostStateTopic, State(c, money, loans, 3000000, at));   // sent before the loan, delivered after it
        c.Session.Update();
        Check(c.Game.Loans == loans + 1 && c.Game.Money == money + 5000, "a host state from before a replayed loan does not undo it (loans " + c.Game.Loans + ", money " + c.Game.Money + ")");
        FromHost(c, Wire.ActDone, act(ActionKind.RepayLoan, at + 2));
        c.Session.Update();
        Check(c.Game.Loans == loans && c.Session.ReplayFailures == 0, "the repay that follows replays (loans " + c.Game.Loans + ", replay failures " + c.Session.ReplayFailures + ")");
        FromHost(c, Wire.HostStateTopic, State(c, 4321, loans, 3000001, at + 2));
        c.Session.Update();
        Check(c.Game.Money == 4321, "a state at the client's stream position still applies (money " + c.Game.Money + ")");
    }

    /// <summary>A confirmed action this copy cannot replay (here: a sell of an item it does not have) leaves it different from the
    /// host's in a way the count-only digest may not see: the client asks for a resync itself, at most once per ReplayResyncSeconds.</summary>
    static void ReplayFailureAsksResync()
    {
        var w = new SimWorld("none", 4002);
        var c = Joined(w);
        w.Run(6);   // past the host's own MinResyncSeconds since the join
        int before = w.Host.Session.Resyncs;
        Func<long, Dictionary<string, string>> sell = sq =>
        {
            var a = new PlayerAction { Player = 0, RequestId = 900 + (int)sq, Kind = ActionKind.SellItem }; a.Args["id"] = "987654";
            var v = new Dictionary<string, string>(); Wire.WriteAction(a, v); v["seq"] = sq.ToString(); return v;
        };
        FromHost(c, Wire.ActDone, sell(c.Session.Seq + 1));
        c.Session.Update();
        Check(c.Session.ReplayFailures == 1, "the sell of an unknown item fails to replay (" + c.Session.ReplayFailures + ")");
        int asked = c.Log.Count(l => l.Contains("asking for a resync"));
        Check(asked == 1, "the client asks the host for a resync after a failed replay (" + asked + ")");
        w.RunUntil(() => w.Host.Session.Resyncs > before && w.Active(c), 30);
        w.Run(1);
        Check(w.Host.Session.Resyncs > before && w.Active(c), "the host sends a fresh snapshot and the client is back in step (resyncs " + before + " -> " + w.Host.Session.Resyncs + ")");
        FromHost(c, Wire.ActDone, sell(c.Session.Seq + 1));
        c.Session.Update();
        int asked2 = c.Log.Count(l => l.Contains("asking for a resync"));
        Check(asked2 == asked, "a second failure inside the throttle window does not ask again (" + asked2 + ")");
    }

    /// <summary>An older host state that arrives after a newer one is ignored (it would put money back until the next change).</summary>
    static void StaleHostStateIgnored()
    {
        var w = new SimWorld("none", 4002);
        var c = Joined(w);
        long sq = c.Session.Seq;
        FromHost(c, Wire.HostStateTopic, State(c, 777, 0, 2000001, sq));
        FromHost(c, Wire.HostStateTopic, State(c, 555, 0, 2000000, sq));
        c.Session.Update();
        Check(c.Game.Money == 777, "a host state older than the last one applied is ignored (money " + c.Game.Money + ")");
    }

    /// <summary>A player whose link died while their game was still loading the host's save: when the load finished the session went
    /// Active again, raised Joined, and sent Ready into a dead link; the player looked joined with nothing coming in.</summary>
    static void LoadFinishedAfterLinkLost()
    {
        var w = new SimWorld("good-wifi", 4003);
        var c = w.AddClient("A", "ka", g => g.DeferLoads = true);
        w.RunUntil(() => c.Game.PendingLoad != null, 30);
        w.Hub.Drop(c.End);
        w.Run(0.5);
        Check(c.Session.State == ClientState.Closed && c.ClosedWith != null, "the link dies mid-load: closed (" + c.ClosedWith + ")");
        c.Game.CompleteLoad();
        w.Run(1);
        Check(c.Session.State == ClientState.Closed && !c.Joined, "the load finishing afterwards does not bring the session back (" + c.Session.State + ", joined " + c.Joined + ")");
        var again = w.AddClient("A", "ka");
        bool ok = w.RunUntil(() => w.Active(again) && w.Host.Session.ActivePlayers.Count == 1, 30);
        Check(ok && again.Session.LocalIndex == 1, "and the player can join again in the same slot");
    }

    /// <summary>Two players with the same name and no player key (TCP: Museum and Campus never set one, Hospital only on Steam;
    /// the default name is "Player"): the second's join "replaced" the first, whose runner reconnected and replaced the second,
    /// and so on. Each copy of the game now says which run of the game it is, so a namesake from another computer is a new player.</summary>
    static void NamesakesBothPlay()
    {
        var w = new SimWorld("good-wifi", 4004);
        w.Host.Game.SpawnPatients = false;
        var a = w.AddClient("Player", "", null, o => o.RunId = "run-a");
        w.RunUntil(() => w.Active(a), 30);
        var left = new List<string>(); w.Host.Session.PlayerLeft += (i, n) => left.Add(n);
        var b = w.AddClient("Player", "", null, o => o.RunId = "run-b");
        w.RunUntil(() => w.Active(b), 30);
        w.Run(2);
        Check(w.Active(a) && w.Active(b) && left.Count == 0 && a.ClosedWith == null, "a second \"Player\" from another computer joins without throwing the first out (" + a.Session.State + "/" + b.Session.State + ", left: " + string.Join(",", left.ToArray()) + ")");
        Check(a.Session.LocalIndex != b.Session.LocalIndex && w.Host.Session.ActivePlayers.Count == 2, "they are two players (" + a.Session.LocalIndex + ", " + b.Session.LocalIndex + ")");
        var names = w.Host.Session.Players.Select(p => p.Name).ToList();
        Check(names.Distinct().Count() == names.Count, "and the player list tells them apart (" + string.Join(", ", names.ToArray()) + ")");
    }

    /// <summary>The same copy of the game (same run) coming back before its old connection was noticed lost still replaces it.</summary>
    static void NamesakeReconnects()
    {
        var w = new SimWorld("none", 4005);
        w.Host.Game.SpawnPatients = false;
        var a = w.AddClient("Player", "", null, o => o.RunId = "run-a");
        w.RunUntil(() => w.Active(a), 30);
        int index = a.Session.LocalIndex;
        a.End.Links.Clear();   // the link dies silently: the host has not noticed
        var again = w.AddClient("Player", "", null, o => o.RunId = "run-a");
        w.RunUntil(() => w.Active(again), 30);
        w.Run(1);
        Check(w.Active(again) && again.Session.LocalIndex == index && w.Host.Session.ActivePlayers.Count == 1, "the same game reconnecting replaces its stale connection and keeps its slot (" + again.Session.LocalIndex + ", " + w.Host.Session.ActivePlayers.Count + " active)");
    }

    /// <summary>The Reject's "for now" flag is optional and last: an older host's Reject (no flag) reads as final.</summary>
    static void RejectRetryOnWire()
    {
        var m = Protocol.Decode(Protocol.Encode(new Message { Type = MsgType.Reject, Text = "later", Retry = true }));
        var bytes = Protocol.Encode(new Message { Type = MsgType.Reject, Text = "no" });
        var old = Protocol.Decode(bytes.Take(bytes.Length - 1).ToArray());   // what a build without the flag sends
        Check(m.Retry && m.Text == "later" && !old.Retry && old.Text == "no", "Reject carries \"for now\"; one without the flag is final");
    }

    /// <summary>A level change sends the new level to every client: the host saved its game once per client in the same frame.</summary>
    static void OneSavePerFrame()
    {
        var w = new SimWorld("none", 4006);
        w.Host.Game.SpawnPatients = false;
        var cs = new[] { w.AddClient("A", "ka"), w.AddClient("B", "kb"), w.AddClient("C", "kc") };
        w.RunUntil(() => cs.All(c => w.Active(c)), 30);
        int joinSaves = w.Host.Game.Saves;
        w.Host.Game.InLevelFlag = false; w.Host.Session.HostLevelChanging("loading");
        w.Run(0.5);
        w.Host.Game.Rooms.Clear(); w.Host.Game.Rooms[700] = "ward"; w.Host.Game.Level = "hospital-9"; w.Host.Game.InLevelFlag = true;
        int before = w.Host.Game.Saves;
        w.Host.Session.HostLevelReady(false);
        int saves = w.Host.Game.Saves - before;
        bool ok = w.RunUntil(() => cs.All(c => w.Active(c) && c.Game.Rooms.ContainsKey(700)), 30);
        Check(ok && saves == 1, "a level change saves the host's game once for three clients (" + saves + " saves), and all three get it");
        Check(joinSaves <= 3, "three joins at once save at most once each (" + joinSaves + ")");
        w.Host.Session.Resync(cs[0].Session.LocalIndex);
        int b2 = w.Host.Game.Saves; w.Run(0.2);
        w.Host.Game.Local(new PlayerAction { Kind = ActionKind.HireStaff, Args = { { "kind", "nurse" } } });
        w.Run(6);
        w.Host.Session.Resync(cs[1].Session.LocalIndex);
        Check(w.Host.Game.Saves - b2 == 1, "a later resync, after the game changed, takes a fresh save");
        Check(w.RunUntil(() => cs.All(c => w.Active(c) && c.Game.Staff.Count == 1), 30), "and every client ends up with the change");
    }

    /// <summary>A join pauses the game and resumes it when the joiner is in. A player who resumed and paused again meanwhile meant to
    /// stay paused: the end of the join resumed their game anyway.</summary>
    static void PauseDuringJoin()
    {
        var w = new SimWorld("good-wifi", 4007);
        w.Host.Game.SpawnPatients = false;
        var a = w.AddClient("A", "ka");
        w.RunUntil(() => w.Active(a), 30);
        var b = w.AddClient("B", "kb", g => g.DeferLoads = true);
        w.RunUntil(() => b.Game.PendingLoad != null, 30);
        Check(w.Host.Game.Paused, "a join pauses the game");
        a.Session.RequestPause(false); w.Run(1);
        a.Session.RequestPause(true); w.Run(1);
        b.Game.CompleteLoad();
        w.RunUntil(() => w.Active(b), 30); w.Run(1);
        Check(w.Host.Game.Paused && a.Game.Paused && b.Game.Paused, "a player who paused again during the join stays paused when it ends");
        var c = w.AddClient("C", "kc", g => g.DeferLoads = true);
        w.RunUntil(() => c.Game.PendingLoad != null, 30);
        c.Game.CompleteLoad();
        w.RunUntil(() => w.Active(c), 30); w.Run(1);
        Check(w.Host.Game.Paused, "a join while a player has paused leaves it paused");
        w.Hub.Drop(c.End);   // room for one more (four players at most)
        a.Session.RequestPause(false); w.Run(1);
        var d = w.AddClient("D", "kd", g => g.DeferLoads = true);
        w.RunUntil(() => d.Game.PendingLoad != null, 30);
        Check(w.Host.Game.Paused, "a join pauses a running game (" + string.Join(",", w.Host.Game.PauseLog.ToArray()) + " " + d.Session.State + ")");
        d.Game.CompleteLoad();
        w.RunUntil(() => w.Active(d), 30); w.Run(1);
        Check(!w.Host.Game.Paused && !a.Game.Paused, "and resumes it when nobody touched the pause");
    }

    /// <summary>S27-J6: the host stops hosting while a join holds the game paused: the join pause goes with the session.</summary>
    static void HostStopsDuringJoin()
    {
        var w = new SimWorld("good-wifi", 4011);
        w.Host.Game.SpawnPatients = false;
        var b = w.AddClient("B", "kb", g => g.DeferLoads = true);
        w.RunUntil(() => b.Game.PendingLoad != null, 30);
        Check(w.Host.Game.Paused, "a join pauses the host");
        w.Host.Session.Dispose();
        Check(!w.Host.Game.Paused, "stopping hosting during the join resumes the game (" + string.Join(",", w.Host.Game.PauseLog.ToArray()) + ")");
        // a pause the host set itself during the join stays
        var w2 = new SimWorld("good-wifi", 4012);
        w2.Host.Game.SpawnPatients = false;
        var c = w2.AddClient("C", "kc", g => g.DeferLoads = true);
        w2.RunUntil(() => c.Game.PendingLoad != null, 30);
        w2.Host.Session.RequestPause(false); w2.Run(1); w2.Host.Session.RequestPause(true); w2.Run(1);
        w2.Host.Session.Dispose();
        Check(w2.Host.Game.Paused, "a pause a player set during the join is not undone when hosting stops");
    }

    /// <summary>Batch 37b: with JoinPauseGraceSeconds, a loading player's lost link keeps the join pause a while; the same player's new
    /// join takes it over; nobody coming back resumes after the grace; a player who leaves on purpose ends it at once. 0 = as before.</summary>
    static void JoinPauseGrace()
    {
        var w = new SimWorld("good-wifi", 4014, 0, o => o.JoinPauseGraceSeconds = 10);
        w.Host.Game.SpawnPatients = false;
        var a = w.AddClient("A", "ka", g => g.DeferLoads = true);
        w.RunUntil(() => a.Game.PendingLoad != null, 30);
        Check(w.Host.Game.Paused, "grace: a join pauses the host");
        w.Hub.Drop(a.End); w.Run(3);
        Check(w.Host.Game.Paused, "grace: the joiner's link drops mid-load, the host stays paused (" + string.Join(",", w.Host.Game.PauseLog.ToArray()) + ")");
        var again = w.AddClient("A", "ka", g => g.DeferLoads = true);
        w.RunUntil(() => again.Game.PendingLoad != null, 30);
        w.Run(12);   // past the first grace: the new join holds the pause now
        Check(w.Host.Game.Paused, "grace: the returning player's join holds the pause past the grace");
        again.Game.CompleteLoad();
        w.RunUntil(() => w.Active(again), 30); w.Run(1);
        Check(!w.Host.Game.Paused, "grace: and its finished load resumes the game");
        // nobody comes back: resumed after the grace
        var b = w.AddClient("B", "kb", g => g.DeferLoads = true);
        w.RunUntil(() => b.Game.PendingLoad != null, 30);
        w.Hub.Drop(b.End); w.Run(5);
        Check(w.Host.Game.Paused, "grace: still paused 5 s after the drop");
        w.Run(7);
        Check(!w.Host.Game.Paused, "grace: resumed when the player did not come back in 10 s");
        // off by default: the drop resumes at once
        var w2 = new SimWorld("good-wifi", 4015);
        w2.Host.Game.SpawnPatients = false;
        var c = w2.AddClient("C", "kc", g => g.DeferLoads = true);
        w2.RunUntil(() => c.Game.PendingLoad != null, 30);
        w2.Hub.Drop(c.End); w2.Run(3);
        Check(!w2.Host.Game.Paused, "grace off (default): a dropped joiner resumes the game at once");
    }

    /// <summary>S27-J4: a player the host drops on its own is told why; a reason trying again can't fix stops the client at once.</summary>
    static void DropsSayWhy()
    {
        var w = new SimWorld("none", 4013, 0, o => o.LoadTimeoutSeconds = 5);
        var stuck = w.AddClient("Stuck", "", g => g.DeferLoads = true);
        w.Run(8);
        Check(stuck.ClosedWith != null && stuck.ClosedWith.Contains("did not finish loading") && stuck.RejectedWith == null && !stuck.Session.HostSaidBye,
            "a load timeout is told to the client, which may try again (closed: " + stuck.ClosedWith + ", rejected: " + stuck.RejectedWith + ")");
        var p = new ReconnectPolicy();
        var v = p.Closed(stuck.ClosedWith, true, false, false, null, 3, n => n);
        Check(!v.Stop && v.Tell && v.Text.Length > 0, "the first failure after the host let the player in is shown: " + v.Text);
    }

    static double Now;
    static void Send(SimWorld.Member m, PlayerAction a, Dictionary<SimWorld.Member, Ledger> ledgers)
    {
        Ledger l;
        if (m.Session.Role == Role.Client && ledgers.TryGetValue(m, out l)) { l.Sent.Add(a); l.SentAt[a] = Now; }
        m.Game.Local(a);
    }

    static string Pick(IEnumerable<int> keys, Random rng)
    {
        var l = keys.ToList();
        return l.Count == 0 || rng.Next(10) == 0 ? "424242" : l[rng.Next(l.Count)].ToString();
    }
}
