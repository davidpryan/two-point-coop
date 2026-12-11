// Mid-game joins into large late-game saves. A late-game level save is JSON text of 5-15 MB in the hospitals measured
// so far (docs/SESSION.md) and the game allows up to 256 MB (SaveSizeLimit); deflate packs it to about 30%. Here the
// host's save carries a JSON-like block of that size (PerfBench.FakeSave) while two players are already in the game and
// keep playing, and one or three more join:
//   - the joiners get in and every copy agrees; the players already in are not dropped and their requests keep coming
//     back quickly (the save goes on the bulk lane, behind their traffic);
//   - the host packs each snapshot once, however many players it goes to (each pack of a big save holds the host's game);
//   - a joiner whose link drops at 90% of the download gets in on the next try;
//   - over a slow line the download takes longer than the load limit, and the limit waits (docs/INTERNET.md).
//
//   COOP_BIGJOIN_MB=a,b,...   save sizes in MB (default 40; the PC-sized run: 15,60,150,250)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

static class BigJoinTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[bigjoin] " + what); if (!ok) failed++; }
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
    static string S(double s) { return s.ToString("0.0", Inv) + " s"; }

    public static int Run()
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var sizes = new List<int>();
            string env = Environment.GetEnvironmentVariable("COOP_BIGJOIN_MB");
            if (!string.IsNullOrEmpty(env)) foreach (string x in env.Split(',')) { int n; if (int.TryParse(x.Trim(), out n) && n > 0) sizes.Add(n); }
            if (sizes.Count == 0) sizes.Add(40);
            foreach (int mb in sizes) { JoinWhilePlaying(mb, 1); JoinWhilePlaying(mb, 2); }
            DropAtNinetyPercent(Math.Min(sizes.Max(), 40));
            SlowLine(Math.Min(sizes.Max(), 15));
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine((failed == 0 ? "BIGJOIN PASSED" : "BIGJOIN: " + failed + " FAILED") + " (" + watch.ElapsedMilliseconds + " ms)");
        return failed;
    }

    static readonly Dictionary<int, byte[]> Saves = new Dictionary<int, byte[]>();
    static byte[] Save(int mb) { byte[] b; if (!Saves.TryGetValue(mb, out b)) Saves[mb] = b = PerfBench.FakeSave(mb * 1024 * 1024, 900 + mb); return b; }

    sealed class Rtt
    {
        public readonly Dictionary<PlayerAction, double> Sent = new Dictionary<PlayerAction, double>();
        public readonly List<double> Took = new List<double>();
        public int Ended;
        public void Hook(CoopSession s, Func<double> now)
        {
            s.ActionAccepted += a => End(a, now());
            s.ActionRefused += (a, why) => End(a, now());
        }
        void End(PlayerAction a, double t) { double at; if (Sent.TryGetValue(a, out at)) { Sent.Remove(a); Took.Add(t - at); Ended++; } }
    }

    /// <summary>Players in a game (host on a 10 Mbit/s home line shared by everyone), then `joiners` more join (four in all)
    /// a host whose save is mb MB while those already in keep building and hiring.</summary>
    static void JoinWhilePlaying(int mb, int joiners)
    {
        string tag = mb + " MB, " + joiners + " joining";
        var w = new SimWorld("good-wifi", 700 + mb + joiners);
        w.Host.Lag.BytesPerSecond = 1.2 * 1024 * 1024; w.Host.Lag.SharedUpload = true;   // ~10 Mbit/s up for everyone
        w.Host.Game.Money = 900000;
        var rtt = new Rtt();
        // four players at most: the host, 3 - joiners already in, the joiners
        var a = w.AddClient("A", "kA"); var b = joiners == 1 ? w.AddClient("B", "kB") : a;
        rtt.Hook(a.Session, w.Clock); if (b != a) rtt.Hook(b.Session, w.Clock);
        if (!w.RunUntil(() => w.Active(a) && w.Active(b), 30)) { Check(false, tag + ": the players already in did not join"); return; }

        w.Host.Game.PadData = Save(mb);
        int packs0 = Squeeze.Packs, saves0 = w.Host.Game.Saves;
        var hostWall = new Stopwatch();
        var cs = new List<SimWorld.Member>();
        for (int i = 0; i < joiners; i++) cs.Add(w.AddClient("J" + i, "kJ" + i));
        double t0 = w.Hub.Now; var rng = new Random(mb);
        var joinedAt = new Dictionary<string, double>();
        var duringRtt = new List<double>();
        while (w.Hub.Now - t0 < 600)
        {
            hostWall.Start(); w.Step(); hostWall.Stop();
            foreach (var c in cs) if (w.Active(c) && !joinedAt.ContainsKey(c.Name)) joinedAt[c.Name] = w.Hub.Now - t0;
            if (joinedAt.Count == cs.Count || cs.Any(c => c.Session.State == ClientState.Closed)) break;
            // the players already in keep playing (the join pause stops the game clock, not the requests)
            if (rng.NextDouble() < 0.05)
            {
                var m = rng.Next(2) == 0 ? a : b;
                var act = new PlayerAction { Kind = rng.Next(2) == 0 ? ActionKind.BuildRoom : ActionKind.HireStaff };
                act.Args["kind"] = "x" + rng.Next(4);
                rtt.Sent[act] = w.Hub.Now; m.Game.Local(act);
            }
        }
        duringRtt.AddRange(rtt.Took);
        w.Host.Game.PadData = null;   // later resyncs (none expected) would be small
        string joined = string.Join(", ", joinedAt.Select(kv => kv.Key + " " + S(kv.Value)).ToArray());
        Check(joinedAt.Count == joiners, tag + ": everyone joining gets in (" + joined + " t=" + S(w.Hub.Now - t0) + " " + string.Join(",", cs.Select(c => c.Name + ":" + c.Session.State + ":" + c.RejectedWith).ToArray()) + string.Join("", cs.Where(c => c.ClosedWith != null).Select(c => "; " + c.Name + ": " + c.ClosedWith).ToArray()) + ")");
        Check(w.Active(a) && w.Active(b) && a.ClosedWith == null && b.ClosedWith == null, tag + ": the players already in stay in");
        int packs = Squeeze.Packs - packs0, saves = w.Host.Game.Saves - saves0;
        Check(packs <= saves && saves <= joiners, tag + ": the host saved " + saves + " time(s) and packed " + packs + " time(s) for " + joiners + " joiner(s) (each holds the host's game)");
        var sorted = duringRtt.OrderBy(x => x).ToList();
        double p95 = sorted.Count > 0 ? sorted[(int)(sorted.Count * 0.95)] : 0;
        Check(rtt.Sent.Count == 0 || w.RunUntil(() => rtt.Sent.Count == 0, 15), tag + ": every request of the players in the game ends (" + rtt.Ended + " ended, " + rtt.Sent.Count + " open)");
        Check(sorted.Count == 0 || p95 < 2.0, tag + ": their requests come back quickly during the download (95% within " + S(p95) + ", " + sorted.Count + " requests)");
        string diff = w.Settled();
        Check(diff == "", tag + ": every copy agrees (" + diff + ")");
        Check(!w.Host.Session.HoldsSnapshot, tag + ": the host does not keep the big save in memory after the join");
        if (joiners == 1)
        {
            var sw = Stopwatch.StartNew(); byte[] z = Squeeze.Pack(Save(mb)); long packMs = sw.ElapsedMilliseconds; sw.Restart();
            Squeeze.Unpack(z, Save(mb).Length); long unpackMs = sw.ElapsedMilliseconds;
            Console.WriteLine("     [bigjoin] " + mb + " MB save packs to " + z.Length / 1024 / 1024 + " MB in " + packMs + " ms (host game held), unpacks in " + unpackMs + " ms (this machine)");
        }
        Console.WriteLine("     [bigjoin] " + tag + ": " + joined + "; sim wall " + hostWall.ElapsedMilliseconds + " ms");
    }

    /// <summary>A late-game save to a player over a host's old DSL line (48 KB/s up): the download takes minutes, longer than the
    /// 300 s load limit for the big sizes, and the player still gets in; the player already in keeps playing.</summary>
    static void SlowLine(int mb)
    {
        var w = new SimWorld("slow-upload", 778, 0, o => o.LoadTimeoutSeconds = 300);
        var a = w.AddClient("A", "kA");
        if (!w.RunUntil(() => w.Active(a), 30)) { Check(false, "slow line: A did not join"); return; }
        w.Host.Game.PadData = Save(mb);
        var j = w.AddClient("J", "kJ");
        double t0 = w.Hub.Now;
        bool ok = w.RunUntil(() => w.Active(j) || j.Session.State == ClientState.Closed, 1500);
        Check(ok && w.Active(j) && w.Active(a), "slow line: a " + mb + " MB save reaches a player over 48 KB/s in " + S(w.Hub.Now - t0) + " (" + j.Session.State + " " + j.ClosedWith + ")");
        w.Host.Game.PadData = null;
        Check(w.Settled() == "", "slow line: every copy agrees");
    }

    /// <summary>The joiner's link drops when 90% of the save has arrived; its next attempt gets the whole save again and gets in.</summary>
    static void DropAtNinetyPercent(int mb)
    {
        var w = new SimWorld("good-wifi", 777);
        w.Host.Lag.BytesPerSecond = 1.2 * 1024 * 1024;
        var a = w.AddClient("A", "kA");
        if (!w.RunUntil(() => w.Active(a), 30)) { Check(false, "drop at 90%: A did not join"); return; }
        w.Host.Game.PadData = Save(mb);
        var j = w.AddClient("J", "kJ");
        bool reached = w.RunUntil(() => j.LastProgressTotal > 0 && j.LastProgressDone >= j.LastProgressTotal * 0.9, 300);
        Check(reached, "drop at 90%: the download reaches 90% (" + j.LastProgressDone / 1024 + " of " + j.LastProgressTotal / 1024 + " KB)");
        w.Hub.Drop(j.End);
        w.Run(2);
        Check(j.Session.State == ClientState.Closed && j.RejectedWith == null, "the joiner sees a lost link, not a refusal (" + j.ClosedWith + ")");
        var again = w.AddClient("J", "kJ");
        double t0 = w.Hub.Now;
        bool ok = w.RunUntil(() => w.Active(again), 300);
        Check(ok && w.Active(a), "its next attempt gets in after " + S(w.Hub.Now - t0) + " and the player already in stays");
        w.Host.Game.PadData = null;
        Check(w.Settled() == "", "and every copy agrees");
    }
}
