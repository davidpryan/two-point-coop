// Sweep 22: the TCP transport's threads (src/Core/Net/Transport.cs) on loopback.
//   - S22-N1: an unexpected exception on a connection's receive or send thread ends that connection, never the process;
//   - S22-N2: Dispose racing a new connection leaves nothing open;
//   - S22-N3: a connection that fails while being set up is closed, not leaked;
//   - S22-N6: receive backpressure: a slow consumer of a big stream keeps the queue under the cap and still gets every
//     message in order; closing or disposing during a stall returns promptly.
using System;
using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using TwoPointCoop.Core.Net;

static class TransportTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[transport] " + what); if (!ok) failed++; }
    static bool Wait(Func<bool> f, int ms) { var w = Stopwatch.StartNew(); while (!f() && w.ElapsedMilliseconds < ms) Thread.Sleep(5); return f(); }

    public static int Run()
    {
        failed = 0;
        bool counting = Transport.TestCounting;
        Transport.TestCounting = false;
        try { UnexpectedOnThread(); AdoptRaces(12960); Backpressure(12962); StallThenClose(12964, false); StallThenClose(12966, true); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        finally { Transport.TestCounting = counting; Transport.TestAdoptHook = null; }
        Console.WriteLine(failed == 0 ? "TRANSPORT PASSED" : "TRANSPORT: " + failed + " FAILED");
        return failed;
    }

    /// <summary>The loops run with a client that never connected: GetStream throws InvalidOperationException.</summary>
    static void UnexpectedOnThread()
    {
        var t = new Transport();
        Type connT = typeof(Transport).GetNestedType("Conn", BindingFlags.NonPublic);
        foreach (string loop in new[] { "ReceiveLoop", "SendLoop" })
        {
            object c = Activator.CreateInstance(connT);
            connT.GetField("Id").SetValue(c, 900);
            connT.GetField("Client").SetValue(c, new TcpClient());
            Exception thrown = null;
            try { typeof(Transport).GetMethod(loop, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(t, new[] { c }); }
            catch (TargetInvocationException ex) { thrown = ex.InnerException; }
            Check(thrown == null && (int)connT.GetField("Closed").GetValue(c) == 1, loop + ": an unexpected exception closes the connection instead of escaping the thread (" + (thrown == null ? "none" : thrown.GetType().Name) + ")");
        }
        bool reason = false; NetEvent e;
        while (t.TryDequeue(out e)) if (e.Kind == NetEventKind.Error && e.Text != null && e.Text.Contains("receive stopped: InvalidOperationException")) reason = true;
        Check(reason, "the receive thread's error is reported with its reason");
        t.Dispose();
    }

    static bool SawDisconnect(Transport t, int ms)
    {
        bool seen = false;
        Wait(() => { NetEvent e; while (t.TryDequeue(out e)) if (e.Kind == NetEventKind.Disconnected) seen = true; return seen; }, ms);
        return seen;
    }

    static void AdoptRaces(int port)
    {
        // S22-N2: the host is disposed after Adopt's first check, before the insert.
        var host = new Transport { DisposeFlushMilliseconds = 0 };
        host.Listen(port);
        Transport.TestAdoptHook = t => { if (t != host) return; Transport.TestAdoptHook = null; host.Dispose(); };
        var client = new Transport { DisposeFlushMilliseconds = 0 };
        client.Connect("127.0.0.1", port);
        bool gone = SawDisconnect(client, 3000);
        Check(gone && host.ConnectionCount == 0, "a connection adopted while the host disposes is closed (peer saw the close: " + gone + ", host connections " + host.ConnectionCount + ")");
        bool announced = false; NetEvent he;
        while (host.TryDequeue(out he)) if (he.Kind == NetEventKind.Connected) announced = true;
        Check(!announced, "the disposed host does not announce that connection");
        client.Dispose();
        Transport.TestAdoptHook = null;

        // S22-N3: setting up an accepted connection fails: the socket is closed, the host keeps accepting.
        var host2 = new Transport { DisposeFlushMilliseconds = 0 };
        host2.Listen(port + 1);
        Transport.TestAdoptHook = t => { if (t != host2) return; Transport.TestAdoptHook = null; throw new ObjectDisposedException("socket reset"); };
        var c2 = new Transport { DisposeFlushMilliseconds = 0 };
        c2.Connect("127.0.0.1", port + 1);
        bool closed = SawDisconnect(c2, 3000);
        Check(closed && host2.ConnectionCount == 0, "an accepted connection whose setup fails is closed, not leaked (peer saw the close: " + closed + ")");
        var c3 = new Transport { DisposeFlushMilliseconds = 0 };
        c3.Connect("127.0.0.1", port + 1);
        Check(Wait(() => host2.ConnectionCount == 1, 3000), "the host still accepts the next one");
        c2.Dispose(); c3.Dispose(); host2.Dispose();
    }

    static Transport[] Pair(int port, out int hostConn)
    {
        var host = new Transport { DisposeFlushMilliseconds = 0 };
        host.Listen(port);
        var client = new Transport { DisposeFlushMilliseconds = 0 };
        client.Connect("127.0.0.1", port);
        int id = -1;
        Wait(() => { NetEvent e; while (host.TryDequeue(out e)) if (e.Kind == NetEventKind.Connected) id = e.ConnId; return id >= 0; }, 3000);   // (re-run at the end only reads more events)
        Wait(() => client.ConnectionCount == 1, 3000);
        hostConn = id;
        return new[] { host, client };
    }

    static int ClientConn(Transport client) { int id = 0; NetEvent e; while (client.TryDequeue(out e)) if (e.Kind == NetEventKind.Connected) id = e.ConnId; return id; }

    static void Backpressure(int port)
    {
        long hi = Transport.HighWaterBytes, lo = Transport.LowWaterBytes;
        Transport.HighWaterBytes = 2L << 20; Transport.LowWaterBytes = 1L << 20;
        int stalls = Transport.TestStalls;
        try
        {
            int hc; var p = Pair(port, out hc); var host = p[0]; var client = p[1];
            int cc = ClientConn(client);
            const int Count = 60, Size = 512 * 1024;   // 30 MB, a save stream's worth for this cap
            for (int i = 0; i < Count; i++)
            {
                var m = new byte[Size]; BitConverter.GetBytes(i).CopyTo(m, 0); m[Size - 1] = (byte)i;
                client.SendBulk(cc, m);
            }
            Thread.Sleep(300);   // the consumer is away: the queue fills to the cap and the reader stops
            long peak = host.ReceivedBytesWaiting(hc);
            int next = 0; bool order = true; var clock = Stopwatch.StartNew();
            while (next < Count && clock.ElapsedMilliseconds < 20000)
            {
                peak = Math.Max(peak, host.ReceivedBytesWaiting(hc));
                NetEvent e;
                if (!host.TryDequeue(out e)) { Thread.Sleep(1); continue; }
                if (e.Kind != NetEventKind.Data) continue;
                if (e.Data.Length != Size || BitConverter.ToInt32(e.Data, 0) != next || e.Data[Size - 1] != (byte)next) order = false;
                next++;
                Thread.Sleep(2);   // slow consumer
            }
            Check(next == Count && order, "a slow consumer gets all " + Count + " bulk messages in order (" + next + ", order " + order + ")");
            Check(peak <= Transport.HighWaterBytes + Protocol.MaxMessageBytes, "the receive queue stayed under the cap (peak " + peak / 1024 + " KB, cap " + Transport.HighWaterBytes / 1024 + " KB)");
            Check(Transport.TestStalls > stalls, "the reader paused while the queue was full (" + (Transport.TestStalls - stalls) + " stalls)");
            client.Dispose(); host.Dispose();
        }
        finally { Transport.HighWaterBytes = hi; Transport.LowWaterBytes = lo; }
    }

    static void StallThenClose(int port, bool dispose)
    {
        long hi = Transport.HighWaterBytes, lo = Transport.LowWaterBytes;
        Transport.HighWaterBytes = 1L << 20; Transport.LowWaterBytes = 512 * 1024;
        try
        {
            int before = Transport.TestReceiving, stalls = Transport.TestStalls;
            int hc; var p = Pair(port, out hc); var host = p[0]; var client = p[1];
            int cc = ClientConn(client);
            for (int i = 0; i < 8; i++) client.SendBulk(cc, new byte[512 * 1024]);
            Check(Wait(() => Transport.TestStalls > stalls, 5000), (dispose ? "dispose" : "close") + ": the host's reader stalled on a full queue");
            var w = Stopwatch.StartNew();
            if (dispose) host.Dispose(); else host.Disconnect(hc);
            client.Dispose();
            bool ended = Wait(() => Transport.TestReceiving <= before, 2000);
            Check(ended && w.ElapsedMilliseconds < 1000, (dispose ? "dispose" : "close") + " during a stall ends the receive threads promptly (" + w.ElapsedMilliseconds + " ms)");
            if (!dispose) host.Dispose();
        }
        finally { Transport.HighWaterBytes = hi; Transport.LowWaterBytes = lo; }
    }
}
