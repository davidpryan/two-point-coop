// The part of the random clicking both games share. See run.sh.
//   <game>.exe <seeds> <frames> [first seed] [-v]        <game>.exe -pictures <folder>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using UnityEngine;
using R = System.Random;

static partial class UiFuzz
{
    static readonly int[][] Screens = { new[] { 1280, 720 }, new[] { 1366, 768 }, new[] { 1600, 900 }, new[] { 1920, 1080 }, new[] { 3440, 1440 }, new[] { 3840, 2160 } };
    static readonly string[] Names = { "Ann", "<size=400>Bob</size>", "Maximilian Featherstoneh", "Åse", "" };

    static R _r; static UiCheckHost _host; static Vector2 _mouse;
    static SimWorld _world; static int _gen; static bool _client;
    static readonly List<string> Trail = new List<string>();
    static readonly SortedDictionary<string, int> Seen = new SortedDictionary<string, int>(StringComparer.Ordinal);
    static readonly HashSet<string> Pressed = new HashSet<string>();
    static int _clicks;

    static bool Chance(double p) { return _r.NextDouble() < p; }
    static T One<T>(IList<T> l) { return l[_r.Next(l.Count)]; }
    static void Did(string s) { Trail.Add(s); if (Trail.Count > 12) Trail.RemoveAt(0); Ui.Where = s; }

    static int Main(string[] a)
    {
        bool pics = a.Length > 1 && a[0] == "-pictures"; string to = pics ? Path.GetFullPath(a[1]) : null;
        int seeds = a.Length > 0 && !pics ? int.Parse(a[0]) : 20, frames = a.Length > 1 && !pics ? int.Parse(a[1]) : 1500, first = a.Length > 2 && a[2][0] != '-' ? int.Parse(a[2]) : 1;
        string dir = Path.Combine(Path.GetTempPath(), "ui-check-" + System.Diagnostics.Process.GetCurrentProcess().Id);
        Directory.CreateDirectory(dir); Directory.SetCurrentDirectory(dir);
        try
        {
            Setup(dir);
            if (pics) { Pictures(to); return 0; }
            for (int s = first; s < first + seeds; s++) { try { Run(s, frames); } catch (Exception ex) { Problem(s, -1, "the check itself: " + ex); } }
            BotCheck();
        }
        finally { Directory.SetCurrentDirectory("/"); try { Directory.Delete(dir, true); } catch (Exception) { } }
        if (seeds * frames >= 20000 && !Pressed.Contains("Host address")) Problem(0, 0, "no text box was ever pressed");
        foreach (var k in Seen.OrderByDescending(x => x.Value).Take(25)) Console.WriteLine("  " + k.Value + "x " + k.Key);
        if (Array.IndexOf(a, "-v") >= 0) Console.WriteLine("pressed: " + string.Join(" | ", Pressed.OrderBy(x => x, StringComparer.Ordinal).ToArray()));
        Console.WriteLine("ui-check " + Which + ": " + (Seen.Count == 0 ? "OK" : "FAILED, " + Seen.Count + " kind(s) of problem") + " (" + seeds + " runs of " + frames + " frames, " + _clicks + " clicks on " + Pressed.Count + " different buttons and boxes)");
        return Seen.Count == 0 ? 0 : 1;
    }

    /// <summary>The parts of the window as SVG files, over a plain green ground.</summary>
    static void Pictures(string to)
    {
        _r = new R(3); Ui.Between = null; Directory.CreateDirectory(to);
        foreach (bool live in new[] { false, true }) foreach (string part in live ? new[] { "window", "settings", "chat", "closed" } : new[] { "window", "help", "settings" })
        {
            Screen.width = 1920; Screen.height = 1080; Scene(live); foreach (string p in new[] { "nochat", "closed" }) _host.Show(p); Idle();
            if (part != "closed" && part != "chat") _host.Show("window"); Idle(); _host.Show(part); for (int i = 0; i < 8; i++) Idle();
            Ui.Picture = new System.Text.StringBuilder(); Idle(); string svg = Ui.Picture.ToString(); Ui.Picture = null;
            File.WriteAllText(Path.Combine(to, Which.ToLowerInvariant() + (live ? "-session-" : "-menu-") + part + ".svg"), "<svg xmlns='http://www.w3.org/2000/svg' width='1920' height='1080' font-family='Arial, Liberation Sans' xml:space='preserve'><rect width='1920' height='1080' fill='#5d8a63'/>\n" + svg + "</svg>");
        }
    }

