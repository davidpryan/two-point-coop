using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using CoopPlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

/// <summary>
/// Game-free benchmark and budget check for a late-game hospital: about 300 patients, 80 staff, 1500 items, 4 players.
///
/// Entity frames are generated the way GameBridge.ReadEntities makes them (staff: mode, def, hap, nrg, xp; patients: illness, def,
/// hap, hp, dx, goto; positions that move while walking) with a synthetic hospital that walks, queues, gets treated, arrives and
/// leaves. Three parts:
///   1. the entity-frame pipeline alone (SnapdeltaHost / SnapdeltaClient): bytes per second and CPU per frame, at game speeds 1 and 3;
///   2. a whole 4-player session over the simulated network with the same traffic: bytes per second per client by message kind,
///      message counts, and the host's CPU per Update;
///   3. the snapshot (join) of a 5, 10 and 15 MB save: bytes on the wire, time to stream it under the load limits at 1 MB/s;
///   4. the digest's item hash (world.itemhash) at 2000 items.
/// The numbers are printed with "[perf]" (always with `mono bin/test.exe PerfBench`, or COOP_BENCH=1); the checks are the budgets in
/// docs/SESSION.md ("Performance").
/// </summary>
static class PerfBench
{
    static int failed;
    static bool verbose;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[perf] " + what); if (!ok) failed++; }
    static void Say(string s) { if (verbose) Console.WriteLine("[perf] " + s); }
    static string I(long n) { return n.ToString(CultureInfo.InvariantCulture); }

    public static int Run()
    {
        verbose = Environment.GetEnvironmentVariable("COOP_BENCH") == "1" || Environment.GetCommandLineArgs().Contains("PerfBench");
        var sw = Stopwatch.StartNew();
        try
        {
            EntityPipeline();
            WholeSession();
            Snapshots();
            DigestHashing();
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "PERF OK (" + sw.Elapsed.TotalSeconds.ToString("0.0") + " s)" : "PERF: " + failed + " FAILED");
        return failed;
    }

    // ------------------------------------------------------------------------------------------------------ the synthetic hospital

    /// <summary>A late-game hospital: patients and staff that move at game speed, with the stat and route props the bridge mirrors.</summary>
    sealed class Hospital
    {
        public sealed class Person
        {
            public int Id; public bool Staff; public float X, Y; public float Vx, Vy; public bool Walking;
            public float Hap, Hp, Dx, Nrg, Xp; public int Goto, Reason, Mode; public string Illness, Def;
        }
        public readonly List<Person> People = new List<Person>();
        readonly Random _r;
        int _nextId = 1;
        public float Speed = 1f;   // game speed multiplier
        static readonly string[] Illnesses = { "Illness_Flu", "Illness_Pukey", "Illness_LightHeaded", "Illness_Hairyitis", "Illness_SweatyPalms", "Illness_BrokenWind", "Illness_Fractured", "Illness_Mummified", "Illness_Slack_Tongue", "Illness_InvisibleCold" };
        static readonly string[] Defs = { "Patient_Male_01", "Patient_Female_01", "Patient_Male_02", "Patient_Female_02", "Patient_Elder_01", "Patient_Child_01" };
        static readonly string[] Modes = { "Normal", "Normal", "Normal", "Training", "OnBreak", "Resting" };
        static readonly string[] StaffDefs = { "Doctor", "Nurse", "Assistant", "Janitor" };

        public Hospital(int patients, int staff, int seed)
        {
            _r = new Random(seed);
            for (int i = 0; i < staff; i++) People.Add(Make(true));
            for (int i = 0; i < patients; i++) People.Add(Make(false));
        }

        Person Make(bool staff)
        {
            var p = new Person { Id = _nextId++, Staff = staff, X = (float)(_r.NextDouble() * 120 - 20), Y = (float)(_r.NextDouble() * 90 - 10), Walking = _r.NextDouble() < 0.6 };
            Retarget(p);
            p.Hap = 40 + (float)_r.NextDouble() * 55; p.Hp = 30 + (float)_r.NextDouble() * 70; p.Dx = (float)_r.NextDouble() * 100;
            p.Nrg = 30 + (float)_r.NextDouble() * 70; p.Xp = (float)_r.NextDouble() * 300;
            p.Illness = Illnesses[_r.Next(Illnesses.Length)]; p.Def = staff ? StaffDefs[_r.Next(StaffDefs.Length)] : Defs[_r.Next(Defs.Length)];
            p.Goto = _r.NextDouble() < 0.5 ? 100 + _r.Next(40) : 0; p.Reason = 1 + _r.Next(2);
            return p;
        }

