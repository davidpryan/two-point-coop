using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>"Games on your network": the two packets, what a host refuses to answer, its rate limits, and real questions and answers
/// over loopback sockets.</summary>
static class LanDiscoveryTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[lan] " + what); if (!ok) failed++; }
    const string G = "hospital";

    public static int Run()
    {
        failed = 0;
        try { Packets(); Junk(); Rates(); Finding(); Sockets(); PortTaken(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "LANDISCOVERY PASSED" : "LANDISCOVERY: " + failed + " FAILED");
        return failed;
    }

    static LanGame Game(string name = "Ann", int port = 7777, int players = 2, bool pw = false) { return new LanGame { Name = name, ModVersion = "0.14.67", Port = port, Players = players, MaxPlayers = 4, Password = pw, Id = 77 }; }
    static IPEndPoint At(string ip) { return new IPEndPoint(IPAddress.Parse(ip), 50000); }

    static void Packets()
    {
        byte[] ask = LanWire.EncodeAsk(G, 0x1122334455667788UL); ulong round;
        Check(ask.Length == LanWire.Size && LanWire.DecodeAsk(ask, ask.Length, G, out round) && round == 0x1122334455667788UL, "question round trip");
        Check(!LanWire.DecodeAsk(ask, ask.Length, "museum", out round) && !LanWire.DecodeAsk(ask, ask.Length, "hosp", out round), "a question about another game is not ours");
        byte[] a = LanWire.EncodeAnswer(G, 5, Game("Ann", 7780, 3, true));
        var g = LanWire.DecodeAnswer(a, a.Length, G, 5);
        Check(g != null && g.Name == "Ann" && g.Port == 7780 && g.Players == 3 && g.MaxPlayers == 4 && g.Password && g.ModVersion == "0.14.67" && g.Id == 77, "answer round trip");
        Check(LanWire.DecodeAnswer(a, a.Length, G, 6) == null && LanWire.DecodeAnswer(a, a.Length, "museum", 5) == null && LanWire.DecodeAnswer(ask, ask.Length, G, 5) == null, "an answer to another round or for another game is dropped");
        byte[] big = LanWire.EncodeAnswer(G, 5, new LanGame { Name = new string('\u4e16', 500), ModVersion = new string('9', 500), Port = 7777, Players = 5000, MaxPlayers = -3 });
        g = LanWire.DecodeAnswer(big, big.Length, G, 5);
        Check(big.Length < LanWire.Size && g != null && g.Name.Length == PlayerNames.MaxLength && g.ModVersion.Length == 24 && g.Players == 99 && g.MaxPlayers == 0, "the longest answer (" + big.Length + " bytes) is smaller than a question (" + LanWire.Size + ")");
        big = LanWire.EncodeAnswer(G, 5, Game("<size=400>Bob\n</size>"));
        Check(LanWire.DecodeAnswer(big, big.Length, G, 5).Name == "size=400Bob/size", "names are cleaned");
        var shown = Game("Ann", 7777, 4, true); shown.Address = IPAddress.Parse("192.168.1.20");
        Check(shown.Line("0.14.67") == "Ann   192.168.1.20:7777\n4 of 4 players (full), needs a password" && shown.Line("0.15.0").EndsWith("has co-op mod 0.14.67 (you have 0.15.0)"), "row text: " + shown.Line("0.15.0").Replace("\n", " | "));
    }

    static void Junk()
    {
        double now = 0; int asked = 0;
        var r = new LanResponder(G, () => { asked++; return Game(); }, () => now);
        byte[] ask = LanWire.EncodeAsk(G, 9);
        foreach (string ip in new[] { "192.168.1.5", "10.0.0.5", "172.20.1.1", "169.254.7.7", "100.70.1.2", "127.0.0.1" })
            Check(r.Handle(ask, ask.Length, At(ip)) != null, "answers " + ip);
        foreach (string ip in new[] { "203.0.113.7", "8.8.8.8", "172.32.0.1", "100.128.0.1", "0.0.0.0", "255.255.255.255", "224.0.0.251" })
            Check(r.Handle(ask, ask.Length, At(ip)) == null, "does not answer " + ip);
        int before = asked;
        Check(r.Handle(ask, ask.Length - 1, At("10.0.0.6")) == null && r.Handle(ask.Concat(new byte[] { 0 }).ToArray(), ask.Length + 1, At("10.0.0.6")) == null && r.Handle(new byte[0], 0, At("10.0.0.6")) == null && r.Handle(ask, ask.Length, null) == null
            && r.Handle(LanWire.EncodeAnswer(G, 9, Game()), 60, At("10.0.0.6")) == null && asked == before, "wrong size, empty, or an answer: ignored without looking anything up");
        var rnd = new Random(11); int bad = 0, got = 0;
        byte[] good = LanWire.EncodeAnswer(G, 9, Game());
        for (int i = 0; i < 20000; i++)
        {
            now += 1;
            byte[] p = (i % 2 == 0 ? ask : good).ToArray();
            int n = p.Length;
            if (i % 5 == 0) { p = new byte[rnd.Next(0, 300)]; rnd.NextBytes(p); n = p.Length; }
            else for (int k = rnd.Next(1, 6); k > 0; k--) p[rnd.Next(p.Length)] = (byte)rnd.Next(256);
            if (i % 7 == 0) n = rnd.Next(0, p.Length + 1);
            try
            {
                byte[] a = r.Handle(p, n, At("10.0.0.7")); if (a != null && a.Length > LanWire.Size) bad++;
                var g = LanWire.DecodeAnswer(p, n, G, 9); if (g != null) { got++; if (g.Port < 1 || g.Name.Length > PlayerNames.MaxLength || g.Name.Any(c => c < ' ' || c == '<')) bad++; }
            }
            catch (Exception ex) { bad++; if (bad == 1) Console.WriteLine(ex); }
        }
        Check(bad == 0, "20,000 damaged and random packets: never an exception, never a bad value (" + got + " still readable)");
        Check(new LanResponder(G, () => null, () => 0).Handle(ask, ask.Length, At("10.0.0.6")) == null, "a host with nothing to say stays silent");
    }

    static void Rates()
    {
        double now = 0;
        var r = new LanResponder(G, () => Game(), () => now);
        byte[] ask = LanWire.EncodeAsk(G, 1);
        int one = 0; for (int i = 0; i < 500; i++) if (r.Handle(ask, ask.Length, At("10.0.0.5")) != null) one++;
        Check(one == (int)LanResponder.BurstOne, "one address gets " + one + " answers at once");
        now = 10; one = 0; for (int i = 0; i < 1000; i++) { now += 0.01; if (r.Handle(ask, ask.Length, At("10.0.0.5")) != null) one++; }
        Check(one <= LanResponder.BurstOne + 10 * LanResponder.RateOne + 1, "and " + one + " in the next 10 s, however often it asks");
        now = 100; int all = 0; for (int i = 0; i < 5000; i++) if (r.Handle(ask, ask.Length, At("10.1." + i / 250 + "." + (1 + i % 250))) != null) all++;
        Check(all <= (int)LanResponder.BurstAll, "5,000 addresses at once get " + all + " answers together");
        now = 200; Check(r.Handle(ask, ask.Length, At("10.9.9.9")) != null, "and the next player is answered again later");
    }

    static LocalAddresses NoNetworks() { return new LocalAddresses { Look = () => new List<LocalAddress>() }; }

    static void Finding()
    {
        double now = 0;
        var f = new LanFinder(G, NoNetworks(), () => now);
        Check(!f.Take(LanWire.EncodeAnswer(G, 0, Game()), 60, At("10.0.0.5")) && f.Games().Count == 0, "nothing is taken before a search");
        f.Dispose();
    }

    /// <summary>Polls both ends until done or 5 s of real time.</summary>
    static bool Pump(Func<bool> done, params Action[] polls)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until) { foreach (var p in polls) p(); if (done()) return true; Thread.Sleep(5); }
        return false;
    }

    static void Sockets()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        double skip = 0;
        Func<double> clock = () => sw.Elapsed.TotalSeconds + skip;
        int players = 1; string why;
        var a = new LanResponder(G, () => Game("Ann", 7461, players), clock);
        var m = new LanResponder("museum", () => Game("Mia", 7462), clock);
        var b = new LanResponder(G, () => Game("Bob", 7463, 4, true), clock);
        Check(a.Start(7461, out why) && m.Start(7462, out why) && b.Start(7463, out why), "three hosts answer on their ports " + why);
        var f = new LanFinder(G, NoNetworks(), clock);
        Action pump = () => { f.Poll(); a.Poll(); m.Poll(); b.Poll(); };
        f.Search(new[] { 7461, 7462, 7463, 7461, 0, 70000 }, new[] { IPAddress.Parse("203.0.113.7"), null });
        Check(f.Error == null && f.Searching, "searching");
        Check(Pump(() => f.Games().Count == 2, pump), "both hospital hosts are found (" + f.Games().Count + ")");
        Pump(() => !f.Searching, pump);
        var games = f.Games();
        Check(games.Count == 2 && games[0].Name == "Ann" && games[0].Port == 7461 && games[0].Players == 1 && games[1].Name == "Bob" && games[1].Password && games[1].Full, "each once, with its facts; the museum host is not among them");
        Check(games.Count == 2 && ConnectHelp.IsNearby(games[0].Address) && games[0].Target.EndsWith(":7461"), "with the address to join (" + (games.Count > 0 ? games[0].Target : "") + ")");
        Check(a.Answered >= 1 && m.Answered == 0, "the museum host did not answer a hospital question");

        // junk first in line: an empty packet, one too long, half a question
        using (var u = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
        {
            var to = new IPEndPoint(IPAddress.Loopback, 7461 + Transport.TestPortOffset);
            foreach (int n in new[] { 0, 9000, 100, 257, 0 }) u.SendTo(new byte[n], to);
        }
        players = 2; b.Dispose();
        f.Search(new[] { 7461, 7462, 7463 }, null);
        Check(f.Games().Count == 2, "a new search keeps the list while it runs");
        Pump(() => !f.Searching, pump); f.Poll();
        games = f.Games();
        Check(games.Count == 1 && games[0].Name == "Ann" && games[0].Players == 2, "then the host that stopped is gone and the other is up to date, past the junk (" + string.Join(", ", games.Select(g => g.Name + " " + g.Players).ToArray()) + ")");

        a.Dispose(); a.Dispose(); m.Dispose(); f.Dispose(); f.Dispose(); a.Poll(); f.Poll();
        Check(!a.Open && f.Games().Count == 0 && !f.Searching, "disposed twice and polled afterwards: nothing happens");
        var again = new LanResponder(G, () => Game(), clock);
        Check(again.Start(7461, out why), "the port is free again at once " + why);
        again.Dispose();
    }

    static void PortTaken()
    {
        string why;
        var a = new LanResponder(G, () => Game(), () => 0); var b = new LanResponder(G, () => Game(), () => 0);
        Check(a.Start(7465, out why) && !b.Start(7465, out why) && !string.IsNullOrEmpty(why) && !b.Open, "a port in use: a reason, no exception (" + why + ")");
        b.Poll(); b.Dispose(); a.Dispose();
    }
}
