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
        public void Send(int connId, byte[] payload)
        {
            KeyValuePair<End, int> l;
            if (Links.TryGetValue(connId, out l)) l.Key.Events.Enqueue(new NetEvent { Kind = NetEventKind.Data, ConnId = l.Value, Data = payload });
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
        public string RejectedWith, ClosedWith; public bool Joined; public long LastProgressDone, LastProgressTotal; public int ProgressEvents;
    }

    public readonly SimHub Hub = new SimHub();
    public readonly Member Host = new Member { Name = "host" };
    public readonly List<Member> Clients = new List<Member>();
    readonly string _profile; readonly int _seed; int _n;
    public double Dt = 0.05;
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

    public void Step() { Hub.Now += Dt; foreach (var m in All.ToList()) { m.Game.Tick(Dt); m.Session.Update(); } }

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
