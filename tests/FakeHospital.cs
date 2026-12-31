using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using CoopPlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

/// <summary>A game-free IGameBridge: money, day, rooms/items/staff/patients as simple dictionaries. Patients appear and move through the
/// copy's own seeded RNG, so two copies left alone would drift: only the host's decisions and entity frames keep them together.</summary>
sealed class FakeHospital : IGameBridge, ILifecycleBridge, ISnapshotSeq
{
    public byte[] Meta; public readonly List<byte[]> AppliedMeta = new List<byte[]>();
    public byte[] ReadMeta() { return Meta; }
    public void ApplyMeta(byte[] meta) { AppliedMeta.Add(meta); }

    public sealed class Patient { public int Id; public float X, Y; public int Mood; public string Illness = ""; public bool Treated; public int Outcome, Pending; public bool Parked; }

    public string Name, Level = "hospital-1", Version = "1.30.0 (Windows 1)";
    public bool InLevelFlag = true;
    public List<string> Dlc = new List<string> { "base", "", "base", "pharma" };   // the real game: one blank, one duplicate
    public long Money = 100000; public int Day = 1, Speed = 1, Rep = 50, Loans; public bool Paused;
    public readonly SortedDictionary<int, string> Rooms = new SortedDictionary<int, string>(), Items = new SortedDictionary<int, string>(), Staff = new SortedDictionary<int, string>();
    public readonly SortedDictionary<int, Patient> Patients = new SortedDictionary<int, Patient>();
    /// <summary>A "slow.test" digest value, set by tests directly (not saved, so a load does not change it).</summary>
    public string Slow;
    public readonly SortedDictionary<string, int> Prices = new SortedDictionary<string, int>(StringComparer.Ordinal);
    public int NextId = 1;
    /// <summary>The newer action kinds (docs/FEATURES.md): per-room settings, item repair/upgrade levels, staff job exclusions and names,
    /// closed rooms, patient orders, the applicant pool (host decisions), and the host's edit-lock table (src/Core/Coop/EditLocks.cs).</summary>
    public readonly SortedDictionary<string, string> Settings = new SortedDictionary<string, string>(StringComparer.Ordinal), Names = new SortedDictionary<string, string>(StringComparer.Ordinal);
    public readonly SortedDictionary<int, int> ItemLevels = new SortedDictionary<int, int>();
    public readonly SortedDictionary<int, string> Applicants = new SortedDictionary<int, string>();
    public readonly SortedSet<int> ClosedRooms = new SortedSet<int>(), JobsOff = new SortedSet<int>(), Ordered = new SortedSet<int>();
    public readonly EditLocks Locks = new EditLocks();
    public bool SpawnApplicants;
    public readonly Random Rng;
    public CoopSession Session;
    public readonly List<string> DecisionLog = new List<string>(), HostApplied = new List<string>(), Replayed = new List<string>(), PauseLog = new List<string>();
    public int Orphans, ReplayRefused;
    /// <summary>Host: runs at the end of every host-side apply (not replays) with its result, as the game's own consequences of an action
    /// (decisions it makes inside the apply, a throw). "room.check" decisions log whether the room they name exists yet in <see cref="Checks"/>.</summary>
    public Action<PlayerAction, bool> OnHostApply;
    public readonly List<string> Checks = new List<string>();
    public bool DeferLoads; public Action<bool> PendingLoad;
    public int PadBytes;
    /// <summary>The padding is zeros (a save that deflates to almost nothing) instead of noise.</summary>
    public bool PadZeros;
    /// <summary>Bytes appended to every save as they are (BigJoinTest: a big JSON-like level save).</summary>
    public byte[] PadData;
    public int Loads;
    public IList<CoopPlayerInfo> LastCursors; public CoopPlayerInfo Cursor = new CoopPlayerInfo();
    public bool SpawnPatients = true, Frozen;
    /// <summary>A patient already gone when the host's departure decision arrives is not an orphan (a send-home action raced it).</summary>
    public bool Quiet;
    /// <summary>Client: run this copy's own patient sim too (local treatment rolls and departures), as the real game does. Without
    /// <see cref="Authority"/> those local outcomes stand (the copies drift); with it they go through the core books of
    /// src/Core/SimAuthority.cs the way the bridge uses them (outcome = the host's, departures parked until the host's despawn).</summary>
    public bool LocalSim, Authority;
    public readonly TreatmentBook Book = new TreatmentBook();
    public readonly DepartureBook Departures = new DepartureBook();
    public int LocalOutcomes, LocalDepartures, Released;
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
        if (!replay && OnHostApply != null) OnHostApply(a, ok);   // the host's game reacts inside the same apply (a decision made by the action)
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
        if (!replay && Session != null && Session.Role != Role.Client && a.Kind != ActionKind.EditLock && Locks.Count > 0)
        {   // the bridge's EditGuard: an action that touches a room another player is editing is refused
            string why = Locks.CheckAny(RoomsOf(a), a.Player, null);
            if (why != null) { refuse = why; return false; }
        }
        switch (a.Kind)
        {
            case ActionKind.EditLock:
            {
                if (Session != null && Session.Role == Role.Client) return true;   // clients keep no table
                int room = int.Parse(a.Get("room", "0"));
                if (a.Get("on") == "1")
                {
                    if (!Rooms.ContainsKey(room)) { refuse = "unknown room " + room; return false; }
                    int holder;
                    if (!Locks.TryAcquire(room, a.Player, out holder)) { refuse = Locks.Check(room, a.Player, null); return false; }
                }
                else Locks.Release(room, a.Player);
                return true;
            }
            case ActionKind.EditRoom:
            {   // accept an edit: only the holder (the guard already refused the others); releases the lock
                int room = int.Parse(a.Get("room", "0"));
                if (!Rooms.ContainsKey(room)) { refuse = "no such room"; return false; }
                if (!replay && Locks.HolderOf(room) != a.Player) { refuse = "you are not editing this room"; return false; }
                Rooms[room] = Rooms[room].Split('+')[0] + "+" + a.Get("rev", "1");
                if (!replay) Locks.Release(room, a.Player);
                return true;
            }
            case ActionKind.RoomSetting:
            {
                int room = int.Parse(a.Get("room", "0"));
                if (!Rooms.ContainsKey(room)) { refuse = "no such room"; return false; }
                Settings[room + "." + a.Get("setting", "high")] = a.Get("value", "1"); return true;
            }
            case ActionKind.OpenCloseRoom:
            {
                int room = int.Parse(a.Get("room", "0"));
                if (!Rooms.ContainsKey(room)) { refuse = "no such room"; return false; }
                if (a.Get("open") == "0") ClosedRooms.Add(room); else ClosedRooms.Remove(room);
                return true;
            }
            case ActionKind.ItemMaintenance:
            {
                int id = int.Parse(a.Get("item", "0"));
                if (!Items.ContainsKey(id)) { refuse = "no such item"; return false; }
                if (!replay && Money < 150) { refuse = "not enough money"; return false; }
                if (!replay && a.Get("op") == "upgrade" && ItemLevels.ContainsKey(id) && ItemLevels[id] >= 3) { refuse = "already at the top level"; return false; }
                if (a.Get("op") == "upgrade") { int l; ItemLevels.TryGetValue(id, out l); ItemLevels[id] = l + 1; }
                Money -= 150; return true;
            }
            case ActionKind.StaffJobs:
            {
                int id = int.Parse(a.Get("staff", "0"));
                if (!Staff.ContainsKey(id)) { refuse = "no such staff member"; return false; }
                if (!JobsOff.Remove(id)) JobsOff.Add(id);   // toggles
                return true;
            }
            case ActionKind.RenameCharacter:
            {
                string who = a.Get("kind", "staff") + a.Get("id", "0");
                if (a.Get("kind", "staff") == "staff" && !Staff.ContainsKey(int.Parse(a.Get("id", "0")))) { refuse = "no such staff member"; return false; }
                Names[who] = a.Get("name", ""); return true;
            }
            case ActionKind.PatientOrder:
            {
                int id = int.Parse(a.Get("patient", "0"));
                if (!Patients.ContainsKey(id)) { refuse = "no such patient"; return false; }
                if (!replay && Ordered.Contains(id)) { refuse = "already ordered"; return false; }
                Ordered.Add(id); return true;
            }
            case ActionKind.PatientSendHome:
            {   // the host's game sends the patient off and decides the departure (a decision made inside Apply, before the confirmed action)
                int id = int.Parse(a.Get("patient", "0"));
                if (replay) return true;
                if (!Patients.ContainsKey(id)) { refuse = "no such patient"; return false; }
                Patients.Remove(id); Ordered.Remove(id);
                if (Session != null) Session.Decide("patient.leave", "p" + id, -1, Pl(id));
                return true;
            }
            case ActionKind.BuildRoom:
                string at = a.Get("at");   // optional tile: "x,y"; two rooms cannot share one
                if (!replay && at != "" && Rooms.Values.Any(v => v.EndsWith("@" + at))) { refuse = "that tile is taken"; return false; }
                if (!replay && Money < 1000) { refuse = "not enough money"; return false; }
                Money -= 1000; Rooms[IdFor(a, replay)] = a.Get("kind", "gp") + (at != "" ? "@" + at : ""); return true;
            case ActionKind.DeleteRoom:
            {
                int id = int.Parse(a.Get("id", "0"));
                if (!Rooms.ContainsKey(id)) { refuse = "no such room"; return false; }
                Rooms.Remove(id); Money += 500; Locks.Forget(id); ClosedRooms.Remove(id);
                foreach (string k in Settings.Keys.Where(k => k.StartsWith(id + ".")).ToList()) Settings.Remove(k);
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
                if (a.Get("applicant") != "")
                {
                    int ap = int.Parse(a.Get("applicant"));
                    if (!replay && !Applicants.ContainsKey(ap)) { refuse = "that applicant is gone"; return false; }
                    Applicants.Remove(ap);
                }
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

    static IEnumerable<int> RoomsOf(PlayerAction a)
    {
        int r;
        if (int.TryParse(a.Get("room", "0"), out r) && r > 0) yield return r;
        if (a.Kind == ActionKind.DeleteRoom && int.TryParse(a.Get("id", "0"), out r) && r > 0) yield return r;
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
            case "patient.treated":
            {
                Patient p; int outcome = f.Length > 1 ? int.Parse(f[1]) : 0;
                if (!Patients.TryGetValue(id, out p)) { if (!Authority) Orphans++; break; }
                p.Treated = true;
                if (!Authority) { if (p.Outcome == 0) p.Outcome = outcome; break; }   // a local outcome stands: drift
                switch (Book.OnHost(id, outcome))
                {
                    case TreatFix.SetPending: p.Pending = outcome; break;
                    default: p.Outcome = outcome; break;   // None/Kill/Survive/Relabel: the host's result
                }
                if (p.Outcome == 0 && p.Pending != 0) p.Outcome = p.Pending;   // the fake has no treatment duration: the end comes now
                break;
            }
            case "applicant": Applicants[id] = f[1]; if (id >= NextId) NextId = id + 1; break;
            case "applicant.remove": Applicants.Remove(id); break;
            case "room.check": Checks.Add(id + (Rooms.ContainsKey(id) ? ":there" : ":missing")); break;
            case "room.pre": Checks.Add("pre" + id + (Rooms.ContainsKey(id) ? ":there" : ":missing")); break;
            case "patient.leave":
                Ordered.Remove(id);
                if (Authority) { Departures.Despawn(id); Book.Forget(id); Patients.Remove(id); break; }
                if (!Patients.Remove(id) && !Quiet) Orphans++;
                break;
        }
    }

    static int HostOutcomeOf(int id) { return 1 + id % 3; }

    /// <summary>Client with LocalSim: its own rolls, as every copy of the real game runs them.</summary>
    void ClientLocalSim()
    {
        foreach (var p in Patients.Values.ToList())
        {
            if (p.Parked) continue;
            if (p.Outcome == 0 && Rng.NextDouble() < 0.1)
            {
                int local = 1 + Rng.Next(3);
                LocalOutcomes++;
                // with authority the local roll is only provisional (the real game: it picks the animation at treatment start; the
                // outcome applied at the end is the host's, Patient.PendingTreatmentOutcome); the host's decision ends the treatment
                if (Authority) { if (Book.RolledOutcome(p.Id) < 0 && Book.HostOutcome(p.Id) < 0) Book.Rolled(p.Id, local); }
                else { p.Outcome = local; p.Treated = true; }
            }
            else if (p.Outcome != 0 && Rng.NextDouble() < 0.15)
            {
                LocalDepartures++;
                if (Authority) { if (Departures.Park(p.Id, Session == null ? 0 : _clock, "left")) p.Parked = true; }
                else Patients.Remove(p.Id);
            }
        }
    }
    double _clock;

    /// <summary>Host only: the game's own, non-deterministic life. Everything the clients must share goes through Session.Decide.</summary>
    public void Tick(double dt)
    {
        _clock += dt;
        if (Session != null && Session.Role == Role.Client && LocalSim && !Paused && !Frozen && InLevelFlag && Session.State == ClientState.Active)
        {
            _acc += dt; if (_acc >= 0.25) { _acc -= 0.25; ClientLocalSim(); }
            return;
        }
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
        if (SpawnApplicants)
        {
            if (Applicants.Count < 6 && Rng.NextDouble() < 0.2)
            {
                int ap = NextId++; string kind = "s" + Rng.Next(3); Applicants[ap] = kind;
                Session.Decide("applicant", "pool", -1, Pl(ap, kind));
            }
            else if (Applicants.Count > 4 && Rng.NextDouble() < 0.2)
            {
                int ap = Applicants.Keys.First(); Applicants.Remove(ap);
                Session.Decide("applicant.remove", "a" + ap, -1, Pl(ap));
            }
        }
        var untreated = Patients.Values.Where(x => !x.Treated).ToList();
        if (untreated.Count > 0 && Rng.NextDouble() < 0.3)
        {
            var p = untreated[Rng.Next(untreated.Count)]; p.Treated = true; Money += 100;
            p.Outcome = HostOutcomeOf(p.Id);
            Session.Decide("patient.treated", "p" + p.Id, -1, Pl(p.Id, p.Outcome));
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
            if (e.Kind != "patient" || !Patients.TryGetValue(e.NetId, out p)) continue;   // parked ones too: hidden in the real game, harmless here
            p.X = e.X; p.Y = e.Y; p.Mood = int.Parse(e.Props["mood"]); p.Treated = e.Props["treated"] == "1";
        }
        if (Authority && Departures.ParkedCount > 0)
            foreach (int id in Departures.HostFrame(new HashSet<int>(host.Where(e => e.Kind == "patient").Select(e => e.NetId)), _clock)) { Patients.Remove(id); Released++; }
    }

    public IDictionary<string, string> Digest()
    {
        var d = new Dictionary<string, string>();
        d["rooms.count"] = I(Rooms.Count); d["rooms.ids"] = string.Join(",", Rooms.Select(kv => kv.Key + kv.Value).ToArray());
        d["items.count"] = I(Items.Count); d["items.ids"] = string.Join(",", Items.Select(kv => kv.Key + kv.Value).ToArray());
        d["staff.count"] = I(Staff.Count); d["staff.ids"] = string.Join(",", Staff.Select(kv => kv.Key + kv.Value).ToArray());
        d["patients.count"] = I(Patients.Count); d["patients.ids"] = string.Join(",", Patients.Values.Select(p => p.Id + p.Illness).ToArray());
        d["patients.outcomes"] = string.Join(",", Patients.Values.Where(p => p.Outcome != 0).Select(p => p.Id + ":" + p.Outcome).ToArray());
        d["rooms.settings"] = string.Join(",", Settings.Select(kv => kv.Key + "=" + kv.Value).ToArray()) + "|closed:" + string.Join(",", ClosedRooms.Select(x => x.ToString()).ToArray());
        d["items.levels"] = string.Join(",", ItemLevels.Select(kv => kv.Key + ":" + kv.Value).ToArray());
        d["staff.extra"] = string.Join(",", Names.Select(kv => kv.Key + "=" + kv.Value).ToArray()) + "|jobsoff:" + string.Join(",", JobsOff.Select(x => x.ToString()).ToArray());
        d["applicants.ids"] = string.Join(",", Applicants.Select(kv => kv.Key + kv.Value).ToArray());
        d["patients.ordered"] = string.Join(",", Ordered.Where(x => Patients.ContainsKey(x)).Select(x => x.ToString()).ToArray());
        d["prices.all"] = string.Join(",", Prices.Select(kv => kv.Key + "=" + kv.Value).ToArray());
        if (Slow != null) d["slow.test"] = Slow;   // state on each copy's own clock (SlowKeys.cs); not in the save
        return d;
    }

    public string DigestText() { return string.Join(";", Digest().OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value).ToArray()); }