    static void Problem(int seed, int frame, string what)
    {
        int n, at = what.IndexOf("   [", StringComparison.Ordinal); string kind = at < 0 ? what : what.Substring(0, at);   // without what the player did
        Seen.TryGetValue(kind, out n); Seen[kind] = n + 1;
        if (n == 0 && Seen.Count <= 12) Console.WriteLine("seed " + seed + " frame " + frame + ": " + what + "\n    after: " + string.Join(" > ", Trail.ToArray()));
    }

    static void Resize() { var s = One(Screens); Screen.width = s[0]; Screen.height = s[1]; Did("screen " + s[0] + "x" + s[1]); }

    static List<LanGame> SomeGames() { return Enumerable.Range(0, _r.Next(8)).Select(i => new LanGame { Name = One(Names), Port = 7777, Players = _r.Next(5), MaxPlayers = 4, Password = Chance(0.3), ModVersion = Chance(0.8) ? "0.1.0" : "0.0.9", Address = IPAddress.Parse("192.168.100." + (200 + i)) }).ToList(); }
    static List<KeyValuePair<string, string>> SomeAddresses() { return Enumerable.Range(0, _r.Next(5)).Select(i => new KeyValuePair<string, string>(One(new[] { "This network", "Tailscale", "ZeroTier" }), "192.168.100." + (200 + i) + ":7777")).ToList(); }
    const string NoPort = "Players outside your network cannot reach you: the router did not open the port. Forward TCP 7777 to this computer, or use Tailscale.";
    static readonly string[] Copied = { "", "10.0.0.5", "http://bad address/", "10.0.0.5:9000" };

    static void PlayersComeAndGo()
    {
        if (_world == null) return;
        if (_world.Clients.Count < 3) { _world.AddClient(One(Names), "k" + _r.Next(99)); Did("a player joins"); }
        else if (!_client && Chance(0.5)) { _world.Hub.Drop(_world.Clients[0].End); _world.Clients.RemoveAt(0); Did("a player drops"); }
    }

    /// <summary>A session of the kind the player asked for (null: hosting before a save is loaded, or a host that never answers).</summary>
    static CoopSession NewSession(CoopController ctl)
    {
        _world = null;
        if (ctl.Mode == CoopMode.Off || Chance(0.15)) return null;
        _world = new SimWorld("", _r.Next(1000)); _client = ctl.Mode == CoopMode.Join;
        for (int i = _client ? 1 + _r.Next(3) : _r.Next(4); i > 0; i--) _world.AddClient(One(Names), "k" + i);
        if (Chance(0.7)) _world.Run(3);
        Did(ctl.Mode + " with " + _world.Clients.Count);
        return _client ? _world.Clients[0].Session : _world.Host.Session;
    }

    /// <summary>The bot's check (expect-ui) from start to end; what must be there of it.</summary>
    static void BotParts(bool live, Action frame)
    {
        var c = new UiCheck(_host); string r = null;
        for (int i = 0; i < 600 && r == null; i++) { r = c.Step(Time.realtimeSinceStartup); frame(); }
        if (r == null || r.Length > 0) Problem(0, 0, "the bot's check: " + (r ?? "never ended") + " " + Ui.Where);
        if (live && !c.Done.Contains("nochat")) Problem(0, 0, "the bot's check never reached the chat");
    }
    static CoopSession Lobby() { _world = new SimWorld("", 5); foreach (string n in new[] { "Bob", "Maximilian Featherstoneh", "Ann" }) _world.AddClient(n, "k" + n); _world.Run(5); return _world.Host.Session; }
    static List<LanGame> LobbyGames() { return new List<LanGame> { new LanGame { Name = "Bob", Port = 7777, Players = 2, MaxPlayers = 4, Password = true, ModVersion = "0.1.0", Address = IPAddress.Parse("192.168.1.20") }, new LanGame { Name = "Maximilian", Port = 7777, Players = 1, MaxPlayers = 4, ModVersion = "0.0.9", Address = IPAddress.Parse("192.168.1.31") } }; }
    static CoopSession FullLobby() { _world = new SimWorld("", 5); for (int i = 0; i < 3; i++) _world.AddClient("WWWWWWWWWWWWWWWWWWWWWWWW", "k" + i); _world.Run(5); return _world.Host.Session; }
}
