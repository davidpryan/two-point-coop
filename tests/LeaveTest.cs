using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>Leaving on purpose over real loopback TCP, the way the mod's runners do it: Session.Dispose (which queues the goodbye)
/// and then the transport's Dispose straight away. The goodbye used to be cut off by the socket closing 19 times in 20: clients
/// took "Stop hosting" for a lost connection and kept reconnecting, and the host logged a leaving player as "connection lost".</summary>
static class LeaveTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[leave] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try { Tcp(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "LEAVE PASSED" : "LEAVE: " + failed + " FAILED");
        return failed;
    }

    static void Pump(List<CoopSession> s, List<FakeHospital> g, Func<bool> done, double max)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < max)
        {
            for (int i = 0; i < s.Count; i++) { if (s[i] == null) continue; g[i].Tick(0.01); s[i].Update(); }
            if (done()) return;
            Thread.Sleep(2);
        }
    }

    static void Tcp()
    {
        const int Rounds = 5;
        int hostBye = 0, clientLeft = 0;
        for (int k = 0; k < Rounds; k++)
        {
            int port = 12995;
            var log = new List<string>();
            var host = new Transport(); host.Listen(port);
            var ts = new List<Transport> { host };
            try
            {
                var hg = new FakeHospital("h", 1);
                var hs = new CoopSession(hg, host, Role.Host, new SessionOptions { Name = "host", Log = x => { lock (log) log.Add(x); } });
                hg.Session = hs;
                var s = new List<CoopSession> { hs }; var g = new List<FakeHospital> { hg };
                for (int i = 0; i < 2; i++)
                {
                    var t = new Transport(); ts.Add(t); t.Connect("127.0.0.1", port);
                    var cg = new FakeHospital("c" + i, 2 + i) { InLevelFlag = false };
                    var cs = new CoopSession(cg, t, Role.Client, new SessionOptions { Name = "c" + i });
                    cg.Session = cs; s.Add(cs); g.Add(cg);
                }
                Pump(s, g, () => s.Skip(1).All(x => x.State == ClientState.Active) && hs.ActivePlayers.Count == 2, 20);
                var leaver = s[2];
                leaver.Dispose(); ts[2].Dispose(); s[2] = null;
                Pump(s, g, () => hs.ActivePlayers.Count == 1, 3);
                lock (log) if (log.Any(l => l.Contains("(c1) left: left"))) clientLeft++;
                hs.Dispose(); host.Dispose(); s[0] = null;
                Pump(s, g, () => s[1].State == ClientState.Closed, 3);
                if (s[1].HostSaidBye) hostBye++;
            }
            finally { foreach (var t in ts) t.Dispose(); }
        }
        Check(clientLeft == Rounds, "a player who leaves is logged by the host as leaving, not as a lost connection (" + clientLeft + " of " + Rounds + ")");
        Check(hostBye == Rounds, "clients hear the host's goodbye when it stops hosting, so they do not reconnect (" + hostBye + " of " + Rounds + ")");
    }
}