    public int Saves;
    /// <summary>Called as a save starts (InternetTest: the host's game freezes for the save of a big hospital).</summary>
    public Action Saving;
    /// <summary>Runs after each load (a test drifts the copy again).</summary>
    public Action Loaded;
    /// <summary>The next this many SaveSnapshot calls answer null ("not ready yet", as Two Point Museum's asynchronous save does).</summary>
    public int PendingSaves;
    /// <summary>SnapSeqTest: the next SaveSnapshot answers these bytes, said to be captured at stream number NextSaveSeq (a two-step
    /// snapshot as Two Point Museum's; batch 32b). Without it SnapshotSeq is -1 ("now"), as for a bridge without ISnapshotSeq.</summary>
    public byte[] NextSave; public long NextSaveSeq = -1;
    long _lastCapSeq = -1;
    public long SnapshotSeq { get { return _lastCapSeq; } }
    /// <summary>Saves as Two Point Museum does (museum/src/Join/Snapshot.cs): the first call captures the level and answers null, a call
    /// this many seconds later gets those bytes and the stream number they were captured at; too old, or of another level: starts over.</summary>
    public double TwoStepSeconds;
    byte[] _step; double _stepAt; long _stepSeq; string _stepLevel; int _twoStepLoads;
    public int TwoStepSaves { get { return _twoStepLoads; } }
    public byte[] SaveSnapshot()
    {
        if (TwoStepSeconds <= 0) return SaveNow();
        if (_step != null && _clock - _stepAt < TwoStepSeconds) return null;
        if (_step != null && _clock - _stepAt < TwoStepSeconds + 30 && _stepLevel == Level) { var b = _step; _step = null; _lastCapSeq = _stepSeq; _twoStepLoads++; return b; }
        _step = SaveNow(); _stepAt = _clock; _stepSeq = Session.Seq; _stepLevel = Level;
        return null;
    }

