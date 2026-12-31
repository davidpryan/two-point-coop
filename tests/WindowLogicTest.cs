using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>Logic both games' co-op windows and runners share: when to stop reconnecting, text typed into a box of our own, keys and clicks from
/// two sources, line breaks, the game's own keys, and a copy that cannot read its DLC.</summary>
static class WindowLogicTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[window] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try { Reconnect(); Typing(); Characters(); Wrapping(); Sources(); Keys(); Markup(); NoDlc(); Lan(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "WINDOW PASSED" : "WINDOW: " + failed + " FAILED");
        return failed;
    }

    static void Reconnect()
    {
        Func<int, double> d = n => n * 2;
        var p = new ReconnectPolicy();
        var v = p.Closed("no answer", false, false, false, null, 2, d);
        Check(!v.Stop && v.Tell && v.Wait == 2 && p.Attempt == 1 && !p.Reached, "first try failed: said once, tried again");
        for (int i = 0; i < 10; i++) v = p.Closed("no answer", false, false, false, null, 2, d);
        Check(!v.Stop && !v.Tell, "a host never reached may still be loading: no limit, no more notices");
        p.Reset(); p.Joined();
        Check(!p.Closed("link lost", true, false, false, null, 2, d).Stop && !p.Closed("link lost", false, false, false, null, 2, d).Stop, "two tries after a lost link");
        v = p.Closed("link lost", false, false, false, null, 2, d);
        Check(v.Stop && v.Tell && v.Text.Contains("2 tries"), "then it gives up: " + v.Text);
        p.Reset();
        v = p.Closed("wrong password", false, true, false, null, 5, d);
        Check(v.Stop && !v.Tell && v.Text == "wrong password", "a refusal stops at once and is not told twice");
        v = p.Closed("bye", true, false, true, null, 5, d);
        Check(v.Stop && v.Tell && v.Text.Contains("ended"), "the host ended the session: no retry");
        v = p.Closed("could not load", true, false, false, "this copy has no career save", 5, d);
        Check(v.Stop && v.Tell && v.Text.Contains("no career save"), "a save that can never load here: no retry: " + v.Text);
        p.Reset();
        p.Closed("link lost", true, false, false, null, 3, d);
        v = p.Closed("x " + ConnectHelp.NobodyHosting, false, false, false, null, 3, d);
        Check(!v.Stop && !v.Tell && !p.Closed("x " + ConnectHelp.NobodyHosting, false, false, false, null, 3, d).Stop, "a host that restarts its game gets all the tries, without a notice each");
        v = p.Closed("x " + ConnectHelp.NobodyHosting, false, false, false, null, 3, d);
        Check(v.Stop && v.Tell && v.Text.Contains("closed the game"), "a closed host game ends it after the tries: " + v.Text);
        Check(new ReconnectPolicy().Closed("x", true, false, false, null, 0, d).Stop, "retries=0 never tries again");
        // S27-J2: a join whose first try only reached the host on a later attempt, then failed: that failure is shown once
        p = new ReconnectPolicy();
        p.Closed("no answer", false, false, false, null, 5, d); p.Closed("no answer", false, false, false, null, 5, d);
        v = p.Closed("load failed", true, false, false, null, 5, d);
        Check(!v.Stop && v.Tell, "the first failure after the host let this player in is told");
        Check(!p.Closed("load failed", true, false, false, null, 5, d).Tell, "and not again on the next try");
    }

    static void Typing()
    {
        var t = new TextEntry(5);
        t.Insert("ab"); t.Left(); t.Insert('c'); Check(t.Text == "acb" && t.Caret == 2, "typed at the caret");
        t.Backspace(); t.Delete(); t.Delete(); Check(t.Text == "a" && t.Caret == 1, "backspace and delete");
        t.Insert("1\r\n2\u00013456789"); Check(t.Text == "a1234", "pasted: no control characters, cut at the limit: " + t.Text);
        t.Home(); t.Backspace(); t.Left(); t.End(); t.Right(); Check(t.Caret == 5 && t.Text == "a1234", "the caret stays inside");
        t.Text = null; Check(t.Text == "" && t.Caret == 0, "null is empty");
        t.Insert("x\ud83d\ude00"); t.Backspace(); Check(t.Text == "x", "an emoji goes in one step");
        t.Text = "abcd"; t.Insert("\ud83d\ude00"); Check(t.Text == "abcd", "half an emoji never goes in");
        t.Text = "secret"; Check(t.Shown(false, true, false, 40) == "*****" && t.Shown(true, true, true, 40) == "*****|" && t.Shown(true, false, false, 40).TrimEnd() == "secre", "a password shows stars only");
        var l = new TextEntry(300, new string('a', 200) + "END");
        Check(l.Shown(true, false, true, 20).EndsWith("END|") && l.Shown(true, false, true, 20).Length <= 20, "a long text shows the part being typed");
        l.Home(); Check(l.Shown(true, false, true, 20).StartsWith("|a"), "and its start when the caret is there");
    }

    static void Characters()
    {
        Check(KeyChars.Of("A", "a", false) == 'a' && KeyChars.Of("A", "A", true) == 'A' && KeyChars.Of("Space", "Space", false) == ' ', "letters");
        Check(KeyChars.Of("A", "Q", false) == 'q' && KeyChars.Of("Semicolon", "\u00f6", true) == '\u00d6', "the key's own label wins (French, German)");
        Check(KeyChars.Of("Digit2", "2", false) == '2' && KeyChars.Of("Digit2", "2", true) == '@' && KeyChars.Of("Digit2", "\u00e9", true) == '2', "digits");
        Check(KeyChars.Of("Numpad7", "Num 7", false) == '7' && KeyChars.Of("NumpadPeriod", "", false) == '.' && KeyChars.Of("Period", ".", false) == '.' && KeyChars.Of("Semicolon", ";", true) == ':', "an address can be typed");
        Check(KeyChars.Of("F8", "F8", false) == '\0' && KeyChars.Of("LeftShift", "Shift", true) == '\0' && KeyChars.Of(null, null, false) == '\0', "other keys give nothing");
        Check(KeyChars.All().Distinct().Count() == KeyChars.All().Count && KeyChars.All().All(k => KeyChars.Of(k, null, false) != '\0'), "every listed key gives a character");
    }

    static void Wrapping()
    {
        int n;
        Check(TextWrap.Break("one two three", 8, out n) == "one two\nthree" && n == 2, "breaks at a blank");
        Check(TextWrap.Break(new string('x', 20), 8, out n).Split('\n').All(s => s.Length <= 8) && n == 3, "a long word is cut");
        Check(TextWrap.Break("a\nb", 8, out n) == "a\nb" && n == 2 && TextWrap.Break("", 8, out n) == "" && n == 1 && TextWrap.Break(null, 8, out n) == "", "line breaks kept, empty is one line");
        string t = "The host has not allowed you to change prices, loans, marketing or research.";
        string b = TextWrap.Break(t, 30, out n);
        Check(b.Replace('\n', ' ') == t && b.Split('\n').Length == n && b.Split('\n').All(s => s.Length <= 30), "nothing is lost");
    }

    static void Sources()
    {
        string k;
        var p = new InputPick<string>();
        p.Device("a", 0);
        Check(!p.Take(0.05, out k), "a press waits for IMGUI first");
        p.Imgui();
        Check(!p.Take(1, out k) && p.ImguiWorks, "IMGUI saw it: not handled twice");
        p.Device("b", 2); Check(!p.Take(3, out k), "and stays the only source");
        p = new InputPick<string>();
        p.Device("a", 0); p.Device("b", 0.01);
        Check(p.Take(0.2, out k) && k == "a" && p.Take(0.2, out k) && k == "b" && !p.Take(0.2, out k), "IMGUI silent: the device's presses, in order, once each");
        p.Device("c", 1); Check(p.Take(1.05, out k) && k == "c", "with a shorter wait from then on");
        p.Device("d", 2); p.Forget(); Check(!p.Take(9, out k), "forgotten when the box loses the keyboard");
    }

    static void Keys()
    {
        var used = GameKeys.FromJson("{\"path\":\"<Keyboard>/g\"},{\"path\":\"<Mouse>/leftButton\"},{\"path\":\"<Keyboard>/Tab\"}");
        Check(used.SetEquals(new[] { "g", "tab" }) && GameKeys.FromJson(null).Count == 0 && GameKeys.FromJson("<Keyboard>/").Count == 0, "the game's keys from its own list");
        Check(GameKeys.Pick("H", false, used, "J") == "H" && GameKeys.Pick("G", false, used, "Tab", "B") == "B" && GameKeys.Pick("G", false, used, "Tab") == "", "a taken key moves to the next free one");
        Check(GameKeys.Pick("G", true, used, "B") == "G" && GameKeys.Pick("none", true, used, "B") == "", "a key the player chose stays");
    }

    static void Markup()
    {
        string s = CoopText.NoMarkup("<size=400>Bob</size>");
        Check(s.IndexOf('<') < 0 && s.IndexOf('>') < 0 && s.Contains("Bob") && CoopText.NoMarkup(null) == "", "no markup in another player's text");
    }

    static void NoDlc()
    {
        var w = new SimWorld("good-wifi", 58);
        var c = w.AddClient("Una", "", g => g.Dlc = null);
        w.RunUntil(() => c.Session.State == ClientState.Active || c.Session.State == ClientState.Closed, 30);
        Check(c.Session.State == ClientState.Active, "a copy that cannot read its DLC is let in: " + (c.Session.RejectReason ?? "joined"));
        c = w.AddClient("Emil", "", g => g.Dlc = new List<string>());
        w.RunUntil(() => c.Session.State == ClientState.Active || c.Session.State == ClientState.Closed, 30);
        Check(c.Session.State == ClientState.Closed && (c.Session.RejectReason ?? "").Contains("DLC"), "a copy that has none of the host's is told: " + c.Session.RejectReason);
    }

    static void Lan()
    {
        bool on = false; double now = 0; var log = new List<string>();
        var l = new LanGames("museum", 7787, () => on, () => new List<string>(), log.Add, () => now);
        l.StartHost(7471, () => new LanGame { Name = "Mia" }); l.PollHost(); l.PollSearch(7471); l.Search(7471);
        Check(!l.Enabled && !l.Searching && l.Games().Count == 0 && log.Count == 0, "switched off (lan=0, test runs): no answer, no search");
        l.Dispose(); l.Dispose();
    }
}
