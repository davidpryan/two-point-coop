// Clicks through the Hospital co-op window at random, here, without the game: the real CoopUi, Overlay, LifecycleUi, UiInput and Settings
// on the stand-in interface of Imgui.cs, over real sessions (tests/CoopSimNet.cs). See run.sh.
//   ui-check.exe <seeds> <frames> [first seed]
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using TwoPointCoop.Mod;
using TwoPointCoop.Mod.Bridge;
using TwoPointCoop.Mod.Net;
using UnityEngine;
using R = System.Random;

static partial class UiFuzz
{
    const string Which = "Hospital";
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    static CoopUi _ui; static Overlay _over; static Action[] _gui;

    static object Get(string f) { return typeof(CoopUi).GetField(f, Any).GetValue(_ui); }
    static void Setup(string dir)
    {
        TwoPointCoop.Mod.Testing.SecondInstance.Folder = dir;
        _ui = new CoopUi(); _over = new Overlay(); _host = CoopUiHost();
        _gui = new Action[] { Call(_ui, "OnGUI"), Call(_over, "OnGUI") };
        Camera.main = new Camera(); Ui.CheckText = true; Ui.Between = Threads;
    }

    static UiCheckHost CoopUiHost() { return (UiCheckHost)typeof(CoopUi).GetMethod("TestHost", Any).Invoke(null, null); }
    static Action Call(object o, string m) { return (Action)Delegate.CreateDelegate(typeof(Action), o, o.GetType().GetMethod(m, Any)); }

    static void Run(int seed, int frames)
    {
        _r = new R(seed); Trail.Clear();
        Settings.Ctl.Leave(); CoopRunner.Session = null; _world = null; Settings.AutoTest = ""; Settings.HelpSeen = Chance(0.5);
        Resize(); Input.Held.Clear(); GameBridge.Instance.InLevel = Chance(0.5); LanLink.Found.Clear(); Settings.Recent.Items.Clear();
        int stuck = 0;
        for (int f = 0; f < frames; f++)
        {
            World(); Frame(true); stuck = Check(seed, f, stuck);
            if (f % 60 != 59) continue;
            // nobody touches anything: the window must come to rest, whole on the screen
            Did("rest"); Input.Held.Clear(); Ui.Between = null;
            for (int i = 0; i < 20; i++) { Frame(false); stuck = Check(seed, f, stuck); }
            bool tall = (bool)Get("_tall"); string at = Get("_rect").ToString();
            for (int i = 0; i < 6; i++) { Frame(false); if ((bool)Get("_tall") != tall || Get("_rect").ToString() != at) { Problem(seed, f, "the window does not come to rest: " + at + " and " + Get("_rect")); break; } }
            Ui.Between = Threads;
            if (_host.WindowOpen()) { string fit = _host.Fit(); if (fit != null) Problem(seed, f, fit); }
        }
    }

    static int Check(int seed, int f, int stuck)
    {
        foreach (string x in Ui.Faults) Problem(seed, f, x); Ui.Faults.Clear();
        foreach (string x in Log.Errors) Problem(seed, f, x.Split('\n')[0]); Log.Errors.Clear();
        bool may = _host.WindowOpen() || _host.ChatOpen();
        stuck = UiInput.TypingNow && !may ? stuck + 1 : 0;
        if (stuck == 5) Problem(seed, f, "the game's keys are held with no box open");
        _idle = may || Config().Capturing != null ? 0 : _idle + 1;
        if (_idle == 5 && GUIUtility.keyboardControl != 0) Problem(seed, f, "a closed box still has the keyboard: the chat and ping keys stay dead");
        if (_host.ChatOpen() && !_host.Live()) Problem(seed, f, "the chat box is open with no session to draw it in");
        return stuck;
    }
    static int _idle;
    static SettingsPanel Config() { return (SettingsPanel)Get("Config"); }

    /// <summary>What arrives on other threads, so also between a Layout pass and the event after it: answers of games on the network and of the
    /// router. Now and then the game also hangs there for a moment.</summary>
    static void Threads()
    {
        if (!Chance(0.06)) return;
        switch (_r.Next(4)) { case 0: Games(); break; case 1: LanLink.Searching = !LanLink.Searching; break; case 2: Router(); break; default: Time.realtimeSinceStartup += 0.7f; break; }
    }
    static void Games() { LanLink.Found = SomeGames(); }
    static void Router()
    {
        CoopRunner.PublicAddress = Chance(0.5) ? "203.0.113.200:7777" : "";
        CoopRunner.Reach = Chance(0.5) ? "" : NoPort;
    }

