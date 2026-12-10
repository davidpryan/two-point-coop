using System;
using System.Collections.Generic;
using System.Linq;
using TpcCoop;

/// <summary>The client join machine over a pretend game with a virtual clock: every start place, every timeout, save
/// blocking, snapshot format.</summary>
static class JoinTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[join] " + what); if (!ok) failed++; }

    sealed class FakeGame : IJoinSteps
    {
        public GamePlace At = GamePlace.MainMenu;
        public bool HasCareer = true, SaveHangs, LoadHangs, ModeHangs;
        public readonly List<string> Calls = new List<string>();
        int _countdown = -1; GamePlace _then; bool _hostUp, _ownSaved;
        public string Scratch;

        void After(int frames, GamePlace then) { _countdown = frames; _then = then; At = GamePlace.Busy; }
        public void Frame()
        {
            if (_countdown > 0 && --_countdown == 0) { At = _then; if (_then == GamePlace.InLevel && Calls.Last().StartsWith("load")) _hostUp = true; }
        }
        public GamePlace Place { get { return At; } }
        public string WriteScratch(CampusSnapshot s) { Calls.Add("scratch " + s.File.Length); Scratch = "/tmp/coopsnap.sav"; return Scratch; }
        public void StartSaveOwn() { Calls.Add("save-own"); if (!SaveHangs) _ownSaved = true; }
        public bool OwnSaveDone { get { return _ownSaved; } }
        public void StartLeaveMode() { Calls.Add("leave-mode"); if (!ModeHangs) After(3, GamePlace.MainMenu); }
        public bool StartCareer() { Calls.Add("career"); if (!HasCareer) return false; After(3, GamePlace.WorldMap); return true; }
        public void StartLoadHostLevel(CampusSnapshot s, string path) { Calls.Add("load " + s.LevelId + " from " + path); _hostUp = false; if (!LoadHangs) After(5, GamePlace.InLevel); }
        public bool HostLevelUp { get { return _hostUp; } }
        public void StartQuitToMenu() { Calls.Add("quit-to-menu"); After(2, GamePlace.MainMenu); }
    }

    static byte[] Snap(string level = "freshleigh")
    {
        return new CampusSnapshot { GameVersion = "1.0", LevelId = level, LevelName = "Freshleigh Meadows", IdCounter = 42, File = new byte[] { 1, 2, 3, 4 } }.Build();
    }

    static double now;
    static bool? Run(FakeGame g, JoinMachine m, byte[] save, int frames = 400, double secondsPerFrame = 0.1)
    {
        bool? result = null;
        m.Begin(save, ok => result = ok);
        for (int i = 0; i < frames && result == null; i++) { g.Frame(); m.Pump(); now += secondsPerFrame; }
        return result;
    }

    static JoinMachine Make(FakeGame g) { return new JoinMachine(g, () => now, () => "1.0"); }

    public static int Run()
    {
        try { Format(); FromMenu(); FromOwnLevel(); FromWorldMapAndOtherMode(); Failures(); Saves(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "JOIN PASSED" : "JOIN: " + failed + " FAILED");
        return failed;
    }

    static void Format()
    {
        string why;
        var p = CampusSnapshot.Parse(Snap(), out why);
        Check(p != null && p.LevelId == "freshleigh" && p.IdCounter == 42 && p.File.SequenceEqual(new byte[] { 1, 2, 3, 4 }) && p.GameVersion == "1.0", "snapshot round trip");
        var b = Snap(); Array.Resize(ref b, b.Length - 2);
        Check(CampusSnapshot.Parse(b, out why) == null && why.Contains("cut short"), "a cut-short snapshot is refused: " + why);
        Check(CampusSnapshot.Parse(new byte[] { 9, 9, 9, 9, 9, 9, 9, 9, 9 }, out why) == null && why.Contains("wrong header"), "a foreign payload is refused: " + why);
        Check(CampusSnapshot.Parse(null, out why) == null, "no data is refused");
    }

    static void FromMenu()
    {
        var g = new FakeGame(); var m = Make(g);
        var r = Run(g, m, Snap());
        Check(r == true && string.Join(",", g.Calls.ToArray()) == "scratch 4,career,load freshleigh from /tmp/coopsnap.sav", "from the main menu: career, then the host's level from the scratch file (" + string.Join(",", g.Calls.ToArray()) + ")");
        Check(!m.InProgress && m.RedirectPath == null, "done: no redirect left");
        Check(m.SavesBlocked, "after a join, saves stay blocked while the host's campus is loaded");
        m.AtMainMenu();
        Check(!m.SavesBlocked, "back at the main menu, saves are allowed again");
    }

    static void FromOwnLevel()
    {
        var g = new FakeGame { At = GamePlace.InLevel }; var m = Make(g);
        bool blockedDuringOwnSave = true;
        bool? result = null;
        m.Begin(Snap(), ok => result = ok);
        for (int i = 0; i < 200 && result == null; i++)
        {
            g.Frame(); m.Pump(); now += 0.1;
            if (g.Calls.Count == 2 && g.Calls[1] == "save-own" && m.Phase != null && m.Phase.Contains("saving")) blockedDuringOwnSave = m.SavesBlocked;
        }
        Check(result == true && g.Calls.SequenceEqual(new[] { "scratch 4", "save-own", "load freshleigh from /tmp/coopsnap.sav" }), "from inside your own campus: it is saved first, then the host's is loaded");
        Check(!blockedDuringOwnSave, "your own save is allowed while it is being written");
    }

    static void FromWorldMapAndOtherMode()
    {
        var g = new FakeGame { At = GamePlace.WorldMap }; var m = Make(g);
        Check(Run(g, m, Snap()) == true && g.Calls.Count == 2 && g.Calls[1].StartsWith("load"), "from the world map: load at once");
        g = new FakeGame { At = GamePlace.Other }; m = Make(g);
        Check(Run(g, m, Snap()) == true && g.Calls.SequenceEqual(new[] { "scratch 4", "leave-mode", "career", "load freshleigh from /tmp/coopsnap.sav" }), "from another mode: main menu, career, load");
    }

    static void Failures()
    {
        var g = new FakeGame { HasCareer = false }; var m = Make(g);
        Check(Run(g, m, Snap()) == false && m.LastError.Contains("no career save"), "no career save: clear refusal");
        Check(!m.SavesBlocked, "a join that never loaded anything does not block saves");

        g = new FakeGame { LoadHangs = true }; m = Make(g); m.LoadSeconds = 10;
        Check(Run(g, m, Snap()) == false && m.LastError.Contains("did not load"), "a load that hangs times out: " + m.LastError);
        Check(m.SavesBlocked, "a failed load keeps saves blocked (the host's data may be half in)");
        m.LeaveHostGame();
        Check(g.Calls.Last() == "quit-to-menu", "leaving afterwards goes to the main menu");

        g = new FakeGame { At = GamePlace.InLevel, SaveHangs = true }; m = Make(g); m.SaveSeconds = 5;
        Check(Run(g, m, Snap()) == false && m.LastError.Contains("saving your own"), "own save that hangs times out");

        g = new FakeGame { At = GamePlace.Other, ModeHangs = true }; m = Make(g); m.ModeSeconds = 5;
        Check(Run(g, m, Snap()) == false && m.LastError.Contains("main menu"), "a mode that never reaches the menu times out");

        g = new FakeGame { At = GamePlace.Busy }; m = Make(g); m.BusySeconds = 5;
        Check(Run(g, m, Snap()) == false && m.LastError.Contains("busy"), "a game that stays busy times out");

        g = new FakeGame(); m = Make(g);
        bool? second = null;
        m.Begin(Snap(), ok => { });
        m.Begin(Snap(), ok => second = ok);
        Check(second == false && m.InProgress, "a second join while one runs is refused, the first goes on");
        bool? cancelled = null;
        m.Cancel("test");
        g = new FakeGame(); m = Make(g);
        m.Begin(Snap(), ok => cancelled = ok); m.Cancel("session ended");
        Check(cancelled == false && !m.InProgress && m.LastError.Contains("cancelled"), "cancel ends the join with done(false)");

        g = new FakeGame(); m = Make(g);
        Check(Run(g, m, new byte[] { 1, 2 }) == false && g.Calls.Count == 0, "a bad payload fails before touching the game");
    }

    static void Saves()
    {
        var g = new FakeGame(); var m = Make(g);
        Check(!m.SavesBlocked, "idle: saves allowed");
        m.Begin(Snap(), ok => { });
        Check(m.SavesBlocked && m.RedirectLevel == "freshleigh" && m.RedirectPath == "/tmp/coopsnap.sav", "joining: saves blocked, loads of the host's level redirected");
        m.AtMainMenu();
        Check(m.SavesBlocked, "the main menu during a join does not unblock");
        m.Cancel("x");
    }
}