        void Retarget(Person p)
        {
            double a = _r.NextDouble() * Math.PI * 2; double v = 0.9 + _r.NextDouble() * 1.2;   // m/s, walking speed of a character
            p.Vx = (float)(Math.Cos(a) * v); p.Vy = (float)(Math.Sin(a) * v);
        }

        /// <summary>Advance dt seconds of real time (game seconds = dt * Speed).</summary>
        public void Step(double dt)
        {
            double g = dt * Speed;
            int arrivals = 0;
            for (int i = People.Count - 1; i >= 0; i--)
            {
                var p = People[i];
                if (p.Walking) { p.X += p.Vx * (float)g; p.Y += p.Vy * (float)g; }
                if (_r.NextDouble() < 0.06 * g) { p.Walking = !p.Walking; if (p.Walking) Retarget(p); }
                else if (p.Walking && _r.NextDouble() < 0.08 * g) Retarget(p);
                // stats: slow drifts that change a whole point only now and then (the mirror rounds to 1)
                if (_r.NextDouble() < 0.10 * g) p.Hap += (float)(_r.NextDouble() * 2 - 1.1);
                if (p.Staff)
                {
                    if (_r.NextDouble() < 0.12 * g) p.Nrg += (float)(_r.NextDouble() * 2 - 1.2);
                    if (_r.NextDouble() < 0.03 * g) p.Xp += 1;
                    if (_r.NextDouble() < 0.01 * g) p.Mode = _r.Next(Modes.Length);
                }
                else
                {
                    if (_r.NextDouble() < 0.05 * g) p.Hp += (float)(_r.NextDouble() * 2 - 1.2);
                    if (_r.NextDouble() < 0.04 * g) p.Dx += 1;
                    if (_r.NextDouble() < 0.04 * g) p.Goto = _r.NextDouble() < 0.7 ? 100 + _r.Next(40) : 0;
                    // a patient leaves (cured, dead, gave up) about every 12 s of game time; a new one arrives in step
                    if (_r.NextDouble() < (1.0 / 12.0) * g / Math.Max(1, People.Count(x => !x.Staff)) * 300 / 25) { People.RemoveAt(i); arrivals++; }
                }
            }
            for (int i = 0; i < arrivals; i++) People.Add(Make(false));
        }

        /// <summary>What GameBridge.ReadEntities builds: staff first, then patients; same keys and value formats.</summary>
        public List<EntityState> Read()
        {
            var list = new List<EntityState>(People.Count);
            foreach (var p in People.Where(x => x.Staff).Concat(People.Where(x => !x.Staff)))
            {
                var e = new EntityState(p.Id, p.Staff ? "staff" : "patient") { X = p.X, Y = 0, Z = p.Y, Moving = true };
                if (p.Staff) { e.Props["mode"] = Modes[p.Mode]; e.Props["def"] = p.Def; }
                else { e.Props["illness"] = p.Illness; e.Props["def"] = p.Def; }
                e.Props["hap"] = StatMirror.Q(p.Hap, 1f);
                if (p.Staff) { e.Props["nrg"] = StatMirror.Q(p.Nrg, 1f); e.Props["xp"] = StatMirror.Q(p.Xp, 1f); }
                else { e.Props["hp"] = StatMirror.Q(p.Hp, 1f); e.Props["dx"] = StatMirror.Q(p.Dx, 1f); if (p.Goto != 0) e.Props["goto"] = RouteBook.Encode(p.Goto, p.Reason); }
                list.Add(e);
            }
            return list;
        }
    }

    // ------------------------------------------------------------------------------------------------------ 1. the entity pipeline

