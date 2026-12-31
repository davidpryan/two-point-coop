using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TwoPointCoop.Core.Net;

/// <summary>
/// Sweep 34 Steam: P2PTransport's framing below the session. A sequence number per peer shows a Steam session that failed
/// and lost what it held (S34-N1: no message torn across the hole, the peer dropped so it reconnects), Steam's
/// P2PSessionConnectFail drops the peer at once, and a session is closed only after Steam has sent its last packets
/// (S34-N2: a disconnect or a dispose no longer throws away the goodbye queued before it).
/// </summary>
static class P2PFrameTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[p2pframe] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        try { Whole(); Wraparound(); SilentLoss(); ReportedLoss(); DisconnectDrains(); DisposeDrains(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "P2PFRAME PASSED" : "P2PFRAME: " + failed + " FAILED");
        return failed;
    }

    sealed class End
    {
        public FakeSteam Steam; public P2PTransport T; public int Conn;
        public readonly List<byte[]> Got = new List<byte[]>();
        public int Connects, Disconnects; public readonly List<string> Notes = new List<string>();
        public void Drain()
        {
            NetEvent e;
            while (T.TryDequeue(out e))
            {
                if (e.Kind == NetEventKind.Connected) { Connects++; Conn = e.ConnId; }
                else if (e.Kind == NetEventKind.Disconnected) Disconnects++;
                else if (e.Kind == NetEventKind.Data) Got.Add(e.Data);
                else if (e.Text != null) Notes.Add(e.Text);
            }
        }
    }

    sealed class Pair
    {
        public readonly FakeSteamNet Net = new FakeSteamNet();
        public End Host = new End(), Client = new End();
        public bool HostGone, ClientGone;
        public Pair()
        {
            Host.Steam = Net.NewUser("host"); Client.Steam = Net.NewUser("client");
            Func<double> clock = () => Net.Now;
            Host.T = P2PTransport.Host(Host.Steam, "tpc-frame", "1", false, clock);
            RunUntil(() => Host.T.LobbyReady, 5);
            Client.T = P2PTransport.Join(Client.Steam, Host.T.LobbyId, "tpc-frame", "1", 0, clock);
            RunUntil(() => Host.Connects > 0 && Client.Connects > 0, 10);
        }
        public void Step()
        {
            Net.Step(0.05);
            if (!HostGone) Host.T.Poll();
            if (!ClientGone && Client.T != null) Client.T.Poll();
            Host.Drain(); if (Client.T != null) Client.Drain();
        }
        public bool RunUntil(Func<bool> c, double s) { double end = Net.Now + s; while (Net.Now < end) { if (c()) return true; Step(); } return c(); }
        public void Run(double s) { double end = Net.Now + s; while (Net.Now < end) Step(); }
    }

    static byte[] Fill(int n, byte b) { var a = new byte[n]; for (int i = 0; i < n; i++) a[i] = b; return a; }
    static bool Is(byte[] got, int n, byte b) { return got.Length == n && got.All(x => x == b); }
    static bool AllWhole(List<byte[]> got, params KeyValuePair<int, byte>[] kinds) { return got.All(g => kinds.Any(k => Is(g, k.Key, k.Value))); }
    static KeyValuePair<int, byte> K(int n, byte b) { return new KeyValuePair<int, byte>(n, b); }

    static void Whole()
    {
        var p = new Pair();
        Check(p.Host.Connects == 1 && p.Client.Connects == 1, "host and client connect through the fake Steam");
        p.Host.T.Send(p.Host.Conn, Fill(500 * 1024, 0xA1));
        p.Host.T.SendBulk(p.Host.Conn, Fill(100 * 1024, 0xB2));
        p.Host.T.Send(p.Host.Conn, Fill(10, 0xC3));
        p.Client.T.Send(p.Client.Conn, Fill(300 * 1024, 0xD4));
        p.Run(3);
        Check(p.Client.Got.Count == 3 && AllWhole(p.Client.Got, K(500 * 1024, 0xA1), K(100 * 1024, 0xB2), K(10, 0xC3)), "pieced, bulk and small messages arrive whole with numbered packets (" + p.Client.Got.Count + ")");
        Check(p.Host.Got.Count == 1 && Is(p.Host.Got[0], 300 * 1024, 0xD4), "and the other way");
        p.Run(5);
        Check(p.Host.Disconnects == 0 && p.Client.Disconnects == 0 && p.Host.T.SessionBreaks == 0 && p.Client.T.SessionBreaks == 0, "pings and data keep their numbering: no drop on a sound link");
    }

    /// <summary>S36-R2: the numbering wraps past uint.MaxValue without a false hole (set near the end on both sides by reflection).</summary>
    static void Wraparound()
    {
        var p = new Pair();
        const uint nearEnd = uint.MaxValue - 2;
        SetSeq(p.Host.T, "SendSeq", nearEnd); SetSeq(p.Client.T, "RecvSeq", nearEnd);
        SetSeq(p.Client.T, "SendSeq", nearEnd); SetSeq(p.Host.T, "RecvSeq", nearEnd);
        for (int i = 0; i < 8; i++) { p.Host.T.Send(p.Host.Conn, Fill(10, (byte)i)); p.Client.T.Send(p.Client.Conn, Fill(10, (byte)i)); }
        p.Run(3);
        Check(p.Client.Got.Count == 8 && p.Host.Got.Count == 8 && p.Host.T.SessionBreaks == 0 && p.Client.T.SessionBreaks == 0 && p.Host.Disconnects == 0 && p.Client.Disconnects == 0,
            "the sequence number wraps past uint.MaxValue without a drop (" + p.Client.Got.Count + "/" + p.Host.Got.Count + ")");
        Check(GetSeq(p.Host.T, "SendSeq") < 100 && GetSeq(p.Client.T, "RecvSeq") == GetSeq(p.Host.T, "SendSeq"), "both sides wrapped to the same number");
    }

    static object OnlyPeer(P2PTransport t)
    {
        var peers = (System.Collections.IDictionary)typeof(P2PTransport).GetField("_peers", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(t);
        foreach (object v in peers.Values) return v;
        throw new InvalidOperationException("no peer");
    }
    static void SetSeq(P2PTransport t, string field, uint v) { object peer = OnlyPeer(t); peer.GetType().GetField(field).SetValue(peer, v); }
    static uint GetSeq(P2PTransport t, string field) { object peer = OnlyPeer(t); return (uint)peer.GetType().GetField(field).GetValue(peer); }

    static void SilentLoss()
    {
        var p = new Pair();
        p.Net.BytesPerSecond = 150 * 1024;
        p.Host.T.Send(p.Host.Conn, Fill(600 * 1024, 0xA1));   // three pieces, about 4 s at this rate
        p.Run(1.6);
        Check(p.Client.Got.Count == 0, "a 600 KB message is part way over");
        p.Host.Steam.LoseSession(p.Client.Steam.MyId, false);   // Steam drops its queue and says nothing
        Check(p.Host.Steam.Lost > 0, "Steam lost queued pieces (" + p.Host.Steam.Lost + ")");
        p.Host.T.Send(p.Host.Conn, Fill(600 * 1024, 0xB2));
        p.Host.T.Send(p.Host.Conn, Fill(20, 0xC3));
        p.RunUntil(() => p.Client.Disconnects > 0 && p.Host.Disconnects > 0, 15);
        Check(AllWhole(p.Client.Got, K(600 * 1024, 0xA1), K(600 * 1024, 0xB2), K(20, 0xC3)), "no torn message is delivered (" + string.Join(",", p.Client.Got.Select(g => g.Length.ToString()).ToArray()) + ")");
        Check(p.Client.Disconnects == 1 && p.Client.T.SessionBreaks == 1 && p.Client.Notes.Any(n => n.Contains("was due")), "the client sees the hole in the numbering and drops the host: " + p.Client.Notes.LastOrDefault());
        Check(p.Host.Disconnects == 1, "its bye drops the player on the host too, so the session reconnects and sends a fresh save");
        bool again = p.RunUntil(() => p.Host.Connects == 2 && p.Client.Connects == 2, 15);
        p.Net.BytesPerSecond = 0;
        p.Host.T.Send(p.Host.Conn, Fill(300 * 1024, 0xE5));
        p.Run(2);
        Check(again && p.Client.Got.Count > 0 && Is(p.Client.Got.Last(), 300 * 1024, 0xE5), "the knock that follows connects afresh and the numbering starts over");
    }

    static void ReportedLoss()
    {
        var p = new Pair();
        p.Host.Steam.LoseSession(p.Client.Steam.MyId, true);
        p.Step();
        Check(p.Host.Disconnects == 1 && p.Host.Notes.Any(n => n.Contains("P2PSessionConnectFail")), "Steam's session failure drops the player at once: " + p.Host.Notes.LastOrDefault());
        p.Run(1);
        Check(p.Client.Disconnects == 1, "and the client hears the bye");
    }

    static void DisconnectDrains()
    {
        var p = new Pair();
        p.Net.BytesPerSecond = 300 * 1024;
        p.Host.T.Send(p.Host.Conn, Fill(600 * 1024, 0xA1));   // e.g. the session's Reject or goodbye, still in Steam's queue
        p.Step();
        p.Host.T.Disconnect(p.Host.Conn);
        Check(P2PTransport.ClosingCount(p.Host.Steam) == 1 && p.Host.Steam.Closes == 0, "the session is not closed while Steam still holds data for it");
        p.RunUntil(() => p.Client.Disconnects > 0, 10);
        Check(p.Client.Got.Count == 1 && Is(p.Client.Got[0], 600 * 1024, 0xA1) && p.Host.Steam.Lost == 0, "the client gets the whole message before the bye");
        p.Run(0.5);
        Check(P2PTransport.ClosingCount(p.Host.Steam) == 0 && p.Host.Steam.Closes == 1, "then the session is closed");
        // The fake throws a closed session's queue away, as Steam does: closing at once would have lost it.
        p.Host.Steam.Send(p.Client.Steam.MyId, new byte[100]); p.Host.Steam.Close(p.Client.Steam.MyId);
        Check(p.Host.Steam.Lost == 1, "(the fake Steam drops what a close finds queued)");
    }

    static void DisposeDrains()
    {
        var p = new Pair();
        p.Net.BytesPerSecond = 200 * 1024;
        p.Client.T.Send(p.Client.Conn, Fill(400 * 1024, 0xD4));   // the client's "left" before its transport goes
        p.Step();
        p.Client.T.Dispose(); p.ClientGone = true;
        bool heard = p.RunUntil(() => p.Host.Disconnects > 0, 10);
        Check(heard && p.Host.Got.Count == 1 && Is(p.Host.Got[0], 400 * 1024, 0xD4) && p.Client.Steam.Lost == 0, "a disposed transport's last message and bye still arrive (closed by another transport's poll)");
        bool closed = p.RunUntil(() => P2PTransport.ClosingCount(p.Client.Steam) == 0, 3);
        Check(closed && p.Client.Steam.Closes == 1, "its session is closed once sent");
        p.HostGone = true; p.Host.T.Dispose();
        double t0 = p.Net.Now;
        while (P2PTransport.ClosingCount(p.Host.Steam) > 0 && p.Net.Now - t0 < 5) { p.Net.Step(0.05); P2PTransport.PumpClosings(); }
        Check(P2PTransport.ClosingCount(p.Host.Steam) == 0, "PumpClosings (the Steam link's tick) finishes closes when no transport is left");
    }
}
