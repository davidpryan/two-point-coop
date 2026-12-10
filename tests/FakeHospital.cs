using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using CoopPlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

/// <summary>A game-free IGameBridge: money, day, rooms/items/staff/patients as simple dictionaries. Patients appear and move through the
/// copy's own seeded RNG, so two copies left alone would drift: only the host's decisions and entity frames keep them together.</summary>
sealed class FakeHospital : IGameBridge, ILifecycleBridge
{
    public byte[] Meta; public readonly List<byte[]> AppliedMeta = new List<byte[]>();
    public byte[] ReadMeta() { return Meta; }
    public void ApplyMeta(byte[] meta) { AppliedMeta.Add(meta); }

    public sealed class Patient { public int Id; public float X, Y; public int Mood; public string Illness = ""; public bool Treated; }

    public string Name, Level = "hospital-1", Version = "1.30.0 (Windows 1)";
    public bool InLevelFlag = true;
    public List<string> Dlc = new List<string> { "base", "", "base", "pharma" };   // the real game: one blank, one duplicate
    public long Money = 100000; public int Day = 1, Speed = 1, Rep = 50, Loans; public bool Paused;
    public readonly SortedDictionary<int, string> Rooms = new SortedDictionary<int, string>(), Items = new SortedDictionary<int, string>(), Staff = new SortedDictionary<int, string>();
    public readonly SortedDictionary<int, Patient> Patients = new SortedDictionary<int, Patient>();
    public readonly SortedDictionary<string, int> Prices = new SortedDictionary<string, int>(StringComparer.Ordinal);
    public int NextId = 1;
    public readonly Random Rng;
    public CoopSession Session;
    public readonly List<string> DecisionLog = new List<string>(), HostApplied = new List<string>(), Replayed = new List<string>(), PauseLog = new List<string>();
    public int Orphans, ReplayRefused;
    public bool DeferLoads; public Action<bool> PendingLoad;
    public int PadBytes;
    public int Loads;
    public IList<CoopPlayerInfo> LastCursors; public CoopPlayerInfo Cursor = new CoopPlayerInfo();
    public bool SpawnPatients = true, Frozen;
    double _acc, _dayAcc;

    public FakeHospital(string name, int seed) { Name = name; Rng = new Random(seed); }

    public bool InLevel { get { return InLevelFlag; } }
    public string LevelId { get { return InLevelFlag ? Level : ""; } }
    public string GameVersion { get { return Version; } }
    public IList<string> InstalledDlc { get { return Dlc; } }
    public event Action<PlayerAction> LocalAction;
    public void Local(PlayerAction a) { if (LocalAction != null) LocalAction(a); }

    static string I(long n) { return n.ToString(CultureInfo.InvariantCulture); }

    public bool Apply(PlayerAction a, bool replay, out string refuse)
    {
        refuse = null;
        bool ok = Do(a, replay, out refuse);
        if (a.Kind == ActionKind.SetPause) return ok;   // logged in PauseLog
        if (replay) { if (ok) Replayed.Add(Key(a)); else ReplayRefused++; }
        else if (ok) HostApplied.Add(Key(a));
        return ok;
    }

    static string Key(PlayerAction a) { return a.Player + ":" + a.RequestId + ":" + a.Kind + ":" + a.Get("id"); }

    int IdFor(PlayerAction a, bool replay)
    {
        if (!replay) { int id = NextId++; a.Args["id"] = I(id); return id; }   // the host annotates the action with what it assigned
        int r = int.Parse(a.Get("id", "0")); if (r >= NextId) NextId = r + 1; return r;
    }