    byte[] SaveNow()
    {
        if (PendingSaves > 0) { PendingSaves--; return null; }
        if (NextSave != null) { var held = NextSave; NextSave = null; _lastCapSeq = NextSaveSeq; return held; }
        _lastCapSeq = -1;
        Saves++;
        if (Saving != null) Saving();
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(Money); w.Write(Day); w.Write(Speed); w.Write(Rep); w.Write(Loans); w.Write(Paused); w.Write(NextId);
            w.Write(Rooms.Count); foreach (var kv in Rooms) { w.Write(kv.Key); w.Write(kv.Value); }
            w.Write(Items.Count); foreach (var kv in Items) { w.Write(kv.Key); w.Write(kv.Value); }
            w.Write(Staff.Count); foreach (var kv in Staff) { w.Write(kv.Key); w.Write(kv.Value); }
            w.Write(Prices.Count); foreach (var kv in Prices) { w.Write(kv.Key); w.Write(kv.Value); }
            w.Write(Patients.Count); foreach (var p in Patients.Values) { w.Write(p.Id); w.Write(p.X); w.Write(p.Y); w.Write(p.Mood); w.Write(p.Illness); w.Write(p.Treated); w.Write(p.Outcome); }
            w.Write(Settings.Count); foreach (var kv in Settings) { w.Write(kv.Key); w.Write(kv.Value); }
            w.Write(Names.Count); foreach (var kv in Names) { w.Write(kv.Key); w.Write(kv.Value); }
            w.Write(ItemLevels.Count); foreach (var kv in ItemLevels) { w.Write(kv.Key); w.Write(kv.Value); }
            w.Write(Applicants.Count); foreach (var kv in Applicants) { w.Write(kv.Key); w.Write(kv.Value); }
            w.Write(ClosedRooms.Count); foreach (int x in ClosedRooms) w.Write(x);
            w.Write(JobsOff.Count); foreach (int x in JobsOff) w.Write(x);
            w.Write(Ordered.Count); foreach (int x in Ordered) w.Write(x);
            w.Write(Level);
            if (PadData != null) w.Write(PadData);   // BigJoinTest: a late-game level save (JSON-like text)
            if (PadBytes > 0) { var pad = new byte[PadBytes]; if (!PadZeros) new Random(PadBytes).NextBytes(pad); w.Write(pad); }   // noise, as a save that does not deflate: the chunk and pacing tests mean to stream every byte (CoopPack covers the packed path)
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
            for (int n = r.ReadInt32(); n > 0; n--) { var p = new Patient { Id = r.ReadInt32(), X = r.ReadSingle(), Y = r.ReadSingle(), Mood = r.ReadInt32(), Illness = r.ReadString(), Treated = r.ReadBoolean(), Outcome = r.ReadInt32() }; Patients[p.Id] = p; }
            Settings.Clear(); Names.Clear(); ItemLevels.Clear(); Applicants.Clear(); ClosedRooms.Clear(); JobsOff.Clear(); Ordered.Clear();
            for (int n = r.ReadInt32(); n > 0; n--) { string k = r.ReadString(); Settings[k] = r.ReadString(); }
            for (int n = r.ReadInt32(); n > 0; n--) { string k = r.ReadString(); Names[k] = r.ReadString(); }
            for (int n = r.ReadInt32(); n > 0; n--) { int k = r.ReadInt32(); ItemLevels[k] = r.ReadInt32(); }
            for (int n = r.ReadInt32(); n > 0; n--) { int k = r.ReadInt32(); Applicants[k] = r.ReadString(); }
            for (int n = r.ReadInt32(); n > 0; n--) ClosedRooms.Add(r.ReadInt32());
            for (int n = r.ReadInt32(); n > 0; n--) JobsOff.Add(r.ReadInt32());
            for (int n = r.ReadInt32(); n > 0; n--) Ordered.Add(r.ReadInt32());
            Level = r.ReadString();
        }
        Locks.Clear();
        InLevelFlag = true; Loads++;
        var loaded = Loaded; if (loaded != null) loaded();
        DecisionLog.Clear();
        Book.Clear(); Departures.Clear();
    }

    public void ShowCursors(IList<CoopPlayerInfo> players) { LastCursors = players; }
    public CoopPlayerInfo LocalCursor() { return Cursor; }
}
