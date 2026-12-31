using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>Host and clients over real loopback TCP with a misbehaving middle box between them. The simulated links of the other suites
/// work on whole messages; this one works on bytes, below the framing of src/Core/Net/Transport.cs: it cuts the stream into tiny pieces,
/// stalls it, resets it or closes it in the middle of a message, closes one direction only, and goes silent while staying open. The
/// players join again as the runners do; at the end everybody is in step, no message arrived mangled and nothing threw. The sessions'
/// clock runs at Speed times real time, so that the 30 s silence limit is seen in seconds.
///
///   COOP_TCP_SEEDS=N / COOP_TCP_FROM=S / COOP_TCP_ONLY=S   (default 1 seed, about 8 s real time each)</summary>
static class TcpChaosTest
{
    const int HostPort = 12971, ProxyPort = 12972;
    const double Speed = 6;
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[tcp] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try
        {
            int only = 0, n; int.TryParse(Environment.GetEnvironmentVariable("COOP_TCP_ONLY"), out only);
            if (!int.TryParse(Environment.GetEnvironmentVariable("COOP_TCP_SEEDS"), out n) || n <= 0) n = 1;
            int from = only > 0 ? only : TestSeeds.From("COOP_TCP_FROM");
            for (int s = from; s < from + (only > 0 ? 1 : n); s++) Play(s, only > 0);
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "TCP PASSED" : "TCP: " + failed + " FAILED");
        return failed;
    }

    /// <summary>One proxied connection: two pump threads, and a fault the test sets.</summary>
    sealed class Pipe
    {
        public readonly TcpClient A, B; readonly Random _r; readonly object _lock = new object();
        public volatile bool Tiny, Hole, Dead; public long StallUntil; public int CutAfter = -1; public bool Reset; int _ends;
        public Pipe(TcpClient a, TcpClient b, int seed)
        {
            A = a; B = b; _r = new Random(seed); a.NoDelay = b.NoDelay = true;
            Start(a, b); Start(b, a);
        }
        void Start(TcpClient x, TcpClient y) { new Thread(() => Pump(x, y)) { IsBackground = true, Name = "proxy" }.Start(); }
        int Next(int n) { lock (_lock) return _r.Next(n); }

        void Pump(TcpClient x, TcpClient y)
        {
            var buf = new byte[32 * 1024];
            try
            {
                var from = x.GetStream(); var to = y.GetStream();
                int n;
                while (!Dead && (n = from.Read(buf, 0, buf.Length)) > 0)
                {
                    if (Hole) continue;   // read and swallowed: both ends still see an open connection
                    int at = 0, tiny = Tiny ? 400 : 0;   // the first bytes in tiny pieces, across the length words
                    while (at < n && !Dead)
                    {
                        while (!Dead && Environment.TickCount < Interlocked.Read(ref StallUntil)) Thread.Sleep(5);
                        int k = at < tiny ? Math.Min(1 + Next(9), n - at) : n - at;
                        if (CutAfter >= 0)
                        {   // the rest of the budget goes through, then the connection ends in the middle of whatever this is
                            k = Math.Min(k, CutAfter); CutAfter -= k;
                            if (k > 0) to.Write(buf, at, k);
                            if (CutAfter <= 0) { Kill(Reset); return; }
                        }
                        else to.Write(buf, at, k);
                        at += k;
                    }
                }
                if (!Dead) try { y.Client.Shutdown(SocketShutdown.Send); } catch (Exception) { }   // pass the end on
            }
            catch (Exception) { Kill(false); }
            if (Interlocked.Increment(ref _ends) == 2) Kill(false);
        }

        public void HalfClose() { try { B.Client.Shutdown(SocketShutdown.Send); } catch (Exception) { } }

        public void Kill(bool reset)
        {
            Dead = true;
            foreach (var c in new[] { A, B }) { try { if (reset) c.LingerState = new LingerOption(true, 0); c.Close(); } catch (Exception) { } }
        }
    }

    sealed class Proxy : IDisposable
    {
        readonly TcpListener _l; readonly int _seed; int _n; volatile bool _off; public readonly List<Pipe> Pipes = new List<Pipe>();
        public Proxy(int seed)
        {
            _seed = seed; _l = new TcpListener(IPAddress.Loopback, ProxyPort + Transport.TestPortOffset); _l.Start();
            new Thread(() =>
            {
                while (!_off)
                {
                    TcpClient a = null;
                    try { a = _l.AcceptTcpClient(); var b = new TcpClient(); b.Connect(IPAddress.Loopback, HostPort + Transport.TestPortOffset); lock (Pipes) Pipes.Add(new Pipe(a, b, _seed * 100 + ++_n)); }
                    catch (Exception) { if (a != null) a.Close(); if (!_off) Thread.Sleep(20); }
                }
            }) { IsBackground = true, Name = "proxy accept" }.Start();
        }
        public Pipe Pick(Random r) { lock (Pipes) { var l = Pipes.Where(p => !p.Dead && !p.Hole).ToList(); return l.Count == 0 ? null : l[r.Next(l.Count)]; } }
        public void Calm() { lock (Pipes) foreach (var p in Pipes) { p.Tiny = false; p.StallUntil = 0; if (p.Hole) p.Kill(false); } }
        public void Dispose() { _off = true; try { _l.Stop(); } catch (Exception) { } lock (Pipes) foreach (var p in Pipes) p.Kill(false); }
    }

    sealed class Client { public string Name; public Transport T; public FakeHospital G; public CoopSession S; public double BackAt = -1; public string Rejected; }

    static void Play(int seed, bool verbose)
    {
        var r = new Random(seed * 401 + 3);
        var watch = Stopwatch.StartNew(); Func<double> clock = () => watch.Elapsed.TotalSeconds * Speed;
        var log = new List<string>(); Action<string> say = x => { lock (log) log.Add(clock().ToString("0.00") + " " + x); };
        var did = new SortedDictionary<string, int>(StringComparer.Ordinal);
        Action<string> note = k => { int c; did.TryGetValue(k, out c); did[k] = c + 1; say("--- " + k); };
        var made = new List<Transport>();
        var host = new Transport(); made.Add(host); host.Listen(HostPort);
        using (var proxy = new Proxy(seed))
        try
        {
            var g = new FakeHospital("host", seed) { PadBytes = 600 * 1024, Money = 500000 };
            var hs = new CoopSession(g, host, Role.Host, new SessionOptions { Name = "host", Log = say }, clock); g.Session = hs;
            var cl = new List<Client>(); int no = 0, joins = 0;
            Action<Client> join = c =>
            {
                if (c.S != null) { c.S.Dispose(); c.T.Dispose(); }
                c.T = new Transport { DisposeFlushMilliseconds = 20 }; made.Add(c.T); c.T.Connect("127.0.0.1", ProxyPort);
                c.G = new FakeHospital(c.Name, seed * 50 + ++no) { InLevelFlag = false };
                c.S = new CoopSession(c.G, c.T, Role.Client, new SessionOptions { Name = c.Name, PlayerKey = c.Name, RunId = c.Name, Log = say }, clock); c.G.Session = c.S;
                c.S.Rejected += why => c.Rejected = why; c.BackAt = -1; joins++;
            };
            for (int i = 0; i < 2; i++) { var c = new Client { Name = "N" + i }; cl.Add(c); join(c); }
            double last = clock();
            Action step = () =>
            {
                double now = clock(), dt = Math.Min(0.5, now - last); last = now;
                g.Tick(dt); hs.Update();
                foreach (var c in cl)
                {
                    c.S.Update();
                    if (c.S.State != ClientState.Closed) continue;
                    if (c.BackAt < 0) c.BackAt = now + 1 + r.Next(3); else if (now >= c.BackAt) join(c);
                }
                Thread.Sleep(3);
            };
            int sent = 0; double end = 42, nextFault = 3;
            while (clock() < end)
            {
                step();
                if (r.Next(3) == 0)
                {
                    var a = new PlayerAction { Kind = r.Next(3) == 0 ? ActionKind.BuildRoom : r.Next(2) == 0 ? ActionKind.HireStaff : ActionKind.SetPrice };
                    a.Args["price"] = r.Next(900).ToString(); a.Args["illness"] = "i" + r.Next(5); a.Args["name"] = new string('x', r.Next(3000));
                    int k = r.Next(3); if (k == 2) g.Local(a); else if (cl[k].S.State == ClientState.Active) cl[k].G.Local(a);
                    sent++;
                }
                if (clock() < nextFault) continue;
                nextFault = clock() + 0.5 + r.NextDouble() * 4;
                var p = proxy.Pick(r); if (p == null) continue;
                switch (r.Next(9))
                {
                    case 0: case 1: p.Tiny = true; note("tiny"); break;
                    case 2: case 3: p.StallUntil = Environment.TickCount + r.Next(100, 900); note("stall"); break;
                    case 4: p.Reset = true; p.CutAfter = r.Next(2, 5000); note("reset"); break;
                    case 5: case 6: p.Reset = false; p.CutAfter = r.Next(2, 5000); note("cut"); break;
                    case 7: p.HalfClose(); note("half-close"); break;
                    default: p.Hole = true; note("silent"); break;
                }
            }
            proxy.Calm(); g.Frozen = true;
            if (hs.State == ClientState.Active) hs.RequestPause(false);
            Func<bool> same = () => cl.All(c => c.S.State == ClientState.Active && c.G.DigestText() == g.DigestText() && c.G.Money == g.Money) && hs.LoadingCount == 0;
            double until = clock() + 60;
            while (clock() < until && !same()) step();
            bool ok = same(); double took = clock() - end;
            string tag = "seed " + seed + ": " + sent + " requests, " + joins + " joins, " + string.Join(" ", did.Select(kv => kv.Key + ":" + kv.Value).ToArray());
            List<string> wrong; lock (log) wrong = log.Where(l => l.Contains("undecodable") || l.Contains(" threw") || l.Contains("desync with") || l.Contains("replay of")).ToList();
            Check(ok, tag + ": everybody back and in step " + took.ToString("0.0") + " s after the line got better" + (ok ? "" : " (" + string.Join(",", cl.Select(c => c.Name + " " + c.S.State + " " + c.Rejected).ToArray()) + ")"));
            Check(wrong.Count == 0 && cl.All(c => c.Rejected == null), "seed " + seed + ": no mangled message, no desync, nobody refused for good (" + string.Join(" | ", wrong.Take(3).ToArray()) + ")");
            if (!ok || wrong.Count > 0) { Console.WriteLine("     rerun: COOP_TCP_ONLY=" + seed + " mono bin/test.exe TcpChaos"); lock (log) foreach (var l in log.Skip(Math.Max(0, log.Count - (verbose ? 120 : 15)))) Console.WriteLine("       " + l); }
            foreach (var c in cl) c.S.Dispose();
            hs.Dispose();
        }
        finally { foreach (var t in made) { t.DisposeFlushMilliseconds = 20; t.Dispose(); } }
    }
}
