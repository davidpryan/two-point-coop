using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>In-memory network on a simulated clock: one host end with a connection per client, client ends with connection 1.
/// Wrap each end in a LagTransport for delay and loss.</summary>
sealed class SimHub
{
    public double Now;
    int _nextConn = 1;
    public sealed class End : ITransport
    {
        public readonly ConcurrentQueue<NetEvent> Events = new ConcurrentQueue<NetEvent>();
        public readonly Dictionary<int, KeyValuePair<End, int>> Links = new Dictionary<int, KeyValuePair<End, int>>();   // my conn id -> (peer end, peer's conn id for me)
        public int ConnectionCount { get { return Links.Count; } }
        public void Poll() { }
        public bool TryDequeue(out NetEvent e) { return Events.TryDequeue(out e); }
        /// <summary>Beyond what TCP or Steam reliable can do (they never repeat or reorder), for proving the session does not rely on it:
        /// each message sent is repeated with probability DupProb, and held back behind the next one with probability ReorderProb.
        /// Off by default; tests switch it on after the join handshake (the handshake itself needs the real transports' order).</summary>
        public double DupProb, ReorderProb; public Random Chaos = new Random(1);
        NetEvent _held; bool _hasHeld; End _heldTo;
        static readonly HashSet<string> ChaosTopics = new HashSet<string> { Wire.ActDone, Wire.ActAns, Wire.Decision, Wire.HostStateTopic, Wire.Dig, Wire.DigRes, Wire.Players, Wire.Cursor, Wire.ActReq };
        /// <summary>Only the steady-state traffic is repeated or reordered: not the join handshake and the save stream.</summary>
        static bool Chaotic(byte[] payload)
        {
            try
            {
                var m = Protocol.Decode(payload);
                return m.Type == MsgType.Snapshot || m.Type == MsgType.SnapDelta || (m.Type == MsgType.Game && ChaosTopics.Contains(m.Text));
            }
            catch (Exception) { return false; }
        }
        /// <summary>Measuring and tampering hooks for the traffic tests: Observe sees every payload this end sends, Tamper may replace it.</summary>
        public Action<byte[]> Observe; public Func<byte[], byte[]> Tamper;
        /// <summary>A dead link nobody is told about (InternetTest): nothing this end sends or is sent arrives, and no event comes.</summary>
        public bool Dark;
        public void Send(int connId, byte[] payload)
        {
            if (Observe != null) Observe(payload);
            if (Tamper != null) payload = Tamper(payload);
            KeyValuePair<End, int> l;
            if (!Links.TryGetValue(connId, out l)) return;
            if (Dark || l.Key.Dark) return;
            var ev = new NetEvent { Kind = NetEventKind.Data, ConnId = l.Value, Data = payload };
            var q = l.Key.Events;
            if ((DupProb > 0 || ReorderProb > 0) && !Chaotic(payload)) { q.Enqueue(ev); return; }
            if (_hasHeld && _heldTo == l.Key) { q.Enqueue(ev); q.Enqueue(_held); _hasHeld = false; return; }
            if (ReorderProb > 0 && Chaos.NextDouble() < ReorderProb) { if (_hasHeld) _heldTo.Events.Enqueue(_held); _held = ev; _heldTo = l.Key; _hasHeld = true; return; }
            q.Enqueue(ev);
            if (DupProb > 0 && Chaos.NextDouble() < DupProb) q.Enqueue(ev);
        }
        /// <summary>Releases a held-back message (call from the sim step so a lone message is only late, never lost).</summary>
        public void ReleaseHeld()
        {
            if (!_hasHeld) return;
            _heldTo.Events.Enqueue(_held); _hasHeld = false;
        }
        public void Disconnect(int connId)
        {
            KeyValuePair<End, int> l;
            if (!Links.TryGetValue(connId, out l)) return;
            Links.Remove(connId); l.Key.Links.Remove(l.Value);
            l.Key.Events.Enqueue(new NetEvent { Kind = NetEventKind.Disconnected, ConnId = l.Value });
        }
        public void Dispose() { }
    }

    public readonly End HostEnd = new End();

