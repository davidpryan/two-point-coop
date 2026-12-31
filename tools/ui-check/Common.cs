// The part of the random clicking both games share. See run.sh.
//   ui-check-<game>.exe <seeds> <frames> [first seed] [-v]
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
        int seeds = a.Length > 0 ? int.Parse(a[0]) : 20, frames = a.Length > 1 ? int.Parse(a[1]) : 1500, first = a.Length > 2 && a[2][0] != '-' ? int.Parse(a[2]) : 1;
        string dir = Path.Combine(Path.GetTempPath(), "ui-check-" + System.Diagnostics.Process.GetCurrentProcess().Id);
        Directory.CreateDirectory(dir); Directory.SetCurrentDirectory(dir);
        try
        {
            Setup(dir);
            for (int s = first; s < first + seeds; s++) { try { Run(s, frames); } catch (Exception ex) { Problem(s, -1, "the check itself: " + ex); } }
            BotCheck();
        }
        finally { Directory.SetCurrentDirectory("/"); try { Directory.Delete(dir, true); } catch (Exception) { } }
        if (!Pressed.Contains("Host address")) Problem(0, 0, "no text box was ever pressed");
        foreach (var k in Seen.OrderByDescending(x => x.Value).Take(25)) Console.WriteLine("  " + k.Value + "x " + k.Key);
        if (Array.IndexOf(a, "-v") >= 0) Console.WriteLine("pressed: " + string.Join(" | ", Pressed.OrderBy(x => x, StringComparer.Ordinal).ToArray()));
        Console.WriteLine("ui-check " + Which + ": " + (Seen.Count == 0 ? "OK" : "FAILED, " + Seen.Count + " kind(s) of problem") + " (" + seeds + " runs of " + frames + " frames, " + _clicks + " clicks on " + Pressed.Count + " different buttons and boxes)");
        return Seen.Count == 0 ? 0 : 1;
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
    static CoopSession FullLobby() { _world = new SimWorld("", 5); for (int i = 0; i < 3; i++) _world.AddClient("WWWWWWWWWWWWWWWWWWWWWWWW", "k" + i); _world.Run(5); return _world.Host.Session; }
}
