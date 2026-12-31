// Clicks through the Museum co-op window at random, without the game. Its window is laid out by hand and reads the mouse and keyboard
// itself (from GUI events, or from the Input System when those never come), so what can go wrong is another list than Hospital's: things
// on top of each other, text past its place, a window that does not fit, keys that stay held.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TpmCoop;
using TpmCoop.Ui;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using UnityEngine;
using UnityEngine.InputSystem;
using R = System.Random;

static partial class UiFuzz
{
    const string Which = "Museum";
    static readonly Action[] Gui = { CoopUi.Draw };
    static bool _events;   // GUI events arrive (else only the Input System sees mouse and keyboard)
    static readonly Dictionary<object, string> Boxes = new Dictionary<object, string>();
    static object Static(string f) { return typeof(CoopUi).GetField(f, BindingFlags.Static | BindingFlags.NonPublic).GetValue(null); }
    public static string BoxName(object entry) { string n; return Boxes.TryGetValue(entry, out n) ? n : "?"; }

    static void Setup(string dir)
    {
        BepInEx.Paths.GameRootPath = BepInEx.Paths.BepInExRootPath = dir; CoopCfg.Load(System.IO.Path.Combine(dir, "coop.cfg"), s => { });
        foreach (string f in new[] { "_name", "_pw", "_port", "_code", "_chat" }) Boxes[Static(f)] = f; Boxes[Static("_ip")] = "Host address";
        _host = CoopUi.TestHost(); Ui.CheckText = true;
    }

