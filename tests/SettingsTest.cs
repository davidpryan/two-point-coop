using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TwoPointCoop.Core.Coop;
using PlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

/// <summary>What both games' windows share so that nobody has to edit coop.cfg: the settings table and panel, choosing keys, writing
/// the file, the first-time help, the ready messages, and who everybody waits for while a player loads.</summary>
static class SettingsTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[settings] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try { Table(); Names(); Numbers(); Panel(); KeyRules(); Release(); File(); PasswordLine(); Templates(); Help(); Quick(); WaitText(); WaitSession(); WaitPlayerPause(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "SETTINGS PASSED" : "SETTINGS: " + failed + " FAILED");
        return failed;
    }

    sealed class Rig
    {
        public readonly Dictionary<string, string> V = new Dictionary<string, string>();
        public readonly KeysInUse Keys = new KeysInUse { Chat = "T", Game = new List<string> { "w", "1", "space", "f5" } };
        public int Saves; public string Error; public SettingsPanel P;
        public Rig(params string[] rows)
        {
            foreach (var s in PlayerSettings.All) V[s.Key] = s.Default;
            P = new SettingsPanel(rows.Length > 0 ? rows : PlayerSettings.All.Select(s => s.Key).ToArray(), k => V[k], (k, v) => V[k] = v, () => { Saves++; return Error; }, () => Keys);
            P.SetOpen(true);
        }
        public SettingInfo S(string k) { return PlayerSettings.Find(k); }
        public string Press(string row, string key) { P.Cancel(); P.Choose(S(row), 0); P.Press(key, 0); return P.Note; }
    }

    static void Table()
    {
        var all = PlayerSettings.All;
        Check(all.Select(s => s.Key).Distinct().Count() == all.Length && all.All(s => s.Label.Length > 0 && s.Label.Length <= 40), "every setting has its own key and a short label");
        Check(all.All(s => s.Help.EndsWith(".") && s.Help.Count(c => c == '.') == 1), "one sentence of help each");
        var test = new[] { "autotest", "role", "own_cursor", "probe", "mute", "skip_patches", "only_patches", "trace_hits", "allow_untested", "allow_other_version", "digest_counts", "digest_slow", "ui", "steam", "netsim" };
        Check(!all.Any(s => test.Contains(s.Key)), "no test or developer key");
        Check(all.Where(s => s.Type == SettingType.Number).All(s => int.Parse(s.Default) >= s.Min && int.Parse(s.Default) <= s.Max && s.Step > 0), "defaults inside the range");
        Check(all.Where(s => s.Type == SettingType.Key).All(s => KeyNames.Label(s.Default) != null) && KeyNames.FitsWindow(PlayerSettings.Find("hotkey").Default), "default keys can be chosen again");
        Check(PlayerSettings.Find("upnp").FullHelp.Contains("next time you host") && PlayerSettings.Find("lan").FullHelp.Contains("host or join") && !PlayerSettings.Find("retries").FullHelp.Contains("next time"), "says when a change counts later");
        Check(PlayerSettings.Find("autotest") == null, "unknown key");
    }

    static void Names()
    {
        Check(KeyNames.Label("Alpha1") == "1" && KeyNames.Label("Digit1") == "1" && KeyNames.Label("1") == "1" && KeyNames.Same("Alpha1", "digit1"), "digits of both input systems");
        Check(KeyNames.Label("Keypad7") == "Numpad 7" && KeyNames.Label("Numpad7") == "Numpad 7" && !KeyNames.Same("Keypad7", "Alpha7"), "the number pad is separate");
        Check(KeyNames.Label("PageUp") == "Page Up" && KeyNames.Label("BackQuote") == "`" && KeyNames.Label("leftBracket") == "[" && KeyNames.Label("g") == "G" && KeyNames.Label("f12") == "F12", "names in words");
        foreach (string bad in new[] { null, "", "None", "LeftShift", "Return", "Enter", "Tab", "Escape", "Space", "F0", "F01", "F13", "F1x", "Mouse0", "Alpha", "AlphaX", "Joystick1Button0", "\u00e9" })
            if (KeyNames.Label(bad) != null) Check(false, "cannot be chosen: " + bad);
        Check(KeyNames.InputSystem().All(k => KeyNames.Label(k) != null) && KeyNames.InputSystem().Select(KeyNames.Label).Distinct().Count() == KeyNames.InputSystem().Count, "every key asked for has a name of its own");
        Check(!KeyNames.Same("none", "none") && !KeyNames.Same("", null) && KeyNames.IsNone("None") && KeyNames.IsNone(null), "two switched-off keys do not clash");
    }

    static void Numbers()
    {
        var t = PlayerSettings.Find("load_timeout"); var r = PlayerSettings.Find("retries");
        Check(PlayerSettings.StepNumber(t, "300", 1) == "360" && PlayerSettings.StepNumber(t, "300", -1) == "240", "one step");
        Check(PlayerSettings.StepNumber(t, "90", 1) == "120" && PlayerSettings.StepNumber(t, "90", -1) == "60" && PlayerSettings.StepNumber(t, "62.5", 1) == "120", "a value between steps goes to the next whole one");
        Check(PlayerSettings.StepNumber(t, "10", 1) == "60" && PlayerSettings.StepNumber(t, "9999", -1) == "1800" && !PlayerSettings.CanStep(t, "10", -1) && !PlayerSettings.CanStep(t, "1800", 1), "stays in the range");
        Check(PlayerSettings.StepNumber(r, "0", 1) == "1" && !PlayerSettings.CanStep(r, "0", -1) && PlayerSettings.StepNumber(r, "abc", 1) == "6" && PlayerSettings.StepNumber(r, "NaN", 1) == "6", "nonsense counts as the default");
        Check(PlayerSettings.Show(t, "300") == "5 minutes" && PlayerSettings.Show(t, "60") == "1 minute" && PlayerSettings.Show(t, "90") == "90 seconds", "time in words");
        Check(PlayerSettings.Show(r, "0") == "never" && PlayerSettings.Show(r, "1") == "1 time" && PlayerSettings.Show(PlayerSettings.Find("upnp"), "1") == "on" && PlayerSettings.Show(PlayerSettings.Find("jumpkey"), "none") == "off", "the rest in words");
    }

    static void Panel()
    {
        var g = new Rig("hotkey", "pingkey", "jumpkey", "upnp", "lan", "retries", "load_timeout");
        Check(g.P.Rows.Count == 7 && !g.P.Rows.Any(s => s.Key == "max_players"), "a game without a setting does not show it");
        g.P.Flip(g.S("upnp")); Check(g.V["upnp"] == "0" && g.Saves == 1 && g.P.IsOff(g.S("upnp")), "a switch flips and is saved");
        g.P.Step(g.S("retries"), 1); Check(g.V["retries"] == "6" && g.Saves == 2, "a number steps and is saved");
        g.V["retries"] = "0"; g.P.Step(g.S("retries"), -1); Check(g.V["retries"] == "0" && g.Saves == 2, "nothing to save at the end of the range");
        g.P.SwitchOff(g.S("pingkey")); g.P.SwitchOff(g.S("hotkey")); Check(g.V["pingkey"] == "none" && g.V["hotkey"] == "F8", "a key can be switched off, the window key cannot");
        g.Error = "disk full"; g.P.Flip(g.S("lan")); Check(g.P.SaveError == "disk full", "a failed save is told"); g.Error = null;
        g.P.Standard(); Check(g.P.SaveError == null && PlayerSettings.All.All(s => g.V[s.Key] == s.Default), "back to the standard settings");
        Check(!new Rig().P.Rows.Any(s => s == null) && new SettingsPanel(new string[0], null, null, null, null).Open == false, "closed by default");
    }

    static void KeyRules()
    {
        var g = new Rig();
        Check(g.Press("pingkey", "P") == null && g.V["pingkey"] == "P" && g.Saves == 1 && g.P.Capturing == null, "a free key is taken and saved");
        Check(g.Press("pingkey", "P") == null && g.Saves == 1 && g.P.Capturing == null, "the same key again changes nothing");
        string w = g.Press("jumpkey", "P");
        Check(w != null && w.Contains("ping key") && g.V["jumpkey"] == "H" && g.P.Capturing != null && g.P.NoteKey == "jumpkey", "the ping key is refused as look key, and it goes on waiting: " + w);
        g.P.Press("J", 1); Check(g.V["jumpkey"] == "J" && g.P.Note == null && g.P.Capturing == null, "the next key is taken");
        Check((g.Press("pingkey", "T") ?? "").Contains("chat"), "the chat key is refused");
        Check((g.Press("pingkey", "W") ?? "").Contains("game itself") && (g.Press("pingkey", "Alpha1") ?? "").Contains("game itself") && (g.Press("hotkey", "F5") ?? "").Contains("game itself"), "the game's keys are refused");
        Check((g.Press("pingkey", "F8") ?? "").Contains("window key"), "the window key is refused");
        Check((g.Press("hotkey", "K") ?? "").Contains("F1 to F12") && g.Press("hotkey", "F9") == null && g.V["hotkey"] == "F9", "a letter would close the window while typing");
        Check((g.Press("pingkey", "LeftShift") ?? "").Contains("cannot be used") && g.V["pingkey"] == "P", "Shift is refused");
        g.V["jumpkey"] = "none"; Check(g.Press("pingkey", "H") == null, "the key of something switched off is free");
        g.Keys.Game = new List<string>(); g.Keys.Chat = ""; Check(g.Press("pingkey", "W") == null, "nothing known about the game's keys: the player decides");
        g.V["pingkey"] = "W"; g.Keys.Game = new List<string> { "w" }; Check(g.Press("pingkey", "W") == null, "a clash that is there already is not made worse by choosing it again");
    }

    static void Release()
    {
        var g = new Rig(); var ping = g.S("pingkey");
        g.P.Choose(ping, 0); Check(g.P.Capturing == ping, "waits for a key");
        g.P.Choose(ping, 1); Check(g.P.Capturing == null, "a second click stops it");
        g.P.Choose(ping, 0); g.P.Tick(SettingsPanel.CaptureSeconds - 0.1); bool still = g.P.Capturing != null; g.P.Tick(SettingsPanel.CaptureSeconds);
        Check(still && g.P.Capturing == null, "and it stops by itself after a while");
        g.P.Choose(ping, 0); g.P.SetOpen(false); Check(g.P.Capturing == null && !g.P.Open, "closing the settings stops it");
        g.P.Choose(ping, 0); Check(g.P.Capturing == null, "a closed part never waits");
        g.P.SetOpen(true); g.P.Choose(ping, 0); g.P.Flip(g.S("lan")); Check(g.P.Capturing == null, "using another setting stops it");
        g.P.Choose(g.S("lan"), 0); Check(g.P.Capturing == null, "only keys wait");
        g.P.Press("K", 0); Check(g.V["pingkey"] == "G", "a key press that nobody waits for does nothing");
    }

    static void File()
    {
        var src = new List<string> { "# my notes, port=1", "Name = Ann   # that's me", "upnp=1", "own=thing # keep", "", "# upnp=1", "upnp=1  # twice", "password=a#b" };
        var v = new Dictionary<string, string> { { "name", "Bob" }, { "upnp", "0" }, { "password", "c#d\r\nrole=host" }, { "lan", "0" } };
        var r = CfgText.Update(src, v, "password");
        Check(r[0] == src[0] && r[3] == src[3] && r[4] == "" && r[5] == src[5], "comments and unknown keys stay");
        Check(r[1] == "name=Bob   # that's me", "a changed line keeps its comment");
        Check(r[2] == "upnp=0" && r[6] == "upnp=0   # twice", "a key that stands there twice: both, the reader takes the last");
        Check(r[7] == "password=c#drole=host" && r.Count == 9 && r[8] == "lan=0", "a value stays on its line, a new key goes to the end");
        Check(CfgText.Update(r, v, "password").SequenceEqual(r), "saving again changes nothing");
        Check(CfgText.Update(new string[0], v).Count == 4, "a new file");
        var hash = new Dictionary<string, string> { { "name", "Al #1" }, { "password", "a#b" } };
        var h = CfgText.Update(new[] { "name = x  # yours" }, hash, "password");
        Check(!h[0].Contains("Al #") && h.Any(l => l.EndsWith("a#b")) && CfgText.Update(h, hash, "password").SequenceEqual(h), "a # in a value never becomes a comment, a password keeps it: " + string.Join("|", h.ToArray()));
    }

    static void PasswordLine()
    {
        Func<string, string> back = pw => CfgText.ReadPassword(CfgText.Update(new[] { "password=old  # mine" }, new Dictionary<string, string> { { "password", pw } }, "password")[0].Substring("password=".Length));
        Check(CfgText.ReadPassword("abc   # for Friday") == "abc" && CfgText.ReadPassword("   # none") == "" && CfgText.ReadPassword(" a#b ") == "a#b" && CfgText.ReadPassword("#1") == "#1", "a note after the password is not part of it, a # inside it is");
        foreach (var pw in new[] { "", "abc", "a#b", "#1", "a #b", "a # b", "\"x\"", "\"a #b\"", "\"", "two words" }) Check(back(pw) == pw, "a password comes back as it was saved: " + pw);
    }

    static void Templates()
    {
        string root = Directory.GetCurrentDirectory();
        while (root != null && !Directory.Exists(Path.Combine(root, "packaging"))) root = Path.GetDirectoryName(root);
        if (root == null) { Check(false, "packaging folder not found"); return; }
        foreach (string f in new[] { "hospital/coop.cfg", "museum/coop.cfg.example" })
        {
            var have = System.IO.File.ReadAllLines(Path.Combine(root, "packaging", f)).Where(l => !l.StartsWith("#") && l.Contains("=")).ToDictionary(l => l.Substring(0, l.IndexOf('=')).Trim(), l => l.Substring(l.IndexOf('=') + 1).Trim());
            var wrong = PlayerSettings.All.Where(s => s.Key != "max_players" || f.StartsWith("museum")).Where(s => !have.ContainsKey(s.Key) || have[s.Key] != s.Default).Select(s => s.Key).ToArray();
            Check(wrong.Length == 0, f + " has every setting with its default " + string.Join(", ", wrong));
        }
    }

    static void Help()
    {
        var l = HelpText.Lines("museum", "F9", "T", "Digit2", "none");
        Check(l.Count <= 6 && l.All(s => s.Length <= 70), "at most six short lines");
        Check(l[5].Contains("F9 this window") && l[5].Contains("T chat") && l[5].Contains("2 show a spot") && !l[5].Contains("look"), "the keys in use now: " + l[5]);
        Check(l[1].Contains("museum") && HelpText.Lines("hospital", "F8", "", "", null)[5] == "Keys: F8 this window, Enter chat.", "without the keys that are off");
        Check(HelpText.ShowByItself(false, 0, false, false), "a new player sees it");
        Check(!HelpText.ShowByItself(true, 0, false, false) && !HelpText.ShowByItself(false, 1, false, false) && !HelpText.ShowByItself(false, 0, true, false) && !HelpText.ShowByItself(false, 0, false, true), "not after Got it, a join, in a session or in a test run");
    }

    static void Quick()
    {
        Check(QuickChat.Messages.Length == 6 && QuickChat.Messages.All(m => ChatText.Clean(m) == m), "six messages that pass the chat's cleaning unchanged");
        var log = new List<string>();
        Func<bool> ping = () => { log.Add("ping"); return true; }; Func<string, bool> chat = t => { log.Add(t); return true; };
        Check(QuickChat.Send(0, ping, chat) && string.Join("|", log.ToArray()) == "ping|Look at my ping", "a ping first, then the words");
        log.Clear(); Check(QuickChat.Send(0, null, chat) && log.Count == 1 && QuickChat.Send(1, ping, chat) && log.Count == 2, "no ping without a spot or with another message");
        Check(!QuickChat.Send(-1, ping, chat) && !QuickChat.Send(6, ping, chat) && !QuickChat.Send(1, ping, t => false), "nothing sent");
        var w = new SimWorld("none", 91); var a = w.AddClient("Ann"); w.RunUntil(() => w.Active(a), 30);
        var got = new List<string>(); w.Host.Session.ChatReceived += (i, n, t) => got.Add(n + ":" + t);
        for (int i = 0; i < 9; i++) QuickChat.Send(2, null, a.Session.SendChat);
        w.Run(1);
        Check(got.Count == 5 && got[0] == "Ann:Ready", "the host's chat limit holds for them: " + got.Count);
    }

    static PlayerInfo P(int i, string n, bool loading, int pct) { return new PlayerInfo { Index = i, Name = n, Loading = loading, LoadPercent = pct }; }

    static void WaitText()
    {
        var me = P(0, "Host", false, -1);
        Check(LoadingText.Of(new[] { me, P(1, "Bob", false, -1) }, 0, "hospital") == null, "nobody loads: nothing to say");
        Check(LoadingText.Of(new[] { me, P(1, "Bob", true, 43) }, 0, "hospital") == "The game is paused while Bob is getting the hospital (43%).", "who and how far");
        Check(LoadingText.Of(new[] { me, P(1, "Bob", true, -1), P(2, "", true, 100), P(3, "Cy", true, 0) }, 0, "museum") == "The game is paused while Bob is getting the museum, Player 3 is opening the museum and Cy is getting the museum (0%).", "several, one opening, one unknown");
        Check(LoadingText.Of(new[] { P(1, "Me", true, 5) }, 1, "museum") == null, "not about oneself");
        Check(LoadingText.Percent(0) == 0 && LoadingText.Percent(100) == 100 && LoadingText.Percent(101) == -1 && LoadingText.Percent(-5) == -1 && LoadingText.Percent(long.MaxValue) == -1, "a percentage from the wire is checked");
        Check(CoopText.PlayerState(P(1, "Bob", true, 43)) == "loading 43%" && CoopText.PlayerState(P(1, "Bob", true, 100)).StartsWith("loading (") && CoopText.PlayerState(P(1, "Bob", true, -1)) == "loading", "the player list says it too");
    }

    static void WaitSession()
    {
        var w = new SimWorld("none", 92, 0, o => { o.PackSave = false; o.Place = "museum"; });
        var ann = w.AddClient("Ann"); w.RunUntil(() => w.Active(ann), 30); w.Run(1);
        Check(w.Host.Session.LoadingWait == null && ann.Session.LoadingWait == null, "everybody plays: nothing to say");
        w.Host.Game.PadBytes = 8 * 1024 * 1024;
        var bob = w.AddClient("Bob");
        var seen = new List<int>(); string host = null, other = null, self = null;
        w.RunUntil(() =>
        {
            host = w.Host.Session.LoadingWait ?? host; other = ann.Session.LoadingWait ?? other; self = bob.Session.LoadingWait ?? self;
            var p = ann.Session.Players.FirstOrDefault(x => x.Name == "Bob");
            if (p != null && p.LoadPercent >= 0) seen.Add(p.LoadPercent);
            return w.Active(bob);
        }, 60);
        Check(host != null && host.Contains("paused while Bob") && other != null && other.Contains("paused while Bob") && other.Contains("museum"), "the host and the other player see who loads: " + other);
        Check(self == null, "the player who loads has their own progress");
        Check(seen.Count > 0 && seen.All(p => p >= 0 && p <= 100) && seen.SequenceEqual(seen.OrderBy(x => x)), "the other player sees the percentage rise");
        w.Run(2);
        Check(w.Host.Session.LoadingWait == null && ann.Session.LoadingWait == null && ann.Session.Players.All(p => p.LoadPercent == -1) && !ann.Game.Paused, "gone when the game goes on");
    }

    static void WaitPlayerPause()
    {
        var w = new SimWorld("none", 93, 0, o => o.PackSave = false);
        var ann = w.AddClient("Ann"); w.RunUntil(() => w.Active(ann), 30); w.Run(1);
        w.Host.Game.Paused = true; w.Run(1);
        w.Host.Game.PadBytes = 4 * 1024 * 1024;
        var bob = w.AddClient("Bob"); string said = null;
        w.RunUntil(() => { said = said ?? w.Host.Session.LoadingWait ?? ann.Session.LoadingWait; return w.Active(bob); }, 60);
        Check(said == null, "a pause a player made is not blamed on the one who loads");
    }
}
