using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using PlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

/// <summary>Player-facing UI logic without the game: host/join/leave state machine, address parsing, toasts, roster diffs,
/// plus the session's ping / loading state / notices that the co-op window shows.</summary>
static class CoopUiTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[coopui] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try { Controller(); Addresses(); Toasts(); Roster(); Text(); SessionInfo(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "COOPUI PASSED" : "COOPUI: " + failed + " FAILED");
        return failed;
    }

    static void Controller()
    {
        var c = new CoopController(); string err;
        Check(c.Mode == CoopMode.Off && !c.Active && c.Generation == 0, "starts solo");
        Check(c.TryHost(LinkKind.Tcp, 7777, out err) && c.Mode == CoopMode.Host && c.Port == 7777 && c.Generation == 1, "host over TCP");
        Check(c.TryJoin(LinkKind.Tcp, "10.0.0.5:9000", 7777, out err) && c.Mode == CoopMode.Join && c.Address == "10.0.0.5" && c.Port == 9000 && c.Generation == 2, "host -> join switches at runtime and bumps the generation");
        c.Leave();
        Check(c.Mode == CoopMode.Off && c.Generation == 3, "leave -> solo");
        int g = c.Generation; c.Leave();
        Check(c.Generation == g, "leave while solo changes nothing");
        Check(!c.TryHost(LinkKind.Tcp, 0, out err) && err != null && c.Mode == CoopMode.Off && c.Generation == g && c.LastError == err, "bad port refused, state kept, error remembered");
        Check(!c.TryJoin(LinkKind.Tcp, "  ", 7777, out err) && c.Mode == CoopMode.Off, "empty address refused");
        Check(c.TryJoin(LinkKind.Tcp, "myhost.example", 7777, out err) && c.Port == 7777 && c.Address == "myhost.example", "default port used");
        c.ReportStopped("the host refused this client: full");
        Check(c.Stopped && c.Mode == CoopMode.Join && c.LastError.Contains("refused"), "runner stop keeps the mode and shows the reason");
        Check(c.TryHost(LinkKind.Tcp, 7778, out err) && !c.Stopped && c.LastError == "", "a new action clears stopped and the error");
        c.Leave();
        Check(c.TryHost(LinkKind.Steam, 1, out err) && c.Link == LinkKind.Steam && c.Describe().Contains("Steam"), "host via Steam ignores the port");
        string code = P2PTransport.LobbyCode(0x0186000012345678UL);
        Check(c.TryJoin(LinkKind.Steam, code, 7777, out err) && c.Lobby == 0x0186000012345678UL, "join a Steam lobby by code (" + code + ")");
        Check(!c.TryJoin(LinkKind.Steam, "hello", 7777, out err) && err != null, "garbage lobby code refused");
        Check(c.Mode == CoopMode.Join && c.Lobby == 0x0186000012345678UL, "a refused join leaves the current session setting alone");
    }

    static void Addresses()
    {
        string h, e; int p;
        Check(AddressParser.TryParse("192.168.1.20", 7777, out h, out p, out e) && h == "192.168.1.20" && p == 7777, "ip only");
        Check(AddressParser.TryParse(" 100.64.0.5:7780 ", 7777, out h, out p, out e) && h == "100.64.0.5" && p == 7780, "ip:port with spaces");
        Check(AddressParser.TryParse("[::1]:9000", 7777, out h, out p, out e) && h == "::1" && p == 9000, "bracketed IPv6 with port");
        Check(AddressParser.TryParse("fe80::1", 7777, out h, out p, out e) && h == "fe80::1" && p == 7777, "bare IPv6 keeps the default port");
        Check(!AddressParser.TryParse("1.2.3.4:99999", 7777, out h, out p, out e), "port out of range");
        Check(!AddressParser.TryParse("1.2.3.4:abc", 7777, out h, out p, out e), "port not a number");
        Check(!AddressParser.TryParse(":7777", 7777, out h, out p, out e), "no host");
        Check(!AddressParser.TryParse("a b", 7777, out h, out p, out e), "space inside");
    }

    static void Toasts()
    {
        var q = new ToastQueue();
        q.Add("A", ToastKind.Info, 0); q.Add("A", ToastKind.Info, 0.5);
        Check(q.Count == 1, "same text twice within 2 s is one toast");
        Check(q.Visible(1).Count == 1 && q.Visible(1)[0].Alpha == 1f, "visible, opaque");
        var v = q.Visible(6.2);
        Check(v.Count == 1 && v[0].Alpha > 0f && v[0].Alpha < 1f, "fading at the end of its life (" + (v.Count > 0 ? v[0].Alpha.ToString() : "-") + ")");
        Check(q.Visible(7.6).Count == 0, "gone after its life");
        for (int i = 0; i < 9; i++) q.Add("T" + i, ToastKind.Good, 10 + i * 0.01);
        var vis = q.Visible(10.5);
        Check(vis.Count == 5 && vis[4].Text == "T8" && vis[0].Text == "T4", "at most 5, the newest");
        q.Add("", ToastKind.Info, 11); Check(q.Visible(10.6).Count == 5, "empty text ignored");
    }

    static PlayerInfo P(int i, string n, bool loading = false, int ping = -1) { return new PlayerInfo { Index = i, Name = n, Loading = loading, PingMs = ping }; }

    static void Roster()
    {
        var w = new RosterWatcher();
        var r = w.Observe(new[] { P(0, "Host"), P(1, "Me") }, 1);
        Check(r.Count == 0, "first list is only recorded");
        r = w.Observe(new[] { P(0, "Host"), P(1, "Me"), P(2, "Bo", true) }, 1);
        Check(r.Count == 1 && r[0].Key == "Bo joined" && r[0].Value == ToastKind.Good, "a new player joined");
        r = w.Observe(new[] { P(0, "Host"), P(1, "Me"), P(2, "Bo") }, 1);
        Check(r.Count == 0, "loading -> active is not a join");
        r = w.Observe(new[] { P(0, "Host"), P(1, "Me") }, 1);
        Check(r.Count == 1 && r[0].Key == "Bo left", "a player left");
        var c = new RosterWatcher();
        r = c.Observe(new[] { P(1, "Me") }, 1);
        Check(r.Count == 0, "a client's list with only itself is not recorded yet");
        r = c.Observe(new[] { P(0, "Host"), P(1, "Me") }, 1);
        Check(r.Count == 0, "the host is not announced as joining when the full list lands after a (re)join");
        var h = new RosterWatcher();
        r = h.Observe(new[] { P(0, "Host") }, 0, true);
        Check(r.Count == 0, "the local player never gets a toast for itself");
    }

    static void Text()
    {
        Check(CoopText.Row(P(1, "Ann", false, 42), 1) == "2  Ann (you)   42 ms   active", "row text: " + CoopText.Row(P(1, "Ann", false, 42), 1));
        Check(CoopText.Row(P(0, "H", false, 0), 1).Contains("host"), "host shown as host");
        Check(CoopText.Row(P(2, "", true), 0).Contains("Player 3") && CoopText.Row(P(2, "", true), 0).EndsWith("loading"), "unnamed loading player");
        Check(CoopText.Nice("BuildRoom") == "build room", "nice action name");
        Check(CoopText.RefusedText(new PlayerAction { Kind = ActionKind.BuyPlot }, "not enough money") == "The host couldn't do that (buy plot): not enough money", "refusal text");
        Check(CoopText.RefusedText(new PlayerAction { Kind = ActionKind.BuyPlot }, "the host has not allowed you to spend") == "Not allowed (buy plot): the host has not allowed you to spend", "permission refusal text");
        { var q = new ToastQueue(); q.Add("the host ended the co-op session", ToastKind.Error, 0); Check(q.Visible(0.1)[0].Text == "The host ended the co-op session", "toast capitalised"); }
        Check(ActivityText.Clean("Room_DT_Ward") == "Ward" && ActivityText.Clean("Room_D_GP_Office") == "GP Office" && ActivityText.Clean("Item_Bench_TwoSeater") == "Bench Two Seater", "clean def names");
        { var h = new PlayerAction { Kind = ActionKind.HireStaff }; h.Args["applicant"] = "e1.Doctor.3"; Check(ActivityText.Describe(h) == "hired a Doctor", "hire role"); }
        Check(CoopText.PlayerColor(1)[0] != CoopText.PlayerColor(2)[0] || CoopText.PlayerColor(1)[2] != CoopText.PlayerColor(2)[2], "players differ in colour");
    }

    /// <summary>Ping, loading flag and notices through a real session pair over the simulated network.</summary>
    static void SessionInfo()
    {
        var w = new SimWorld("good-wifi", 21);
        var notes = new List<string>();
        w.Host.Session.Notice += s => notes.Add(s);
        var c = w.AddClient("Ann");
        bool sawLoading = false;
        w.RunUntil(() => { if (w.Host.Session.Players.Any(p => p.Loading)) sawLoading = true; return c.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Contains(c.Session.LocalIndex); }, 30);
        Check(sawLoading, "host sees the joiner as loading before active");
        w.Run(3);
        var onHost = w.Host.Session.Players.First(p => p.Index == c.Session.LocalIndex);
        Check(!onHost.Loading && onHost.PingMs >= 0, "host sees Ann active with a ping (" + onHost.PingMs + " ms)");
        var onClient = c.Session.Players;
        Check(onClient.Count == 2 && onClient.Any(p => p.Index == 0 && p.PingMs == 0), "client sees the host entry");
        var me = onClient.FirstOrDefault(p => p.Index == c.Session.LocalIndex);
        Check(me != null && me.PingMs >= 0 && me.PingMs < 2000, "client's own ping reaches it through the list (" + (me == null ? -1 : me.PingMs) + " ms)");
        var cnotes = new List<string>();
        c.Session.Notice += s => cnotes.Add(s);
        w.Run(6);
        w.Host.Session.Resync(c.Session.LocalIndex);
        w.Run(2);
        Check(cnotes.Any(s => s.StartsWith("Resyncing")), "client gets a resync notice");
    }
}
