using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>Four players (host + 3 clients) over the fake hospital with the newer action kinds (room settings, edit locks, item maintenance,
/// staff jobs, patient orders, send home, applicants): concurrent conflicting actions, an edit lock contended by three clients, a client
/// leaving while holding a lock, a late join during a level change, a resync of one client while the others act, and a randomized mix.
///
///   COOP_FOUR_SEEDS=N   seeds of the randomized mix (default 12)
///   COOP_FOUR_ONLY=S    one seed, verbose</summary>
static class CoopFourTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[four] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try
        {
            Join(); Conflicts(); LockContention(); LeaverFreesLock(); LateJoinDuringLevelChange(); ResyncOne(); LevelChangeClearsLocks(); ResyncWhileAway(); TwoJoinsOnePause();
            DropDuringLevelChange(); JoinWhileOtherResyncs(); HostTakeoverTwoJoins();
            int only, n;
            if (int.TryParse(Environment.GetEnvironmentVariable("COOP_FOUR_ONLY"), out only)) Fuzz(only, true);
            else
            {
                if (!int.TryParse(Environment.GetEnvironmentVariable("COOP_FOUR_SEEDS"), out n) || n <= 0) n = 12;
                int from = TestSeeds.From("COOP_FOUR_FROM");
                for (int s = from; s < from + n; s++) Fuzz(s, false);
            }
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "FOUR PASSED" : "FOUR: " + failed + " FAILED");
        return failed;
    }

    // ---- helpers

    sealed class Ledger
    {
        public readonly Dictionary<PlayerAction, int> Ends = new Dictionary<PlayerAction, int>();
        public readonly Dictionary<PlayerAction, string> Why = new Dictionary<PlayerAction, string>();
        public readonly HashSet<PlayerAction> Sent = new HashSet<PlayerAction>();
        public int Twice, Accepted, Refused;
        public void Hook(CoopSession s) { s.ActionAccepted += a => End(a, null); s.ActionRefused += (a, why) => End(a, why ?? "?"); }
        void End(PlayerAction a, string why)
        {
            if (!Sent.Contains(a)) return;
            int n; Ends.TryGetValue(a, out n); Ends[a] = n + 1; if (n > 0) Twice++;
            if (why == null) Accepted++; else { Refused++; Why[a] = why; }
        }
        public int Open { get { return Sent.Count(a => !Ends.ContainsKey(a)); } }
        public bool Ok(PlayerAction a) { return Ends.ContainsKey(a) && !Why.ContainsKey(a); }
    }

    static readonly Dictionary<SimWorld.Member, Ledger> Ledgers = new Dictionary<SimWorld.Member, Ledger>();

    static SimWorld.Member Add(SimWorld w, string name, string key, Action<FakeHospital> g = null)
    {
        var m = w.AddClient(name, key, g);
        var l = new Ledger(); l.Hook(m.Session); Ledgers[m] = l;
        return m;
    }

    static SimWorld Four(string profile, int seed, bool patients = false)
    {
        var w = new SimWorld(profile, seed);
        w.Host.Game.SpawnPatients = patients; w.Host.Game.SpawnApplicants = false;
        w.Host.Game.Money = 500000;
        foreach (string n in new[] { "B", "C", "D" }) Add(w, n, "k" + n);
        bool ok = w.RunUntil(() => w.Clients.All(c => w.Active(c)) && w.Host.Session.ActivePlayers.Count == 3, 60);
        if (!ok) Check(false, "four players did not all join (" + string.Join(",", w.Clients.Select(c => c.Name + ":" + c.Session.State).ToArray()) + ")");
        w.Run(1);
        return w;
    }

    static PlayerAction Act(SimWorld.Member m, ActionKind k, params string[] kv)
    {
        var a = new PlayerAction { Kind = k };
        for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
        Ledger l;
        if (m.Session.Role == Role.Client && Ledgers.TryGetValue(m, out l)) l.Sent.Add(a);
        m.Game.Local(a);
        return a;
    }

    static SimWorld.Member[] Players(SimWorld w) { return new[] { w.Host }.Concat(w.Clients).ToArray(); }
    static string Settle(SimWorld w) { w.Run(1); return w.Settled(4); }
    static int Open() { return Ledgers.Values.Sum(l => l.Open); }
    static void ResetLedgers() { Ledgers.Clear(); }

    // ---- 1. everyone joins, each does something different, all converge

    static void Join()
    {
        ResetLedgers();
        var w = Four("good-wifi", 71);
        var idx = w.Clients.Select(x => x.Session.LocalIndex).OrderBy(x => x).ToArray();
        Check(idx.SequenceEqual(new[] { 1, 2, 3 }), "three clients get the indexes 1, 2, 3 (" + string.Join(",", idx.Select(i => i.ToString()).ToArray()) + ")");
        var fifth = w.AddClient("E");
        w.RunUntil(() => fifth.RejectedWith != null || w.Active(fifth), 20);
        Check(fifth.RejectedWith != null && fifth.RejectedWith.Contains("full"), "a fifth player is refused: " + fifth.RejectedWith);
        var b = w.Clients[0]; var c = w.Clients[1]; var d = w.Clients[2];
        Act(w.Host, ActionKind.BuildRoom, "kind", "gp");
        Act(b, ActionKind.BuildRoom, "kind", "xray"); Act(c, ActionKind.HireStaff, "kind", "nurse"); Act(d, ActionKind.SetPrice, "illness", "flu", "price", "40");
        w.Run(3);
        Act(b, ActionKind.PlaceItem, "room", w.Host.Game.Rooms.Keys.First().ToString(), "kind", "desk");
        Act(c, ActionKind.RoomSetting, "room", w.Host.Game.Rooms.Keys.First().ToString(), "setting", "high", "value", "1");
        Act(d, ActionKind.OpenCloseRoom, "room", w.Host.Game.Rooms.Keys.Last().ToString(), "open", "0");
        w.Run(3);
        string diff = Settle(w);
        Check(diff == "" && w.Host.Game.Rooms.Count == 2 && w.Host.Game.Staff.Count == 1 && w.Host.Game.Items.Count == 1 && w.Host.Game.Settings.Count == 1 && w.Host.Game.ClosedRooms.Count == 1,
            "different actions from four players all land and converge (" + diff + ")");
        Check(Open() == 0 && Ledgers.Values.All(l => l.Twice == 0 && l.Refused == 0), "every request ended once, none refused");
    }

    // ---- 2. conflicting actions in the same tick

    static void Conflicts()
    {
        foreach (string profile in new[] { "none", "good-wifi", "bad-link" })
        {
            ResetLedgers();
            var w = Four(profile, 72, true);
            var g = w.Host.Game;
            for (int i = 0; i < 3; i++) Act(w.Host, ActionKind.BuildRoom, "kind", "r" + i);
            w.Run(3);
            int r1 = g.Rooms.Keys.First(), r2 = g.Rooms.Keys.Skip(1).First(), r3 = g.Rooms.Keys.Last();
            Act(w.Host, ActionKind.PlaceItem, "room", r1.ToString(), "kind", "desk");
            Act(w.Host, ActionKind.HireStaff, "kind", "doc"); Act(w.Host, ActionKind.HireStaff, "kind", "doc");
            w.Run(3);
            int item = g.Items.Keys.First(), staff = g.Staff.Keys.First();
            g.SpawnApplicants = true; w.Run(6); g.SpawnApplicants = false;
            if (g.Applicants.Count == 0) { g.Applicants[g.NextId] = "s1"; g.Session.Decide("applicant", "pool", -1, System.Text.Encoding.UTF8.GetBytes(g.NextId + "|s1")); g.NextId++; }
            g.Frozen = true; w.Run(3);
            int applicant = g.Applicants.Keys.First();
            int patient = g.Patients.Keys.Count > 0 ? g.Patients.Keys.First() : -1;
            if (patient < 0) { Check(false, "no patient to fight over"); continue; }
            w.Host.Game.Money = 500000; w.Run(2);
            var all = Players(w);
            // every player, same tick, same targets
            var delRoom = all.Select(m => Act(m, ActionKind.DeleteRoom, "id", r1.ToString())).ToArray();
            var sell = all.Select(m => Act(m, ActionKind.SellItem, "id", item.ToString())).ToArray();
            var fire = all.Select(m => Act(m, ActionKind.FireStaff, "id", staff.ToString())).ToArray();
            var hire = all.Select(m => Act(m, ActionKind.HireStaff, "kind", "x", "applicant", applicant.ToString())).ToArray();
            var build = all.Select(m => Act(m, ActionKind.BuildRoom, "kind", "z", "at", "9,9")).ToArray();
            var order = all.Select(m => Act(m, ActionKind.PatientOrder, "patient", patient.ToString())).ToArray();
            var upg = all.Select(m => Act(m, ActionKind.ItemMaintenance, "item", item.ToString(), "op", "upgrade")).ToArray();
            w.Run(8);
            Func<PlayerAction[], int> won = arr => arr.Count(a => a.Player == 0 ? true : Ledgers.Values.Any(l => l.Ok(a)));
            // the host's own requests are applied at once (no ledger): count a host win by its effect
            Check(g.Rooms.Count == 3 - 1 + 1 && !g.Rooms.ContainsKey(r1) && g.Rooms.Values.Count(v => v.EndsWith("@9,9")) == 1, profile + ": one delete and one build at a taken tile win (" + string.Join(",", g.Rooms.Select(kv => kv.Key + kv.Value).ToArray()) + ")");
            Check(!g.Items.ContainsKey(item), profile + ": the item is gone once (room delete took it, the sells refused)");
            Check(!g.Staff.ContainsKey(staff) && g.Staff.Count == 1 + 1 /* the other doc + one applicant hire */, profile + ": one fire, one applicant hire (" + g.Staff.Count + " staff)");
            Check(!g.Applicants.ContainsKey(applicant) && g.Ordered.Contains(patient), profile + ": the applicant went to one hire and the patient got one order");
            int hostWins = 0;
            var clientWins = new[] { delRoom, sell, fire, hire, build, order, upg }.Select(arr => arr.Skip(1).Count(a => Ledgers.Values.Any(l => l.Ok(a)))).ToArray();
            Check(clientWins.All(x => x <= 1), profile + ": no conflict has two client winners (" + string.Join(",", clientWins.Select(x => x.ToString()).ToArray()) + ")");
            Check(g.Loans == 0 && Open() == 0 && Ledgers.Values.All(l => l.Twice == 0), profile + ": every client request ended once (open " + Open() + ")");
            string diff = w.Settled(4);
            bool clean = w.Clients.All(c => c.Session.ReplayFailures == 0 && c.Game.ReplayRefused == 0 && c.Game.Orphans == 0) && g.Orphans == 0;
            Check(diff == "" && clean, profile + ": four copies converge, no replay failure or orphan (" + diff + "; " + string.Join(",", w.Clients.Select(c => c.Session.ReplayFailures + "/" + c.Game.ReplayRefused + "/" + c.Game.Orphans).ToArray()) + ")");
        }
    }

    // ---- 3. an edit lock contended by three clients (and the host)

    static void LockContention()
    {
        ResetLedgers();
        var w = Four("good-wifi", 73);
        var g = w.Host.Game;
        Act(w.Host, ActionKind.BuildRoom, "kind", "gp"); Act(w.Host, ActionKind.BuildRoom, "kind", "xray");
        w.Run(3);
        int r1 = g.Rooms.Keys.First(), r2 = g.Rooms.Keys.Last();
        var b = w.Clients[0]; var c = w.Clients[1]; var d = w.Clients[2];
        var lb = Act(b, ActionKind.EditLock, "room", r1.ToString(), "on", "1");
        var lc = Act(c, ActionKind.EditLock, "room", r1.ToString(), "on", "1");
        var ld = Act(d, ActionKind.EditLock, "room", r1.ToString(), "on", "1");
        w.Run(3);
        var winners = new[] { b, c, d }.Where(m => g.Locks.HolderOf(r1) == m.Session.LocalIndex).ToList();
        Check(winners.Count == 1, "three clients ask for one room in the same tick: exactly one holds it (holder " + g.Locks.HolderOf(r1) + ")");
        var loser = new[] { b, c, d }.First(m => m != winners[0]); var loser2 = new[] { b, c, d }.First(m => m != winners[0] && m != loser);
        var acts = new Dictionary<SimWorld.Member, PlayerAction> { { b, lb }, { c, lc }, { d, ld } };
        Check(Ledgers[winners[0]].Ok(acts[winners[0]]) && !Ledgers[loser].Ok(acts[loser]) && !Ledgers[loser2].Ok(acts[loser2]), "the other two are refused");
        string why = Ledgers[loser].Why[acts[loser]];
        Check(why.Contains("is editing this room"), "the refusal names the holder: " + why);
        // the room is out of bounds for everyone but the holder
        var hostTry = Act(w.Host, ActionKind.RoomSetting, "room", r1.ToString(), "setting", "high", "value", "1");
        var ltry = Act(loser, ActionKind.RoomSetting, "room", r1.ToString(), "setting", "high", "value", "1");
        var del = Act(loser2, ActionKind.DeleteRoom, "id", r1.ToString());
        var own = Act(winners[0], ActionKind.RoomSetting, "room", r1.ToString(), "setting", "extra", "value", "2");
        var other = Act(loser, ActionKind.RoomSetting, "room", r2.ToString(), "setting", "high", "value", "1");
        w.Run(3);
        Check(!g.Settings.ContainsKey(r1 + ".high"), "the host's and a client's setting on the locked room are refused");
        Check(g.Rooms.ContainsKey(r1) && !Ledgers[loser2].Ok(del), "a delete of the locked room is refused");
        Check(Ledgers[winners[0]].Ok(own) && g.Settings[r1 + ".extra"] == "2" && Ledgers[loser].Ok(other) && g.Settings.ContainsKey(r2 + ".high"), "the holder can act on it, and everyone on other rooms");
        // one room per player: the holder taking the second room frees the first
        var move = Act(winners[0], ActionKind.EditLock, "room", r2.ToString(), "on", "1");
        w.Run(2);
        Check(g.Locks.HolderOf(r2) == winners[0].Session.LocalIndex && g.Locks.HolderOf(r1) == -1, "taking a second room frees the first");
        var take = Act(loser, ActionKind.EditLock, "room", r1.ToString(), "on", "1");
        w.Run(2);
        Check(g.Locks.HolderOf(r1) == loser.Session.LocalIndex, "a freed room goes to the next asker");
        // accept the edit: only the holder; releases
        var bad = Act(loser2, ActionKind.EditRoom, "room", r1.ToString(), "rev", "9");
        var good = Act(loser, ActionKind.EditRoom, "room", r1.ToString(), "rev", "2");
        w.Run(3);
        Check(!Ledgers[loser2].Ok(bad) && Ledgers[loser].Ok(good) && g.Rooms[r1].EndsWith("+2") && g.Locks.HolderOf(r1) == -1, "only the holder's edit is accepted and it releases the lock");
        // the host takes a room, clients are refused on it
        var hl = Act(w.Host, ActionKind.EditLock, "room", r1.ToString(), "on", "1");
        var cl = Act(c, ActionKind.EditLock, "room", r1.ToString(), "on", "1");
        w.Run(3);
        Check(g.Locks.HolderOf(r1) == 0 && !Ledgers[c].Ok(cl) && Ledgers[c].Why[cl].Contains("the host is editing"), "the host holds a room against a client: " + (Ledgers[c].Why.ContainsKey(cl) ? Ledgers[c].Why[cl] : "?"));
        string diff = Settle(w);
        Check(diff == "" && Open() == 0 && Ledgers.Values.All(l => l.Twice == 0), "all converge, every request ended once (" + diff + ")");
    }

    // ---- 4. a client leaves while holding a lock

    static void LeaverFreesLock()
    {
        ResetLedgers();
        var w = Four("good-wifi", 74);
        var g = w.Host.Game;
        Act(w.Host, ActionKind.BuildRoom, "kind", "gp"); w.Run(3);
        int r = g.Rooms.Keys.First();
        var b = w.Clients[0]; var c = w.Clients[1]; var d = w.Clients[2];
        Act(c, ActionKind.EditLock, "room", r.ToString(), "on", "1"); w.Run(2);
        int cIdx = c.Session.LocalIndex;
        Check(g.Locks.HolderOf(r) == cIdx, "C holds the room");
        var before = Act(b, ActionKind.EditLock, "room", r.ToString(), "on", "1"); w.Run(2);
        Check(!Ledgers[b].Ok(before), "B is refused while C holds it");
        w.Hub.Drop(c.End);
        w.Run(2);
        Check(g.Locks.HolderOf(r) == -1 && g.Locks.Count == 0, "C's link dies: its lock is freed on the host");
        var after = Act(d, ActionKind.EditLock, "room", r.ToString(), "on", "1"); w.Run(2);
        Check(Ledgers[d].Ok(after) && g.Locks.HolderOf(r) == d.Session.LocalIndex, "D can take it now");
        // C comes back (same key): same index, no stale lock, can lock another room
        var c2 = Add(w, "C", "kC");
        w.RunUntil(() => w.Active(c2), 30);
        Check(w.Active(c2) && c2.Session.LocalIndex == cIdx, "C rejoins in its own slot");
        Act(w.Host, ActionKind.BuildRoom, "kind", "xray"); w.Run(2);
        int r2 = g.Rooms.Keys.Last();
        var lk = Act(c2, ActionKind.EditLock, "room", r2.ToString(), "on", "1"); w.Run(2);
        Check(Ledgers[c2].Ok(lk) && g.Locks.HolderOf(r2) == cIdx, "the rejoined C holds a room again");
        // the host-side drop of a holder that never said goodbye: the host kicks it by a corrupt link (second leaver while holding)
        w.Hub.Drop(d.End); w.Hub.Drop(c2.End); w.Run(2);
        Check(g.Locks.Count == 0, "two holders leave at once: both locks freed");
        string diff = Settle(w);
        Check(diff == "", "the rest converge (" + diff + ")");
    }

    // ---- 5. late join and a loading client during a level change ("lc away")

    static void LateJoinDuringLevelChange()
    {
        ResetLedgers();
        var w = new SimWorld("good-wifi", 75);
        w.Host.Game.Money = 500000; w.Host.Game.SpawnPatients = false;
        var b = Add(w, "B", "kB"); var c = Add(w, "C", "kC", g => g.DeferLoads = true);
        w.RunUntil(() => w.Active(b) && c.Game.PendingLoad != null, 30);
        Act(w.Host, ActionKind.BuildRoom, "kind", "gp"); w.Run(2);
        var ev = new List<string>(); b.Session.HostLifecycle += (k, t) => ev.Add(k);
        // C is mid-load; the host leaves its level; D arrives while the host is away
        w.Host.Game.InLevelFlag = false; w.Host.Session.HostLevelChanging("loading");
        w.Run(0.5);
        var d = Add(w, "D", "kD");
        w.Run(3);
        Check(d.RejectedWith != null || d.Session.State == ClientState.Closed || !w.Active(d), "D asks to join while the host is away: not let in (" + d.RejectedWith + ")");
        Check(b.Session.HostAway, "B is told the host is away");
        var req = Act(b, ActionKind.BuildRoom, "kind", "late"); w.Run(1);
        Check(!Ledgers[b].Ok(req) && Ledgers[b].Why.ContainsKey(req), "B's request while away is refused (" + (Ledgers[b].Why.ContainsKey(req) ? Ledgers[b].Why[req] : "?") + ")");
        // the new level
        var hg = w.Host.Game;
        hg.Rooms.Clear(); hg.Items.Clear(); hg.Staff.Clear(); hg.Patients.Clear(); hg.Settings.Clear(); hg.Locks.Clear();
        hg.Rooms[hg.NextId++] = "lvl2"; hg.Rooms[hg.NextId++] = "lvl2b"; hg.Level = "hospital-2"; hg.InLevelFlag = true;
        w.Host.Session.HostLevelReady(false);
        w.Run(1);
        c.Game.CompleteLoad();   // the old save finishes: the new level follows
        var d2 = Add(w, "D", "kD");
        bool ok = w.RunUntil(() => { if (c.Game.PendingLoad != null) c.Game.CompleteLoad(); if (d2.Game.PendingLoad != null) d2.Game.CompleteLoad(); return w.Active(b) && w.Active(c) && w.Active(d2) && w.Host.Session.ActivePlayers.Count == 3; }, 60);
        Check(ok, "after the host is back everyone, the loading one and the late one included, is active (" + string.Join(",", w.Clients.Select(x => x.Name + ":" + x.Session.State).ToArray()) + ")");
        Check(new[] { b, c, d2 }.All(m => m.Game.Level == "hospital-2" && m.Game.Rooms.Count == 2), "all three hold the new level");
        // all of them act in the new level
        Act(b, ActionKind.RoomSetting, "room", hg.Rooms.Keys.First().ToString(), "setting", "high", "value", "1");
        Act(c, ActionKind.BuildRoom, "kind", "new"); Act(d2, ActionKind.HireStaff, "kind", "nurse");
        w.Run(4);
        string diff = Settle(w);
        Check(diff == "" && hg.Rooms.Count == 3 && hg.Staff.Count == 1 && hg.Settings.Count == 1, "they all act in the new level and converge (" + diff + ")");
        // and a same-level away (a menu over the level) with four players
        var e = Add(w, "E", "kE");   // the fourth client: host + 3 = full
        w.RunUntil(() => e.RejectedWith != null || w.Active(e), 10);
        Check(e.RejectedWith != null, "a fourth client is refused: the table is full");
    }

    // ---- 6. a resync of one client while the others act

    static void ResyncOne()
    {
        ResetLedgers();
        var w = Four("good-wifi", 76, true);
        var g = w.Host.Game;
        g.SpawnApplicants = true;
        for (int i = 0; i < 3; i++) Act(w.Host, ActionKind.BuildRoom, "kind", "r" + i);
        w.Run(4);
        var rng = new Random(76);
        var c = w.Clients[1];
        int loadsB = w.Clients[0].Game.Loads, loadsD = w.Clients[2].Game.Loads;
        for (int step = 0; step < 60; step++)
        {
            if (step == 10) Check(w.Host.Session.Resync(c.Session.LocalIndex), "the host resyncs C while the rest keep playing");
            foreach (var m in Players(w).Where(m => w.Active(m) || m == w.Host))
            {
                if (rng.Next(3) != 0) continue;
                var room = g.Rooms.Count == 0 ? "1" : g.Rooms.Keys.ElementAt(rng.Next(g.Rooms.Count)).ToString();
                switch (rng.Next(4))
                {
                    case 0: Act(m, ActionKind.RoomSetting, "room", room, "setting", "s" + rng.Next(3), "value", rng.Next(5).ToString()); break;
                    case 1: Act(m, ActionKind.PlaceItem, "room", room, "kind", "i" + rng.Next(3)); break;
                    case 2: if (g.Applicants.Count > 0) Act(m, ActionKind.HireStaff, "kind", "n", "applicant", g.Applicants.Keys.ElementAt(rng.Next(g.Applicants.Count)).ToString()); break;
                    default: Act(m, ActionKind.SetPrice, "illness", "ill" + rng.Next(3), "price", rng.Next(100).ToString()); break;
                }
            }
            w.Run(0.3);
        }
        g.SpawnApplicants = false;
        w.Run(3);
        string diff = Settle(w);
        Check(diff == "" && w.Active(c), "after a resync of one client in the middle of play all four converge (" + diff + ")");
        Check(c.Game.Loads >= 2 && w.Clients[0].Game.Loads == loadsB && w.Clients[2].Game.Loads == loadsD, "only C reloaded (loads " + c.Game.Loads + "/" + w.Clients[0].Game.Loads + "/" + w.Clients[2].Game.Loads + ")");
        Check(w.Clients.All(x => x.Session.ReplayFailures == 0) && Ledgers.Values.All(l => l.Twice == 0), "no replay failure, no request answered twice");
        Check(Open() == 0 || w.RunUntil(() => Open() == 0, 15), "every request of C that was in flight when it reloaded ended exactly once");
    }

    // ---- 7. a new level clears the lock table and the players keep editing

    static void LevelChangeClearsLocks()
    {
        ResetLedgers();
        var w = Four("none", 77);
        var g = w.Host.Game;
        Act(w.Host, ActionKind.BuildRoom, "kind", "gp"); w.Run(2);
        int r = g.Rooms.Keys.First();
        Act(w.Clients[0], ActionKind.EditLock, "room", r.ToString(), "on", "1"); w.Run(1);
        Check(g.Locks.Count == 1, "B holds a lock");
        g.InLevelFlag = false; w.Host.Session.HostLevelChanging("loading");
        w.Run(1);
        g.Rooms.Clear(); g.Items.Clear(); g.Settings.Clear(); g.Locks.Clear(); g.Rooms[g.NextId++] = "n"; g.Level = "hospital-3"; g.InLevelFlag = true;
        w.Host.Session.HostLevelReady(false);
        bool ok = w.RunUntil(() => w.Clients.All(c => w.Active(c)) && w.Host.Session.ActivePlayers.Count == 3 && w.Clients.All(c => c.Game.Level == "hospital-3"), 60);
        Check(ok, "all three clients follow the host to the new level");
        int nr = g.Rooms.Keys.First();
        var l1 = Act(w.Clients[1], ActionKind.EditLock, "room", nr.ToString(), "on", "1"); w.Run(2);
        Check(Ledgers[w.Clients[1]].Ok(l1), "locks work in the new level");
        Check(Settle(w) == "", "converged");
    }

    /// <summary>Found by the fuzz (seeds 92, 110): a resync forced while the host's level was away saved nothing valid and stamped the client
    /// with the current level generation, so after the new level came up that client counted as up to date and stayed on the old level.</summary>
    static void ResyncWhileAway()
    {
        ResetLedgers();
        var w = Four("none", 78);
        var g = w.Host.Game; var d = w.Clients[2]; w.Run(7);   // past MinResyncSeconds
        g.InLevelFlag = false; w.Host.Session.HostLevelChanging("loading"); w.Run(0.5);
        Check(!w.Host.Session.Resync(d.Session.LocalIndex), "a resync while the host's level is away is refused");
        g.Rooms.Clear(); g.Rooms[g.NextId++] = "fresh"; g.Level = "hospital-9"; g.InLevelFlag = true;
        w.Host.Session.HostLevelReady(false);
        bool ok = w.RunUntil(() => w.Clients.All(c => w.Active(c) && c.Game.Level == "hospital-9"), 60);
        Check(ok && Settle(w) == "", "every client, the one whose resync was refused included, is on the new level");
    }

    /// <summary>Sweep 9: the join pause with two (and three) joiners loading at once. The game stays paused until the last one is in, a
    /// joiner whose link dies mid-load does not end the pause for the one still loading, and the game runs again once nobody loads.</summary>
    static void TwoJoinsOnePause()
    {
        ResetLedgers();
        var w = new SimWorld("good-wifi", 79);
        var g = w.Host.Game; g.SpawnPatients = false; g.SpawnApplicants = false;
        var b = Add(w, "B", "kB", x => x.DeferLoads = true);
        var c = Add(w, "C", "kC", x => x.DeferLoads = true);
        var d = Add(w, "D", "kD", x => x.DeferLoads = true);
        w.RunUntil(() => b.Game.PendingLoad != null && c.Game.PendingLoad != null && d.Game.PendingLoad != null, 30);
        Check(g.Paused, "three joins loading at once pause the game");
        b.Game.CompleteLoad();
        w.RunUntil(() => w.Active(b), 30); w.Run(1);
        Check(g.Paused, "the first joiner in does not resume while two still load (" + string.Join(",", g.PauseLog.ToArray()) + ")");
        w.Hub.Drop(c.End); w.Run(2);
        Check(g.Paused, "a joiner whose link dies mid-load does not resume while another still loads");
        d.Game.CompleteLoad();
        w.RunUntil(() => w.Active(d), 30); w.Run(1);
        Check(!g.Paused && !b.Game.Paused && !d.Game.Paused, "the last joiner in resumes the game everywhere (" + string.Join(",", g.PauseLog.ToArray()) + ")");
        Check(g.PauseLog.Count(x => x == "resume") == 1, "resumed exactly once (" + string.Join(",", g.PauseLog.ToArray()) + ")");
        var c2 = Add(w, "C", "kC");
        w.RunUntil(() => w.Active(c2), 30); w.Run(1);
        Check(!g.Paused && Settle(w) == "", "the dropped player rejoins; running and converged");
    }

    // ---- Sweep 66: multi-peer cases around level changes, resyncs and the join pause

    /// <summary>S66: one of three clients drops while it loads the host's new level. The other two get in, the level-change pause ends
    /// once (it does not wait for the dropped one past its grace), and the dropped player rejoins straight into the new level.</summary>
    static void DropDuringLevelChange()
    {
        ResetLedgers();
        var w = Four("none", 80);
        var g = w.Host.Game; var b = w.Clients[0]; var c = w.Clients[1]; var d = w.Clients[2];
        foreach (var m in w.Clients) m.Game.DeferLoads = true;
        g.InLevelFlag = false; w.Host.Session.HostLevelChanging("loading"); w.Run(1);
        g.Rooms.Clear(); g.Items.Clear(); g.Settings.Clear(); g.Rooms[g.NextId++] = "lvl4"; g.Level = "hospital-4"; g.InLevelFlag = true;
        int resumes = g.PauseLog.Count(x => x == "resume");
        w.Host.Session.HostLevelReady(false);
        w.RunUntil(() => w.Clients.All(m => m.Game.PendingLoad != null), 30);
        Check(g.Paused && w.Clients.All(m => m.Game.PendingLoad != null), "level change: all three load the new level, the host is paused");
        w.Hub.Drop(c.End); w.Run(1);
        b.Game.CompleteLoad(); w.RunUntil(() => w.Active(b), 30); w.Run(1);
        Check(g.Paused, "level change: still paused while D loads (" + string.Join(",", g.PauseLog.ToArray()) + ")");
        d.Game.CompleteLoad(); w.RunUntil(() => w.Active(d), 30);
        bool resumed = w.RunUntil(() => !g.Paused, 30);
        Check(resumed && g.PauseLog.Count(x => x == "resume") == resumes + 1, "level change: the game resumes once when the two left are in (the dropped one holds it only for its grace) (" + string.Join(",", g.PauseLog.ToArray()) + ")");
        Check(w.Host.Session.ActivePlayers.Count == 2 && b.Game.Level == "hospital-4" && d.Game.Level == "hospital-4", "level change: B and D hold the new level");
        var c2 = Add(w, "C", "kC");
        bool ok = w.RunUntil(() => w.Active(c2), 30);
        Check(ok && c2.Game.Level == "hospital-4" && c2.Session.LocalIndex == c.Session.LocalIndex, "level change: the dropped player rejoins in its slot, on the new level");
        Check(w.RunUntil(() => !g.Paused, 30) && Settle(w) == "", "level change: running and converged after the rejoin");
    }

    /// <summary>S66: a new player joins while another client's resync load is still running. Both loads pause the game once, the
    /// resynced client and the joiner get their own saves, nobody else reloads, and the game resumes only when both are in.</summary>
    static void JoinWhileOtherResyncs()
    {
        ResetLedgers();
        var w = new SimWorld("good-wifi", 81);
        var g = w.Host.Game; g.SpawnPatients = false; g.SpawnApplicants = false; g.Money = 500000;
        var b = Add(w, "B", "kB"); var c = Add(w, "C", "kC");
        w.RunUntil(() => w.Active(b) && w.Active(c), 60); w.Run(7);   // past MinResyncSeconds
        Act(w.Host, ActionKind.BuildRoom, "kind", "gp"); w.Run(2);
        b.Game.DeferLoads = true;
        int loadsC = c.Game.Loads;
        Check(w.Host.Session.Resync(b.Session.LocalIndex), "resync+join: the host resyncs B");
        w.RunUntil(() => b.Game.PendingLoad != null, 30);
        var d = Add(w, "D", "kD", x => x.DeferLoads = true);
        w.RunUntil(() => d.Game.PendingLoad != null, 30);
        Check(d.Game.PendingLoad != null && b.Game.PendingLoad != null, "resync+join: D's join load starts while B's resync load runs");
        Act(c, ActionKind.BuildRoom, "kind", "ward"); w.Run(2);
        d.Game.CompleteLoad(); w.RunUntil(() => w.Active(d), 30); w.Run(1);
        b.Game.CompleteLoad(); w.RunUntil(() => w.Active(b), 30); w.Run(1);
        bool ok = w.RunUntil(() => w.Active(b) && w.Active(d) && w.Host.Session.ActivePlayers.Count == 3, 30);
        Check(ok && c.Game.Loads == loadsC, "resync+join: B and D are in; C never reloaded (loads " + c.Game.Loads + "/" + loadsC + ")");
        Check(w.RunUntil(() => !g.Paused, 30), "resync+join: the game runs again (" + string.Join(",", g.PauseLog.ToArray()) + ")");
        string diff = Settle(w);
        Check(diff == "" && w.Clients.All(m => m.Session.ReplayFailures == 0) && Open() == 0, "resync+join: C's build during both loads reached everybody, all converge (" + diff + ")");
    }

    /// <summary>S66 (S63-1 with two joiners): the host resumes by hand during B's join (the pause is the host's now); C then joins while B
    /// still loads and pauses again; C's arrival does not resume while B loads; B's arrival resumes.</summary>
    static void HostTakeoverTwoJoins()
    {
        ResetLedgers();
        var w = new SimWorld("good-wifi", 82);
        var g = w.Host.Game; g.SpawnPatients = false; g.SpawnApplicants = false;
        var b = Add(w, "B", "kB", x => x.DeferLoads = true);
        w.RunUntil(() => b.Game.PendingLoad != null, 30); w.Run(0.5);
        g.Paused = false; w.Run(0.5);   // the host's own pause key
        Check(!w.Host.Session.JoinPaused && w.Host.Session.JoinPauseTakeovers == 1, "takeover+join: the host's resume took B's join pause over");
        var c = Add(w, "C", "kC", x => x.DeferLoads = true);
        w.RunUntil(() => c.Game.PendingLoad != null, 30); w.Run(0.5);
        Check(g.Paused && w.Host.Session.JoinPaused, "takeover+join: C's join pauses again while B still loads");
        c.Game.CompleteLoad(); w.RunUntil(() => w.Active(c), 30); w.Run(1);
        Check(g.Paused, "takeover+join: C in, B still loading: still paused (" + string.Join(",", g.PauseLog.ToArray()) + ")");
        b.Game.CompleteLoad(); w.RunUntil(() => w.Active(b), 30); w.Run(1);
        Check(!g.Paused && !w.Host.Session.JoinPaused && w.Host.Session.JoinPauseTakeovers == 1, "takeover+join: B in, the game runs (" + string.Join(",", g.PauseLog.ToArray()) + ")");
        Check(Settle(w) == "", "takeover+join: converged");
    }

    // ---- 8. randomized four-player play with the new kinds

    static readonly ActionKind[] Kinds = { ActionKind.BuildRoom, ActionKind.PlaceItem, ActionKind.SellItem, ActionKind.HireStaff, ActionKind.FireStaff, ActionKind.DeleteRoom,
        ActionKind.EditLock, ActionKind.EditLock, ActionKind.EditRoom, ActionKind.RoomSetting, ActionKind.OpenCloseRoom, ActionKind.ItemMaintenance, ActionKind.StaffJobs,
        ActionKind.RenameCharacter, ActionKind.PatientOrder, ActionKind.PatientSendHome, ActionKind.SetPrice, ActionKind.TakeLoan, ActionKind.SetSpeed };

    static string Pick(IEnumerable<int> keys, Random rng)
    {
        var l = keys.ToList();
        return l.Count == 0 || rng.Next(12) == 0 ? "424242" : l[rng.Next(l.Count)].ToString();
    }

    static void Fuzz(int seed, bool verbose)
    {
        ResetLedgers();
        var rng = new Random(seed * 7919 + 3);
        string profile = new[] { "none", "good-wifi", "bad-link" }[seed % 3];
        var w = new SimWorld(profile, seed + 9000, 16 * 1024);
        var g = w.Host.Game; g.Money = 400000; g.SpawnApplicants = true;
        bool authority = seed % 2 == 0;
        Action<FakeHospital> cfg = x => { x.LocalSim = authority; x.Authority = authority; };
        foreach (string n in new[] { "B", "C", "D" }) Add(w, n, "k" + n, cfg);
        bool chaos = seed % 4 == 1;
        var down = new Dictionary<string, double>();
        double awayUntil = -1; bool newLevel = false; int levelNo = 1, drops = 0, lockDrops = 0, resyncs = 0, levels = 0, sent = 0;
        var bad = new List<string>();
        double chaosFrom = 12;
        while (w.Hub.Now < 70)
        {
            w.Step();
            if (chaos && Math.Abs(w.Hub.Now - chaosFrom) < w.Dt / 2) w.Chaos(0.04, 0.06);
            // invariant: only players that are still connected hold locks
            if (w.Hub.Now > 5 && ((int)(w.Hub.Now * 20)) % 10 == 0)
            {
                var gone = g.Locks.Rooms.Where(r => { int h = g.Locks.HolderOf(r); return h != 0 && !LiveClient(w, h); }).ToList();
                if (gone.Count > 0 && bad.Count < 3) bad.Add("t=" + w.Hub.Now.ToString("0.0") + " rooms " + string.Join(",", gone.Select(x => x + " by " + g.Locks.HolderOf(x) + " [" + string.Join(" ", w.Clients.Select(cc => cc.Name + cc.Session.LocalIndex + cc.Session.State).ToArray()) + "]").ToArray()) + " locked by a player who is not active");
                var dup = g.Locks.Rooms.Select(r => g.Locks.HolderOf(r)).GroupBy(h => h).Any(grp => grp.Count() > 1);
                if (dup && bad.Count < 3) bad.Add("t=" + w.Hub.Now.ToString("0.0") + " a player holds two rooms");
            }
            foreach (var c in w.Clients) if (c.Game.PendingLoad != null) c.Game.CompleteLoad();
            if (rng.NextDouble() < 0.002) w.SetNet(rng.NextDouble() * 0.25, rng.NextDouble() * 0.08, rng.NextDouble() * 0.1, 0);
            // a client drops, preferably one holding a lock
            if (rng.NextDouble() < 0.004)
            {
                var holders = w.Clients.Where(x => w.Active(x) && g.Locks.RoomOf(x.Session.LocalIndex) != 0).ToList();
                var pool = holders.Count > 0 && rng.Next(2) == 0 ? holders : w.Clients.Where(x => w.Active(x)).ToList();
                var c = pool.OrderBy(x => rng.Next()).FirstOrDefault();
                if (c != null) { if (g.Locks.RoomOf(c.Session.LocalIndex) != 0) lockDrops++; w.Hub.Drop(c.End); drops++; down["k" + c.Name] = w.Hub.Now; }
            }
            foreach (var c in w.Clients.Where(x => x.Session.State == ClientState.Closed).ToList())
                if (!down.ContainsKey("k" + c.Name) && !w.Clients.Any(x => x.Name == c.Name && x.Session.State != ClientState.Closed)) down["k" + c.Name] = w.Hub.Now;
            foreach (var k in down.Keys.ToList())
                if (w.Hub.Now - down[k] > 1 + rng.Next(4))
                {
                    down.Remove(k);
                    var nc = Add(w, k.Substring(1), k, cfg);
                    if (chaos && w.Hub.Now > chaosFrom) { nc.End.DupProb = 0.04; nc.End.ReorderProb = 0.06; }
                }
            // a forced resync of one client
            if (rng.NextDouble() < 0.004)
            {
                var c = w.Clients.Where(x => w.Active(x)).OrderBy(x => rng.Next()).FirstOrDefault();
                if (c != null && w.Host.Session.Resync(c.Session.LocalIndex)) resyncs++;
            }
            // the host leaves its level for a while (same level or a new one)
            if (awayUntil < 0 && rng.NextDouble() < 0.0025)
            {
                newLevel = rng.Next(2) == 0;
                g.InLevelFlag = false; w.Host.Session.HostLevelChanging(newLevel ? "loading" : "menu");
                awayUntil = w.Hub.Now + 0.5 + rng.NextDouble() * 3;
            }
            if (awayUntil >= 0 && w.Hub.Now > awayUntil)
            {
                if (newLevel)
                {
                    g.Rooms.Clear(); g.Items.Clear(); g.Staff.Clear(); g.Patients.Clear(); g.Settings.Clear(); g.ClosedRooms.Clear(); g.ItemLevels.Clear(); g.Names.Clear(); g.JobsOff.Clear(); g.Ordered.Clear(); g.Applicants.Clear(); g.Locks.Clear();
                    for (int i = 0; i < 3; i++) g.Rooms[g.NextId++] = "lvl" + levelNo;
                    g.Level = "hospital-" + (++levelNo); levels++;
                }
                g.InLevelFlag = true; w.Host.Session.HostLevelReady(!newLevel); awayUntil = -1;
            }
            // everyone goes for the same lock or object in the same tick
            if (awayUntil < 0 && rng.NextDouble() < 0.015)
            {
                var who = Players(w).Where(m => m == w.Host || w.Active(m)).ToList();
                bool lockFight = rng.Next(2) == 0;
                string target = Pick(g.Rooms.Keys, rng);
                foreach (var m in who) { if (lockFight) Act(m, ActionKind.EditLock, "room", target, "on", "1"); else Act(m, ActionKind.DeleteRoom, "id", target); sent++; }
            }
            if (rng.NextDouble() < 0.5 && awayUntil < 0)
            {
                var who = Players(w)[rng.Next(4)];
                if (who != w.Host && !w.Active(who)) continue;
                var k = Kinds[rng.Next(Kinds.Length)];
                string room = Pick(g.Rooms.Keys, rng);
                PlayerAction a = null;
                switch (k)
                {
                    case ActionKind.BuildRoom: a = Act(who, k, "kind", "r" + rng.Next(4), "at", rng.Next(4) + "," + rng.Next(4)); break;
                    case ActionKind.PlaceItem: a = Act(who, k, "room", room, "kind", "i" + rng.Next(3)); break;
                    case ActionKind.SellItem: a = Act(who, k, "id", Pick(g.Items.Keys, rng)); break;
                    case ActionKind.HireStaff: a = rng.Next(2) == 0 && g.Applicants.Count > 0 ? Act(who, k, "kind", "s1", "applicant", Pick(g.Applicants.Keys, rng)) : Act(who, k, "kind", "s" + rng.Next(3)); break;
                    case ActionKind.FireStaff: a = Act(who, k, "id", Pick(g.Staff.Keys, rng)); break;
                    case ActionKind.DeleteRoom: a = Act(who, k, "id", room); break;
                    case ActionKind.EditLock: a = Act(who, k, "room", room, "on", rng.Next(3) == 0 ? "0" : "1"); break;
                    case ActionKind.EditRoom: a = Act(who, k, "room", room, "rev", rng.Next(9).ToString()); break;
                    case ActionKind.RoomSetting: a = Act(who, k, "room", room, "setting", "s" + rng.Next(3), "value", rng.Next(4).ToString()); break;
                    case ActionKind.OpenCloseRoom: a = Act(who, k, "room", room, "open", rng.Next(2).ToString()); break;
                    case ActionKind.ItemMaintenance: a = Act(who, k, "item", Pick(g.Items.Keys, rng), "op", rng.Next(2) == 0 ? "repair" : "upgrade"); break;
                    case ActionKind.StaffJobs: a = Act(who, k, "staff", Pick(g.Staff.Keys, rng)); break;
                    case ActionKind.RenameCharacter: a = Act(who, k, "kind", "staff", "id", Pick(g.Staff.Keys, rng), "name", "n" + rng.Next(50)); break;
                    case ActionKind.PatientOrder: a = Act(who, k, "patient", Pick(g.Patients.Keys, rng)); break;
                    case ActionKind.PatientSendHome: a = Act(who, k, "patient", Pick(g.Patients.Keys, rng)); break;
                    case ActionKind.SetPrice: a = Act(who, k, "illness", "ill" + rng.Next(4), "price", rng.Next(0, 10200).ToString()); break;
                    case ActionKind.TakeLoan: a = Act(who, k); break;
                    case ActionKind.SetSpeed: a = Act(who, k, "speed", rng.Next(0, 4).ToString()); break;
                }
                sent++;
            }
        }
        // quiescence
        if (awayUntil >= 0) { g.InLevelFlag = true; w.Host.Session.HostLevelReady(!newLevel); }
        w.Chaos(0, 0);
        foreach (var c in w.Clients) { c.End.DupProb = 0; c.End.ReorderProb = 0; }
        foreach (var k in down.Keys.ToList()) Add(w, k.Substring(1), k, cfg);
        foreach (string n in new[] { "B", "C", "D" })
            if (!w.Clients.Any(c => c.Name == n && c.Session.State != ClientState.Closed)) Add(w, n, "k" + n, cfg);
        w.SetNet(0.05, 0.01, 0, 0);
        w.Host.Session.RequestPause(false);
        var live = w.Clients.GroupBy(c => c.Name).Select(x => x.Last()).ToList();
        g.SpawnPatients = false; g.SpawnApplicants = false; g.Frozen = true;
        w.Run(1);
        for (int round = 0; round < 4; round++)
        {
            w.RunUntil(() => { foreach (var c in w.Clients) if (c.Game.PendingLoad != null) c.Game.CompleteLoad(); return w.Host.Session.LoadingCount == 0 && live.All(c => w.Active(c)) && w.Differences() == ""; }, 30);
            // a join the host refused while it was away (the session closes half a second later): that player tries again
            var again = live.Where(c => c.Session.State == ClientState.Closed).Select(c => c.Name).ToList();
            if (again.Count == 0) break;
            foreach (string n in again) Add(w, n, "k" + n, cfg);
            live = w.Clients.GroupBy(c => c.Name).Select(x => x.Last()).ToList();
        }
        w.Run(12);
        string diff = w.Differences();
        int active = live.Count(c => w.Active(c));
        bool leakedLock = g.Locks.Rooms.Any(r => { int h = g.Locks.HolderOf(r); return h != 0 && !live.Any(c => c.Session.LocalIndex == h && w.Active(c)); });
        string tag = "seed " + seed + " " + profile + (chaos ? "+chaos" : "") + (authority ? "+authority" : "") + ": " + sent + " requests, " + drops + " drops (" + lockDrops + " holding a lock), " + resyncs + " resyncs, " + levels + " new levels";
        Check(diff == "" && active == 3, tag + ": four players converge (" + diff + (active != 3 ? " active " + active + "/3: " + string.Join(",", live.Select(c => c.Name + " " + c.Session.State + " " + c.ClosedWith).ToArray()) : "") + ")");
        Check(!leakedLock && bad.Count == 0, "seed " + seed + ": lock table sane, nothing held by a player who left (" + string.Join("; ", bad.ToArray()) + ")");
        var ends = new List<string>();
        foreach (var kv in Ledgers) if (kv.Value.Twice > 0 || kv.Value.Open > 0) ends.Add(kv.Key.Name + ": " + kv.Value.Open + " open, " + kv.Value.Twice + " twice");
        Check(ends.Count == 0, "seed " + seed + ": every request ended exactly once (" + string.Join("; ", ends.ToArray()) + ")");
        bool clean = live.All(c => c.Session.ReplayFailures == 0 && c.Game.ReplayRefused == 0 && c.Game.Orphans == 0) && g.Orphans == 0;
        Check(clean, "seed " + seed + ": no replay failure, no orphan decision (" + string.Join(",", live.Select(c => c.Name + " " + c.Session.ReplayFailures + "/" + c.Game.ReplayRefused + "/" + c.Game.Orphans).ToArray()) + ")");
        if (diff != "" || active != 3 || !clean || ends.Count > 0 || leakedLock || bad.Count > 0)
        {
            Console.WriteLine("     rerun: COOP_FOUR_ONLY=" + seed + " mono bin/test.exe CoopFour");
            foreach (var c in live) foreach (var l in c.Log.Where(x => x.Contains("failed") || x.Contains("threw") || x.Contains("gap")).Take(6)) Console.WriteLine("     " + c.Name + ": " + l);
            foreach (var l in w.Host.Log.Where(x => x.Contains("desync") || x.Contains("threw")).Take(6)) Console.WriteLine("     host: " + l);
            if (verbose) { Console.WriteLine("     --- host log"); foreach (var l in w.Host.Log) Console.WriteLine("       " + l); foreach (var c in w.Clients.Where(x => x.Name == "D")) { Console.WriteLine("     --- D log " + c.Session.LocalIndex); foreach (var l in c.Log) Console.WriteLine("       " + l); } }
        }
    }

    /// <summary>A client session with that player index whose link is still up (a reloading one counts: its edit ends when its game reloads).</summary>
    static bool LiveClient(SimWorld w, int index) { return w.Clients.Any(c => c.Session.LocalIndex == index && c.Session.State != ClientState.Closed && c.End.ConnectionCount > 0); }
}