    static void EntityPipeline()
    {
        foreach (float speed in verbose ? new[] { 1f, 3f } : new[] { 3f })
        {
            var h = new Hospital(300, 80, 11) { Speed = speed };
            var host = new SnapdeltaHost();
            int clients = 3, frames = verbose ? 600 : 240;   // 5 minutes (2 minutes when only checking) at 2 Hz
            var cl = Enumerable.Range(0, clients).Select(_ => new SnapdeltaClient()).ToList();
            double now = 0, hostMs = 0, clientMs = 0, readMs = 0; long bytes = 0, keyBytes = 0, deltaBytes = 0; int keys = 0, deltas = 0;
            long maxFrame = 0;
            var watch = new Stopwatch();
            for (int f = 0; f < frames; f++)
            {
                now += 0.5; h.Step(0.5);
                watch.Restart();
                var list = h.Read();
                var frame = new SnapFrame { Seq = host.NextSeq(), Area = "level", HostTime = now };
                frame.Entities = list.Select(e => e.Copy()).OrderBy(e => e.NetId).ToList();
                readMs += watch.Elapsed.TotalMilliseconds;
                byte[] keyBytesMsg = null;
                Func<byte[]> key = () => keyBytesMsg ?? (keyBytesMsg = Protocol.Encode(Snapdelta.AsSnapshot(frame)));
                for (int c = 0; c < clients; c++)
                {
                    watch.Restart();
                    bool isKey;
                    byte[] data = host.For(c + 1, frame, key, now, out isKey);
                    hostMs += watch.Elapsed.TotalMilliseconds;
                    bytes += data.Length; if (isKey) { keyBytes += data.Length; keys++; } else { deltaBytes += data.Length; deltas++; }
                    if (data.Length > maxFrame) maxFrame = data.Length;
                    watch.Restart();
                    Message m = Protocol.Decode(data);
                    bool ask;
                    if (m.Type == MsgType.Snapshot) cl[c].OnKey(m); else cl[c].OnDelta(m, out ask);
                    clientMs += watch.Elapsed.TotalMilliseconds;
                    host.Ack(c + 1, frame.Seq, now + 0.1);   // the ack is back before the next frame
                }
            }
            double secs = frames * 0.5;
            double perClient = bytes / (double)clients / secs;
            Say("entities x" + speed + ": 300 patients + 80 staff, " + clients + " clients, " + frames + " frames: " + (perClient / 1024).ToString("0.0") + " KB/s per client ("
                + keys + " keyframes " + keyBytes / 1024 + " KB, " + deltas + " deltas " + deltaBytes / 1024 + " KB, avg delta " + (deltas == 0 ? 0 : deltaBytes / deltas) + " B, max frame " + maxFrame + " B)");
            Say("entities x" + speed + ": host CPU per frame " + (hostMs / frames).ToString("0.00") + " ms for " + clients + " clients (+" + (readMs / frames).ToString("0.00") + " ms read/copy/sort), client decode+merge " + (clientMs / frames / clients).ToString("0.00") + " ms per frame");
            double budget = speed == 1f ? EntityBudgetBytesPerSecond : EntityBudgetBytesPerSecond * 1.5;
            Check(perClient < budget, "entity frames at speed " + speed + ": " + (perClient / 1024).ToString("0.0") + " KB/s per client (budget " + budget / 1024 + " KB/s)");
            Check((hostMs + readMs) / frames < 25, "host entity CPU " + ((hostMs + readMs) / frames).ToString("0.0") + " ms per 500 ms tick for 3 clients (budget 25)");
        }
    }

    const double EntityBudgetBytesPerSecond = 8 * 1024;

    // ------------------------------------------------------------------------------------------------------ 2. a whole session

    /// <summary>Counts what a connection puts on the wire (after the simulated link), by message kind.</summary>
    sealed class Meter : ITransport
    {
        public readonly ITransport Inner;
        public readonly Dictionary<string, long> Bytes = new Dictionary<string, long>(), Count = new Dictionary<string, long>();
        public readonly Dictionary<int, long> PerConn = new Dictionary<int, long>();
        public Meter(ITransport inner) { Inner = inner; }
        public int ConnectionCount { get { return Inner.ConnectionCount; } }
        public void Poll() { Inner.Poll(); }
        public bool TryDequeue(out NetEvent e) { return Inner.TryDequeue(out e); }
        public void Disconnect(int connId) { Inner.Disconnect(connId); }
        public void Dispose() { Inner.Dispose(); }
        public void Send(int connId, byte[] payload)
        {
            string k;
            try { var m = Protocol.Decode(payload); k = m.Type == MsgType.Game ? m.Text : m.Type.ToString(); } catch (Exception) { k = "?"; }
            long n; Bytes.TryGetValue(k, out n); Bytes[k] = n + payload.Length + 4;
            Count.TryGetValue(k, out n); Count[k] = n + 1;
            PerConn.TryGetValue(connId, out n); PerConn[connId] = n + payload.Length + 4;
            Inner.Send(connId, payload);
        }
        public void Reset() { Bytes.Clear(); Count.Clear(); PerConn.Clear(); }
    }