    /// <summary>One frame: what the player does, then the picture.</summary>
    static void Frame(bool act)
    {
        Time.frameCount++; Time.realtimeSinceStartup += 0.033f;
        ((Action)Delegate.CreateDelegate(typeof(Action), _over, typeof(Overlay).GetMethod("Update", Any)))();
        if (act) Player();
        Ui.Send(new Event { type = EventType.Repaint, Screen = _mouse }, _gui);
    }

    static void Player()
    {
        double p = _r.NextDouble();
        if (p < 0.5) return;
        if (p < 0.85)
        {
            var l = Ui.Controls.Where(c => c.Visible && c.Enabled).ToList();
            // the window first: the buttons beside it are few and would take turns otherwise
            var win = l.Where(c => c.Window != 0).ToList(); if (win.Count > 0 && Chance(0.85)) l = win;
            if (l.Count == 0 || Chance(0.05)) { Click("an empty place", new Vector2(Screen.width * 0.7f, Screen.height * 0.5f)); return; }
            var k = One(l);
            // the ways out end the scene: less often than the rest
            if ((k.Text == "Leave" || k.Text == "Stop hosting") && Chance(0.8)) return;
            _clicks++; Pressed.Add(Shown(k));
            Click(k.Kind + " '" + (Shown(k)) + "'", new Vector2(k.Screen.x + k.Screen.width / 2, k.Screen.y + k.Screen.height / 2));
            if (k.Kind == "text") for (int i = _r.Next(6); i > 0; i--) Type(One(new[] { '1', '.', 'a', ':', ' ', '<', '#', '"' }));
        }
        else if (p < 0.94)
        {
            var k = One(new[] { KeyCode.F8, KeyCode.F8, KeyCode.F8, KeyCode.T, KeyCode.Return, KeyCode.Escape, KeyCode.G, KeyCode.H, KeyCode.J, KeyCode.Backspace, KeyCode.K, KeyCode.F6, KeyCode.Tab });
            Did("key " + k); Input.Held.Add(k); Ui.Send(new Event { type = EventType.KeyDown, keyCode = k, Screen = _mouse, alt = Chance(0.05) }, _gui);
            if (k >= KeyCode.A && k <= KeyCode.Z) Ui.Send(new Event { type = EventType.KeyDown, character = (char)k, Screen = _mouse }, _gui);
            if (k != KeyCode.Tab || Chance(0.3)) { Input.Held.Clear(); Ui.Send(new Event { type = EventType.KeyUp, keyCode = k, Screen = _mouse }, _gui); }
        }
        else { Did("wheel"); Ui.Send(new Event { type = EventType.ScrollWheel, delta = new Vector2(0, Chance(0.6) ? 6 : -6), Screen = _mouse }, _gui); }
    }

    static string Shown(Ui.Control k) { return k.Name == "coop.ip" ? "Host address" : k.Name ?? k.Text; }

    static void Type(char c) { Did("type " + c); Ui.Send(new Event { type = EventType.KeyDown, character = c, Screen = _mouse }, _gui); }

    static void Click(string what, Vector2 at)
    {
        Did("click " + what); _mouse = at; Input.mousePosition = new Vector3(at.x, Screen.height - at.y, 0);
        Ui.Send(new Event { type = EventType.MouseDown, Screen = at }, _gui);
        if (Chance(0.5)) { Time.frameCount++; Ui.Send(new Event { type = EventType.Repaint, Screen = at }, _gui); }
        Ui.Send(new Event { type = EventType.MouseUp, Screen = at }, _gui);
    }

    // ---- the world around the window

