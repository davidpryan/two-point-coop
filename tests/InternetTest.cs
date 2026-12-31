// The internet test tier: the session over simulated internet links (NetProfile "far-away", "mobile", "slow-upload",
// and mixes where each player has a different line), plus what plain profiles leave out: link stalls (wifi roaming, a
// mobile hand-over), a dead link nobody is told about (a NAT that forgot the connection, a router reboot, a laptop
// lid), one host upload shared by every player, and the host away from its level for longer than the silence limit.
// Everything runs on the in-memory SimHub and the simulated clock (no ports, no sleeps).
//
//   COOP_NET_SEEDS=N   seeds of the play run per profile (default 2)
//   COOP_NET_ONLY=P    only that profile's play run, verbose
//
// What each check guards, and the numbers it found, are in docs/INTERNET.md.
using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

static class InternetTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[inet] " + what); if (!ok) failed++; }
    static void Note(string what) { Console.WriteLine("     [inet] " + what); }
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
    static string S(double s) { return s.ToString("0.0", Inv) + " s"; }

    public static int Run()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            string only = Environment.GetEnvironmentVariable("COOP_NET_ONLY");
            int seeds;
            if (!int.TryParse(Environment.GetEnvironmentVariable("COOP_NET_SEEDS"), out seeds) || seeds <= 0) seeds = 2;
            if (string.IsNullOrEmpty(only))
            {
                LinkModel();
                SilentClientLink();
                SilentHost();
                HostDiesAway();
                HostSilentInHandshake();
                HostSilentMidTransfer();
                ClientDiesWhileHostAway();
                NoFalseSilence();
                Stalls();
                SharedUploadJoins();
                DualStack();
            }
            foreach (string p in new[] { "far-away", "mobile", "slow-upload", "mixed" })
                if (string.IsNullOrEmpty(only) || only == p)
                    for (int s = TestSeeds.From("COOP_NET_FROM"), end = s + seeds; s < end; s++) Play(p, s, !string.IsNullOrEmpty(only));
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine((failed == 0 ? "INET PASSED" : "INET: " + failed + " FAILED") + " (" + watch.ElapsedMilliseconds + " ms)");
        return failed;
    }

    // ---- helpers

    sealed class Ledger
    {
        public readonly Dictionary<PlayerAction, double> SentAt = new Dictionary<PlayerAction, double>();
        public readonly Dictionary<PlayerAction, int> Ends = new Dictionary<PlayerAction, int>();
        public readonly List<double> Rtt = new List<double>();
        public int Twice;
        public void Hook(CoopSession s, Func<double> now)
        {
            s.ActionAccepted += a => End(a, now(), true);
            s.ActionRefused += (a, why) => End(a, now(), false);
        }
        void End(PlayerAction a, double t, bool ok)
        {
            double sent;
            if (!SentAt.TryGetValue(a, out sent)) return;
            int n; Ends.TryGetValue(a, out n); Ends[a] = n + 1; if (n > 0) Twice++;
            if (ok && n == 0) Rtt.Add(t - sent);
        }
        public int Open { get { return SentAt.Keys.Count(a => !Ends.ContainsKey(a)); } }
    }

    static PlayerAction Act(SimWorld w, SimWorld.Member m, Dictionary<SimWorld.Member, Ledger> led, ActionKind k, params string[] kv)
    {
        var a = new PlayerAction { Kind = k };
        for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
        Ledger l;
        if (m.Session.Role == Role.Client && led.TryGetValue(m, out l)) l.SentAt[a] = w.Hub.Now;
        m.Game.Local(a);
        return a;
    }

    /// <summary>Sets one end's line: latency, jitter in seconds, loss fraction, upload in KB/s (0 = none), stalls a minute.</summary>
    static void Line(SimWorld.Member m, NetProfile p)
    {
        m.Lag.SetProfile(p.LatencyMs / 1000, p.JitterMs / 1000, p.LossPercent / 100);
        m.Lag.BytesPerSecond = p.UploadKBps * 1024; m.Lag.PacketBytes = p.PacketBytes;
        m.Lag.StallsPerMinute = p.StallsPerMinute; m.Lag.StallSeconds = p.StallSeconds; m.Lag.SharedUpload = p.SharedUpload;
    }

    static NetProfile P(string name) { NetProfile p; if (!NetProfile.TryGet(name, out p)) throw new Exception("no profile " + name); return p; }

    static bool AllActive(SimWorld w) { return w.Clients.All(c => w.Active(c)) && w.Host.Session.ActivePlayers.Count == w.Clients.Count; }

    // ---- the link model itself

    /// <summary>The new LagTransport pieces on a bare in-memory pair: a stall holds everything back then delivers it in order,
    /// a dark link swallows without a word, a shared upload splits one line between connections.</summary>
    static void LinkModel()
    {
        double now = 0;
        MemTransport a, b; MemTransport.Pair(out a, out b);
        var lag = new LagTransport(a, 0.05, 0, 0, () => now, 3);
        { NetEvent x; while (a.TryDequeue(out x)) { } while (b.TryDequeue(out x)) { } }
        var rx = new List<int>();
        Action<double> run = secs => { double end = now + secs; while (now < end - 1e-9) { now += 0.01; lag.Poll(); NetEvent e; while (b.TryDequeue(out e)) if (e.Kind == NetEventKind.Data) rx.Add(int.Parse(Protocol.Decode(e.Data).Text)); } };
        Func<int, byte[]> msg = i => Protocol.Encode(new Message { Type = MsgType.Game, Text = i.ToString() });
        for (int i = 0; i < 5; i++) lag.Send(1, msg(i));
        lag.Stall(2);
        for (int i = 5; i < 10; i++) lag.Send(1, msg(i));
        run(1.9);
        Check(rx.Count == 0 && lag.Stalled, "a stalled link delivers nothing while it lasts (" + rx.Count + " arrived)");
        run(0.3);
        Check(rx.Count == 10 && rx.SequenceEqual(Enumerable.Range(0, 10)), "then everything arrives at once, in order (" + string.Join(",", rx.Select(x => x.ToString()).ToArray()) + ")");

        rx.Clear(); lag.Dark = true;
        for (int i = 0; i < 5; i++) lag.Send(1, msg(i));
        run(1);
        NetEvent ev; bool anyEvent = a.TryDequeue(out ev);
        Check(rx.Count == 0 && lag.Swallowed == 5 && !anyEvent, "a dark link swallows every message and nobody is told (" + lag.Swallowed + " swallowed)");
        lag.Dark = false;

        // shared upload: two connections, one 10 KB/s line, 20 KB to each: both finish around 4 s (not 2 s each)
        now = 0;
        var hub = new SimHub();
        var c1 = hub.Connect(); var c2 = hub.Connect();
        var host = new LagTransport(hub.HostEnd, 0.01, 0, 0, () => hub.Now, 4) { BytesPerSecond = 10 * 1024, SharedUpload = true };
        var done = new Dictionary<SimHub.End, double>();
        foreach (var c in new[] { c1, c2 }) { NetEvent e; while (c.TryDequeue(out e)) { } }
        for (int i = 0; i < 5; i++) { host.SendBulk(1, new byte[4 * 1024]); host.SendBulk(2, new byte[4 * 1024]); }
        var last = new Dictionary<SimHub.End, int>();
        while (hub.Now < 10 && done.Count < 2)
        {
            hub.Now += 0.01; host.Poll();
            foreach (var c in new[] { c1, c2 }) { NetEvent e; while (c.TryDequeue(out e)) if (e.Kind == NetEventKind.Data) { int n; last.TryGetValue(c, out n); last[c] = ++n; if (n == 5) done[c] = hub.Now; } }
        }
        Check(done.Count == 2 && done.Values.All(t => t > 3.0 && t < 4.6) && done.Values.Max() > 3.8, "a shared 10 KB/s upload sends 20 KB to each of two players in about 4 s, side by side ("
            + string.Join(", ", done.Values.Select(t => S(t)).ToArray()) + ")");
    }

    // ---- dead links

    /// <summary>One player's link dies without a word (no Disconnected on either side). The host must drop that player and
    /// the player's copy must give up the link (so its runner reconnects), each within the silence limit; the others play on.
    /// Before the silence limit neither side ever noticed over a quiet link.</summary>
    static void SilentClientLink()
    {
        var w = new SimWorld("far-away", 41);
        w.Host.Game.SpawnApplicants = false;
        var led = new Dictionary<SimWorld.Member, Ledger>();
        var a = w.AddClient("A", "kA"); var b = w.AddClient("B", "kB");
        Check(w.RunUntil(() => AllActive(w), 60), "far-away: two players join");
        double limit = w.Host.Session.Options.SilenceSeconds;
        int aIndex = a.Session.LocalIndex;
        a.End.Dark = true;
        double t0 = w.Hub.Now;
        double hostSaw = -1, clientSaw = -1;
        w.RunUntil(() =>
        {
            if (hostSaw < 0 && !w.Host.Session.ActivePlayers.Contains(aIndex)) hostSaw = w.Hub.Now - t0;
            if (clientSaw < 0 && a.Session.State == ClientState.Closed) clientSaw = w.Hub.Now - t0;
            return hostSaw >= 0 && clientSaw >= 0;
        }, limit + 15);
        Check(hostSaw > limit - 2 && hostSaw < limit + 3, "the host drops a player whose link died silently after ~" + limit + " s (" + (hostSaw < 0 ? "never" : S(hostSaw)) + ")");
        Check(clientSaw > limit - 2 && clientSaw < limit + 3 && a.ClosedWith != null && a.ClosedWith.Contains("lost") && a.RejectedWith == null,
            "the player's copy closes as after a lost link (so it reconnects), not as a refusal (" + (clientSaw < 0 ? "never" : S(clientSaw)) + ": " + a.ClosedWith + ")");
        Check(w.Active(b) && b.ClosedWith == null, "the other player plays on");
        // the line comes back: the player reconnects into the same slot
        var again = w.AddClient("A", "kA");
        Check(w.RunUntil(() => w.Active(again), 60) && again.Session.LocalIndex == aIndex, "after the line is back the player rejoins in the same slot (" + again.Session.LocalIndex + ")");
        Check(w.Settled() == "", "and every copy agrees");
    }

    /// <summary>The host's line dies silently: every client gives up within the limit (its runner then retries).</summary>
    static void SilentHost()
    {
        var w = new SimWorld("good-wifi", 42);
        var a = w.AddClient("A", "kA"); var b = w.AddClient("B", "kB");
        Check(w.RunUntil(() => AllActive(w), 30), "good-wifi: two players join");
        w.Hub.HostEnd.Dark = true;
        double t0 = w.Hub.Now, limit = w.Host.Session.Options.SilenceSeconds;
        bool closed = w.RunUntil(() => w.Clients.All(c => c.Session.State == ClientState.Closed), limit + 10);
        Check(closed && w.Hub.Now - t0 > limit - 2, "both players notice the host has gone after ~" + limit + " s (" + S(w.Hub.Now - t0) + ")");
        Check(w.Clients.All(c => c.RejectedWith == null && c.ClosedWith != null && c.ClosedWith.Contains("lost")), "as a lost link, so they reconnect (" + a.ClosedWith + ")");
    }

    /// <summary>Sweep 20 R1: the host dies while away from its level (a level change, quitting to the menu). The client used to
    /// reset its silence timer while the host was away and waited forever; now the host repeats "away" every few seconds and
    /// the client gives up after the long (busy) limit.</summary>
    static void HostDiesAway()
    {
        var w = new SimWorld("good-wifi", 51);
        var a = w.AddClient("A", "kA");
        Check(w.RunUntil(() => w.Active(a), 30), "away: a player joins");
        w.Host.Game.InLevelFlag = false;
        w.Host.Session.HostLevelChanging("at the main menu");
        w.Run(2);
        Check(a.Session.HostAway, "away: the client sees the host away");
        w.Run(60);
        Check(a.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Count == 1, "away: a minute at the menu drops nobody (the host's keepalive and the client's heartbeat)");
        w.Hub.HostEnd.Dark = true; w.HostFrozenUntil = 1e9;
        double t0 = w.Hub.Now, limit = CoopSession.BusySilenceSeconds;
        bool closed = w.RunUntil(() => a.Session.State == ClientState.Closed, limit + 20);
        Check(closed && w.Hub.Now - t0 > limit - 5 && a.ClosedWith != null && a.ClosedWith.Contains("lost"),
            "away: a client notices a host that died while away after the long limit (" + S(w.Hub.Now - t0) + ", " + a.Session.State + " " + a.ClosedWith + ")");
    }

    /// <summary>Sweep 20 R2: a host that never answers the hello (it died right after accepting the connection). The client
    /// reset its timer in the handshake and never gave up.</summary>
    static void HostSilentInHandshake()
    {
        var w = new SimWorld("good-wifi", 52);
        w.Hub.HostEnd.Dark = true; w.HostFrozenUntil = 1e9;
        var a = w.AddClient("A", "kA");
        double limit = w.Host.Session.Options.SilenceSeconds;
        bool closed = w.RunUntil(() => a.Session.State == ClientState.Closed, limit + 10);
        Check(closed && a.ClosedWith != null && a.ClosedWith.Contains("lost") && a.RejectedWith == null,
            "handshake: a client gives up on a host that never answers its hello within the limit (" + S(w.Hub.Now) + ", " + a.Session.State + " " + a.ClosedWith + ")");
    }

    /// <summary>Sweep 20 R2: the host goes silent in the middle of the save transfer. The client reset its timer while loading;
    /// before SaveEnd the host owes it chunks and the player list every second.</summary>
    static void HostSilentMidTransfer()
    {
        var w = new SimWorld("far-away", 54, 8 * 1024 * 1024);
        var a = w.AddClient("A", "kA");
        w.RunUntil(() => a.LastProgressDone > 0, 60);
        Check(a.Session.State == ClientState.Loading, "mid-transfer: the save transfer started (" + a.LastProgressDone + "/" + a.LastProgressTotal + ")");
        w.Hub.HostEnd.Dark = true; w.HostFrozenUntil = 1e9;
        double t0 = w.Hub.Now, limit = w.Host.Session.Options.SilenceSeconds;
        bool closed = w.RunUntil(() => a.Session.State == ClientState.Closed, limit + 30);
        Check(closed && a.ClosedWith != null && a.ClosedWith.Contains("lost"),
            "mid-transfer: a client gives up on a host that went silent within the limit (" + S(w.Hub.Now - t0) + ", " + a.Session.State + " " + a.ClosedWith + ", " + a.LastProgressDone + "/" + a.LastProgressTotal + ")");
    }

    /// <summary>Sweep 20 R3: a player whose link dies while the host is away. The host stopped counting silence while away, so
    /// the new level was sent to the dead player too and held everyone paused for LoadTimeoutSeconds (120 s).</summary>
    static void ClientDiesWhileHostAway()
    {
        var w = new SimWorld("good-wifi", 56);
        var a = w.AddClient("A", "kA"); var b = w.AddClient("B", "kB");
        Check(w.RunUntil(() => AllActive(w), 30), "dead while away: two players join");
        int aIndex = a.Session.LocalIndex;
        w.Host.Game.InLevelFlag = false;
        w.Host.Session.HostLevelChanging("loading");
        w.Run(2);
        a.End.Dark = true;
        w.Run(w.Host.Session.Options.SilenceSeconds + 10);
        Check(!w.Host.Session.ActivePlayers.Contains(aIndex), "dead while away: the host drops the silent player while it is away");
        Check(w.Active(b), "dead while away: the other player stays");
        w.Host.Game.Level = "l2"; w.Host.Game.InLevelFlag = true;
        w.Host.Session.HostLevelReady(false);
        double t0 = w.Hub.Now;
        bool back = w.RunUntil(() => w.Active(b) && !w.Host.Game.Paused, 30);
        Check(back, "dead while away: the new level is not held paused for the dead player (" + S(w.Hub.Now - t0) + ", paused " + w.Host.Game.Paused + ")");
    }

    /// <summary>Long quiet spells that are not a dead link must never trip the limit: the host away from its level (a long
    /// load), a player whose game takes a minute to load the save, a game left paused, a long host autosave.</summary>
    static void NoFalseSilence()
    {
        var w = new SimWorld("far-away", 43);
        var a = w.AddClient("A", "kA");
        Check(w.RunUntil(() => AllActive(w), 60), "far-away: a player joins");
        double limit = w.Host.Session.Options.SilenceSeconds;

        // host away twice the limit (loading a big level, then back in the same level)
        w.Host.Game.InLevelFlag = false;
        w.Host.Session.HostLevelChanging("loading");
        w.Run(limit * 2);
        w.Host.Game.InLevelFlag = true;
        w.Host.Session.HostLevelReady(true);
        w.Run(5);
        Check(w.Active(a) && a.ClosedWith == null && w.Host.Session.ActivePlayers.Count == 1, "the host away from its level for " + (int)(limit * 2) + " s drops nobody (" + a.Session.State + ")");

        // a slow PC: the joining game takes 1.5x the limit to load the save
        var slow = w.AddClient("S", "kS", g => g.DeferLoads = true);
        bool got = w.RunUntil(() => slow.Game.PendingLoad != null, 60);
        w.Run(limit * 1.5);
        if (slow.Game.PendingLoad != null) slow.Game.CompleteLoad();
        Check(got && w.RunUntil(() => w.Active(slow), 20) && slow.ClosedWith == null, "a player whose game loads the save for " + (int)(limit * 1.5) + " s still joins (" + slow.Session.State + " " + slow.ClosedWith + ")");

        // the host's game frozen for twice the limit while it saves a big hospital for another joiner
        // (what the host sends after the save started waits for the frame to end; what it sent before still leaves)
        w.Host.Game.Saving = () => { if (w.HostFrozenUntil < w.Hub.Now) { w.HostFrozenUntil = w.Hub.Now + limit * 2; w.Host.Lag.HoldSends(limit * 2); } };
        var late = w.AddClient("L", "kL");
        bool lateIn = w.RunUntil(() => w.Active(late) && w.Host.Session.ActivePlayers.Count == 3, limit * 2 + 60);
        w.Host.Game.Saving = null;
        Check(lateIn && w.Clients.All(c => w.Active(c) && c.ClosedWith == null), "the host's game frozen " + (int)(limit * 2) + " s by the save for a join keeps everyone, and the joiner gets in ("
            + string.Join(",", w.Clients.Select(c => c.Name + " " + c.Session.State + " " + c.ClosedWith).ToArray()) + ")");

        // paused for twice the limit: heartbeats keep both sides alive
        w.Host.Session.RequestPause(true);
        w.Run(limit * 2);
        Check(AllActive(w) && w.Clients.All(c => c.ClosedWith == null), "a game left paused for " + (int)(limit * 2) + " s keeps everyone (" + string.Join(",", w.Clients.Select(c => c.Name + " " + c.Session.State + " " + c.ClosedWith).ToArray()) + "; host sees " + string.Join(",", w.Host.Session.ActivePlayers.Select(i => i.ToString()).ToArray()) + ")");
        w.Host.Session.RequestPause(false);

        // the host busy (a long autosave) for a while: the host's own sends go on in the sim, so this is the floor case
        w.Host.Session.HostBusy(true, "autosave"); w.Run(10); w.Host.Session.HostBusy(false, "");
        w.Run(3);
        Check(AllActive(w), "a 10 s autosave keeps everyone");
    }

    // ---- stalls

    /// <summary>The host's line stalls (nothing gets through, then it all arrives): short stalls cost nothing, one under the
    /// silence limit costs no player, one over it drops and the players reconnect. Every copy agrees afterwards.</summary>
    static void Stalls()
    {
        foreach (double secs in new[] { 3.0, 12.0, 25.0, 40.0 })
        {
            var w = new SimWorld("good-wifi", 44 + (int)secs);
            w.Host.Game.Money = 200000;
            var led = new Dictionary<SimWorld.Member, Ledger>();
            var a = w.AddClient("A", "kA"); var b = w.AddClient("B", "kB");
            foreach (var c in w.Clients) { var l = new Ledger(); l.Hook(c.Session, w.Clock); led[c] = l; }
            if (!w.RunUntil(() => AllActive(w), 30)) { Check(false, "stall " + secs + ": players did not join"); continue; }
            int resyncs = w.Host.Session.Resyncs;
            double limit = w.Host.Session.Options.SilenceSeconds;
            w.Host.Lag.Stall(secs);
            foreach (var c in w.Clients) c.Lag.Stall(secs);
            // both sides keep playing into the stall
            for (int i = 0; i < 6; i++) { Act(w, w.Clients[i % 2], led, ActionKind.BuildRoom, "kind", "s" + i); w.Run(0.5); }
            w.Run(secs + 5);
            bool over = secs > limit;
            if (!over)
            {
                Check(AllActive(w) && w.Clients.All(c => c.ClosedWith == null), "a " + secs + " s stall of the host's line drops nobody (" + string.Join(",", w.Clients.Select(c => c.Session.State.ToString()).ToArray()) + ")");
                Check(led.Values.All(l => l.Open == 0 && l.Twice == 0), "every request made during it ends once (open " + led.Values.Sum(l => l.Open) + ")");
                Check(w.Host.Session.Resyncs - resyncs <= 2, "it costs at most a couple of resyncs (" + (w.Host.Session.Resyncs - resyncs) + ")");
            }
            else
            {
                Check(w.Clients.All(c => c.Session.State == ClientState.Closed && c.ClosedWith != null && c.RejectedWith == null), "a " + secs + " s stall (over the " + limit + " s limit) closes the players as a lost link");
                var back = new[] { w.AddClient("A", "kA"), w.AddClient("B", "kB") };
                Check(w.RunUntil(() => back.All(c => w.Active(c)), 60), "and they reconnect when it is over");
            }
            string diff = w.Settled();
            Check(diff == "", "after a " + secs + " s stall every copy agrees (" + diff + ")");
        }
    }

    // ---- joins over one shared host upload

    /// <summary>Three players join at once over a host's slow shared upload (save that does not deflate): every one finishes,
    /// none hits the load limit, and the join time is what the line allows (not 3x one join, not starved by the game's traffic).</summary>
    static void SharedUploadJoins()
    {
        foreach (int kb in new[] { 300, 1200, 6000 })
        {
            // the mod's load limit (300 s); the 6 MB save needs longer than that on this line, which must not count as "not loading"
            var w = new SimWorld("slow-upload", 51 + kb, kb * 1024, o => o.LoadTimeoutSeconds = 300);
            w.Host.Game.PadZeros = false;
            double t0 = w.Hub.Now;
            var cs = new[] { w.AddClient("A", "kA"), w.AddClient("B", "kB"), w.AddClient("C", "kC") };
            var joinedAt = new Dictionary<string, double>();
            bool ok = w.RunUntil(() => { foreach (var c in cs) if (w.Active(c) && !joinedAt.ContainsKey(c.Name)) joinedAt[c.Name] = w.Hub.Now - t0; return joinedAt.Count == 3 || cs.Any(c => c.Session.State == ClientState.Closed); }, 900);
            double line = 3.0 * kb / P("slow-upload").UploadKBps;
            Check(ok && joinedAt.Count == 3, "slow-upload: three players join at once with a " + kb + " KB save over one " + P("slow-upload").UploadKBps + " KB/s upload (" + string.Join(", ", joinedAt.Select(kv => kv.Key + " " + S(kv.Value)).ToArray())
                + string.Join("", cs.Where(c => c.ClosedWith != null).Select(c => "; " + c.Name + " closed: " + c.ClosedWith).ToArray()) + "; the line needs " + S(line) + ")");
            if (joinedAt.Count == 3) Check(joinedAt.Values.Max() < line * 1.6 + 10, "the last join takes at most ~1.6x what the line needs (" + S(joinedAt.Values.Max()) + " vs " + S(line) + ")");
            Check(w.Settled() == "", "and every copy agrees");
        }
    }

    // ---- the real TCP transport: IPv6 and names

    /// <summary>The host listens on IPv4 and IPv6 at once; a player can connect by IPv4, by IPv6 and by a name.</summary>
    static void DualStack()
    {
        var host = new Transport();
        try
        {
            host.Listen(12993);
            var targets = new List<string> { "127.0.0.1", "localhost" };
            if (System.Net.Sockets.Socket.OSSupportsIPv6) targets.Add("::1");
            foreach (string addr in targets)
            {
                var client = new Transport();
                try
                {
                    client.Connect(addr, 12993);
                    bool hostSaw = false, clientSaw = false; string err = null;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    while (!(hostSaw && clientSaw) && err == null && watch.ElapsedMilliseconds < 5000)
                    {
                        NetEvent e;
                        while (host.TryDequeue(out e)) if (e.Kind == NetEventKind.Connected) hostSaw = true;
                        while (client.TryDequeue(out e)) { if (e.Kind == NetEventKind.Connected) clientSaw = true; else if (e.Kind == NetEventKind.Error) err = e.Text; }
                        System.Threading.Thread.Sleep(5);
                    }
                    Check(hostSaw && clientSaw, "tcp: a player connects to the dual-stack host by " + addr + (err != null ? " (" + err + ")" : ""));
                }
                finally { client.Dispose(); }
            }
        }
        finally { host.Dispose(); }
    }

    // ---- play over the internet profiles

    /// <summary>A host and three players on one profile ("mixed": host on good wifi, players far away, on mobile and on
    /// a slow line) play for two simulated minutes: everyone joins, nobody is dropped, every request ends once, copies agree,
    /// and the round trip of a request is what the line allows.</summary>
    static void Play(string profile, int seed, bool verbose)
    {
        bool mixed = profile == "mixed";
        var w = new SimWorld(mixed ? "good-wifi" : profile, 600 + seed * 7 + profile.Length, 250 * 1024);
        var rng = new Random(seed * 101 + profile.Length);
        w.Host.Game.Money = 400000;
        var led = new Dictionary<SimWorld.Member, Ledger>();
        string[] lines = { "far-away", "mobile", "slow-upload" };
        for (int i = 0; i < 3; i++)
        {
            var c = w.AddClient("P" + i, "k" + i);
            if (mixed) Line(c, P(lines[i]));
            var l = new Ledger(); l.Hook(c.Session, w.Clock); led[c] = l;
        }
        double t0 = w.Hub.Now;
        bool joined = w.RunUntil(() => AllActive(w), 240);
        string tag = profile + " seed " + seed;
        Check(joined, tag + ": three players join (" + S(w.Hub.Now - t0) + ")");
        if (!joined) { Note(string.Join(", ", w.Clients.Select(c => c.Name + " " + c.Session.State + " " + c.ClosedWith).ToArray())); return; }
        int resyncs = w.Host.Session.Resyncs, stalls = 0;
        double end = w.Hub.Now + 120;
        var kinds = new[] { ActionKind.BuildRoom, ActionKind.PlaceItem, ActionKind.HireStaff, ActionKind.SetPrice, ActionKind.SellItem, ActionKind.FireStaff, ActionKind.DeleteRoom };
        while (w.Hub.Now < end)
        {
            w.Step();
            if (rng.NextDouble() < 0.06)
            {
                var m = w.All.ElementAt(rng.Next(4));
                var k = kinds[rng.Next(kinds.Length)];
                var g = w.Host.Game;
                Func<IEnumerable<int>, string> pick = keys => { var l = keys.ToList(); return l.Count == 0 ? "9999" : l[rng.Next(l.Count)].ToString(); };
                switch (k)
                {
                    case ActionKind.BuildRoom: Act(w, m, led, k, "kind", "r" + rng.Next(5)); break;
                    case ActionKind.PlaceItem: Act(w, m, led, k, "room", pick(g.Rooms.Keys), "kind", "desk"); break;
                    case ActionKind.HireStaff: Act(w, m, led, k, "kind", "doc"); break;
                    case ActionKind.SetPrice: Act(w, m, led, k, "what", "t" + rng.Next(3), "value", (100 + rng.Next(100)).ToString()); break;
                    case ActionKind.SellItem: Act(w, m, led, k, "id", pick(g.Items.Keys)); break;
                    case ActionKind.FireStaff: Act(w, m, led, k, "id", pick(g.Staff.Keys)); break;
                    case ActionKind.DeleteRoom: if (rng.Next(4) == 0) Act(w, m, led, k, "id", pick(g.Rooms.Keys)); break;
                }
            }
        }
        w.Run(15);
        stalls = w.All.Sum(m => m.Lag.Stalls);
        string diff = w.Settled(6);
        int open = led.Values.Sum(l => l.Open), twice = led.Values.Sum(l => l.Twice);
        var rtts = led.Values.SelectMany(l => l.Rtt).OrderBy(x => x).ToList();
        double p50 = rtts.Count > 0 ? rtts[rtts.Count / 2] : -1, p95 = rtts.Count > 0 ? rtts[(int)(rtts.Count * 0.95)] : -1;
        Check(AllActive(w) && w.Clients.All(c => c.ClosedWith == null), tag + ": nobody dropped in two minutes (" + string.Join(",", w.Clients.Select(c => c.Name + " " + c.Session.State).ToArray()) + ", " + stalls + " stalls)");
        Check(open == 0 && twice == 0, tag + ": every request ended exactly once (open " + open + ", twice " + twice + ")");
        Check(diff == "", tag + ": every copy agrees (" + diff + ")");
        Check(w.Host.Session.Resyncs - resyncs <= 2, tag + ": at most a couple of resyncs while playing (" + (w.Host.Session.Resyncs - resyncs) + ")");
        Check(p95 > 0 && p95 < 3.5, tag + ": a request's round trip: median " + S(p50) + ", 95% under " + S(p95) + " (" + rtts.Count + " requests)");
        if (verbose) foreach (var m in w.All) Note(m.Name + ": " + m.Lag.Describe() + ", stalls " + m.Lag.Stalls + ", resent " + m.Lag.Resent);
    }
}
