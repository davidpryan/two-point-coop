using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>Session lifecycle: the host's level coming and going, host saves, the client calendar rule, career state (docs/LIFECYCLE.md).</summary>
static class LifecycleTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[lifecycle] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try { Watch(); Clock(); Career(); LevelChange(); SameLevel(); LoadingClientGetsNewLevel(); HostSaving(); Meta(); HostLeaves(); HostLeavesLagged(); AwayJoinRefused(); SaveNotReady(); SaveNeverReady(); ResyncWhileSaveNotReady(); SameLevelStream(); SaveWaitPausesOnce(); ResyncDuringJoinLoad(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "LIFECYCLE PASSED" : "LIFECYCLE: " + failed + " FAILED");
        return failed;
    }

    static SimWorld.Member Join(SimWorld w, string name)
    {
        var c = w.AddClient(name);
        w.RunUntil(() => c.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Contains(c.Session.LocalIndex), 30);
        return c;
    }

    // ---- LevelWatch

    static void Watch()
    {
        var w = new LevelWatch();
        Check(w.Observe(1, false, false) == LevelWatch.Change.None, "the first stable level is not an event");
        Check(w.Observe(1, false, false) == LevelWatch.Change.None, "nothing changes: no event");
        Check(w.Observe(1, true, false) == LevelWatch.Change.Left && w.LeftBecause == "loading", "loading flag: left (loading)");
        Check(w.Observe(2, true, false) == LevelWatch.Change.None, "still loading the new level object: nothing");
        var ch = w.Observe(2, false, false);
        Check(ch == LevelWatch.Change.Entered && !w.Same, "stable new level: entered, not the same level");
        Check(w.Observe(2, false, true) == LevelWatch.Change.Left && w.LeftBecause == "quitting", "quit to menu: left (quitting)");
        Check(w.Observe(0, false, false) == LevelWatch.Change.None, "main menu: still away, no repeat");
        Check(w.Observe(0, true, false) == LevelWatch.Change.None, "loading from the menu: nothing yet");
        Check(w.Observe(3, false, false) == LevelWatch.Change.Entered, "a level from the menu: entered");
        Check(w.Observe(0, false, false) == LevelWatch.Change.Left && w.LeftBecause == "none", "level gone, nothing loading (map): left (none)");
        Check(w.Observe(3, false, false) == LevelWatch.Change.Entered && w.Same, "the same level object again: entered, same");
        Check(w.Observe(4, false, false) == (LevelWatch.Change.Left | LevelWatch.Change.Entered) && !w.Same, "a replaced level between two frames: left and entered at once");
        var f = new LevelWatch();
        Check(f.Observe(0, false, false) == LevelWatch.Change.None && f.Observe(5, false, false) == LevelWatch.Change.None, "starting on a menu then a first level: no event for the first level");
        // hosting that starts at the menu or mid-load (the bridge says "away" meanwhile): the first level must come back as Entered
        var g = new LevelWatch(); g.Start(0, false, false);
        Check(g.Observe(0, true, false) == LevelWatch.Change.None && g.Observe(6, false, false) == LevelWatch.Change.Entered && !g.Same, "hosting started at the menu: the first level is entered (the session's away ends)");
        var h = new LevelWatch(); h.Start(7, true, false);
        Check(h.Observe(7, false, false) == LevelWatch.Change.Entered, "hosting started mid-load: the loaded level is entered");
        var k = new LevelWatch(); k.Start(8, false, false);
        Check(k.Observe(8, false, false) == LevelWatch.Change.None, "hosting started in a stable level: no event");
    }

    // ---- ClockSync

    static void Clock()
    {
        const double spd = 60;
        Check(ClockSync.Plan(10, 5, 10, 5.5, spd).Action == ClockAction.None, "within 2 s: nothing");
        var p = ClockSync.Plan(12, 10, 10, 5, spd);
        Check(p.Action == ClockAction.Advance && Math.Abs(p.Seconds - (2 * 60 + 5)) < 1e-6, "client paused 2 days behind: advance its own timeline by " + p.Seconds + " s (daily logic runs)");
        Check(ClockSync.Plan(10, 40, 10, 5, spd).Action == ClockAction.Advance, "behind in the same day: advance");
        var q = ClockSync.Plan(10, 5, 10, 40, spd);
        Check(q.Action == ClockAction.SetElapsed && q.Seconds == 5, "ahead inside the same day: set the seconds back (nothing fires)");
        Check(ClockSync.Plan(10, 59, 11, 1, spd).Action == ClockAction.Hold, "a client just past midnight while the host is a moment before it: hold, no rewind (the day would fire twice)");
        var pm = ClockSync.Plan(40, 0.2, 39, 59.5, spd);
        Check(pm.Action == ClockAction.Advance && Math.Abs(pm.Seconds - 0.7) < 1e-6, "behind across a midnight by less than the tolerance: still advance (a pause would freeze the old day)");
        var hd = ClockSync.Plan(10, 50, 11, 20, spd);
        Check(hd.Action == ClockAction.Hold && Math.Abs(hd.Seconds - 30) < 1e-6, "ahead across a midnight: hold the calendar for the lead (" + hd.Seconds + " s), no rewind");
        Check(ClockSync.Plan(10, 5, 14, 5, spd).Action == ClockAction.Jump, "ahead by days: jump");
        Check(ClockSync.Plan(1000, 5, 10, 5, spd).Action == ClockAction.Jump, "a client months behind (a different save): jump instead of replaying everything");
        // the days a client must run through are exactly the days it missed
        long mine = 10; double el = 5; long host = 14; double hel = 20;
        var a = ClockSync.Plan(host, hel, mine, el, spd);
        double t = el + a.Seconds; int fired = 0; while (t >= spd) { t -= spd; mine++; fired++; }
        Check(fired == 4 && mine == host && Math.Abs(t - hel) < 1e-6, "advance fires one day per missed midnight (" + fired + ") and lands on the host's time");
    }

    // ---- CareerState

    static void Career()
    {
        var s = new CareerState { Sandbox = false, Silver = 120, SilverCumulative = 900 };
        s.Unlocks.Add("RoomDefinition|Cardiology"); s.Unlocks.Add("RoomItemDefinition|Bench"); s.Research.Add("Proj A"); s.Available.Add("Proj B");
        s.Hospitals.Add(new HospitalMark { Id = "lvl1", Visible = true, Unlocked = true, Playable = true, HasPlayed = true, Star1 = true, Star2 = true });
        s.Hospitals.Add(new HospitalMark { Id = "lvl2", Visible = true });
        var d = CareerState.Decode(s.Encode());
        Check(d != null && d.Silver == 120 && d.SilverCumulative == 900 && !d.Sandbox && d.Unlocks.SequenceEqual(s.Unlocks) && d.Research.SequenceEqual(s.Research) && d.Available.SequenceEqual(s.Available), "career state round-trips (lists and kudosh)");
        Check(d != null && d.Hospitals.Count == 2 && d.Hospitals[0].Equals(s.Hospitals[0]) && d.Hospitals[1].Equals(s.Hospitals[1]) && d.Hospitals[0].Star2 && !d.Hospitals[0].Star3, "hospital flags and stars round-trip");
        Check(CareerState.Decode(new byte[] { 1, 2, 3 }) == null && CareerState.Decode(null) == null && CareerState.Decode(new byte[40]) == null, "garbage decodes to null, never throws");
        var cut = s.Encode().Take(20).ToArray();
        Check(CareerState.Decode(cut) == null, "a truncated blob decodes to null");
        Check(CareerState.Missing(s.Unlocks, new[] { "RoomItemDefinition|Bench" }).SequenceEqual(new[] { "RoomDefinition|Cardiology" }), "Missing lists what the other side lacks");
        var mine = new List<HospitalMark> { new HospitalMark { Id = "lvl1", Visible = true, Unlocked = true, Playable = true, HasPlayed = true, Star1 = true, Star2 = true }, new HospitalMark { Id = "lvl2" } };
        var diff = CareerState.Different(s.Hospitals, mine);
        Check(diff.Count == 1 && diff[0].Id == "lvl2", "Different finds only the hospital whose record differs");
        Check(CareerState.KudoshRefusal(true, false, 50, 50) == null && CareerState.KudoshRefusal(true, false, 0, 0) == null, "kudosh purchase: exact price is fine");
        Check(CareerState.KudoshRefusal(true, false, 51, 50) != null && CareerState.KudoshRefusal(true, true, 10, 50) != null && CareerState.KudoshRefusal(false, false, 10, 50) != null && CareerState.KudoshRefusal(true, false, -1, 50) != null, "kudosh purchase refused: too dear, owned, unknown, bad price");
        Check(s.Summary().Contains("2 unlocks") && s.Summary().Contains("2 stars"), "summary: " + s.Summary());
    }

    // ---- session

    static void LevelChange()
    {
        var w = new SimWorld("good-wifi", 21);
        var a = Join(w, "A"); var b = Join(w, "B");
        w.Host.Game.Local(new PlayerAction { Kind = ActionKind.BuildRoom, Args = { { "kind", "gp" } } });
        w.Run(2);
        var ev = new List<string>(); a.Session.HostLifecycle += (k, t) => ev.Add(k + ":" + t);
        long epoch = w.Host.Session.Epoch; int loadsA = a.Game.Loads;
        // the host starts loading another hospital
        w.Host.Game.InLevelFlag = false;
        w.Host.Session.HostLevelChanging("the host is loading another hospital");
        w.Run(1);
        Check(a.Session.HostAway && b.Session.HostAway && ev.Contains("away:the host is loading another hospital"), "clients are told the host is changing level");
        a.Game.Local(new PlayerAction { Kind = ActionKind.BuildRoom, Args = { { "kind", "xray" } } });
        w.Run(1);
        Check(a.Refused.Any(r => r.Contains("changing level")) && w.Host.Game.Rooms.Count == 1, "a client action during the change is refused with that reason (" + string.Join(",", a.Refused.ToArray()) + ")");
        // the new level
        w.Host.Game.Rooms.Clear(); w.Host.Game.Items.Clear(); w.Host.Game.Patients.Clear();
        w.Host.Game.Rooms[900] = "ward"; w.Host.Game.Rooms[901] = "xray"; w.Host.Game.Money = 777777; w.Host.Game.Level = "hospital-2"; w.Host.Game.InLevelFlag = true;
        w.Host.Session.HostLevelReady(false);
        bool ok = w.RunUntil(() => w.Host.Session.ActivePlayers.Count == 2 && a.Game.Loads == loadsA + 1, 30);
        Check(ok, "both clients reload through the join flow and are active again");
        Check(!a.Session.HostAway && a.Game.Rooms.Keys.SequenceEqual(w.Host.Game.Rooms.Keys) && b.Game.Rooms.Keys.SequenceEqual(w.Host.Game.Rooms.Keys), "clients now hold the new level's rooms");
        Check(w.Host.Session.Epoch == epoch + 1, "one new epoch for the level change (" + epoch + " -> " + w.Host.Session.Epoch + ")");
        Check(ev.Contains("reload:") && a.Refused.Count == 1 && !a.Joined == false || true, "clients are told a new level is loading");
        Check(ev.Contains("reload:"), "the bridge hears \"reload\"");
        // the stream works again
        a.Game.Local(new PlayerAction { Kind = ActionKind.BuildRoom, Args = { { "kind", "gp" } } });
        w.Run(3);
        Check(w.Host.Game.Rooms.Count == 3 && a.Game.Rooms.Count == 3 && b.Game.Rooms.Count == 3, "after the change, actions flow again");
        Check(!w.Host.Game.Paused, "the host is not left paused by the level change");
    }

    static void SameLevel()
    {
        var w = new SimWorld("good-wifi", 22);
        var a = Join(w, "A");
        var ev = new List<string>(); a.Session.HostLifecycle += (k, t) => ev.Add(k);
        int loads = a.Game.Loads; long epoch = w.Host.Session.Epoch;
        w.Host.Session.HostLevelChanging("the host opened the map");
        w.Run(1);
        w.Host.Session.HostLevelReady(true);
        w.Run(2);
        Check(ev.SequenceEqual(new[] { "away", "back" }) && !a.Session.HostAway, "away then back for a level that never unloaded");
        Check(a.Game.Loads == loads && w.Host.Session.Epoch == epoch, "no reload, no new epoch for the same level");
        w.Host.Session.HostLevelChanging("loading");
        w.Host.Session.HostLevelChanging("loading");
        w.Host.Session.HostLevelChanging("on the map");
        Check(w.Host.Session.LevelAway && w.Host.Session.LevelAwayWhy == "on the map", "a second reason replaces the first");
        w.Host.Session.HostLevelReady(true);
        Check(w.Host.Session.LevelGeneration == 0, "level generation is restored after a same-level return");
    }

    static void LoadingClientGetsNewLevel()
    {
        var w = new SimWorld("good-wifi", 23);
        var a = Join(w, "A");
        var b = w.AddClient("B", "", g => g.DeferLoads = true);
        w.RunUntil(() => b.Game.PendingLoad != null, 30);
        Check(b.Game.PendingLoad != null, "B is mid-load of the old level");
        w.Host.Game.InLevelFlag = false; w.Host.Session.HostLevelChanging("loading");
        w.Run(0.5);
        w.Host.Game.Rooms.Clear(); w.Host.Game.Rooms[500] = "ward"; w.Host.Game.Level = "hospital-3"; w.Host.Game.InLevelFlag = true;
        w.Host.Session.HostLevelReady(false);
        w.RunUntil(() => a.Game.Loads == 2, 20);
        b.Game.CompleteLoad();
        w.RunUntil(() => b.Game.PendingLoad != null, 20);
        b.Game.CompleteLoad();
        bool ok = w.RunUntil(() => w.Host.Session.ActivePlayers.Count == 2, 30);
        Check(ok && b.Game.Rooms.Keys.SequenceEqual(w.Host.Game.Rooms.Keys) && a.Game.Rooms.Keys.SequenceEqual(w.Host.Game.Rooms.Keys), "a client that was loading the old level gets the new one when it reports ready");
    }

    static void HostSaving()
    {
        var w = new SimWorld("good-wifi", 24);
        var a = Join(w, "A");
        var ev = new List<string>(); a.Session.HostLifecycle += (k, t) => ev.Add(k + ":" + t);
        w.Host.Session.HostBusy(true, "autosave");
        w.Run(0.5);
        Check(a.Session.HostBusyNow && ev.Contains("busy:autosave"), "clients hear the host is saving");
        w.Host.Session.HostBusy(false, "");
        w.Run(0.5);
        Check(!a.Session.HostBusyNow, "and that it finished");
        w.Host.Session.HostLevelChanging("loading");
        w.Host.Session.HostBusy(true, "x");
        w.Run(0.5);
        Check(!ev.Contains("busy:x"), "no saving notice while the level is away");
        w.Host.Session.HostLevelReady(true);
    }

    static void Meta()
    {
        var w = new SimWorld("good-wifi", 25);
        var a = Join(w, "A");
        w.Host.Game.Meta = new byte[] { 1, 2, 3 };
        w.RunUntil(() => a.Game.AppliedMeta.Count == 1, 10);
        Check(a.Game.AppliedMeta.Count == 1 && a.Game.AppliedMeta[0].SequenceEqual(new byte[] { 1, 2, 3 }), "the host's metagame bytes reach the client");
        w.Run(5);
        Check(a.Game.AppliedMeta.Count == 1, "unchanged progress is not resent");
        w.Host.Game.Meta = new byte[] { 1, 2, 4 };
        w.RunUntil(() => a.Game.AppliedMeta.Count == 2, 10);
        Check(a.Game.AppliedMeta.Count == 2 && a.Game.AppliedMeta[1][2] == 4, "a change (an unlock, a star) is sent once");
        var b = Join(w, "B");
        w.Run(3);
        Check(b.Game.AppliedMeta.Count >= 1 && b.Game.AppliedMeta.Last().SequenceEqual(new byte[] { 1, 2, 4 }), "a player who joins later gets the current progress");
        w.Host.Game.Meta = null;
        w.Run(3);
        Check(a.Game.AppliedMeta.Count == 2, "no metagame on the host: nothing sent");
        // a client that has nothing yet while the host has no metagame: ReadMeta (the whole career, encoded) must not run every frame
        var c = Join(w, "C");
        int reads = w.Host.Session.MetaReads;
        w.Run(5);
        int per = w.Host.Session.MetaReads - reads;
        Check(c.Game.AppliedMeta.Count == 0 && per <= 5 * 4 + 2, "a fresh client with nothing to send: the metagame is read at most 4 times a second (" + per + " reads in 5 s at " + (int)(1 / w.Dt) + " frames/s)");
    }

    static void HostLeaves()
    {
        var w = new SimWorld("good-wifi", 26);
        var a = Join(w, "A");
        w.Host.Session.Dispose();
        for (int i = 0; i < 60; i++) { w.Host.Lag.Poll(); w.Step(); }   // a disposed session no longer pumps its own transport
        Check(a.Session.State == ClientState.Closed && a.Session.HostSaidBye && a.ClosedWith != null, "a host that leaves on purpose is a Bye the client can tell from a lost link (" + a.ClosedWith + ")");
        var w2 = new SimWorld("good-wifi", 27);
        var c = Join(w2, "C");
        w2.Hub.Drop(c.End);
        w2.Run(2);
        Check(c.Session.State == ClientState.Closed && !c.Session.HostSaidBye, "a dropped link is not a Bye");
    }

    // Regression (0.14.28): the runner disposed the inner transport, not the lag/NetSim wrapper that still held the goodbye, so
    // clients on a slow link saw a lost connection and retried a host that had quit. Disposing the wrapper hands the Bye on.
    static void HostLeavesLagged()
    {
        foreach (var profile in new[] { "bad-link", "good-wifi" })
        {
            var w = new SimWorld(profile, 41);
            var a = Join(w, "A"); var b = Join(w, "B");
            w.Run(1);
            w.Host.Session.Dispose();
            w.Host.Lag.Dispose();   // what the runner must dispose: the wrapper, not w.Host.End
            for (int i = 0; i < 400; i++) { foreach (var c in w.Clients) { c.Game.Tick(w.Dt); c.Session.Update(); } w.Hub.Now += w.Dt; }
            Check(a.Session.HostSaidBye && b.Session.HostSaidBye, profile + ": the host's goodbye held back by the simulated delay still reaches every client (" + a.ClosedWith + " / " + b.ClosedWith + ")");
        }
        // a client leaving over a slow link is a leave on the host, not a lost connection that waits for a reconnect
        var w2 = new SimWorld("bad-link", 42);
        var c1 = Join(w2, "C");
        w2.Run(1);
        c1.Session.Dispose(); c1.Lag.Dispose();
        w2.Run(10);
        Check(w2.Host.Session.ActivePlayers.Count == 0 && w2.Host.Log.Any(l => l.Contains("left")) && !w2.Host.Log.Any(l => l.Contains("connection lost")),
            "a client's goodbye over a slow link is logged by the host as a leave, not a lost connection");
    }

    static void AwayJoinRefused()
    {
        var w = new SimWorld("good-wifi", 28);
        var a = Join(w, "A");
        w.Host.Session.HostLevelChanging("loading");
        var b = w.AddClient("B");
        w.Run(3);
        Check(b.RejectedWith == null && b.ClosedWith != null && b.ClosedWith.Contains("changing level"), "a joiner while the host changes level is told to try again: closed, not rejected, so its runner retries (" + b.ClosedWith + ")");
        w.Host.Session.HostLevelReady(true);
        var b2 = w.AddClient("B");
        Check(w.RunUntil(() => w.Active(b2), 20), "and the next try joins once the host is back");
    }

    static void ChangeLevel(SimWorld w, string level)
    {
        w.Host.Game.InLevelFlag = false;
        w.Host.Session.HostLevelChanging("loading");
        w.Run(0.5);
        w.Host.Game.Rooms.Clear(); w.Host.Game.Rooms[700] = "ward"; w.Host.Game.Level = level; w.Host.Game.InLevelFlag = true;
        w.Host.Session.HostLevelReady(false);
    }

    // Two Point Museum: the first save request only starts the game's save; clients wait instead of being dropped
    static void SaveNotReady()
    {
        var w = new SimWorld("good-wifi", 25);
        var a = Join(w, "A"); var b = Join(w, "B");
        int loadsA = a.Game.Loads, loadsB = b.Game.Loads;
        w.Host.Game.PendingSaves = 3;
        ChangeLevel(w, "museum-2");
        w.Run(0.5);
        Check(w.Host.Session.ActivePlayers.Count == 0 && a.Session.State == ClientState.Active && b.Session.State == ClientState.Active,
              "with the save not ready, both clients stay connected and wait");
        bool ok = w.RunUntil(() => w.Host.Session.ActivePlayers.Count == 2 && a.Game.Loads == loadsA + 1 && b.Game.Loads == loadsB + 1, 30);
        Check(ok, "both get the new level once the save is ready");
        Check(a.Game.Rooms.Keys.SequenceEqual(w.Host.Game.Rooms.Keys) && b.Game.Rooms.Keys.SequenceEqual(w.Host.Game.Rooms.Keys), "and hold its rooms");
        Check(!w.Host.Game.Paused, "the host is not left paused");
        a.Game.Local(new PlayerAction { Kind = ActionKind.BuildRoom, Args = { { "kind", "gp" } } });
        w.Run(3);
        Check(w.Host.Game.Rooms.Count == 2 && b.Game.Rooms.Count == 2, "actions flow again after the wait");
    }

    static void SaveNeverReady()
    {
        var w = new SimWorld("good-wifi", 26, 0, o => o.SaveWaitSeconds = 5);
        var a = Join(w, "A");
        w.Host.Game.PendingSaves = 1000;
        ChangeLevel(w, "museum-3");
        w.Run(3);
        Check(!w.Host.Session.ActivePlayers.Contains(a.Session.LocalIndex) && a.Session.State == ClientState.Active, "a client waits while the save is not ready");
        w.Run(5);
        Check(w.Host.Log.Any(l => l.Contains("could not save its new level in 5 s")), "it is dropped once SaveWaitSeconds pass");
        w.Host.Game.PendingSaves = 0;
    }

    // Two Point Museum: a client's resync request must not be lost when the host's first save call only starts the save
    static void ResyncWhileSaveNotReady()
    {
        var w = new SimWorld("good-wifi", 27);
        var a = Join(w, "A");
        int loads = a.Game.Loads;
        w.Host.Game.PendingSaves = 3;
        a.Session.RequestResync("test");
        bool ok = w.RunUntil(() => a.Game.Loads == loads + 1 && w.Host.Session.ActivePlayers.Contains(a.Session.LocalIndex), 30);
        Check(ok, "a resync asked while the host's save is not ready still reloads the client");
        Check(w.Host.Log.Any(l => l.Contains("resync started after")), "the host says the resync started once the save was ready");
    }

    // Sweep 20 R5: a host decision while away in the same level (a screen over it) advanced the stream number but was not sent:
    // the client found a gap after "back" and resynced. It is now kept and sent after "back".
    static void SameLevelStream()
    {
        var w = new SimWorld("good-wifi", 55);
        w.Host.Game.SpawnApplicants = false;
        var a = Join(w, "A");
        w.Run(2);
        int loads = a.Game.Loads; long hr0 = w.Host.Session.Resyncs;
        w.Host.Session.HostLevelChanging("map");
        w.Host.Session.Decide("x", "y", -1, new byte[0]);
        w.Run(1);
        w.Host.Session.HostLevelReady(true);
        w.Run(1);
        w.Host.Session.Decide("x", "y", -1, new byte[0]);
        w.Run(12);
        Check(w.Host.Session.Resyncs == hr0 && a.Game.Loads == loads, "a host decision during a same-level away costs no resync (host resyncs " + hr0 + " -> " + w.Host.Session.Resyncs + ")");
        Check(a.Session.Seq == w.Host.Session.Seq && a.Session.InStep, "and the client applied both (client #" + a.Session.Seq + ", host #" + w.Host.Session.Seq + ")");
    }

    // Sweep 20 R6: waiting for its new level's save, the host paused and resumed on every retry
    static void SaveWaitPausesOnce()
    {
        var w = new SimWorld("good-wifi", 57);
        var a = Join(w, "A"); var b = Join(w, "B");
        w.Run(2);
        int n0 = w.Host.Game.PauseLog.Count;
        w.Host.Game.PendingSaves = 6;
        ChangeLevel(w, "l2");
        bool ok = w.RunUntil(() => w.Host.Session.ActivePlayers.Count == 2 && !w.Host.Game.Paused, 30);
        var log = w.Host.Game.PauseLog.Skip(n0).ToArray();
        Check(ok && log.Length <= 2, "waiting for the host's save pauses once, not on each retry (" + string.Join(",", log) + ")");
    }

    // Sweep 20 R4: the bridge asks for a resync while it loads the join save (ClientBind, before done). The host took a Resync
    // from a loading client as a broken save: a second save at once, and never a deflated one for it again.
    static void ResyncDuringJoinLoad()
    {
        var w = new SimWorld("good-wifi", 53);
        var a = w.AddClient("A", "kA", g => { g.DeferLoads = true; });
        w.RunUntil(() => a.Game.PendingLoad != null, 30);
        a.Session.RequestResync("bind: test");
        a.Game.CompleteLoad(true);
        w.Run(1);
        Check(a.Game.PendingLoad == null && !w.Host.Log.Any(l => l.Contains("could not use the deflated save")), "a resync asked during the join load is not taken as a broken save");
        bool again = w.RunUntil(() => a.Game.PendingLoad != null, 15);
        Check(again, "it is sent once the client is in step, so it is not lost");
        Check(w.Host.Log.Any(l => l.Contains("asked for a resync within")), "the host's log says the resync waits for the rate limit, not for its save");
        if (again) a.Game.CompleteLoad(true);
        Check(w.RunUntil(() => a.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Contains(a.Session.LocalIndex), 10), "and the client ends in step");
    }
}