    /// <summary>A bridge with only the traffic: the late-game hospital's entities, a host state that changes with every frame of the
    /// game (the balance moves all the time), the usual digest, and a save of a chosen size.</summary>
    sealed class BenchBridge : IGameBridge
    {
        public readonly Hospital H; public long Balance = 1000000; public int Applied; public long Frames;
        public byte[] Save = new byte[0];
        public double ReadEntitiesMs, ReadStateMs; public long ReadStateCalls;
        readonly Stopwatch _w = new Stopwatch();
        public BenchBridge(Hospital h) { H = h; }
        public bool InLevel { get { return true; } }
        public string LevelId { get { return "level-1"; } }
        public string GameVersion { get { return "1.30.0"; } }
        public IList<string> InstalledDlc { get { return new List<string> { "base" }; } }
#pragma warning disable 67
        public event Action<PlayerAction> LocalAction;
#pragma warning restore 67
        public bool Apply(PlayerAction action, bool replay, out string refuse) { refuse = null; return true; }
        public HostState ReadHostState()
        {
            _w.Restart();
            var s = new HostState { Balance = Balance, Year = 2, Month = 4, Day = 11, SpeedIndex = 1, Reputation = 640, LevelId = "level-1" };
            string[] rep = { "_totalMedicalReputation", "_totalPatientReputation", "_desiredTotalPatientReputation", "_totalStaffReputation", "_desiredTotalStaffReputation", "_totalPricesReputation", "_totalSpecialReputation", "_normalisedMedicalReputation", "_normalisedStaffReputation" };
            foreach (string r in rep) s.Extra["rep." + r] = ((int)(Balance / 1000) % 100 / 100.0).ToString("0.##", CultureInfo.InvariantCulture);
            s.Extra["prestige"] = "812.5";
            ReadStateMs += _w.Elapsed.TotalMilliseconds; ReadStateCalls++;
            return s;
        }
        public void ApplyHostState(HostState s) { Applied++; }
        public void ApplyDecision(string domain, string subject, int occurrence, byte[] payload) { }
        public IList<EntityState> ReadEntities() { _w.Restart(); var l = H.Read(); ReadEntitiesMs += _w.Elapsed.TotalMilliseconds; return l; }
        public void ApplyEntities(IList<EntityState> host) { Applied++; }
        public IDictionary<string, string> Digest()
        {
            return new Dictionary<string, string> { { "world.rooms", "42" }, { "world.items", "1500" }, { "world.hospital-items", "160" }, { "people.staff", "80" }, { "people.staffjobs", "a1b2c3d4" }, { "people.patients", I(H.People.Count(p => !p.Staff)) } };
        }
        public byte[] SaveSnapshot() { return Save; }
        public void LoadSnapshot(byte[] save, Action<bool> done) { Applied++; done(true); }
        public void ShowCursors(IList<CoopPlayerInfo> players) { }
        public CoopPlayerInfo LocalCursor() { return new CoopPlayerInfo { Name = "me", CursorX = 10.5f, CursorY = 0, CursorZ = 33.25f }; }
        public void Tick(double dt) { Frames++; Balance += 37; H.Step(dt); }
    }

    sealed class BenchWorld
    {
        public readonly SimHub Hub = new SimHub();
        public readonly BenchBridge HostGame; public readonly CoopSession Host; public readonly Meter HostMeter;
        public readonly List<BenchBridge> ClientGames = new List<BenchBridge>(); public readonly List<CoopSession> Clients = new List<CoopSession>(); public readonly List<Meter> ClientMeters = new List<Meter>();
        public readonly List<string> Log = new List<string>();
        public double Dt = 1.0 / 60;
        public double HostUpdateMs; public long HostUpdates; public double ClientUpdateMs;
        readonly Stopwatch _w = new Stopwatch();
        readonly double _upload;
        public LagTransport HostLag;

