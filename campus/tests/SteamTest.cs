using System;
using System.Collections.Generic;
using System.Linq;
using TpcCoop;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Shared;
using TwoPointCoop.Core.Net;

/// <summary>Campus co-op through Steam friends on a simulated Steam (tests/FakeFlatSteam.cs) and clock: the window's Steam rows,
/// Host via Steam, an invite from the window reaching the friend, the friend joining from the window's "Join (invited you)"
/// button, a game started from an accepted invite, and the Steam rows saying why when Steam is not up.</summary>
static class SteamTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[steam] " + what); if (!ok) failed++; }

    sealed class Port : IRunnerGame
    {
        public int Leaves; public readonly List<string> Toasts = new List<string>();
        public bool Busy { get { return false; } }
        public void LeaveHostGame() { Leaves++; }
        public void CancelJoin(string why) { }
        public string JoinPhase { get { return null; } }
        public void Toast(string text, ToastKind kind) { Toasts.Add(kind + ": " + text); }
    }

    sealed class Peer
    {
        public FakeCampus Game; public Port Port = new Port(); public CoopController Ctl = new CoopController();
        public CoopCfg Cfg = new CoopCfg { RetrySeconds = 0.5, RetryMaxSeconds = 2, Retries = 2 };
        public CampusRunner Runner; public CoopWindowModel Window; public FakeSteam Steam; public FakeFlatSteam Flat; public SteamCoopLink Link;
    }

    static FakeSteamNet _net;

    static Peer Make(string name, int seed, bool inLevel, double notReadyUntil = 0, string launch = "")
    {
        var p = new Peer();
        Func<double> clock = () => _net.Now;
        p.Game = new FakeCampus(name, seed) { InLevelFlag = inLevel };
        p.Cfg.Name = name;
        p.Steam = _net.NewUser(name);
        p.Flat = new FakeFlatSteam(_net, p.Steam, 1649080) { NotReadyUntil = notReadyUntil, LaunchLine = launch };
        p.Link = new SteamCoopLink(() => p.Flat, "TwoPointCampusCoop", "0.1.0", null, clock) { ScanSeconds = 1 };
        p.Runner = new CampusRunner(p.Cfg, p.Ctl, p.Game.Bridge, p.Port, "0.1.0", null, clock) { Steam = p.Link };
        p.Window = new CoopWindowModel(p.Cfg, p.Ctl, () => p.Game.Bridge.InLevel, () => p.Runner.Phase, () => p.Runner.Session, clock) { Steam = p.Link, SteamHost = () => p.Runner.SteamTransport };
        var w = p.Window;
        p.Link.InviteSeen = f => w.Toast(f.Name + " invited you", ToastKind.Good);
        return p;
    }

    static void Pump(IEnumerable<Peer> peers, Func<bool> until, double seconds)
    {
        var list = peers.ToList();
        double end = _net.Now + seconds;
        while (_net.Now < end)
        {
            _net.Step(0.05);
            foreach (var p in list) p.Runner.Tick();
            if (until()) return;
        }
    }

    static UiRow Row(Peer p, Func<UiRow, bool> f) { return p.Window.Rows().FirstOrDefault(f); }

    public static int Run()
    {
        failed = 0;
        try { InviteJoin(); LaunchedFromInvite(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        finally { FakeFlatSteam.Reset(); }
        Console.WriteLine(failed == 0 ? "STEAM PASSED" : "STEAM: " + failed + " FAILED");
        return failed;
    }

    static void InviteJoin()
    {
        FakeFlatSteam.Reset();
        _net = new FakeSteamNet { Latency = 0.08 };
        var h = Make("host", 1, true, 2); var c = Make("Ann", 2, false);
        FakeFlatSteam.MakeFriends(h.Steam, c.Steam);
        var all = new[] { h, c };
        h.Window.Open = c.Window.Open = true;
        Pump(all, () => false, 0.2);
        var why = Row(h, r => r.Text.StartsWith("Steam: "));
        Check(why != null && why.Text.Contains("not ready") && Row(h, r => r.Id == "steamhost") == null, "while the game starts Steam the window says why and offers no Steam host: " + (why == null ? "-" : why.Text));
        Pump(all, () => h.Link.Ready, 10);
        Check(Row(h, r => r.Id == "steamhost") != null && Row(h, r => r.Id == "lobby") != null, "once Steam is up the window offers Host via Steam and Join by code");

        h.Window.Click("steamhost");
        Pump(all, () => h.Runner.SteamTransport != null && h.Runner.SteamTransport.LobbyReady, 10);
        var code = Row(h, r => r.Text.StartsWith("Lobby code: "));
        Check(h.Runner.IsHost && code != null && h.Runner.Phase.Contains("Steam lobby"), "Host via Steam opens a lobby; the window shows its code (" + (code == null ? "-" : code.Text) + "), phase: " + h.Runner.Phase);
        var inv = Row(h, r => r.Id.StartsWith("invite:"));
        Check(inv != null && inv.Text == "Invite Ann", "the host's window lists the online friend with an Invite button");
        h.Window.Click(inv.Id);
        Pump(all, () => c.Window.VisibleToasts().Any(t => t.Text.Contains("invited you")), 5);
        var join = Row(c, r => r.Id.StartsWith("friend:"));
        Check(c.Window.VisibleToasts().Any(t => t.Text == "host invited you") && join != null && join.Text == "Join host (invited you)", "the friend gets a toast and a \"Join host (invited you)\" button (" + (join == null ? "-" : join.Text) + ")");

        c.Window.Click(join.Id);
        Pump(all, () => c.Runner.IsClient && c.Runner.Session.State == ClientState.Active && c.Game.Loads == 1 && h.Runner.Session.ActivePlayers.Count == 1, 30);
        Check(c.Runner.IsClient && c.Game.Loads == 1 && h.Runner.Session.ActivePlayers.Count == 1, "the friend joins through Steam and loads the host's campus: " + c.Runner.Phase);
        c.Game.PlayerSetTuition(4321);
        Pump(all, () => h.Game.Fee == 4321 && c.Game.Fee == 4321, 5);
        Check(h.Game.Fee == 4321 && c.Game.Fee == 4321, "a client's request goes through Steam");
        Check(h.Runner.Session.Players.Any(p => p.Name == "Ann"), "the player keeps their chosen name");

        h.Ctl.Leave();
        Pump(all, () => c.Runner.FatalError != null, 10);
        Check(c.Runner.FatalError == "the host ended the co-op session" && FakeFlatSteam.Presence[h.Steam.MyId].Count == 0, "stopping hosting ends the friend's session and clears the host's Join Game presence");
        c.Runner.Shutdown(); h.Runner.Shutdown();
    }

    static void LaunchedFromInvite()
    {
        FakeFlatSteam.Reset();
        _net = new FakeSteamNet();
        var h = Make("host", 3, true);
        h.Ctl.TryHost(LinkKind.Steam, 7797, out _err);
        Pump(new[] { h }, () => h.Runner.SteamTransport != null && h.Runner.SteamTransport.LobbyReady, 10);
        ulong lobby = h.Runner.SteamTransport.LobbyId;
        var c = Make("Bo", 4, false, 1, "+connect_lobby " + lobby);
        var all = new[] { h, c };
        Pump(all, () => c.Runner.IsClient && c.Runner.Session.State == ClientState.Active, 30);
        Check(c.Ctl.Link == LinkKind.Steam && c.Ctl.Lobby == lobby && c.Runner.IsClient && c.Game.Loads == 1, "a game started from an accepted Steam invite joins that lobby by itself: " + c.Runner.Phase);
        Check(c.Port.Toasts.Any(t => t.Contains("invited Steam lobby")), "and says so");
        c.Runner.Shutdown(); h.Runner.Shutdown();
    }
    static string _err;
}
