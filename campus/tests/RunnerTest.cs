using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using TpcCoop;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Shared;

/// <summary>CampusRunner lifecycle over real loopback TCP: host waits for a level, join, leave and rejoin at runtime,
/// reconnect with backoff, refusal is final, port in use is fatal.</summary>
static class RunnerTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[runner] " + what); if (!ok) failed++; }

    sealed class FakePort : IRunnerGame
    {
        public bool BusyFlag;
        public int Leaves;
        public readonly List<string> Toasts = new List<string>();
        public bool Busy { get { return BusyFlag; } }
        public void LeaveHostGame() { Leaves++; }
        public void CancelJoin(string why) { }
        public string JoinPhase { get { return null; } }
        public void Toast(string text, ToastKind kind) { Toasts.Add(kind + ": " + text); }
    }

    sealed class Peer
    {
        public FakeCampus Game; public FakePort Port = new FakePort(); public CoopController Ctl = new CoopController();
        public CoopCfg Cfg = new CoopCfg { RetrySeconds = 0.05, RetryMaxSeconds = 0.2, Retries = 2 };
        public CampusRunner Runner;
        public Peer(string name, int seed, bool inLevel, string version = "0.1.0")
        {
            Game = new FakeCampus(name, seed) { InLevelFlag = inLevel };
            Cfg.Name = name;
            Runner = new CampusRunner(Cfg, Ctl, Game.Bridge, Port, version);
        }
    }

    static void Pump(IEnumerable<Peer> peers, Func<bool> until, double seconds)
    {
        var list = peers.ToList();
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            foreach (var p in list) p.Runner.Tick();
            if (until()) return;
            Thread.Sleep(5);
        }
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
    }

    public static int Run()
    {
        try { HostJoinLeaveRejoin(); RetryThenGiveUp(); Refused(); PortInUse(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "RUNNER PASSED" : "RUNNER: " + failed + " FAILED");
        return failed;
    }

    static void HostJoinLeaveRejoin()
    {
        int port = FreePort();
        var h = new Peer("host", 1, false); var c = new Peer("Ann", 2, false);
        var all = new[] { h, c };
        string err;
        Check(h.Ctl.TryHost(LinkKind.Tcp, port, out err), "host intent accepted");
        Pump(all, () => false, 0.1);
        Check(h.Runner.Session == null && h.Runner.Phase.Contains("waiting for a campus"), "host waits for a level: " + h.Runner.Phase);
        h.Game.InLevelFlag = true;
        Pump(all, () => h.Runner.Session != null, 5);
        Check(h.Runner.IsHost && h.Game.Bridge.Role == CampusRole.Host, "host listens once a campus runs: " + h.Runner.Phase);
        c.Ctl.TryJoin(LinkKind.Tcp, "127.0.0.1:" + port, 7797, out err);
        Pump(all, () => c.Runner.IsClient && c.Runner.Session.State == ClientState.Active && c.Game.Loads == 1 && h.Runner.Session.ActivePlayers.Count == 1, 15);
        Check(c.Runner.IsClient && c.Game.Loads == 1 && c.Game.Bridge.Role == CampusRole.Client, "client joins at runtime and loads the host's save: " + c.Runner.Phase);
        Check(h.Runner.Phase.StartsWith("1 client(s) playing"), "host phase: " + h.Runner.Phase);
        c.Game.PlayerSetTuition(12345);
        Pump(all, () => h.Game.Fee == 12345 && c.Game.Fee == 12345, 5);
        Check(h.Game.Fee == 12345 && c.Game.Fee == 12345, "a client's request goes through the runner's session");
        c.Ctl.Leave();
        Pump(all, () => h.Runner.Session.ActivePlayers.Count == 0, 5);
        Check(c.Runner.Session == null && c.Port.Leaves == 1 && c.Game.Bridge.Role == CampusRole.Solo, "leave: session gone, back to the menu once, bridge solo");
        Check(h.Runner.IsHost && h.Runner.Session.ActivePlayers.Count == 0, "the host keeps hosting after a client leaves: " + h.Runner.Phase);
        c.Ctl.TryJoin(LinkKind.Tcp, "127.0.0.1:" + port, 7797, out err);
        Pump(all, () => c.Runner.IsClient && c.Runner.Session.State == ClientState.Active && c.Game.Loads == 2 && h.Runner.Session.ActivePlayers.Count == 1, 15);
        Check(c.Game.Loads == 2 && h.Runner.Session.ActivePlayers.Count == 1, "rejoin works without a restart");
        h.Ctl.Leave();
        Pump(all, () => c.Runner.FatalError != null, 10);
        Check(h.Runner.Session == null && h.Game.Bridge.Role == CampusRole.Solo, "host stops hosting");
        Check(c.Runner.FatalError == "the host ended the co-op session" && c.Runner.Attempt == 0 && c.Port.Leaves == 2,
            "the host's goodbye ends the client at once: no retries, back to the menu (" + c.Runner.FatalError + ", attempt " + c.Runner.Attempt + ")");
        Pump(all, () => false, 0.5);
        Check(c.Runner.Session == null && c.Runner.Attempt == 0, "and it stays stopped");
        c.Runner.Shutdown(); h.Runner.Shutdown();
    }

    static void RetryThenGiveUp()
    {
        int port = FreePort();
        var c = new Peer("Bob", 3, false);
        string err;
        c.Ctl.TryJoin(LinkKind.Tcp, "127.0.0.1:" + port, 7797, out err);
        Pump(new[] { c }, () => c.Runner.Attempt >= 3, 20);
        Check(c.Runner.Attempt >= 3 && c.Runner.FatalError == null, "a client with no host keeps waiting for it (never reached, no give-up): attempt " + c.Runner.Attempt);
        c.Ctl.Leave();
        Pump(new[] { c }, () => false, 0.05);
        Check(c.Runner.Session == null && c.Runner.Phase == "solo (co-op off)", "leave stops the waiting client");
        c.Runner.Shutdown();
    }

    static void Refused()
    {
        int port = FreePort();
        var h = new Peer("host", 4, true); var c = new Peer("Cid", 5, false, "9.9.9");
        string err;
        h.Ctl.TryHost(LinkKind.Tcp, port, out err);
        c.Ctl.TryJoin(LinkKind.Tcp, "127.0.0.1:" + port, 7797, out err);
        Pump(new[] { h, c }, () => c.Runner.FatalError != null, 15);
        Check(c.Runner.FatalError != null && c.Runner.FatalError.Contains("refused") && c.Runner.Attempt == 0, "a refused client stops at once, no retries: " + c.Runner.FatalError);
        Check(c.Port.Toasts.Any(t => t.StartsWith("Error")), "the refusal is shown to the player");
        Check(c.Port.Toasts.Count(t => t.StartsWith("Error")) == 1, "and shown once (it was doubled, and retries toasted again): " + string.Join(" | ", c.Port.Toasts.ToArray()));
        Pump(new[] { h, c }, () => false, 3);
        Check(c.Port.Toasts.Count(t => t.StartsWith("Error")) == 1 && c.Runner.Attempt == 0 && c.Runner.Session == null, "no retry (and no new toast) follows a refusal");
        h.Runner.Shutdown(); c.Runner.Shutdown();
    }

    static void PortInUse()
    {
        var blocker = new TcpListener(IPAddress.Any, 0); blocker.Start();
        int port = ((IPEndPoint)blocker.LocalEndpoint).Port;
        try
        {
            var h = new Peer("host", 6, true);
            string err;
            h.Ctl.TryHost(LinkKind.Tcp, port, out err);
            Pump(new[] { h }, () => h.Runner.FatalError != null, 5);
            Check(h.Runner.FatalError != null && h.Runner.FatalError.Contains("cannot listen") && h.Ctl.Stopped, "a port in use stops hosting with a reason: " + h.Runner.FatalError);
            h.Runner.Shutdown();
        }
        finally { blocker.Stop(); }
    }
}
