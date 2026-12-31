// Seeing and helping each other: what each player is doing, arrows to spots off screen, ping lines, the "look" key's memory,
// and the host removing a player.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using PlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

static class PresenceTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[presence] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        try { Words(); Tracker(); Notes(); Confirm(); Edge(); EdgeCamera(); EdgeSpread(); Ids(); Relay(); IdleTraffic(); Remove(); RemoveWhileLoading(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "PRESENCE PASSED" : "PRESENCE: " + failed + " FAILED");
        return failed;
    }

    static void Words()
    {
        Check(PresenceText.Of(PresenceKind.EditRoom, "GP's Office") == "editing the GP's Office", "editing a room");
        Check(PresenceText.Of(PresenceKind.PlaceItem, "Bench") == "placing a Bench" && PresenceText.Of(PresenceKind.MoveItem, "Oak Table") == "moving an Oak Table", "placing and moving an item");
        Check(PresenceText.Of(PresenceKind.EditRoom, null) == "editing a room" && PresenceText.Of(PresenceKind.PlaceItem, "") == "placing an item" && PresenceText.Of(PresenceKind.BuildRoom, "Ward") == "building a Ward", "unknown names");
        Check(PresenceText.Of(PresenceKind.Menu, "in the staff menu") == "in the staff menu" && PresenceText.Of(PresenceKind.None, "x") == "", "a menu, nothing");
        string bad = PresenceText.Clean("  a\r\n\tb <size=99>\u202Ec\u0000 \uD83D\uDE00 " + new string('x', 5000));
        Check(bad.StartsWith("a b size=99c ") && bad.Length <= PresenceText.MaxLength && !bad.Any(c => c == '<' || c == '\u202E' || char.IsControl(c) || char.IsSurrogate(c)), "text from the wire is one short plain line: " + bad);
        Check(PresenceText.Clean(null) == "" && PresenceText.Clean(new string(' ', 50)) == "", "empty text");
        var p = new PlayerInfo { Index = 1, Name = "Ann", PingMs = 42, Doing = "in the staff menu" };
        Check(CoopText.Row(p, 0) == "2  Ann   42 ms   active   in the staff menu", "player row: " + CoopText.Row(p, 0));
        Check(PresenceText.CursorLabel(p) == "Ann (in the staff menu)", "cursor label");
        p.Held = "Bench"; Check(PresenceText.CursorLabel(p) == "Ann [Bench]", "what is held comes first at the cursor");
        p.Loading = true; Check(!CoopText.Row(p, 0).Contains("staff menu"), "a loading player only shows the loading");
        Check(!PresenceText.HasSpot(new PlayerInfo()) && !PresenceText.HasSpot(p) && PresenceText.HasSpot(new PlayerInfo { CursorX = 1 }) && !PresenceText.HasSpot(new PlayerInfo { CursorX = float.NaN }), "a spot to go to");
    }

    static void Tracker()
    {
        var t = new PresenceTracker();
        t.Input(0); t.Report("placing a Bench");
        Check(t.Current(0) == "placing a Bench", "shown at once");
        t.Report("in the staff menu"); Check(t.Current(0.5) == "placing a Bench" && t.Current(1.1) == "in the staff menu", "at most one change a second");
        Check(t.Current(119) == "in the staff menu" && t.Current(120) == PresenceText.Away, "away after two minutes without input");
        t.Input(120.2); Check(t.Current(120.2) == "in the staff menu", "back at once");
        t.Reset(); Check(t.Current(500) == "", "a new session starts empty, not away");
    }

    static void Notes()
    {
        var n = new PingNotes();
        Check(n.Add(1, 1, "Me", 1, 0, 1, 0, "H") == null && n.Latest(0) == null, "our own ping: no line, nothing to look at");
        Check(n.Add(2, 1, "Alice", 5, 0, 6, 1, "H") == "pinged a spot. H to look", "another player's ping");
        Check(n.Add(2, 1, "Alice", 7, 0, 8, 3, "H") == null && n.Latest(3).X == 7, "pinging again soon: no second line, but the look key follows");
        Check(n.Add(3, 1, "Bob", 9, 0, 9, 4, "") == "pinged a spot", "someone else is told apart; no key named when it is off");
        Check(n.Add(2, 1, "Alice", 1, 0, 1, 20, "H") != null, "told again later");
        Check(n.Latest(139) != null && n.Latest(141) == null, "an old ping is forgotten");
        Check(n.Add(2, 1, "Alice", float.NaN, 0, 1, 200, "H") == null && n.Latest(200) == null, "a bad point is ignored");
        n.Add(2, 1, "Alice", 1, 0, 1, 300, "H"); n.Clear(); Check(n.Latest(300) == null, "cleared");
    }

    static void Confirm()
    {
        var c = new ConfirmClick();
        Check(!c.Click("1|Ann", 10) && c.Armed("1|Ann", 10.1) && !c.Armed("1|Bob", 10.1), "first click arms that player only");
        Check(!c.Click("1|Ann", 10.2), "a double click does not confirm");
        Check(c.Click("1|Ann", 11) && !c.Armed("1|Ann", 11), "second click confirms once");
        c.Click("1|Ann", 20); Check(!c.Click("1|Ann", 26), "too late: it arms again");
        Check(!c.Click("1|Bob", 27), "another player needs their own two clicks");
    }

    static bool Near(float a, float b, float tol = 0.6f) { return Math.Abs(a - b) <= tol; }

    static void Edge()
    {
        var p = EdgeArrows.Place(100, 200, 5, 1000, 600, 30);
        Check(p.Valid && p.OnScreen && p.X == 100 && p.Y == 200, "on screen: as it is");
        p = EdgeArrows.Place(5000, 300, 5, 1000, 600, 30);
        Check(p.Valid && !p.OnScreen && Near(p.X, 970) && Near(p.Y, 300) && Near(p.Angle, 0), "far right: right edge, pointing right");
        p = EdgeArrows.Place(500, 9000, 5, 1000, 600, 30);
        Check(Near(p.X, 500) && Near(p.Y, 570) && Near(p.Angle, 90), "above: top edge, pointing up");
        p = EdgeArrows.Place(700, 400, -5, 1000, 600, 30);
        Check(p.Valid && !p.OnScreen && p.X < 500 && p.Y < 300, "behind the camera: never on screen, mirrored back (" + p.X + "," + p.Y + ")");
        p = EdgeArrows.Place(500, 300, -5, 1000, 600, 30);
        Check(p.Valid && !p.OnScreen && Near(p.X, 500) && Near(p.Y, 30) && Near(p.Angle, -90), "straight behind: bottom, pointing down");
        p = EdgeArrows.Place(float.PositiveInfinity, float.NegativeInfinity, 0, 1000, 600, 30);
        Check(p.Valid && !p.OnScreen && p.X >= 30 && p.X <= 970 && p.Y >= 30 && p.Y <= 570, "in the camera's plane: still on the edge");
        Check(!EdgeArrows.Place(float.NaN, 0, 1, 1000, 600, 30).Valid && !EdgeArrows.Place(0, 0, 1, 0, 600, 30).Valid, "unusable numbers draw nothing");
        p = EdgeArrows.Place(900, 40, -1, 40, 40, 300);
        Check(p.Valid && p.X >= 0 && p.X <= 40 && p.Y >= 0 && p.Y <= 40, "a margin larger than the window stays inside");
    }

    /// <summary>A pretend camera (tilted down, turned) projecting as Unity does: the arrow must point where the spot really is, in front or behind.</summary>
    static void EdgeCamera()
    {
        var r = new Random(5);
        int behind = 0, wrong = 0, inside = 0;
        const double W = 1920, H = 1080, F = 1500;
        for (int i = 0; i < 4000; i++)
        {
            // camera space: right, up, forward
            double x = r.NextDouble() * 200 - 100, y = r.NextDouble() * 200 - 100, z = r.NextDouble() * 200 - 100;
            if (Math.Abs(z) < 0.5) continue;
            double sx = W / 2 + F * x / z, sy = H / 2 + F * y / z;
            var p = EdgeArrows.Place((float)sx, (float)sy, (float)z, (float)W, (float)H, 34);
            if (p.OnScreen) { inside++; if (z < 0) wrong++; continue; }
            if (z < 0) behind++;
            double a = Math.Atan2(y, x) * 180 / Math.PI, d = Math.Abs(a - p.Angle); if (d > 180) d = 360 - d;
            bool onEdge = Near(p.X, 34, 1) || Near(p.X, 1886, 1) || Near(p.Y, 34, 1) || Near(p.Y, 1046, 1);
            if (d > 0.5 || !onEdge) wrong++;
        }
        Check(behind > 1000 && inside > 50 && wrong == 0, "arrows point to the spot for " + behind + " points behind the camera and the rest (" + wrong + " wrong)");
    }

    static void EdgeSpread()
    {
        var placed = new List<EdgePoint>();
        var a = EdgeArrows.Spread(EdgeArrows.Place(5000, 300, 5, 1000, 600, 30), placed, 600, 160, 24);
        var b = EdgeArrows.Spread(EdgeArrows.Place(5000, 302, 5, 1000, 600, 30), placed, 600, 160, 24);
        var c = EdgeArrows.Spread(EdgeArrows.Place(5000, 301, 5, 1000, 600, 30), placed, 600, 160, 24);
        var ys = new[] { a.Y, b.Y, c.Y }.OrderBy(v => v).ToArray();
        Check(placed.Count == 3 && ys[1] - ys[0] >= 23.9 && ys[2] - ys[1] >= 23.9, "three players the same way: names do not overlap");
        var l = EdgeArrows.Spread(EdgeArrows.Place(-5000, 300, 5, 1000, 600, 30), placed, 600, 160, 24);
        Check(Near(l.Y, 300), "the other side is left alone");
    }

    static void Ids()
    {
        var l = new RemovedPlayers();
        string i1 = new string('a', 32), i2 = new string('b', 32);
        var e = l.Add("Ann", "", "", i1, "run1");
        Check(l.Find("Zed", "", "", i1, "run9") == e, "the same installation under another name, game restarted");
        Check(l.Find("Zed", "", "", "", "run1") == e, "the same running game");
        Check(l.Find("Ann", "", "", i2, "run2") == null, "a namesake on another computer is not shut out");
        Check(l.Find("Ann", "", "", "", "") == e && l.Find("Bob", "", "", "", "") == null, "no id at all: the name decides");
        Check(l.Allow(e.Id) && !l.Allow(e.Id) && l.Find("Ann", "", "", i1, "run1") == null, "allowed back");
        l.Add("Mal", "steam-mal", "steam-ann", "", "");   // used Ann's key
        Check(l.Find("Ann", "steam-ann", "steam-ann", i2, "r") == null && l.Find("M", "steam-mal", "other", i2, "r") != null, "the account Steam vouches for decides over a claimed key");
        string dir = Path.Combine(Path.GetTempPath(), "coop-id-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string f = Path.Combine(dir, "player-id.txt"), id = InstallId.LoadOrCreate(f);
            Check(InstallId.Valid(id) && InstallId.LoadOrCreate(f) == id, "an installation keeps its id");
            File.WriteAllText(f, "junk;inst=x"); string id2 = InstallId.LoadOrCreate(f);
            Check(InstallId.Valid(id2) && id2 != id && InstallId.LoadOrCreate(f) == id2, "a damaged file is replaced");
            string copy = Path.Combine(dir, "copied-id.txt"); File.Copy(f, copy);
            string id3 = InstallId.LoadOrCreate(copy);
            Check(InstallId.Valid(id3) && id3 != id2 && InstallId.LoadOrCreate(copy) == id3, "a copied mod folder gets its own id");
            Check(InstallId.LoadOrCreate(Path.Combine(dir, "no", "such", "dir")) == "", "nowhere to keep it: none");
        }
        finally { Directory.Delete(dir, true); }
    }

    static void Relay()
    {
        var w = new SimWorld("good-wifi", 71);
        var a = w.AddClient("Ann"); var b = w.AddClient("Bob");
        w.RunUntil(() => w.Clients.All(x => w.Active(x)) && w.Host.Session.ActivePlayers.Count == 2, 40);
        a.Game.Cursor = new PlayerInfo { CursorX = 3, CursorZ = 4, Doing = "editing the GP's Office" };
        w.Host.Game.Cursor = new PlayerInfo { CursorX = 1, Doing = "away" };
        w.Run(3);
        int ai = a.Session.LocalIndex;
        Func<SimWorld.Member, int, string> doing = (m, i) => m.Session.Players.First(p => p.Index == i).Doing;
        Check(doing(w.Host, ai) == "editing the GP's Office" && doing(b, ai) == "editing the GP's Office" && doing(b, 0) == "away", "activities reach the host and the other clients");
        Check(b.Game.LastCursors.Any(p => p.Index == ai && p.Doing == "editing the GP's Office"), "and the game side that draws cursors");
        a.Game.Cursor = new PlayerInfo { CursorX = 3, CursorZ = 4 };
        w.Run(3); Check(doing(b, ai) == "", "finished: cleared");
        // a changed copy sends rubbish: the host cleans it before anybody sees it
        a.End.Tamper = d => { Message m; try { m = Protocol.Decode(d); } catch (Exception) { return d; } if (m.Type != MsgType.Game || m.Text != Wire.Cursor) return d; var v = new Dictionary<string, string>(m.Values); v["do"] = "<size=400>\n\u202Eboo" + new string('z', 3000); return Wire.Encode(Wire.Cursor, v); };
        w.Run(3); string got = doing(b, ai), host = doing(w.Host, ai);
        Check(got.Length > 0 && got.Length <= PresenceText.MaxLength && host == got && got.IndexOf('<') < 0 && got.IndexOf('\n') < 0, "hostile text is cleaned by the host: " + got);
    }

    static void IdleTraffic()
    {
        var w = new SimWorld("none", 72);
        var a = w.AddClient("Ann");
        w.RunUntil(() => w.Active(a) && w.Host.Session.ActivePlayers.Count == 1, 30);
        a.Game.Cursor = new PlayerInfo { CursorX = 3, CursorZ = 4, Doing = "in the staff menu" };
        w.Host.Game.Cursor = new PlayerInfo { CursorX = 3, Doing = "away" };
        w.Run(3);
        int cur = 0, pl = 0;
        a.End.Observe = d => { try { var m = Protocol.Decode(d); if (m.Type == MsgType.Game && m.Text == Wire.Cursor) cur++; } catch (Exception) { } };
        w.Hub.HostEnd.Observe = d => { try { var m = Protocol.Decode(d); if (m.Type == MsgType.Game && m.Text == Wire.Players) pl++; } catch (Exception) { } };
        w.Run(20);
        Check(cur >= 15 && cur <= 21 && pl >= 15 && pl <= 21, "idle players with an activity still send once a second (cursor " + cur + ", list " + pl + " in 20 s)");
    }

    static void Remove()
    {
        string idA = new string('a', 32), idB = new string('b', 32);
        var w = new SimWorld("good-wifi", 73);
        var a = w.AddClient("Ann", "", null, o => { o.RunId = "run-a"; o.InstallId = idA; });
        var b = w.AddClient("Bob", "", null, o => { o.RunId = "run-b"; o.InstallId = idB; });
        w.RunUntil(() => w.Clients.All(x => w.Active(x)) && w.Host.Session.ActivePlayers.Count == 2, 40);
        int ai = a.Session.LocalIndex, h;
        w.Host.Game.Locks.TryAcquire(7, ai, out h);
        var left = new List<string>(); w.Host.Session.PlayerLeft += (i, n) => left.Add(i + "|" + n);
        var said = new List<string>(); b.Session.ChatReceived += (f, n, t) => said.Add(t);
        Check(!w.Host.Session.RemovePlayer(0) && !w.Host.Session.RemovePlayer(3) && !b.Session.RemovePlayer(ai), "not the host itself, not an empty seat, not by a client");
        Check(w.Host.Session.RemovePlayer(ai) && !w.Host.Session.RemovePlayer(ai), "removed once");
        Check(left.SequenceEqual(new[] { ai + "|Ann" }) && w.Host.Game.Locks.HolderOf(7) == -1, "leaves like anybody else: edit locks are free");
        w.Run(4);
        Check(a.RejectedWith == CoopSession.RemovedText && a.ClosedWith == null && a.Session.State == ClientState.Closed, "told why, as a refusal (no automatic reconnect): " + a.RejectedWith);
        Check(said.Any(t => t == "Ann was removed by the host") && w.Active(b) && w.Host.Session.ActivePlayers.Count == 1, "the others are told and play on");
        Check(w.Host.Session.Removed.Count == 1 && w.Host.Session.Removed[0].Name == "Ann", "listed for the host");
        var again = w.AddClient("Totally New", "", null, o => { o.RunId = "run-a2"; o.InstallId = idA; });
        w.RunUntil(() => again.Session.State == ClientState.Closed, 20);
        Check(again.RejectedWith == CoopSession.RemovedRejoinText && w.Host.Session.ActivePlayers.Count == 1, "restarted under another name: refused for good");
        var same = w.AddClient("Ann", "", null, o => { o.RunId = "run-c"; o.InstallId = new string('c', 32); });
        Check(w.RunUntil(() => w.Active(same), 30), "another Ann on another computer may join");
        same.Session.Dispose(); w.Run(1);
        Check(w.Host.Session.AllowBack(w.Host.Session.Removed[0].Id) && w.Host.Session.Removed.Count == 0, "allowed back");
        var back = w.AddClient("Ann", "", null, o => { o.RunId = "run-a3"; o.InstallId = idA; });
        Check(w.RunUntil(() => w.Active(back), 30), "and joins again");
        string d = w.Settled(); Check(d == "", "copies agree afterwards " + d);
    }

    static void RemoveWhileLoading()
    {
        var w = new SimWorld("none", 74, 0, o => o.PackSave = false);
        w.Host.Game.PadBytes = 4 * 1024 * 1024;
        var a = w.AddClient("Ann", "", null, o => o.RunId = "run-a");
        w.RunUntil(() => w.Host.Session.LoadingCount == 1, 20);
        bool paused = w.Host.Game.Paused;
        Check(w.Host.Session.RemovePlayer(1) && w.Host.Session.LoadingCount == 0, "a loading player can be removed");
        w.Run(4);
        Check(a.RejectedWith == CoopSession.RemovedText && !a.Joined, "it stops loading and is told");
        Check(paused && !w.Host.Game.Paused, "the join pause ends");
    }
}