    /// <summary>A new client end, already connected to the host.</summary>
    public End Connect()
    {
        var c = new End();
        int hostConn = _nextConn++;
        c.Links[1] = new KeyValuePair<End, int>(HostEnd, hostConn);
        HostEnd.Links[hostConn] = new KeyValuePair<End, int>(c, 1);
        HostEnd.Events.Enqueue(new NetEvent { Kind = NetEventKind.Connected, ConnId = hostConn });
        c.Events.Enqueue(new NetEvent { Kind = NetEventKind.Connected, ConnId = 1 });
        return c;
    }

    /// <summary>The link dies (cable pulled): both ends are told.</summary>
    public void Drop(End client) { client.Events.Enqueue(new NetEvent { Kind = NetEventKind.Disconnected, ConnId = 1 }); client.Disconnect(1); }
}

/// <summary>A host and clients on a SimHub, with the fake games; Step advances simulated time.</summary>
sealed class SimWorld
{
    public sealed class Member
    {
        public string Name; public FakeHospital Game; public CoopSession Session; public SimHub.End End; public LagTransport Lag;
        public readonly List<string> Refused = new List<string>(), Log = new List<string>();
        public string RejectedWith, ClosedWith; public bool Joined; public int Steps; public long LastProgressDone, LastProgressTotal; public int ProgressEvents;
    }

    public readonly SimHub Hub = new SimHub();
    public readonly Member Host = new Member { Name = "host" };
    public readonly List<Member> Clients = new List<Member>();
    readonly string _profile; readonly int _seed; int _n;
    public double Dt = 0.05;
    /// <summary>Until then the host's frame does not run (InternetTest: a big save holding the host's game).</summary>
    public double HostFrozenUntil = -1;
    public Action<SessionOptions> Tune;
    public Func<double> Clock { get { return () => Hub.Now; } }

    static NetProfile NoLag = new NetProfile("none", 0, 0, 0, 0, 0);

    public SimWorld(string profile, int seed, int hostPad = 0, Action<SessionOptions> tune = null)
    {
        _profile = profile; _seed = seed; Tune = tune;
        Host.Game = new FakeHospital("host", seed * 31 + 1) { PadBytes = hostPad };
        Host.Lag = Wrap(Hub.HostEnd);
        Host.Session = new CoopSession(Host.Game, Host.Lag, Role.Host, Opts(Host, "host"), Clock);
        Host.Game.Session = Host.Session;
        Hook(Host);
    }

    LagTransport Wrap(ITransport t)
    {
        NetProfile p;
        int s = _seed * 7 + (++_n);
        if (NetProfile.TryGet(_profile, out p)) return p.Wrap(t, Clock, s);
        return new LagTransport(t, 0, 0, 0, Clock, s);
    }

    SessionOptions Opts(Member m, string name)
    {
        var o = new SessionOptions { Name = name, ModVersion = "0.1.0", Os = "windows", Log = s => { lock (m.Log) m.Log.Add(s); } };
        if (Tune != null) Tune(o);
        return o;
    }

    void Hook(Member m)
    {
        m.Session.ActionRefused += (a, why) => m.Refused.Add(a.Kind + ":" + why);
        m.Session.Rejected += why => m.RejectedWith = why;
        m.Session.Closed += why => m.ClosedWith = why;
        m.Session.Joined += () => m.Joined = true;
        if (m == Host) m.Session.PlayerLeft += (i, n) => m.Game.Locks.ReleaseAll(i);   // CoopRunner: ReleaseEditLocks(player)
        m.Session.LoadProgress += (d, t) => { m.LastProgressDone = d; m.LastProgressTotal = t; m.ProgressEvents++; };
    }

    public Member AddClient(string name, string key = "", Action<FakeHospital> game = null, Action<SessionOptions> tune = null)
    {
        var m = new Member { Name = name };
        m.Game = new FakeHospital(name, _seed * 31 + 100 + Clients.Count + _n) { InLevelFlag = false };
        if (game != null) game(m.Game);
        m.End = Hub.Connect();
        m.Lag = Wrap(m.End);
        var o = Opts(m, name); o.PlayerKey = key;
        if (tune != null) tune(o);
        m.Session = new CoopSession(m.Game, m.Lag, Role.Client, o, Clock);
        m.Game.Session = m.Session;
        Hook(m);
        Clients.Add(m);
        return m;
    }