    bool Do(PlayerAction a, bool replay, out string refuse)
    {
        refuse = null;
        switch (a.Kind)
        {
            case ActionKind.BuildRoom:
                string at = a.Get("at");   // optional tile: "x,y"; two rooms cannot share one
                if (!replay && at != "" && Rooms.Values.Any(v => v.EndsWith("@" + at))) { refuse = "that tile is taken"; return false; }
                if (!replay && Money < 1000) { refuse = "not enough money"; return false; }
                Money -= 1000; Rooms[IdFor(a, replay)] = a.Get("kind", "gp") + (at != "" ? "@" + at : ""); return true;
            case ActionKind.DeleteRoom:
            {
                int id = int.Parse(a.Get("id", "0"));
                if (!Rooms.ContainsKey(id)) { refuse = "no such room"; return false; }
                Rooms.Remove(id); Money += 500;
                foreach (int k in Items.Where(kv => kv.Value.StartsWith(id + ":")).Select(kv => kv.Key).ToList()) Items.Remove(k);
                return true;
            }
            case ActionKind.PlaceItem:
            {
                int room = int.Parse(a.Get("room", "0"));
                if (!Rooms.ContainsKey(room)) { refuse = "no such room"; return false; }
                if (!replay && Money < 100) { refuse = "not enough money"; return false; }
                Money -= 100; Items[IdFor(a, replay)] = room + ":" + a.Get("kind", "desk"); return true;
            }
            case ActionKind.SellItem:
            {
                int id = int.Parse(a.Get("id", "0"));
                if (!Items.ContainsKey(id)) { refuse = "no such item"; return false; }
                Items.Remove(id); Money += 50; return true;
            }
            case ActionKind.HireStaff:
                if (!replay && Money < 200) { refuse = "not enough money"; return false; }
                Money -= 200; Staff[IdFor(a, replay)] = a.Get("kind", "nurse"); return true;
            case ActionKind.FireStaff:
            {
                int id = int.Parse(a.Get("id", "0"));
                if (!Staff.ContainsKey(id)) { refuse = "no such staff member"; return false; }
                Staff.Remove(id); return true;
            }
            case ActionKind.SetPrice:
            {
                int p = int.Parse(a.Get("price", "0"));
                if (p < 0 || p > 9999) { refuse = "price out of range"; return false; }
                Prices[a.Get("illness", "flu")] = p; return true;
            }
            case ActionKind.TakeLoan: Money += 5000; Loans++; return true;
            case ActionKind.RepayLoan:
                if (Loans == 0) { refuse = "no loan"; return false; }
                if (!replay && Money < 5000) { refuse = "not enough money"; return false; }
                Money -= 5000; Loans--; return true;
            case ActionKind.SetPause: Paused = a.Get("paused") == "1"; PauseLog.Add(Paused ? "pause" : "resume"); return true;
            case ActionKind.SetSpeed:
            {
                int s = int.Parse(a.Get("speed", "1"));
                if (s < 0 || s > 3) { refuse = "speed out of range"; return false; }
                Speed = s; return true;
            }
        }
        refuse = "unsupported in the fake"; return false;
    }

    public HostState ReadHostState()
    {
        return new HostState { LevelId = Level, Balance = Money, Year = 1, Month = 1 + (Day / 30) % 12, Day = Day, SpeedIndex = Speed, Paused = Paused, Reputation = Rep,
            Extra = new Dictionary<string, string> { { "loans", I(Loans) } } };
    }

    public void ApplyHostState(HostState s)
    {
        Money = s.Balance; Day = s.Day; Speed = s.SpeedIndex; Paused = s.Paused; Rep = s.Reputation;
        string l; if (s.Extra.TryGetValue("loans", out l)) Loans = int.Parse(l);
    }

    public void ApplyDecision(string domain, string subject, int occurrence, byte[] payload)
    {
        DecisionLog.Add(domain + "|" + subject + "|" + occurrence);
        var f = System.Text.Encoding.UTF8.GetString(payload ?? new byte[0]).Split('|');
        int id = int.Parse(f[0]);
        switch (domain)
        {
            case "patient.spawn":
                Patients[id] = new Patient { Id = id, X = float.Parse(f[1], CultureInfo.InvariantCulture), Y = float.Parse(f[2], CultureInfo.InvariantCulture), Illness = f[3] };
                if (id >= NextId) NextId = id + 1; break;
            case "patient.treated": Patient p; if (Patients.TryGetValue(id, out p)) p.Treated = true; else Orphans++; break;
            case "patient.leave": if (!Patients.Remove(id)) Orphans++; break;
        }
    }

    /// <summary>Host only: the game's own, non-deterministic life. Everything the clients must share goes through Session.Decide.</summary>
    public void Tick(double dt)
    {
        if (Session == null || Session.Role != Role.Host || Paused || Frozen || !InLevelFlag) return;
        _acc += dt; _dayAcc += dt;
        if (_dayAcc >= 1.0) { _dayAcc -= 1.0; Day++; }
        if (_acc < 0.25) return;
        _acc -= 0.25;
        foreach (var p in Patients.Values) { p.X += (float)(Rng.NextDouble() - 0.5); p.Y += (float)(Rng.NextDouble() - 0.5); p.Mood = Rng.Next(5); }
        if (SpawnPatients && Patients.Count < 30 && Rng.NextDouble() < 0.5)
        {
            var p = new Patient { Id = NextId++, X = (float)Rng.NextDouble() * 50, Y = (float)Rng.NextDouble() * 50, Illness = "ill" + Rng.Next(6) };
            Patients[p.Id] = p;
            Session.Decide("patient.spawn", "lobby", -1, Pl(p.Id, p.X.ToString("R", CultureInfo.InvariantCulture), p.Y.ToString("R", CultureInfo.InvariantCulture), p.Illness));
        }
        var untreated = Patients.Values.Where(x => !x.Treated).ToList();
        if (untreated.Count > 0 && Rng.NextDouble() < 0.3)
        {
            var p = untreated[Rng.Next(untreated.Count)]; p.Treated = true; Money += 100;
            Session.Decide("patient.treated", "p" + p.Id, -1, Pl(p.Id));
        }
        var treated = Patients.Values.Where(x => x.Treated).ToList();
        if (treated.Count > 0 && Rng.NextDouble() < 0.25)
        {
            var p = treated[Rng.Next(treated.Count)]; Patients.Remove(p.Id);
            Session.Decide("patient.leave", "p" + p.Id, -1, Pl(p.Id));
        }
    }