        public BenchWorld(Hospital h, double hostUploadPerConn, double latency = 0.04)
        {
            _upload = hostUploadPerConn;
            HostGame = new BenchBridge(h);
            HostMeter = new Meter(Hub.HostEnd);
            HostLag = new LagTransport(HostMeter, latency, 0.005, 0, () => Hub.Now, 3) { BytesPerSecond = hostUploadPerConn };
            Host = new CoopSession(HostGame, HostLag, Role.Host, Opts("host"), () => Hub.Now);
        }

        SessionOptions Opts(string name) { return new SessionOptions { Name = name, ModVersion = "0.1.0", Os = "windows", Log = s => { if (Log.Count < 200) Log.Add(s); }, LoadTimeoutSeconds = 120 }; }

        public CoopSession AddClient(string name)
        {
            var g = new BenchBridge(HostGame.H);   // the digest counts the same people: the copies agree, as in a healthy game
            var end = Hub.Connect();
            var meter = new Meter(end);
            var lag = new LagTransport(meter, 0.04, 0.005, 0, () => Hub.Now, 5 + Clients.Count);
            var s = new CoopSession(g, lag, Role.Client, Opts(name) , () => Hub.Now);
            ClientGames.Add(g); Clients.Add(s); ClientMeters.Add(meter);
            return s;
        }

        public void Step()
        {
            Hub.Now += Dt;
            HostGame.Tick(Dt);
            _w.Restart(); Host.Update(); HostUpdateMs += _w.Elapsed.TotalMilliseconds; HostUpdates++;
            _w.Restart(); foreach (var c in Clients) c.Update(); ClientUpdateMs += _w.Elapsed.TotalMilliseconds;
        }
        public void Run(double seconds) { double end = Hub.Now + seconds; while (Hub.Now < end) Step(); }
        public bool RunUntil(Func<bool> cond, double seconds) { double end = Hub.Now + seconds; while (Hub.Now < end) { if (cond()) return true; Step(); } return cond(); }
    }

    static void WholeSession()
    {
        var h = new Hospital(300, 80, 21);
        var w = new BenchWorld(h, 0);   // unlimited link: the traffic itself is what is measured
        w.HostGame.Save = new byte[300 * 1024];
        for (int i = 0; i < 3; i++) w.AddClient("p" + (i + 2));
        bool joined = w.RunUntil(() => w.Clients.All(c => c.State == ClientState.Active), 60);
        Check(joined, "4 players are in step (" + string.Join(",", w.Clients.Select(c => c.State.ToString()).ToArray()) + ")");
        if (!joined) { foreach (var s in w.Log.Take(30)) Console.WriteLine("    " + s); return; }
        w.Run(5);   // let the first keyframes and acks settle
        w.HostMeter.Reset(); foreach (var m in w.ClientMeters) m.Reset();
        w.HostGame.ReadEntitiesMs = 0; w.HostGame.ReadStateMs = 0; w.HostGame.ReadStateCalls = 0; w.HostUpdateMs = 0; w.HostUpdates = 0; w.ClientUpdateMs = 0;
        double secs = verbose ? 120 : 45;
        w.Run(secs);
        long hostTotal = w.HostMeter.Bytes.Values.Sum();
        double perClient = hostTotal / 3.0 / secs;
        Say("session: 4 players, 300 patients + 80 staff, " + secs + " s at 60 fps: host sends " + (hostTotal / secs / 1024).ToString("0.0") + " KB/s in total, " + (perClient / 1024).ToString("0.0") + " KB/s per client");
        foreach (var kv in w.HostMeter.Bytes.OrderByDescending(x => x.Value))
            Say("   host out  " + kv.Key.PadRight(10) + " " + (kv.Value / 3.0 / secs).ToString("0").PadLeft(7) + " B/s per client  " + (w.HostMeter.Count[kv.Key] / 3.0 / secs).ToString("0.0").PadLeft(6) + " msg/s per client  avg " + kv.Value / w.HostMeter.Count[kv.Key] + " B");
        long clientTotal = w.ClientMeters.Sum(m => m.Bytes.Values.Sum());
        Say("   each client sends " + (clientTotal / 3.0 / secs).ToString("0") + " B/s (" + string.Join(", ", w.ClientMeters[0].Bytes.OrderByDescending(x => x.Value).Select(kv => kv.Key + " " + (kv.Value / secs).ToString("0") + " B/s").ToArray()) + ")");
        Say("   host CPU: " + (w.HostUpdateMs / w.HostUpdates).ToString("0.000") + " ms per Update (sum of the test's bridge reads excluded: entities " + (w.HostGame.ReadEntitiesMs / (secs * 2)).ToString("0.00") + " ms per read, host state " + (w.HostGame.ReadStateMs / w.HostGame.ReadStateCalls * 1000).ToString("0.0") + " us per read, " + (w.HostGame.ReadStateCalls / secs).ToString("0") + " reads/s)");
        double budget = 10 * 1024;
        Check(perClient < budget, "steady traffic per client " + (perClient / 1024).ToString("0.0") + " KB/s (budget " + budget / 1024 + " KB/s)");
        Check(w.HostUpdateMs / w.HostUpdates < 1.5, "host session CPU " + (w.HostUpdateMs / w.HostUpdates).ToString("0.00") + " ms per Update at 60 fps (budget 1.5)");
        long hsCount = w.HostMeter.Count.ContainsKey("hs") ? w.HostMeter.Count["hs"] : 0;
        Check(hsCount / 3.0 / secs <= 8.5, "host state messages " + (hsCount / 3.0 / secs).ToString("0.0") + " per second per client (budget 8)");
    }