    public IEnumerable<Member> All { get { yield return Host; foreach (var c in Clients) yield return c; } }

    public void Step()
    {
        Hub.Now += Dt;
        foreach (var m in All.ToList())
        {
            // the host's game frozen (a long save): its frame does not run, but its send thread still empties the socket
            if (m == Host && Hub.Now < HostFrozenUntil) { Host.Lag.Poll(); continue; }
            m.Game.Tick(Dt); m.Session.Update();
            if (m.End != null && ++m.Steps % 4 == 0) m.End.ReleaseHeld();
            if (m.Steps % 4 == 0 && Hub.HostEnd != null && m == Host) Hub.HostEnd.ReleaseHeld();
        }
    }

    /// <summary>Chaos on every end (duplicates and reordering beyond what the real transports do).</summary>
    public void Chaos(double dup, double reorder)
    {
        int s = 1;
        foreach (var e in new[] { Hub.HostEnd }.Concat(Clients.Where(c => c.End != null).Select(c => c.End))) { e.DupProb = dup; e.ReorderProb = reorder; e.Chaos = new Random(_seed * 13 + s++); }
    }

    /// <summary>Changes the network of every end now (latency, jitter, loss in seconds/fraction, upload bytes per second; 0 = no cap).</summary>
    public void SetNet(double latency, double jitter, double loss, double bytesPerSecond)
    {
        foreach (var m in All) if (m.Lag != null)
        {
            if (bytesPerSecond <= 0 && m.Lag.BytesPerSecond > 0) m.Lag.FlushAll();   // what waits on the old cap goes now (LagTransport cannot drain a queue at speed 0)
            m.Lag.SetProfile(latency, jitter, loss); m.Lag.BytesPerSecond = bytesPerSecond;
        }
    }

    public void Run(double seconds) { double end = Hub.Now + seconds; while (Hub.Now < end) Step(); }

    public bool RunUntil(Func<bool> cond, double maxSeconds)
    {
        double end = Hub.Now + maxSeconds;
        while (Hub.Now < end) { if (cond()) return true; Step(); }
        return cond();
    }

    public bool Active(Member m) { return m.Session.State == ClientState.Active; }

    /// <summary>Freezes the host's own life (days, patients) for a few seconds so the copies can catch up, then compares.</summary>
    public string Settled(double seconds = 4)
    {
        Host.Game.Frozen = true;
        Run(seconds);
        string d = Differences();
        Host.Game.Frozen = false;
        return d;
    }

    /// <summary>Same digest, same host-owned numbers, same patients, on every copy that is in step.</summary>
    public string Differences()
    {
        var l = new List<string>();
        string hd = Host.Game.DigestText();
        foreach (var c in Clients.Where(x => x.Session.State == ClientState.Active))
        {
            if (c.Game.DigestText() != hd) l.Add(c.Name + " digest differs: " + string.Join(" | ", Host.Game.Digest().Where(kv => !c.Game.Digest().ContainsKey(kv.Key) || c.Game.Digest()[kv.Key] != kv.Value).Select(kv => kv.Key).ToArray()));
            if (c.Game.Money != Host.Game.Money || c.Game.Day != Host.Game.Day || c.Game.Paused != Host.Game.Paused || c.Game.Speed != Host.Game.Speed || c.Game.Loans != Host.Game.Loans)
                l.Add(c.Name + " host state differs: money " + c.Game.Money + "/" + Host.Game.Money + " day " + c.Game.Day + "/" + Host.Game.Day + " paused " + c.Game.Paused + "/" + Host.Game.Paused + " speed " + c.Game.Speed + "/" + Host.Game.Speed);
            foreach (var p in Host.Game.Patients.Values)
            {
                FakeHospital.Patient q;
                if (!c.Game.Patients.TryGetValue(p.Id, out q)) continue;
                if (Math.Abs(q.X - p.X) > 0.05 || Math.Abs(q.Y - p.Y) > 0.05 || q.Mood != p.Mood || q.Treated != p.Treated) { l.Add(c.Name + " patient " + p.Id + " differs"); break; }
            }
            if (c.Game.Orphans > 0) l.Add(c.Name + " has " + c.Game.Orphans + " orphan decisions");
        }
        return string.Join("; ", l.ToArray());
    }
}
