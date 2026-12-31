// What is drawn in the world: smooth cursors, requests the host has not answered yet, rooms other players are editing.
using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using PlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

static class WorldMarksTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[world] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        try { Steady(); Uneven(); Idle(); Snaps(); Names(); Waiting(); Refusals(); NoAnswer(); Reload(); Unplaced(); Signs(); LocksToEveryone(); SaidByPlayers(); Quiet(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "WORLD MARKS PASSED" : "WORLD MARKS: " + failed + " FAILED");
        return failed;
    }

    static float X(CursorSmoother c, double now) { float x, y, z; return c.TryGet(1, now, out x, out y, out z) ? x : float.NaN; }
    static bool Is(float a, double b) { return Math.Abs(a - b) < 0.01; }

    // ---- cursors

    static void Steady()
    {
        var c = new CursorSmoother();
        Check(float.IsNaN(X(c, 0)), "nothing arrived: nothing to draw");
        float prev = float.NaN, most = 0; bool back = false;
        for (int f = 0; f <= 120; f++)   // 2 s at 60 frames, 10 arrivals a second, 1 unit each
        {
            double t = f / 60.0;
            if (f % 6 == 0) c.Report(1, f / 6, 0, 0, t);
            float x = X(c, t);
            if (f > 30) { most = Math.Max(most, x - prev); back |= x < prev; }
            prev = x;
        }
        Check(!back && most < 0.2, "a steady move is drawn in even steps (largest " + most + " of 1 per arrival)");
        Check(Is(X(c, 2.0), 18), "a fifth of a second behind: " + X(c, 2.0));
        Check(Is(X(c, 2.2), 20) && Is(X(c, 9), 20), "then exactly at the last spot, never past it");
    }

    static void Uneven()
    {
        var r = new Random(5); var c = new CursorSmoother();
        double next = 0; float x = 0, prev = 0, lo = 0, most = 0; bool outside = false;
        for (int f = 0; f < 3000; f++)
        {
            double t = f / 60.0;
            if (t >= next)
            {
                x += (float)(r.NextDouble() * 4 - 2); next = t + 0.05 + r.NextDouble() * 0.15; c.Report(1, x, 0, 0, t);
                if (f == 0) prev = x;
            }
            float d = X(c, t);
            most = Math.Max(most, Math.Abs(d - prev)); prev = d; lo = Math.Max(lo, Math.Abs(d));
            outside |= float.IsNaN(d);
        }
        Check(!outside && most <= 0.9f, "late and early arrivals: no jump between frames (largest step " + most + ", arrivals up to 2 apart)");
        // several at once after a stall
        c = new CursorSmoother(); c.Report(1, 0, 0, 0, 0); c.Report(1, 0.5f, 0, 0, 0.1);
        for (int i = 1; i <= 40; i++) c.Report(1, i * 0.25f, 0, 0, 1.0);
        prev = X(c, 1.0); most = 0;
        for (int f = 1; f <= 30; f++) { float d = X(c, 1.0 + f / 60.0); most = Math.Max(most, d - prev); prev = d; }
        Check(Is(X(c, 1.0), 0.5) && most < 1 && Is(prev, 10), "a burst after a stall glides to the newest spot (largest step " + most + ")");
    }

    static void Idle()
    {
        var c = new CursorSmoother();
        c.Report(1, 5, 0, 0, 0); bool moved = false;
        for (int s = 1; s <= 60; s++) { c.Report(1, 5, 0, 0, s); for (int k = 0; k < 10; k++) moved |= X(c, s + k / 10.0) != 5; }
        Check(!moved, "a still cursor does not drift");
        c.Report(1, 7, 0, 0, 60.9);
        Check(Is(X(c, 60.9), 5) && Is(X(c, 61.0), 6) && Is(X(c, 61.1), 7), "the first move after standing still starts from there: " + X(c, 60.9) + ", " + X(c, 61.0) + ", " + X(c, 61.1));
    }

    static void Snaps()
    {
        var c = new CursorSmoother();
        c.Report(1, 0, 0, 0, 0); c.Report(1, 1, 0, 0, 0.1); c.Report(1, 100, 0, 0, 0.2);
        Check(X(c, 0.2) == 100, "a large jump is not a flight across the screen");
        c.Report(1, 101, 0, 0, 0.3 + CursorSmoother.GapSeconds);
        Check(X(c, 0.3 + CursorSmoother.GapSeconds) == 101, "after a long silence it starts again at the new spot");
        c.Report(1, 102, 0, 0, 1); Check(X(c, 1) == 102, "a clock that went back starts again");
        c.Report(1, float.NaN, 0, 0, 1.1); Check(float.IsNaN(X(c, 1.1)), "unusable numbers: nothing drawn");
        c.Report(1, 1, 0, 0, 2); c.Report(2, 1, 0, 0, 2); c.Forget(1); Check(c.Count == 1 && float.IsNaN(X(c, 2)), "a player who left is forgotten");
        c.Clear(); Check(c.Count == 0, "cleared");
    }

    // ---- requests

    static void Names()
    {
        Check(RequestMarks.Name("Bench", "place item") == "Bench" && RequestMarks.Name(null, "sell item") == "Sell item" && RequestMarks.Name("", "") == "Request", "the thing's name, else the action's");
        Check(RequestMarks.Name("Ann Lee\u0001GP's Office", "x") == "Ann Lee" && RequestMarks.Name("<!-Missing Translation []-!>", "build room") == "Build room" && RequestMarks.Name("a\n<b>c", "") == "A bc", "one plain line");
    }

    static bool Spot(PlayerAction a, out float x, out float y, out float z)
    {
        x = y = z = 0; string v;
        if (!a.Args.TryGetValue("at", out v)) return false;
        x = float.Parse(v, System.Globalization.CultureInfo.InvariantCulture); return true;
    }
    static RequestMarks Marks() { return new RequestMarks(Spot, a => RequestMarks.Name(a.Get("nm"), CoopText.Label(a))); }

    static SimWorld Two(string net, out SimWorld.Member a, out RequestMarks marks, Action<SessionOptions> tune = null)
    {
        var w = new SimWorld(net, 91, 0, tune);
        var m = a = w.AddClient("Ann");
        w.RunUntil(() => w.Active(m) && w.Host.Session.ActivePlayers.Count == 1, 40);
        w.Run(1);
        var r = marks = Marks();
        m.Session.ActionRefused += (x, why) => r.Refused(m.Session, x, why, w.Hub.Now);
        return w;
    }
    static PlayerAction Send(SimWorld.Member m, ActionKind k, params string[] kv)
    {
        var a = new PlayerAction { Kind = k };
        for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
        m.Game.Local(a); return a;
    }
    /// <summary>Runs step by step as the drawing would; returns the labels seen, each once, in order.</summary>
    static List<string> Watch(SimWorld w, SimWorld.Member m, RequestMarks r, double seconds, Action each = null)
    {
        var seen = new List<string>(); double end = w.Hub.Now + seconds;
        while (w.Hub.Now < end)
        {
            w.Step(); r.Update(m.Session, w.Hub.Now);
            for (int i = 0; i < r.Count; i++) if (!seen.Contains(r[i].Label)) seen.Add(r[i].Label);
            if (r.Line.Length > 0 && !seen.Contains(r.Line)) seen.Add(r.Line);
            if (each != null) each();
        }
        return seen;
    }

    static void Waiting()
    {
        SimWorld.Member a; RequestMarks r;
        var w = Two("none", out a, out r);
        Send(a, ActionKind.BuildRoom, "kind", "gp", "at", "10", "nm", "GP's Office");
        Check(a.Session.WaitingRequests == 1, "the session says one is waiting");
        var seen = Watch(w, a, r, 2);
        Check(seen.Count == 0 && a.Game.Rooms.Count == 1 && a.Session.WaitingRequests == 0, "a fast link shows nothing: " + string.Join(", ", seen.ToArray()));

        w = Two("none", out a, out r); w.SetNet(0.5, 0, 0, 0);
        double sent = w.Hub.Now, first = -1, gone = -1; int rooms = a.Game.Rooms.Count;
        Send(a, ActionKind.BuildRoom, "kind", "gp", "at", "10", "nm", "GP's Office");
        bool gap = false;
        seen = Watch(w, a, r, 3, () =>
        {
            if (r.Count > 0) { if (first < 0) first = w.Hub.Now - sent; if (r[0].X != 10 || r[0].Refused) gap = true; }
            else if (first >= 0 && gone < 0) { gone = w.Hub.Now; gap |= a.Game.Rooms.Count == rooms; }
        });
        Check(seen.SequenceEqual(new[] { "GP's Office: waiting for the host" }), "a slow link: one marker with its name: " + string.Join(", ", seen.ToArray()));
        Check(first >= 0.25 && first < 0.35, "after a quarter of a second (" + first + ")");
        Check(gone > 0 && !gap, "it stays at its spot until the room is there, then goes");

        // bookkeeping the player did not ask for
        Send(a, ActionKind.EditLock, "room", a.Game.Rooms.Keys.First().ToString(), "on", "1", "at", "4");
        Check(Watch(w, a, r, 3).Count == 0, "an edit lock is not shown as a request");

        // many at one spot, and very many
        for (int i = 0; i < 3; i++) Send(a, ActionKind.BuildRoom, "kind", "gp", "at", "20");
        int most = 0; Watch(w, a, r, 0.6, () => most = Math.Max(most, r.Count));
        Check(most == 1, "one marker per spot (" + most + ")");
        for (int i = 0; i < 20; i++) Send(a, ActionKind.BuildRoom, "kind", "gp", "at", (i * 5).ToString());
        most = 0; Watch(w, a, r, 0.6, () => most = Math.Max(most, r.Count));
        Check(most == RequestMarks.MaxShown, "at most " + RequestMarks.MaxShown + " markers (" + most + ")");
        a.Session.Dispose(); r.Update(null, w.Hub.Now); Check(r.Count == 0 && r.Line == "", "left: nothing stays");
    }

    static void Refusals()
    {
        foreach (double lag in new[] { 0.0, 0.5 })
        {
            SimWorld.Member a; RequestMarks r;
            var w = Two("none", out a, out r); w.SetNet(lag, 0, 0, 0);
            Send(a, ActionKind.RoomSetting, "room", "999", "at", "7", "nm", "Bench");
            double from = -1, to = -1;
            var seen = Watch(w, a, r, 6, () => { if (r.Count > 0 && r[0].Refused) { if (from < 0) from = w.Hub.Now; to = w.Hub.Now; if (r[0].X != 7) from = 1e9; } });
            var want = lag == 0 ? new[] { "Bench: refused by the host" } : new[] { "Bench: waiting for the host", "Bench: refused by the host" };
            Check(seen.SequenceEqual(want), "refused with " + lag + " s one way: " + string.Join(", ", seen.ToArray()));
            Check(from > 0 && to - from > 2.2 && to - from < 2.7 && r.Count == 0, "shown briefly at the spot, then gone (" + (to - from) + " s)");
        }
        SimWorld.Member b; RequestMarks q;
        var v = Two("none", out b, out q);
        for (int i = 0; i < 100; i++) q.Refused(b.Session, new PlayerAction { Kind = ActionKind.PlaceItem, RequestId = 1000 + i, Args = { { "at", (i * 3).ToString() } } }, "x", v.Hub.Now);
        Check(q.Count == RequestMarks.MaxShown && q[0].X == 297, "a flood of refusals keeps the newest few");
        q.Clear(); q.Refused(b.Session, new PlayerAction { Kind = ActionKind.FireStaff, RequestId = 1, Args = { { "at", "1" } } }, "already leaving", v.Hub.Now);
        q.Refused(b.Session, new PlayerAction { Kind = ActionKind.FireStaff, RequestId = 2 }, "no", v.Hub.Now);
        q.Update(b.Session, v.Hub.Now);
        Check(q.Count == 0, "a refusal nobody is told about, or without a spot: no marker");
    }

    static void NoAnswer()
    {
        SimWorld.Member a; RequestMarks r;
        var w = Two("none", out a, out r, o => { o.ActionSeconds = 2; o.SilenceSeconds = 0; });
        w.Hub.HostEnd.Tamper = d => { Message m; try { m = Protocol.Decode(d); } catch (Exception) { return d; } return m.Type == MsgType.Game && (m.Text == Wire.ActAns || m.Text == Wire.ActDone) ? Wire.Encode("nothing", new Dictionary<string, string>()) : d; };
        Send(a, ActionKind.BuildRoom, "kind", "gp", "at", "3", "nm", "Ward");
        bool hole = false; double sent = w.Hub.Now; bool refused = false;
        var seen = Watch(w, a, r, 7, () => { refused |= r.Count > 0 && r[0].Refused; if (!refused && w.Hub.Now - sent > 0.4 && r.Count == 0) hole = true; });
        Check(seen.SequenceEqual(new[] { "Ward: waiting for the host", "Ward: no answer from the host" }) && !hole, "asked twice: one marker all the while, then no answer: " + string.Join(", ", seen.ToArray()));
    }

    static void Reload()
    {
        SimWorld.Member a; RequestMarks r;
        var w = Two("none", out a, out r); w.SetNet(0.5, 0, 0, 0);
        w.Host.Session.Resync(1); w.Run(0.3);
        Send(a, ActionKind.BuildRoom, "kind", "gp", "at", "3");
        Watch(w, a, r, 0.1); bool stale = false;
        Watch(w, a, r, 6, () => stale |= !w.Active(a) && (r.Count > 0 || r.Line.Length > 0));
        Check(!stale && r.Count == 0 && a.Session.WaitingRequests == 0, "a reload takes the markers away");
        Send(a, ActionKind.BuildRoom, "kind", "gp", "at", "3"); Watch(w, a, r, 0.4); int before = r.Count;
        w.Host.Session.Dispose(); w.Hub.HostEnd.Dark = true; a.End.Dark = true;
        Watch(w, a, r, 40);
        Check(before == 1 && a.Session.State == ClientState.Closed && r.Count == 0 && r.Line == "", "a lost connection too");
    }

    static void Unplaced()
    {
        SimWorld.Member a; RequestMarks r;
        var w = Two("none", out a, out r); w.SetNet(0.4, 0, 0, 0);
        Send(a, ActionKind.BuildRoom, "kind", "gp");
        Check(Watch(w, a, r, 3).Count == 0, "without a spot and under a second: nothing");
        w.SetNet(0.8, 0, 0, 0);
        Send(a, ActionKind.BuildRoom, "kind", "gp"); w.Run(0.3); Send(a, ActionKind.BuildRoom, "kind", "gp");
        var seen = Watch(w, a, r, 4);
        Check(seen.SequenceEqual(new[] { "Waiting for the host: 1 request", "Waiting for the host: 2 requests" }) && r.Line == "", "one quiet line with the number: " + string.Join(", ", seen.ToArray()));
        var h = Marks(); h.Update(w.Host.Session, w.Hub.Now); Check(h.Count == 0 && h.Line == "" && w.Host.Session.WaitingRequests == 0, "the host never waits");
    }

    // ---- who is editing

    static void Signs()
    {
        int asked = 0; bool have = true;
        var e = new EditSigns((long room, out float x, out float y, out float z) => { asked++; x = room; y = z = 0; if (room == 13) throw new InvalidOperationException(); return have; });
        e.Set(new[] { new PlayerInfo { Index = 0, Name = "Me", EditRoom = 5 }, new PlayerInfo { Index = 1, Name = "Alice", EditRoom = 7 }, new PlayerInfo { Index = 2, Name = "", EditRoom = 7 }, new PlayerInfo { Index = 3, Name = "Dan", EditRoom = 9, Loading = true } }, 0);
        e.Update(1);
        Check(e.Count == 2 && e[0].Text == "Alice is editing" && e[0].HasSpot && e[0].X == 7 && e[0].Player == 1 && e[0].Row == 0 && e[1].Text == "Player 3 is editing" && e[1].Row == 1, "others in the game, not this player, one line each");
        asked = 0; for (int f = 0; f < 60; f++) e.Update(1 + f / 60.0); Check(asked == 2, "rooms are looked up twice a second, not every frame (" + asked + ")");
        have = false; e.Update(3); Check(!e[0].HasSpot, "a room this copy does not have is not drawn");
        have = true; e.Set(new[] { new PlayerInfo { Index = 1, Name = "Alice", EditRoom = 8 } }, 0); e.Update(3.01); Check(e.Count == 1 && e[0].X == 8 && e[0].Row == 0, "another room at once");
        e.Set(new[] { new PlayerInfo { Index = 1, Name = "<b>Al", EditRoom = 13 } }, 0); e.Update(3.02); Check(!e[0].HasSpot && e[0].Text.IndexOf('<') < 0, "a failed look-up draws nothing; no markup");
        e.Set(null, 0); Check(e.Count == 0, "session over");
    }

    static long Editing(SimWorld.Member m, int who) { var p = m.Game.LastCursors == null ? null : m.Game.LastCursors.FirstOrDefault(x => x.Index == who); return p == null ? -1 : p.EditRoom; }


    static void Lie(SimWorld.Member m, string er)
    {
        m.End.Tamper = d => { Message x; try { x = Protocol.Decode(d); } catch (Exception) { return d; } if (x.Type != MsgType.Game || x.Text != Wire.Cursor) return d; var v = new Dictionary<string, string>(x.Values); v["er"] = er; return Wire.Encode(Wire.Cursor, v); };
    }

    static void LocksToEveryone()
    {
        var w = new SimWorld("good-wifi", 92);
        Func<int, long> holds = i => w.Host.Game.Locks.RoomOf(i);
        w = new SimWorld("good-wifi", 92, 0, o => o.EditRoomOf = i => holds(i));
        var a = w.AddClient("Ann"); var b = w.AddClient("Bob");
        w.RunUntil(() => w.Clients.All(x => w.Active(x)) && w.Host.Session.ActivePlayers.Count == 2, 40);
        Send(w.Host, ActionKind.BuildRoom, "kind", "gp"); w.Run(2);
        int room = w.Host.Game.Rooms.Keys.First(), ai = a.Session.LocalIndex, h;
        Send(a, ActionKind.EditLock, "room", room.ToString(), "on", "1"); w.Run(1.5);
        Check(Editing(w.Host, ai) == room && Editing(b, ai) == room, "the lock reaches the host's list and the other client");
        var c = w.AddClient("Cat"); w.RunUntil(() => w.Active(c), 30); w.Run(1.5);
        Check(Editing(c, ai) == room, "and a player who joins later");
        Lie(b, room.ToString()); w.Run(2); Check(Editing(c, b.Session.LocalIndex) == 0, "a player cannot claim a room it has no lock for");
        Send(a, ActionKind.EditLock, "room", room.ToString(), "on", "0"); w.Run(1.5);
        Check(Editing(b, ai) == 0 && Editing(w.Host, ai) == 0, "released: gone everywhere");
        w.Host.Game.Locks.TryAcquire(room, 0, out h); w.Run(1.5); Check(Editing(b, 0) == room && Editing(c, 0) == room, "the host's own edit shows too");
    }

    static void SaidByPlayers()
    {
        var w = new SimWorld("good-wifi", 93);
        var a = w.AddClient("Ann"); var b = w.AddClient("Bob");
        w.RunUntil(() => w.Clients.All(x => w.Active(x)) && w.Host.Session.ActivePlayers.Count == 2, 40);
        int ai = a.Session.LocalIndex;
        a.Game.Cursor = new PlayerInfo { CursorX = 1, EditRoom = 1099511627776L }; w.Host.Game.Cursor = new PlayerInfo { CursorX = 1, EditRoom = 12 }; w.Run(2);
        Check(Editing(b, ai) == 1099511627776L && Editing(w.Host, ai) == 1099511627776L && Editing(b, 0) == 12, "a game without locks: each player says it");
        foreach (string bad in new[] { "-5", "99999999999999999999999", "1e9", " 7", "x<b>", "", new string('9', 5000) }) { Lie(a, bad); w.Run(1.5); Check(Editing(b, ai) == 0 && Editing(w.Host, ai) == 0, "rubbish is no room: " + (bad.Length > 30 ? "5000 digits" : "\"" + bad + "\"")); }
    }

    /// <summary>Drawing asks these every frame: with nothing or a few things to show they must not make garbage.</summary>
    static void Quiet()
    {
        SimWorld.Member a; RequestMarks r;
        var w = Two("none", out a, out r); w.SetNet(5, 0, 0, 0);
        Send(a, ActionKind.BuildRoom, "kind", "gp", "at", "3"); Send(a, ActionKind.BuildRoom, "kind", "gp"); w.Run(1.5);
        double t = w.Hub.Now; r.Update(a.Session, t);
        var c = new CursorSmoother(); for (int i = 0; i < 5; i++) c.Report(1, i, 0, 0, t + i / 10.0);
        var e = new EditSigns((long room, out float x, out float y, out float z) => { x = y = z = 0; return true; });
        e.Set(new[] { new PlayerInfo { Index = 1, Name = "Al", EditRoom = 2 } }, 0);
        GC.Collect(); int g = GC.CollectionCount(0); float sum = 0;
        for (int i = 0; i < 1000000; i++) { r.Update(a.Session, t); e.Update(t + i * 0.001); float x, y, z; c.TryGet(1, t + 0.3, out x, out y, out z); sum += x + e[0].X + r[0].X; }
        Check(GC.CollectionCount(0) - g <= 2 && r.Count == 1 && r.Line.Length > 0 && sum > 0, "a million drawn frames make no garbage (" + (GC.CollectionCount(0) - g) + " collections)");
    }
}
