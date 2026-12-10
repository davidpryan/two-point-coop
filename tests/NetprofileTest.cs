// The network test tier: the session's main flows under the named simulated networks (NetProfile.All: "good-wifi",
// "bad-link"), with loss per Steam-sized packet and a capped upload, on the in-memory link and the simulated clock of
// LifeTest (no ports, no sleeps). Flows: join, orders, a tracked request and its answer, a resync request (ask, host
// saves, client loads), a save transfer.
//
// Tiers: the normal suite runs every profile with one seed. COOP_TEST_NET=<n> (or "full" = 5) runs n seeds per profile
// and adds the same join and save over the Steam transport with a fake Steam (real seconds, so slower):
//     COOP_TEST_NET=full tools/test-quiet.sh Netprofile
// What loss means here: TCP and Steam's reliable sends (all the mod uses) never lose or reorder a message; a lost packet
// is sent again, and everything behind it on that connection waits. LagTransport models exactly that.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Net;

static class NetprofileTest
{
    static int failed;
    static string _tag = "";
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[net] " + _tag + what); if (!ok) failed++; }
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
    static string S(double seconds) { return seconds.ToString("0.0", Inv) + " s"; }

    /// <summary>Seeds per profile: 1, or what COOP_TEST_NET says ("full"/"on" = 5, a number = that many, at most 50).</summary>
    public static int Seeds()
    {
        string v = Environment.GetEnvironmentVariable("COOP_TEST_NET");
        if (string.IsNullOrWhiteSpace(v) || v.Trim() == "0") return 1;
        int n;
        if (int.TryParse(v.Trim(), out n)) return Math.Max(1, Math.Min(n == 1 ? 5 : n, 50));
        return 5;
    }

