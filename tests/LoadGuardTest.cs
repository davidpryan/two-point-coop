using System;
using TwoPointCoop.Core.Coop;

/// <summary>Loads on a client (R2, restart level), online challenges in a session, and the client's year-end review hold (R6).
/// Game-free rules of src/Core/Coop/LoadGuard.cs; the game side is ClientLoadGuard.cs and AwardsHold.cs.</summary>
static class LoadGuardTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[loadguard] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try { Blocks(); MapLaunch(); MapClose(); Online(); RestartIsLevelChange(); Awards(); Saves(); Background(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "LOADGUARD PASSED" : "LOADGUARD: " + failed + " FAILED");
        return failed;
    }

    static void Blocks()
    {
        Check(!LoadGuard.Blocks(false, false, 0), "solo or host: loads pass");
        Check(LoadGuard.Blocks(true, false, 0), "client in a session: a load the player started is refused");
        Check(LoadGuard.Blocks(false, true, 0), "a join in progress (role not live yet): refused too");
        Check(!LoadGuard.Blocks(true, true, 1), "the join flow's own load passes");
        Check(!LoadGuard.Blocks(true, false, 2), "nested own scope passes");
        Check(LoadGuard.BlocksAfterSession(false, true, 0), "session ended, host's hospital still loaded: restart refused");
        Check(!LoadGuard.BlocksAfterSession(false, false, 0), "own hospital (or main menu): restart passes");
        Check(!LoadGuard.BlocksAfterSession(true, true, 0), "in a session (client or host): the session guards decide, not this one");
        Check(!LoadGuard.BlocksAfterSession(false, true, 1), "the mod's own load passes");
        Check(LoadGuard.BlocksSandboxApply(true, true), "client (saves blocked) applying settings to the host's loaded sandbox: refused");
        Check(!LoadGuard.BlocksSandboxApply(true, false), "client editing another, not loaded, sandbox: passes (its own data)");
        Check(!LoadGuard.BlocksSandboxApply(false, true), "host or solo applying to its own loaded sandbox: passes (the host's change resyncs clients)");
        Check(LoadGuard.BlocksWorkshopItem(true, true), "a workshop item placed or moved in a session: refused (no other copy can build it)");
        Check(!LoadGuard.BlocksWorkshopItem(false, true), "a workshop item in solo play: passes");
        Check(!LoadGuard.BlocksWorkshopItem(true, false), "a normal item in a session: passes");
    }

    static void MapLaunch()
    {
        Check(LoadGuard.MapLaunchAllowed(true, false, false), "back into the loaded (host's) hospital: allowed");
        Check(!LoadGuard.MapLaunchAllowed(false, false, false), "another hospital: refused");
        Check(!LoadGuard.MapLaunchAllowed(true, true, false), "restart of the loaded hospital: refused");
        Check(!LoadGuard.MapLaunchAllowed(true, false, true), "new sandbox game: refused");
    }

    static void MapClose()
    {
        // hasLevel, bankrupt, hasNext, nextIsLoaded, ignoreSave, forceLevelLoad
        Check(!LoadGuard.MapCloseLoads(true, false, false, false, false, false), "plain close back to the level: no load");
        Check(!LoadGuard.MapCloseLoads(true, false, true, true, false, false), "close with the loaded level as next: no load");
        Check(LoadGuard.MapCloseLoads(true, false, true, false, false, false), "close into another level: load");
        Check(LoadGuard.MapCloseLoads(true, false, true, true, true, false), "same level, ignoreSave (restart): load");
        Check(LoadGuard.MapCloseLoads(true, false, true, true, false, true), "same level, forced: load");
        Check(LoadGuard.MapCloseLoads(true, true, false, false, false, false), "bankrupt level, plain close: reload");
        Check(LoadGuard.MapCloseLoads(false, false, true, false, false, false), "no level, a next one: load");
        Check(!LoadGuard.MapCloseLoads(false, false, false, false, false, false), "no level, nothing next: no load");
    }

    static void Online()
    {
        Check(LoadGuard.OnlineChallengeRefusal(true, false, true) == LoadGuard.NoOnlineChallenge, "client start: refused");
        Check(LoadGuard.OnlineChallengeRefusal(true, false, false) == LoadGuard.NoOnlineChallenge, "client abandon: refused");
        Check(LoadGuard.OnlineChallengeRefusal(false, true, true) == LoadGuard.NoOnlineChallenge, "host start while hosting: refused");
        Check(LoadGuard.OnlineChallengeRefusal(false, true, false) == null, "host abandon while hosting: allowed");
        Check(LoadGuard.OnlineChallengeRefusal(false, false, true) == null, "solo: allowed");
    }

    /// <summary>The host's "Restart level" is App.LoadLevel of the same config: the level object is replaced while IsLoading is set, so the
    /// host's LevelWatch sees left + a new level, and every client resyncs (docs/LIFECYCLE.md section 1).</summary>
    static void RestartIsLevelChange()
    {
        var w = new LevelWatch();
        w.Start(1, false, false);
        Check(w.Observe(1, false, false) == LevelWatch.Change.None, "restart: playing, nothing");
        Check(w.Observe(1, true, false) == LevelWatch.Change.Left && w.LeftBecause == "loading", "restart: LoadLevelCoroutine sets IsLoading -> left (loading)");
        Check(w.Observe(0, true, false) == LevelWatch.Change.None, "restart: old level unloaded, still loading");
        var ch = w.Observe(2, false, false);
        Check(ch == LevelWatch.Change.Entered && !w.Same, "restart: the fresh level object is a new level (full resync), not 'back'");
        var w2 = new LevelWatch();
        w2.Start(1, false, false);
        var ch2 = w2.Observe(2, false, false);
        Check(ch2 == (LevelWatch.Change.Left | LevelWatch.Change.Entered) && !w2.Same, "restart seen only after it finished: left and entered, a new level");
    }

    static void Awards()
    {
        Check(AwardsWait.ShouldHold(true, 2, 1), "client, year 2, host results still of year 1: hold");
        Check(!AwardsWait.ShouldHold(true, 2, 2), "host results of this year already here: no hold");
        Check(!AwardsWait.ShouldHold(false, 2, -1), "not a live client: no hold");
        Check(!AwardsWait.ShouldHold(true, 0, -1), "year 0 (no review): no hold");

        var a = new AwardsWait { WaitSeconds = 10, CapSeconds = 60 };
        Check(a.Tick(1, 2, -1, false) == AwardsWait.Outcome.Drop && !a.Holding, "nothing held: drop");
        a.Hold(2);
        Check(a.Holding && a.Year == 2, "held for year 2");
        Check(a.Tick(5, 2, 1, false) == AwardsWait.Outcome.Wait, "5 s, nothing yet: wait");
        Check(a.Tick(1, 2, 2, false) == AwardsWait.Outcome.ShowHost && !a.Holding, "host results arrive: show with the host's results");

        a.Hold(3);
        Check(a.Tick(6, 3, 2, false) == AwardsWait.Outcome.Wait, "6 s: wait");
        Check(a.Tick(30, 3, 2, true) == AwardsWait.Outcome.Wait, "host frozen 30 s: the wait does not count down");
        Check(a.Tick(4, 3, 2, false) == AwardsWait.Outcome.ShowLocal && !a.Holding, "10 s of a running host: timeout, local results");

        a.Hold(4);
        Check(a.Tick(59, 4, 3, true) == AwardsWait.Outcome.Wait, "host away 59 s: wait");
        Check(a.Tick(2, 4, 3, true) == AwardsWait.Outcome.ShowLocal, "hard cap reached even with the host away: local results");

        a.Hold(5);
        Check(a.Tick(1, -1, 4, false) == AwardsWait.Outcome.Drop && !a.Holding, "level gone: drop");
        a.Hold(5);
        Check(a.Tick(1, 6, 4, false) == AwardsWait.Outcome.Drop, "year moved on: drop");
    }

    // S47-2: a player's save skipped in a session gets a toast; the game's own saves do not.
    static void Saves()
    {
        Check(LoadGuard.SaveRefusal(false, false, true, false) == null, "solo or host: saves pass, no toast");
        Check(LoadGuard.SaveRefusal(true, true, true, false) == LoadGuard.NoClientSaves, "client presses quicksave: told saves are off");
        Check(LoadGuard.SaveRefusal(true, false, true, false) == LoadGuard.HostHospitalLoaded, "after the session with the host's hospital loaded: main menu first");
        Check(LoadGuard.SaveRefusal(true, true, false, false) == null, "autosave or save on quit: no toast");
        Check(LoadGuard.SaveRefusal(true, true, true, true) == null, "the quicksave at the end of a level load: no toast");
    }

    // S47-1: run in background for the session, the player's value back after it.
    static void Background()
    {
        var b = new BackgroundRun();
        Check(b.Want(false, false) == null, "no session: leave the setting");
        Check(b.Want(true, false) == true, "session starts with it off: turn it on");
        Check(b.Want(true, true) == null, "session goes on: nothing more");
        Check(b.Want(false, true) == false, "session ends: back off");
        Check(b.Want(false, false) == null, "after: nothing");
        Check(b.Want(true, true) == null && b.Want(false, true) == null, "already on (test bot): never touched");
        var c = new BackgroundRun();
        c.Want(true, false); c.Want(true, false);
        Check(c.Want(false, true) == false, "switched off mid-session: on again, and the value from before the session comes back");
        // S48-2: one note when the hold starts and one when it ends, even when nothing had to change
        var d = new BackgroundRun();
        Check(d.Want(false, true) == null && d.Note == null, "no session: no note");
        Check(d.Want(true, true) == null && d.Note == "run in background: on (was on)", "already on at session start: noted");
        Check(d.Want(true, true) == null && d.Note == null, "session goes on: no note");
        Check(d.Want(false, true) == null && d.Note != null && d.Note.Contains("on again"), "session ends: noted");
        var e = new BackgroundRun();
        e.Want(true, false);
        Check(e.Note == "run in background: on (was off)", "off at session start: noted");
        Check(e.Want(false, true) == false && e.Note.Contains("off again"), "restore to off: noted");
    }
}