    // ------------------------------------------------------------------------------------------------------ 3. the snapshot

    /// <summary>Text that looks like a Two Point Hospital level save: JSON with guids, ids, floats and many repeated names.</summary>
    /// <summary>Sweep 11: the item hash of the digest (world.itemhash, src/Mod/Bridge/DigestHashes.cs) at 2000 counted items, built
    /// the way it was (a new line per item and a sort every second) and with the line cache and hash memory, in the steady state
    /// (nothing changed) and with 5 items moved each second. Values must match; the digest runs once a second on every copy.</summary>
    static void DigestHashing()
    {
        const int N = 2000, Seconds = 200;
        var rnd = new Random(2000);
        var items = new object[N]; var def = new string[N]; var x = new float[N]; var z = new float[N]; var rot = new float[N];
        for (int i = 0; i < N; i++) { items[i] = new object(); def[i] = "RoomItem_Def_" + rnd.Next(120); x[i] = rnd.Next(-400, 400) * 0.5f; z[i] = rnd.Next(-400, 400) * 0.5f; rot[i] = rnd.Next(4) * 90f; }
        var cache = new ItemLineCache(); var hasher = new LineHasher(); var list = new List<string>(N);
        bool same = true; double oldMs = 0, newMs = 0, steadyMs = 0;
        for (int sec = 0; sec < Seconds; sec++)
        {
            bool moving = sec % 2 == 1;
            if (moving) for (int k = 0; k < 5; k++) { int i = rnd.Next(N); x[i] += 0.5f; }
            var t = Stopwatch.StartNew();
            var plain = new List<string>();
            for (int i = 0; i < N; i++) plain.Add(DigestLines.Item(def[i], x[i], z[i], rot[i]));
            string a = DigestLines.Hash(plain);
            oldMs += t.Elapsed.TotalMilliseconds;
            t = Stopwatch.StartNew();
            list.Clear();
            for (int i = 0; i < N; i++) list.Add(cache.Line(items[i], def[i], x[i], z[i], rot[i]));
            cache.EndPass();
            string b = hasher.Hash(list);
            double ms = t.Elapsed.TotalMilliseconds;
            if (moving) newMs += ms; else steadyMs += ms;
            if (a != b) same = false;
        }
        double oldPer = oldMs / Seconds, movePer = newMs / (Seconds / 2), steadyPer = steadyMs / (Seconds / 2);
        Say("digest item hash, " + N + " items: before " + oldPer.ToString("0.00") + " ms/s; now " + steadyPer.ToString("0.000") + " ms/s unchanged, " + movePer.ToString("0.00") + " ms/s with 5 moves");
        Check(same, "digest item hash with the line cache equals the plain hash (" + N + " items, " + Seconds + " digests)");
        Check(steadyPer < 2 && movePer < 5, "digest item hash at " + N + " items: " + steadyPer.ToString("0.000") + " ms unchanged, " + movePer.ToString("0.00") + " ms with moves (budget 2 / 5 ms per digest)");
    }