    static byte[] Pl(params object[] f) { return System.Text.Encoding.UTF8.GetBytes(string.Join("|", f.Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)).ToArray())); }

    public IList<EntityState> ReadEntities()
    {
        var l = new List<EntityState>();
        foreach (var kv in Rooms) l.Add(new EntityState(kv.Key, "room") { Props = { { "kind", kv.Value } } });
        foreach (var kv in Items) l.Add(new EntityState(kv.Key, "item") { Props = { { "at", kv.Value } } });
        foreach (var kv in Staff) l.Add(new EntityState(kv.Key, "staff") { Props = { { "kind", kv.Value } } });
        foreach (var p in Patients.Values) l.Add(new EntityState(p.Id, "patient") { X = p.X, Y = p.Y, Moving = true, Props = { { "mood", I(p.Mood) }, { "treated", p.Treated ? "1" : "0" } } });
        return l;
    }

    public void ApplyEntities(IList<EntityState> host)
    {
        foreach (var e in host)
        {
            Patient p;
            if (e.Kind != "patient" || !Patients.TryGetValue(e.NetId, out p)) continue;
            p.X = e.X; p.Y = e.Y; p.Mood = int.Parse(e.Props["mood"]); p.Treated = e.Props["treated"] == "1";
        }
    }

    public IDictionary<string, string> Digest()
    {
        var d = new Dictionary<string, string>();
        d["rooms.count"] = I(Rooms.Count); d["rooms.ids"] = string.Join(",", Rooms.Select(kv => kv.Key + kv.Value).ToArray());
        d["items.count"] = I(Items.Count); d["items.ids"] = string.Join(",", Items.Select(kv => kv.Key + kv.Value).ToArray());
        d["staff.count"] = I(Staff.Count); d["staff.ids"] = string.Join(",", Staff.Select(kv => kv.Key + kv.Value).ToArray());
        d["patients.count"] = I(Patients.Count); d["patients.ids"] = string.Join(",", Patients.Values.Select(p => p.Id + p.Illness).ToArray());
        d["prices.all"] = string.Join(",", Prices.Select(kv => kv.Key + "=" + kv.Value).ToArray());
        return d;
    }

    public string DigestText() { return string.Join(";", Digest().OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value).ToArray()); }

    public byte[] SaveSnapshot()
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(Money); w.Write(Day); w.Write(Speed); w.Write(Rep); w.Write(Loans); w.Write(Paused); w.Write(NextId);
            w.Write(Rooms.Count); foreach (var kv in Rooms) { w.Write(kv.Key); w.Write(kv.Value); }
            w.Write(Items.Count); foreach (var kv in Items) { w.Write(kv.Key); w.Write(kv.Value); }
            w.Write(Staff.Count); foreach (var kv in Staff) { w.Write(kv.Key); w.Write(kv.Value); }
            w.Write(Prices.Count); foreach (var kv in Prices) { w.Write(kv.Key); w.Write(kv.Value); }
            w.Write(Patients.Count); foreach (var p in Patients.Values) { w.Write(p.Id); w.Write(p.X); w.Write(p.Y); w.Write(p.Mood); w.Write(p.Illness); w.Write(p.Treated); }
            w.Write(new byte[PadBytes]);
            w.Flush();
            return ms.ToArray();
        }
    }

    public void LoadSnapshot(byte[] save, Action<bool> done)
    {
        if (DeferLoads) { PendingLoad = ok => { if (ok) DoLoad(save); done(ok); }; return; }
        DoLoad(save); done(true);
    }

    public void CompleteLoad(bool ok = true) { var p = PendingLoad; PendingLoad = null; if (p != null) p(ok); }

    void DoLoad(byte[] save)
    {
        using (var r = new BinaryReader(new MemoryStream(save)))
        {
            Money = r.ReadInt64(); Day = r.ReadInt32(); Speed = r.ReadInt32(); Rep = r.ReadInt32(); Loans = r.ReadInt32(); Paused = r.ReadBoolean(); NextId = r.ReadInt32();
            Rooms.Clear(); Items.Clear(); Staff.Clear(); Prices.Clear(); Patients.Clear();
            for (int n = r.ReadInt32(); n > 0; n--) { int k = r.ReadInt32(); Rooms[k] = r.ReadString(); }
            for (int n = r.ReadInt32(); n > 0; n--) { int k = r.ReadInt32(); Items[k] = r.ReadString(); }
            for (int n = r.ReadInt32(); n > 0; n--) { int k = r.ReadInt32(); Staff[k] = r.ReadString(); }
            for (int n = r.ReadInt32(); n > 0; n--) { string k = r.ReadString(); Prices[k] = r.ReadInt32(); }
            for (int n = r.ReadInt32(); n > 0; n--) { var p = new Patient { Id = r.ReadInt32(), X = r.ReadSingle(), Y = r.ReadSingle(), Mood = r.ReadInt32(), Illness = r.ReadString(), Treated = r.ReadBoolean() }; Patients[p.Id] = p; }
        }
        InLevelFlag = true; Loads++;
        DecisionLog.Clear();
    }

    public void ShowCursors(IList<CoopPlayerInfo> players) { LastCursors = players; }
    public CoopPlayerInfo LocalCursor() { return Cursor; }
}