    static void Run(int seed, int frames)
    {
        _r = new R(seed); Trail.Clear(); var c = CoopCfg.Current;
        CoopCfg.Ctl.Leave(); Runner.Session = null; _world = null; c.Autotest = ""; c.HelpSeen = Chance(0.5); c.Recent.Items.Clear();
        // a fresh start decides anew whether GUI events arrive (Core InputPick)
        foreach (string f in new[] { "Mouse", "Keys" }) { var x = typeof(UiInput).GetField(f, BindingFlags.Static | BindingFlags.NonPublic).GetValue(null); foreach (var p in x.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)) if (p.FieldType == typeof(bool)) p.SetValue(x, false); }
        _events = seed % 2 == 0; Resize(); Runner.Lan.Found.Clear(); MuseumBridge.Instance.InLevel = Chance(0.5); LocalView.Editing = false;
        for (int f = 0; f < frames; f++)
        {
            World(); Frame(true); Check(seed, f);
            if (f % 60 != 59) continue;
            Did("rest"); for (int i = 0; i < 25; i++) { Frame(false); Check(seed, f); }
            float h = (float)Static("_h"); Frame(false); if (h != (float)Static("_h")) Problem(seed, f, "the window does not come to rest: " + h + " and " + Static("_h"));
            if (_host.WindowOpen()) { string fit = _host.Fit(); if (fit != null) Problem(seed, f, fit); }
        }
    }

    static int _idle; static float _scale;
    static void Check(int seed, int f)
    {
        foreach (string x in Ui.Faults) Problem(seed, f, x); Ui.Faults.Clear();
        foreach (string x in CoopPlugin.Errors) Problem(seed, f, x.Split('\n')[0]); CoopPlugin.Errors.Clear();
        _idle = _host.WindowOpen() || _host.ChatOpen() ? 0 : _idle + 1;
        if (_idle == 8 && LocalView.Held) Problem(seed, f, "the game's keys are held with no box open");
        if (_idle == 8 && UiInput.Typing) Problem(seed, f, "a closed box still has the keyboard");
        if (_host.ChatOpen() && !_host.Live()) Problem(seed, f, "the chat box is open with no session to draw it in");
        _now.Clear();
        if (LocalView.Held && !UiInput.JustTyped) Lasting(seed, f, "the game's keys are held and nothing is typed");
        // nothing on top of anything else, and all of the window's own inside it (the chat box and its buttons lie outside)
        float s = _scale, left = 40 * s, right = 540 * s;
        var l = Ui.Controls;
        if (!(_host.WindowOpen() && _host.ChatOpen() && s <= 0.61f)) for (int i = 0; i < l.Count; i++) for (int j = i + 1; j < l.Count; j++)
        {
            Rect a = l[i].Screen, b = l[j].Screen; float w = Math.Min(a.xMax, b.xMax) - Math.Max(a.x, b.x), h = Math.Min(a.yMax, b.yMax) - Math.Max(a.y, b.y);
            if (w > 1.5f && h > 1.5f) Lasting(seed, f, "two controls lie on each other: " + One(l[i]) + " and " + One(l[j]));
        }
        // (at the smallest text size the tallest window and an open chat box do not both fit on 1280x720)
        if (_host.WindowOpen() && !(_host.ChatOpen() && s <= 0.61f)) foreach (var c in l) if (c.Screen.y < (60 + (float)Static("_h")) * s && c.Screen.x >= left - 1 && c.Screen.x < right && c.Screen.xMax > right + 1) Lasting(seed, f, One(c) + " sticks out of the window");
        foreach (var c in l) if (c.Screen.xMax > Screen.width + 1 || c.Screen.yMax > Screen.height + 1 && !_host.WindowOpen()) Lasting(seed, f, One(c) + " is off the screen");
        foreach (string k in _lasting.Keys.ToList()) if (!_now.Contains(k)) _lasting.Remove(k);
    }
    static readonly Dictionary<string, int> _lasting = new Dictionary<string, int>(); static readonly HashSet<string> _now = new HashSet<string>();
    /// <summary>A problem when it is still there three pictures later: the window finds its size in the picture after a change.</summary>
    static void Lasting(int seed, int f, string what) { if (!_now.Add(what)) return; int n; _lasting.TryGetValue(what, out n); _lasting[what] = ++n; if (n == 3) Problem(seed, f, what); }
    static string One(Ui.Control c) { return c.Kind + " '" + (c.Name ?? c.Text) + "'"; }
    static float Scale() { return (float)typeof(CoopUi).GetMethod("ScaleFor", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { _host.WindowOpen() }); }

    static void Frame(bool act)
    {
        Keyboard.Fresh.Clear(); Mouse.Fresh = false; if (!act) { Keyboard.Down.Clear(); Mouse.Down = false; }
        var events = act ? Player() : new List<Event>();
        Runner.Frame = ++Time.frameCount; Time.realtimeSinceStartup += 0.033f;
        CoopUi.Tick();
        if (_events) foreach (var e in events) Ui.Send(e, Gui);
        _scale = Scale();   // the one this picture is drawn at: a window that has just grown is right in the next
        Ui.Send(new Event { type = EventType.Repaint, Screen = _mouse }, Gui);
    }

    static readonly KeyValuePair<Key, KeyCode>[] SomeKeys = new[] { "F8", "F8", "F8", "T", "Enter/Return", "Escape", "G", "H", "J", "K", "Backspace", "F6", "Tab", "V" }
        .Select(n => { var p = n.Split('/'); return new KeyValuePair<Key, KeyCode>((Key)Enum.Parse(typeof(Key), p[0]), (KeyCode)Enum.Parse(typeof(KeyCode), p[p.Length - 1])); }).ToArray();
    static readonly KeyValuePair<Key, char>[] Chars = { new KeyValuePair<Key, char>(Key.Digit1, '1'), new KeyValuePair<Key, char>(Key.Period, '.'), new KeyValuePair<Key, char>(Key.A, 'a'), new KeyValuePair<Key, char>(Key.Space, ' ') };

    static List<Event> Player()
    {
        var ev = new List<Event>(); double p = _r.NextDouble();
        if (Mouse.Down) { Mouse.Down = false; ev.Add(new Event { type = EventType.MouseUp, Screen = _mouse }); return ev; }
        if (Keyboard.Down.Count > 0 && Chance(0.8)) { Keyboard.Down.Clear(); return ev; }
        if (p < 0.4) return ev;
        if (p < 0.75)
        {
            var l = Ui.Controls.Where(c => c.Visible && c.Enabled).ToList(); Ui.Control k = l.Count == 0 || Chance(0.05) ? null : l[_r.Next(l.Count)];
            string what = k == null ? "" : k.Name ?? k.Text;
            if ((what == "Leave" || what == "Stop hosting" || what.StartsWith("Close")) && Chance(0.8)) return ev;
            _mouse = k == null ? new Vector2(Screen.width * 0.7f, Screen.height * 0.5f) : new Vector2(k.Screen.x + k.Screen.width / 2, k.Screen.y + k.Screen.height / 2);
            Did("click " + (k == null ? "an empty place" : One(k))); if (k != null) { _clicks++; Pressed.Add(what); }
            Input.mousePosition = new Vector3(_mouse.x, Screen.height - _mouse.y, 0); Mouse.Down = Mouse.Fresh = true;
            ev.Add(new Event { type = EventType.MouseDown, Screen = _mouse });
        }
        else if (p < 0.88 && UiInput.Typing) { var c = Chars[_r.Next(Chars.Length)]; Did("type " + c.Value); Hit(c.Key); ev.Add(new Event { type = EventType.KeyDown, keyCode = KeyCode.None, character = c.Value, Screen = _mouse }); }
        else
        {
            var k = SomeKeys[_r.Next(SomeKeys.Length)]; if (Chance(0.05)) Keyboard.Down.Add(Chance(0.5) ? Key.LeftCtrl : Key.LeftShift);
            Did("key " + k.Key + (Keyboard.Down.Count > 0 ? " with " + Keyboard.Down.First() : "")); Hit(k.Key);
            ev.Add(new Event { type = EventType.KeyDown, keyCode = k.Value, Screen = _mouse }); if (k.Key >= Key.A && k.Key <= Key.Z) ev.Add(new Event { type = EventType.KeyDown, character = (char)('a' + (k.Key - Key.A)), Screen = _mouse });
        }
        return ev;
    }
    static void Hit(Key k) { Keyboard.Down.Add(k); Keyboard.Fresh.Add(k); }

    static void World()
    {
        var ctl = CoopCfg.Ctl; var b = MuseumBridge.Instance;
        if (ctl.Generation != _gen)
        {
            _gen = ctl.Generation; Runner.Session = NewSession(ctl); CoopUi.ResetSession(); Runner.Phase = ctl.Mode == CoopMode.Off ? "off" : ctl.Describe();
            if (_world != null && Chance(0.8)) b.InLevel = true;
        }
        if (_world != null) _world.Step();
        if (!Chance(0.12)) return;
        switch (_r.Next(17))
        {
            case 0: b.InLevel = !b.InLevel; Did("in a museum: " + b.InLevel); break;
            case 1: if (Chance(0.3)) Resize(); break;
            case 2: Runner.Lan.Found = SomeGames(); Did("games " + Runner.Lan.Found.Count); break;
            case 3: Runner.Lan.Searching = Chance(0.5); break;
            case 4: Runner.Lan.Addresses = SomeAddresses(); Runner.PublicAddress = Chance(0.5) ? "203.0.113.200:7787" : ""; break;
            case 5: Runner.Reach = Chance(0.5) ? "" : NoPort; break;
            case 6: Runner.Steam.Ready = Chance(0.7); Runner.Steam.Friends = Enumerable.Range(0, _r.Next(12)).Select(i => new SteamFriendCoop { Name = One(Names), Lobby = Chance(0.7) ? 109775240000000001UL : 0UL, InvitedMe = Chance(0.3) }).ToList(); break;
            case 7: if (ctl.Active && Chance(0.4)) { ctl.ReportStopped("The host removed you from the game."); Did("stopped"); } else ctl.ReportNote(Chance(0.5) ? "" : "Lost the connection to the host. Trying again in 4 s."); break;
            case 8: JoinFlow.Blocked = Chance(0.8) ? null : "the museum is still loading"; break;
            case 9: LocalView.Editing = Chance(0.3); LocalView.CanLook = Chance(0.7); break;
            case 10: CoopUi.ChatIn(_r.Next(-1, 4), One(Names), Chance(0.3) ? string.Join(" ", Enumerable.Repeat("museum", 40).ToArray()).Substring(0, ChatText.MaxLength) : "hello <b>all</b>"); break;
            case 11: CoopUi.PingIn(_r.Next(4), One(Names), _r.Next(-50, 3000), 0, _r.Next(-50, 2000)); break;
            case 12: CoopUi.Activity(_r.Next(4), One(Names), "built a Prehistory exhibit"); break;
            case 13: CoopUi.Toast(Chance(0.5) ? "Saved" : NoPort, (ToastKind)_r.Next(4)); break;
            case 14: PlayersComeAndGo(); break;
            case 15: if (Runner.Progress == null || Chance(0.4)) Runner.Progress = Chance(0.5) ? null : new JoinProgress(); else Runner.Progress.Report(_r.Next(1000000), 1000000, Runner.Now); break;
            case 16: if (Runner.Session != null) Overlay.Players = Runner.Session.Players; GUIUtility.systemCopyBuffer = One(Copied); break;
        }
    }

    static void Idle() { Frame(false); }
    static void Scene(bool live)
    {
        string e; var c = CoopCfg.Current; CoopCfg.Ctl.Leave(); c.Autotest = ""; c.HelpSeen = true; if (live) CoopCfg.Ctl.TryHost(LinkKind.Tcp, 7787, out e);
        _gen = CoopCfg.Ctl.Generation; Runner.Session = live ? Lobby() : null; CoopUi.ResetSession(); MuseumBridge.Instance.InLevel = live; Runner.Phase = live ? "hosting, 4 players" : "off";
        Runner.Lan.Found = LobbyGames(); Runner.Lan.Addresses = SomeAddresses(); if (!live) return;
        CoopUi.ChatIn(1, "Bob", "shall we build a second Cafe?"); CoopUi.ChatIn(2, "Maximilian", NoPort); CoopUi.Activity(1, "Bob", "built a Gift Shop"); CoopUi.PingIn(1, "Bob", 900, 0, 500); CoopUi.Toast("Ann joined", ToastKind.Good);
    }

    static void BotCheck()
    {
        Ui.CheckText = false;   // the widest names there can be
        foreach (var s in Screens) foreach (bool live in new[] { false, true })
        {
            Trail.Clear(); Screen.width = s[0]; Screen.height = s[1]; Did("bot check " + s[0] + "x" + s[1] + (live ? " in a session" : "")); string e;
            CoopCfg.Ctl.Leave(); LocalView.Editing = false; CoopCfg.Current.Autotest = "smoke"; CoopCfg.Current.ShowChat = true; if (live) CoopCfg.Ctl.TryHost(LinkKind.Tcp, 7787, out e);
            _gen = CoopCfg.Ctl.Generation; Runner.Session = live ? FullLobby() : null; CoopUi.ResetSession(); MuseumBridge.Instance.InLevel = true;
            for (int i = 0; i < 5; i++) Frame(false);
            Ui.Faults.Clear(); CoopPlugin.Errors.Clear();
            BotParts(live, () => { Frame(false); Check(0, 0); });
        }
    }
}