    public static byte[] FakeSave(int bytes, int seed)
    {
        var r = new Random(seed);
        var sb = new StringBuilder(bytes + 1024);
        string[] names = { "Item_Bench", "Item_Plant_Large", "Item_Radiator", "Item_Desk_Reception", "Item_Poster_01", "Item_Bin", "Room_GPOffice", "Room_Pharmacy", "Patient_Male_01", "Illness_Pukey" };
        sb.Append("{\"version\":\"1.30.0\",\"entities\":[");
        int n = 0;
        while (sb.Length < bytes)
        {
            if (n++ > 0) sb.Append(',');
            sb.Append("{\"_ID\":").Append(r.Next(1, 200000)).Append(",\"def\":\"").Append(names[r.Next(names.Length)]).Append("\",\"guid\":\"").Append(Guid.NewGuid().ToString("N"))
              .Append("\",\"pos\":{\"x\":").Append((r.NextDouble() * 150).ToString("0.######", CultureInfo.InvariantCulture)).Append(",\"y\":0,\"z\":").Append((r.NextDouble() * 120).ToString("0.######", CultureInfo.InvariantCulture))
              .Append("},\"rot\":").Append((r.Next(4) * 90).ToString(CultureInfo.InvariantCulture)).Append(",\"attrs\":[").Append(r.Next(100)).Append(',').Append(r.Next(100)).Append(',').Append((r.NextDouble() * 100).ToString("0.####", CultureInfo.InvariantCulture)).Append("],\"state\":\"").Append(r.Next(6)).Append("\"}");
        }
        sb.Append("]}");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    static void Snapshots()
    {
        foreach (int mb in verbose ? new[] { 5, 10, 15 } : new[] { 15 })
        {
            byte[] save = FakeSave(mb * 1024 * 1024, mb);
            // a 10 Mbit/s home upload (about 1.2 MB/s) shared by 3 joiners at once, and a single joiner on it
            foreach (int joiners in verbose ? new[] { 1, 3 } : new[] { 3 })
            {
                double uplink = 1.2 * 1024 * 1024;
                var w = new BenchWorld(new Hospital(300, 80, 5), uplink / joiners, 0.05);
                w.HostGame.Save = save;
                var wall = Stopwatch.StartNew();
                for (int i = 0; i < joiners; i++) w.AddClient("j" + i);
                double t0 = w.Hub.Now;
                bool ok = w.RunUntil(() => w.Clients.All(c => c.State == ClientState.Active), 600);
                double took = w.Hub.Now - t0;
                long sent = w.HostMeter.Bytes.Where(kv => kv.Key.StartsWith("Save", StringComparison.Ordinal)).Sum(kv => kv.Value);
                Say("snapshot " + mb + " MB x" + joiners + " joiner" + (joiners > 1 ? "s" : "") + " at " + (uplink / 1024 / 1024).ToString("0.0") + " MB/s host uplink: " + (ok ? "in step after " + took.ToString("0.0") + " s" : "NOT in step after 600 s")
                    + ", save bytes on the wire per joiner " + (sent / joiners / 1024) + " KB (" + (sent / joiners * 100.0 / save.Length).ToString("0") + "% of " + save.Length / 1024 + " KB), wall " + wall.ElapsedMilliseconds + " ms");
                if (!ok) Say("   log: " + string.Join(" | ", w.Log.Take(12).ToArray()));
                Check(ok, "snapshot " + mb + " MB reaches " + joiners + " joiner(s)");
                if (mb == 15 && joiners == 3) Check(took < 20, "a 15 MB save to 3 joiners at once on a 10 Mbit/s upload takes " + took.ToString("0") + " s (budget 20 s; the load limit is 120 s)");
            }
        }
        // Compression cost and gain on its own (the host does this once per join, on the main thread, with the game paused)
        foreach (int mb in verbose ? new[] { 5, 15 } : new[] { 5 })
        {
            byte[] save = FakeSave(mb * 1024 * 1024, 100 + mb);
            var sw = Stopwatch.StartNew();
            byte[] z = Squeeze.Pack(save);
            double packMs = sw.Elapsed.TotalMilliseconds; sw.Restart();
            byte[] back = Squeeze.Unpack(z, save.Length);
            double unpackMs = sw.Elapsed.TotalMilliseconds;
            Say("squeeze " + mb + " MB: " + z.Length / 1024 + " KB (" + (z.Length * 100.0 / save.Length).ToString("0.0") + "%), pack " + packMs.ToString("0") + " ms, unpack " + unpackMs.ToString("0") + " ms");
            Check(back.Length == save.Length && back.SequenceEqual(save), "squeeze round trip " + mb + " MB");
        }
    }
}