    static void World()
    {
        var ctl = Settings.Ctl; var b = GameBridge.Instance;
        if (ctl.Generation != _gen) Apply(ctl);
        if (_world != null) _world.Step();
        if (!Chance(0.12)) return;
        switch (_r.Next(19))
        {
            case 0: b.InLevel = !b.InLevel; Did("in a hospital: " + b.InLevel); break;
            case 1: if (Chance(0.3)) Resize(); break;
            case 2: Games(); Did("games " + LanLink.Found.Count); break;
            case 3: LanLink.Searching = Chance(0.5); break;
            case 4: LanLink.Addresses = SomeAddresses(); break;
            case 5: Router(); break;
            case 6: CoopRunner.LobbyId = Chance(0.5) ? 0UL : 109775240000000000UL; SteamLink.Ready = Chance(0.7); SteamLink.Lobby = Chance(0.5) ? 0UL : 109775240000000001UL; SteamLink.List = Enumerable.Range(0, _r.Next(9)).Select(i => new KeyValuePair<ulong, string>((ulong)i, One(Names))).ToList(); break;
            case 7: if (ctl.Active && Chance(0.4)) { ctl.ReportStopped("The host removed you from the game."); Did("stopped"); } else ctl.ReportNote(Chance(0.5) ? "" : "Lost the connection to the host. Trying again in 4 s."); break;
            case 8: b.HostDataLoaded = Chance(0.7); b.CanKeepSolo = Chance(0.7); GameBridge.LifecycleBanner = Chance(0.6) ? null : "The host is changing level. Paused until it is back."; Did("banner"); break;
            case 9: GameBridge.HostFrozen = Chance(0.5); GameBridge.HostFrozenSince = Time.realtimeSinceStartup - 1f; GameBridge.HostFrozenWhy = Chance(0.5) ? "" : "Do you want to buy this plot of land for $25,000?"; break;
            case 10: CoopUi.ChatIn(_r.Next(-1, 4), One(Names), Chance(0.3) ? new string('W', ChatText.MaxLength) : "hello <b>all</b>"); break;
            case 11: CoopUi.PingIn(_r.Next(4), One(Names), _r.Next(-50, 3000), 0, _r.Next(-50, 2000)); break;
            case 12: CoopUi.Activity(_r.Next(4), One(Names), "built a GP's Office"); break;
            case 13: CoopUi.Toast(Chance(0.5) ? "Saved" : NoPort, (ToastKind)_r.Next(4)); break;
            case 14: Game.VersionTested = Chance(0.7); LocalView.CanLook = Chance(0.7); break;
            case 15: PlayersComeAndGo(); break;
            case 16: if (CoopRunner.Progress == null || Chance(0.4)) CoopRunner.Progress = Chance(0.5) ? null : new JoinProgress(); else CoopRunner.Progress.Report(_r.Next(1000000), 1000000, Time.realtimeSinceStartup); break;
            case 17: Overlay.SetRemoteCursor(_r.Next(4), new Vector3(_r.Next(-500, 4000), 0, _r.Next(-500, 2500)), One(Names) + " - GP's Office", One(Names), Chance(0.8)); break;
            case 18: if (CoopRunner.Session != null) Overlay.SetEditing(CoopRunner.Session.Players, CoopRunner.Session.LocalIndex); GUIUtility.systemCopyBuffer = One(Copied); break;
        }
    }

    /// <summary>What CoopRunner does with the player's choice: a session of its kind, or none.</summary>
    static void Apply(CoopController ctl)
    {
        _gen = ctl.Generation; CoopUi.ResetSession(); CoopRunner.Session = null; _world = null; CoopRunner.Phase = ctl.Mode == CoopMode.Off ? "off" : ctl.Describe();
        CoopRunner.Session = NewSession(ctl);
        if (_world != null && Chance(0.8)) GameBridge.Instance.InLevel = true;
    }

    static void Idle() { Frame(false); }
    static void Scene(bool live)
    {
        string e; Settings.Ctl.Leave(); Settings.AutoTest = ""; Settings.HelpSeen = true; if (live) Settings.Ctl.TryHost(LinkKind.Tcp, 7777, out e);
        _gen = Settings.Ctl.Generation; CoopUi.ResetSession(); GameBridge.Instance.InLevel = live; CoopRunner.Session = live ? Lobby() : null; CoopRunner.Phase = live ? "hosting, 4 players" : "off";
        LanLink.Found = LobbyGames(); LanLink.Addresses = SomeAddresses(); if (!live) return;
        CoopUi.ChatIn(1, "Bob", "shall we build a second GP's Office?"); CoopUi.ChatIn(2, "Maximilian", NoPort); CoopUi.Activity(1, "Bob", "built a Pharmacy"); CoopUi.PingIn(1, "Bob", 900, 0, 500); CoopUi.Toast("Ann joined", ToastKind.Good);
        Overlay.SetRemoteCursor(1, new Vector3(1100, 0, 700), "Bob - GP's Office", "Bob", true); Overlay.SetRemoteCursor(2, new Vector3(3000, 0, 700), "Maximilian", "Maximilian", true);
    }

    /// <summary>The test bot's own look at the window (expect-ui) passes here too, at every screen size, alone and in a session.</summary>
    static void BotCheck()
    {
        foreach (var s in Screens) foreach (bool live in new[] { false, true })
        {
            Trail.Clear(); Screen.width = s[0]; Screen.height = s[1]; Did("bot check " + s[0] + "x" + s[1] + (live ? " in a session" : ""));
            Settings.Ctl.Leave(); Settings.AutoTest = "smoke"; Settings.ShowChat = true; string e;
            if (live) Settings.Ctl.TryHost(LinkKind.Tcp, 7777, out e);
            _gen = Settings.Ctl.Generation; CoopUi.ResetSession(); GameBridge.Instance.InLevel = true; _world = null; CoopRunner.Session = null;
            if (live) CoopRunner.Session = FullLobby();
            Ui.Between = null; for (int i = 0; i < 5; i++) Frame(false);
            Ui.Faults.Clear(); Log.Errors.Clear();
            BotParts(live, () => { Frame(false); Check(0, 0, 0); });
        }
    }
}