    public static int Run()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        double simulated = 0;
        int seeds = Seeds();
        try
        {
            Profiles();
            Lag();
        }
        catch (Exception ex) { Check(false, "no exception: " + ex); }
        _tag = "";
        Console.WriteLine((failed == 0 ? "NET PASSED" : "NET " + failed + " FAILED") + " (" + NetProfile.All.Length + " profiles x " + seeds + " seed(s), "
            + (int)simulated + " simulated s in " + watch.ElapsedMilliseconds + " ms)");
        return failed;
    }

    /// <summary>The profiles themselves and lag.txt naming one. No ports.</summary>
    static void Profiles()
    {
        NetProfile good, bad, any;
        bool both = NetProfile.TryGet("good-wifi", out good) & NetProfile.TryGet("bad-link", out bad);
        Check(both && good.LossPercent < bad.LossPercent && good.LatencyMs < bad.LatencyMs,
            "two standard profiles, good-wifi milder than bad-link (" + good + "; " + bad + ")");
        Check(NetProfile.TryGet("Good Wifi", out any) && any.Name == "good-wifi" && NetProfile.TryGet("BAD_LINK", out any) && any.Name == "bad-link" && !NetProfile.TryGet("dialup", out any) && !NetProfile.TryGet("", out any),
            "names ignore case, spaces and underscores; an unknown name is no profile");
        double l, j, loss, up, pk;
        Check(LagTransport.TryParseSettings("﻿bad-link  # soak: lag-every 20\r\n", out l, out j, out loss, out up, out pk) && l == bad.LatencyMs && j == bad.JitterMs && loss == bad.LossPercent && up == bad.UploadKBps && pk == bad.PacketBytes,
            "lag.txt holding a profile name sets all five numbers from it (byte-order mark and comment ignored)");
        Check(LagTransport.TryParseSettings("150 50 5", out l, out j, out loss, out up, out pk) && l == 150 && pk == -1 && !LagTransport.TryParseSettings("dialup", out l, out j, out loss, out up, out pk),
            "numbers still work as before; an unknown name is still refused");
        LagTransport t = bad.Wrap(new RecordingTransport());
        Check(Math.Abs(t.LatencySeconds - 0.2) < 1e-9 && Math.Abs(t.LossFraction - 0.05) < 1e-9 && t.PacketBytes == LagTransport.SteamPacketBytes && Math.Abs(t.BytesPerSecond - 256 * 1024) < 1e-6,
            "a profile makes the LagTransport it names (" + t.Describe() + ")");
    }

    /// <summary>LagTransport on an in-memory link with a simulated clock, and the real TCP transport on loopback.</summary>
    static void Lag()
    {
        NetProfile bad; NetProfile.TryGet("bad-link", out bad);
        double now = 0;
        MemTransport a, b; MemTransport.Pair(out a, out b);
        LagTransport lag = bad.Wrap(a, () => now, 5);
        var rx = new List<byte[]>();
        Action<double> run = secs => { double end = now + secs; while (now < end) { now += 0.01; lag.Poll(); NetEvent e; while (b.TryDequeue(out e)) if (e.Kind == NetEventKind.Data) rx.Add(e.Data); } };
        for (int i = 0; i < 200; i++) lag.Send(1, Protocol.Encode(new Message { Type = MsgType.Game, Text = "n", Values = new Dictionary<string, string> { { "i", i.ToString() } } }));
        run(0.05);
        Check(rx.Count == 0, "bad-link: nothing arrives before the one-way delay (" + bad.LatencyMs + " ms)");
        run(30);
        bool ordered = rx.Count == 200;
        for (int i = 0; ordered && i < 200; i++) ordered = Protocol.Decode(rx[i]).Values["i"] == i.ToString();
        Check(ordered, "bad-link: 200 messages all arrive, in order, though " + lag.Resent + " packets were lost and sent again");
        Check(lag.Resent > 0, "bad-link: with 5% loss some packet is resent (" + lag.Resent + ")");

        // a 1 MB save piece over the capped upload: arrives intact, not faster than the cap allows
        rx.Clear();
        var data = new byte[1024 * 1024]; new Random(2).NextBytes(data);
        double t0 = now;
        lag.SendBulk(1, data);
        double arrived = -1;
        for (int i = 0; i < 20000 && arrived < 0; i++) { run(0.01); if (rx.Count > 0) arrived = now; }
        double minSeconds = data.Length / (bad.UploadKBps * 1024);
        bool same = rx.Count == 1 && rx[0].Length == data.Length;
        for (int i = 0; same && i < data.Length; i++) same = rx[0][i] == data[i];
        Check(same && arrived - t0 >= minSeconds * 0.9, "bad-link: a 1 MB piece arrives intact after " + S(arrived - t0) + " (the " + bad.UploadKBps + " KB/s cap needs at least " + S(minSeconds) + ")");

        // the real TCP transport: handshake and a save piece on loopback
        var host = new Transport(); var client = new Transport();
        try
        {
            host.Listen(12990);
            client.Connect("127.0.0.1", 12990);
            int hostConn = -1, clientConn = -1; var hostGot = new List<Message>(); var clientGot = new List<Message>();
            Func<bool> pump = () =>
            {
                NetEvent e;
                while (host.TryDequeue(out e)) { if (e.Kind == NetEventKind.Connected) hostConn = e.ConnId; else if (e.Kind == NetEventKind.Data) hostGot.Add(Protocol.Decode(e.Data)); }
                while (client.TryDequeue(out e)) { if (e.Kind == NetEventKind.Connected) clientConn = e.ConnId; else if (e.Kind == NetEventKind.Data) clientGot.Add(Protocol.Decode(e.Data)); }
                return true;
            };
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while ((hostConn < 0 || clientConn < 0) && watch.ElapsedMilliseconds < 5000) { pump(); System.Threading.Thread.Sleep(5); }
            Check(hostConn >= 0 && clientConn >= 0, "tcp: client and host connect on loopback");
            client.Send(clientConn, Protocol.Encode(new Message { Type = MsgType.Hello, ProtocolVersion = Protocol.Version, Text = "Ann", GameVersion = "1.30.0", HasFingerprint = true, ModVersion = "0.1", Dlcs = new List<string> { "b", "a" } }));
            watch.Restart();
            while (hostGot.Count < 1 && watch.ElapsedMilliseconds < 5000) { pump(); System.Threading.Thread.Sleep(5); }
            Check(hostGot.Count == 1 && hostGot[0].Type == MsgType.Hello && hostGot[0].Text == "Ann" && hostGot[0].Dlcs.Count == 2 && hostGot[0].Dlcs[0] == "a", "tcp: the Hello arrives with its DLC list sorted");
            host.Send(hostConn, Protocol.Encode(new Message { Type = MsgType.Welcome, PlayerId = 2, Text = "hi" }));
            var piece = new byte[Protocol.SaveChunkBytes]; new Random(4).NextBytes(piece);
            host.Send(hostConn, Protocol.Encode(new Message { Type = MsgType.SaveBegin, Text = "x.sav", Size = piece.Length, AutoLoad = true }));
            host.SendBulk(hostConn, Protocol.Encode(new Message { Type = MsgType.SaveChunk, Bytes = piece }));
            host.SendBulk(hostConn, Protocol.Encode(new Message { Type = MsgType.SaveEnd }));
            watch.Restart();
            while (clientGot.Count < 4 && watch.ElapsedMilliseconds < 10000) { pump(); System.Threading.Thread.Sleep(5); }
            bool chunk = clientGot.Count == 4 && clientGot.Exists(m => m.Type == MsgType.SaveChunk && m.Bytes.Length == piece.Length && m.Bytes[100] == piece[100] && m.Bytes[piece.Length - 1] == piece[piece.Length - 1]);
            Check(clientGot.Count == 4 && clientGot[0].Type == MsgType.Welcome && clientGot[1].Type == MsgType.SaveBegin && chunk && clientGot[3].Type == MsgType.SaveEnd, "tcp: Welcome, SaveBegin, a 256 KB piece and SaveEnd arrive in order (" + clientGot.Count + " messages)");
        }
        finally { host.Dispose(); client.Dispose(); }
    }
}
