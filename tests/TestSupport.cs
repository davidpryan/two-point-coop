using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TwoPointCoop.Core.Net;

/// <summary>A fresh temp folder per call, under the system temp path.</summary>
static class TestTemp
{
    static int _n;
    public static string New(string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), "tpcoop-test-" + System.Diagnostics.Process.GetCurrentProcess().Id + "-" + name + "-" + Interlocked.Increment(ref _n));
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        return dir;
    }
}

/// <summary>Where a fuzzer's seeds start (COOP_*_FROM, default 1), so that runs can be split over cores and reach new seeds.</summary>
static class TestSeeds
{
    public static int From(string variable) { int n; return int.TryParse(Environment.GetEnvironmentVariable(variable), out n) && n > 0 ? n : 1; }
}

/// <summary>An in-memory ITransport end: what is sent on connection 1 of one end shows up as Data on connection 1 of the other.</summary>
sealed class MemTransport : ITransport
{
    readonly ConcurrentQueue<NetEvent> _events = new ConcurrentQueue<NetEvent>();
    public MemTransport Peer;
    public readonly List<byte[]> Sent = new List<byte[]>();
    public int ConnectionCount { get { return 1; } }
    public void Poll() { }
    public bool TryDequeue(out NetEvent e) { return _events.TryDequeue(out e); }
    public void Send(int connId, byte[] payload) { Sent.Add(payload); if (Peer != null) Peer._events.Enqueue(new NetEvent { Kind = NetEventKind.Data, ConnId = 1, Data = payload }); }
    public void Disconnect(int connId) { }
    public void Dispose() { }

    public static void Pair(out MemTransport a, out MemTransport b)
    {
        a = new MemTransport(); b = new MemTransport(); a.Peer = b; b.Peer = a;
        a._events.Enqueue(new NetEvent { Kind = NetEventKind.Connected, ConnId = 1 });
        b._events.Enqueue(new NetEvent { Kind = NetEventKind.Connected, ConnId = 1 });
    }
}

/// <summary>A transport that records what is sent and delivers nothing (the tests' stand-in inner transport).</summary>
sealed class RecordingTransport : ITransport
{
    public readonly List<KeyValuePair<int, byte[]>> Sent = new List<KeyValuePair<int, byte[]>>();
    public int ConnectionCount { get { return 1; } }
    public void Poll() { }
    public bool TryDequeue(out NetEvent e) { e = null; return false; }
    public void Send(int connId, byte[] payload) { Sent.Add(new KeyValuePair<int, byte[]>(connId, payload)); }
    public void Disconnect(int connId) { }
    public void Dispose() { }
}
