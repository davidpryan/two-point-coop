using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>Whole-session stress (docs/CORE.md "Running"): everything a session offers at once, over simulated links, with rules checked
/// while it runs instead of only at the end. Mixed in here and in no other suite: permissions changed mid-play, players removed and
/// allowed back, a password, chat and pings, every resync button, a host whose save is not ready yet (Two Point Museum), loads that fail or
/// throw, links that die without anybody being told, slow digest keys, and hours of simulated play.
///
/// Rules: the stream reaches a copy without a gap or a repeat; a request ends exactly once; the host never applies what a player may not
/// do; a removed player stays out until allowed back; a join pause ends with the join; nobody is stuck loading; nothing in the session
/// throws; "calm" seeds (nothing broken on purpose) never see a desync or a resync nobody asked for; the session's tables stay bounded.
///
///   COOP_STRESS_SEEDS=N / COOP_STRESS_FROM=S / COOP_STRESS_ONLY=S   seeds; ONLY prints the log tails
///   COOP_STRESS_SECONDS=T   simulated seconds per seed (default 100)
///   COOP_STRESS_LONG=H      simulated hours of the one long session (default 1; 0 = none)</summary>
static class SessionStressTest
{
    static int failed;
    static bool verbose;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[stress] " + what); if (!ok) failed++; }

    static double Env(string name, double def)
    {
        double v; string s = Environment.GetEnvironmentVariable(name);
        return double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && v >= 0 ? v : def;
    }

    public static int Run()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            RemovedWithRequestWaiting(); LockoutIsForNow(); SlowKeyChain(); SlowKeyWhileAway(); OldLevelLoaded(false); OldLevelLoaded(true);
            double seconds = Env("COOP_STRESS_SECONDS", 100);
            int only = (int)Env("COOP_STRESS_ONLY", 0);
            if (only > 0) { verbose = true; new Play(only, seconds).Go(); }
            else
            {
                int from = Math.Max(1, (int)Env("COOP_STRESS_FROM", 1)), n = (int)Env("COOP_STRESS_SEEDS", 12);
                for (int s = from; s < from + n; s++) new Play(s, seconds).Go();
                double hours = Env("COOP_STRESS_LONG", 1);
                if (hours > 0) new Play(from, hours * 3600) { Long = true }.Go();
            }
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "STRESS PASSED (" + sw.Elapsed.TotalSeconds.ToString("0.0") + " s)" : "STRESS: " + failed + " FAILED");
        return failed;
    }

    /// <summary>A player removed while a request of theirs is on its way: the request ends (its "waiting" mark goes), as on a lost link.</summary>
    static void RemovedWithRequestWaiting()
    {
        var w = new SimWorld("none", 77);
        var c = w.AddClient("Rem", "rem");
        w.RunUntil(() => w.Active(c), 10);
        w.SetNet(0.2, 0, 0, 0);
        c.Game.Local(new PlayerAction { Kind = ActionKind.HireStaff });
        w.Host.Session.RemovePlayer(c.Session.LocalIndex);
        w.Run(3);
        Check(c.Session.State == ClientState.Closed && c.RejectedWith == CoopSession.RemovedText, "a removed player is told so");
        Check(c.Refused.Count == 1 && c.Session.WaitingRequests == 0, "its waiting request ends (" + c.Refused.Count + " refused, " + c.Session.WaitingRequests + " waiting)");
    }

    /// <summary>Somebody guessing the password locks the door for a minute; a friend whose line drops in that minute is refused for now
    /// (their copy tries again), not for good.</summary>
    static void LockoutIsForNow()
    {
        var w = new SimWorld("none", 78, 0, o => o.Password = "right");
        var a = w.AddClient("Ann", "ann");
        w.RunUntil(() => w.Active(a), 10);
        for (int i = 0; i < SessionAuth.MaxFailures; i++) { w.AddClient("Guess" + i, "g" + i, null, o => o.Password = "wrong" + i); w.Run(1); }
        w.Hub.Drop(a.End); w.Run(1);
        var b = w.AddClient("Ann", "ann"); w.Run(2);
        Check(b.RejectedWith == null && b.ClosedWith != null && b.ClosedWith.Contains("too many wrong passwords"), "a friend reconnecting while the door is locked is refused for now (" + (b.RejectedWith ?? b.ClosedWith) + ")");
        w.Run(SessionAuth.Window);
        var c = w.AddClient("Ann", "ann"); w.RunUntil(() => w.Active(c), 10);
        Check(w.Active(c), "and gets in once the minute is over");
    }

    /// <summary>A copy that follows a chain of objectives 12 s behind the host, with no comparable digest while they agree, is never counted;
    /// one that then stays behind is, 30 s after the host left the value it has.</summary>
    static void SlowKeyChain()
    {
        var k = new SlowKeys(); int counted = 0;
        for (int t = 0; t < 120; t++)
        {
            int host = t / 10, mine = Math.Max(0, (t - 12) / 10);
            if (k.Counts("slow.o", "o" + host, "o" + mine, t, 30)) counted++;
        }
        Check(counted == 0, "a copy 12 s behind through twelve objectives is not counted as stuck (" + counted + ")");
        double at = -1;
        for (int t = 120; t < 200 && at < 0; t++) if (k.Counts("slow.o", "o11", "o10", t, 30)) at = t;
        Check(at == 140, "one that then stays behind is counted 30 s after the host moved on (at " + at + ")");
        k = new SlowKeys(); at = -1;
        for (int t = 0; t < 100 && at < 0; t++) if (k.Counts("slow.o", "h" + t, "x" + t, t, 30)) at = t;
        Check(at == 30, "a copy whose value keeps changing but never to one of the host's is counted after 30 s (at " + at + ")");
    }

    /// <summary>The host in a menu for 45 s while a copy is a moment behind on an objective: the copies stand still, so that time does not
    /// make the difference an old one, and coming back does not reload the client.</summary>
    static void SlowKeyWhileAway()
    {
        var w = new SimWorld("none", 79);
        var c = w.AddClient("Sl", "sl");
        w.RunUntil(() => w.Active(c), 10);
        w.Host.Game.SpawnPatients = false;
        w.Host.Game.Slow = "o2"; c.Game.Slow = "o1"; w.Run(3);
        w.Host.Game.InLevelFlag = false; w.Host.Session.HostLevelChanging("map"); w.Run(45);
        w.Host.Game.InLevelFlag = true; w.Host.Session.HostLevelReady(true); w.Run(10);
        int during = w.Host.Session.Resyncs; c.Game.Slow = "o2"; w.Run(5);
        Check(during == 0 && w.Host.Session.Resyncs == 0, "45 s in a menu do not age a short difference (" + w.Host.Session.Resyncs + " resyncs)");
        w.Host.Game.Slow = "o3"; w.Run(28); int early = w.Host.Session.Resyncs; w.Run(10);
        Check(early == 0 && w.Host.Session.Resyncs == 1, "one that lasts 30 s of play is still resynced (" + early + ", then " + w.Host.Session.Resyncs + ")");
    }

    /// <summary>A player still loading a level when the host moves to another and then opens and closes a menu: their copy never plays the
    /// old level, whether the load ends after the menu or while it is open.</summary>
    static void OldLevelLoaded(bool duringMenu)
    {
        var w = new SimWorld("none", 80); var hg = w.Host.Game; var hs = w.Host.Session;
        hg.SpawnPatients = false; hg.Local(new PlayerAction { Kind = ActionKind.BuildRoom });
        var c = w.AddClient("Old", "old", g => g.DeferLoads = true);
        w.RunUntil(() => c.Game.PendingLoad != null, 10);
        hg.InLevelFlag = false; hs.HostLevelChanging("loading"); w.Run(1);
        hg.Rooms.Clear(); hg.Rooms[hg.NextId++] = "new"; hg.Level = "hospital-2"; hg.InLevelFlag = true; hs.HostLevelReady(false); w.Run(1);
        c.Game.DeferLoads = false;
        hs.HostLevelChanging("menu"); w.Run(1);
        if (duringMenu) { c.Game.CompleteLoad(); w.Run(1); }
        hs.HostLevelReady(true);
        var a = new PlayerAction { Kind = ActionKind.DeleteRoom }; a.Args["id"] = hg.Rooms.Keys.First().ToString(); hg.Local(a);
        w.Run(1);
        if (!duringMenu) c.Game.CompleteLoad();
        bool ok = w.RunUntil(() => w.Active(c) && c.Game.Level == "hospital-2" && w.Differences() == "", 10);
        Check(ok && c.Session.ReplayFailures == 0, "a player who loaded the level before the host's (" + (duringMenu ? "ready during" : "ready after") + " a menu) goes straight to the new one (" + c.Session.ReplayFailures + " failed replays, " + w.Differences() + ")");
    }

    sealed class Player
    {
        public string Name, Key; public SimWorld.Member M; public double BackAt = -1; public bool Removed; public int RemovedId;
        public double LoadingSince = -1, DarkSince = -1, SlowAt = -1; public string SlowTo;
        public int MarkAt = -1, MarkLoads = -1, MarkRead; // last mark seen, the load it belongs to, how much of the decision log is read
        public readonly Dictionary<string, int> Said = new Dictionary<string, int>();
        public readonly Dictionary<int, int> LastOf = new Dictionary<int, int>();
    }

    sealed class Play
    {
        readonly int _seed; readonly double _seconds; public bool Long;
        readonly Random _r; readonly SimWorld _w; readonly bool _calm, _chaos, _asyncSave, _authority; readonly string _password, _profile;
        readonly List<Player> _players = new List<Player>();
        readonly Dictionary<PlayerAction, int> _ends = new Dictionary<PlayerAction, int>();
        readonly Dictionary<PlayerAction, string> _by = new Dictionary<PlayerAction, string>();
        readonly SortedDictionary<string, int> _did = new SortedDictionary<string, int>(StringComparer.Ordinal);
        readonly List<string> _bad = new List<string>();
        int _meta, _requests, _chat, _asked, _slowNo, _threw; double _awayUntil = -1, _busyUntil = -1; bool _newLevel; int _level = 1; int _logRead;
        static readonly FieldInfo PausedByJoin = typeof(CoopSession).GetField("_pausedByJoin", BindingFlags.NonPublic | BindingFlags.Instance);

        public Play(int seed, double seconds)
        {
            _seed = seed; _seconds = seconds; _r = new Random(seed * 9973 + 5);
            _calm = seed % 3 == 0; _chaos = !_calm && seed % 3 == 1; _asyncSave = seed % 4 >= 2; _authority = seed % 2 == 0;
            _password = seed % 5 == 0 ? "s3cret" : "";
            _profile = new[] { "none", "good-wifi", "bad-link", "far-away", "mobile", "slow-upload" }[_r.Next(6)];
            _w = new SimWorld(_profile, seed + 9000, _r.Next(6) == 0 ? 200 * 1024 : 8 * 1024, o => { o.Password = _password; });
            var g = _w.Host.Game; g.Money = 500000; g.SpawnApplicants = true;
            Ledger(_w.Host, "host");
            g.OnHostApply = OnHostApply;
            _w.Host.Session.ChatReceived += (f, n, t) => { };
            int players = 2 + _r.Next(3);
            for (int i = 1; i < players; i++) { var p = new Player { Name = "T" + i, Key = "t" + i }; _players.Add(p); Join(p); }
        }

        bool P(double perSecond) { return _r.NextDouble() < perSecond * _w.Dt; }
        void Did(string what) { int n; _did.TryGetValue(what, out n); _did[what] = n + 1; }
        void Bad(string what) { if (_bad.Count < 12) _bad.Add(_w.Hub.Now.ToString("0.00") + " s: " + what); }

        void Ledger(SimWorld.Member m, string who)
        {
            m.Session.ActionAccepted += a => End(a, who);
            m.Session.ActionRefused += (a, why) => End(a, who);
        }

        void End(PlayerAction a, string who)
        {
            int n;
            if (!_ends.TryGetValue(a, out n)) { if (a.Kind != ActionKind.SetPause) Bad(who + ": " + a.Kind + " ended but was never asked"); return; }
            _ends[a] = n + 1;
            if (n > 0) Bad(who + ": " + a.Kind + " #" + a.RequestId + " ended twice");
        }

        void OnHostApply(PlayerAction a, bool ok)
        {
            if (a.Player == 0) return;
            var c = Permissions.CategoryOf(a.Kind);
            if (!Permissions.Has(_w.Host.Session.PermissionsOf(a.Player), c)) Bad("the host applied " + a.Kind + " of player " + a.Player + ", who may not (" + c + ")");
        }

        void Join(Player p)
        {
            bool slowPc = _r.Next(5) == 0;
            p.M = _w.AddClient(p.Name, p.Key, g => { g.LocalSim = _authority; g.Authority = _authority; g.Quiet = true; g.DeferLoads = slowPc; }, o => { o.RunId = "run" + p.Key; o.Password = _password; });
            p.BackAt = -1; p.LoadingSince = -1; p.DarkSince = -1; p.MarkAt = -1; p.MarkLoads = -1; p.MarkRead = 0; p.LastOf.Clear();
            p.SlowTo = _w.Host.Game.Slow; p.SlowAt = _w.Hub.Now + _r.NextDouble() * 15;
            var m = p.M;
            Ledger(m, p.Name);
            m.Session.ChatReceived += (from, n, t) =>
            {
                if (from < 0 || !t.StartsWith("say")) return;
                int no = int.Parse(t.Substring(3)), last;
                if (p.LastOf.TryGetValue(from, out last) && no <= last) Bad(p.Name + " got chat " + no + " of player " + from + " after " + last);
                p.LastOf[from] = no;
            };
            if (_chaos && _w.Hub.Now > 12) { m.End.DupProb = 0.04; m.End.ReorderProb = 0.06; }
        }

        SimWorld.Member AnyActive() { return _players.Select(p => p.M).Where(m => _w.Active(m)).OrderBy(x => _r.Next()).FirstOrDefault(); }
        Player Of(SimWorld.Member m) { return _players.First(p => p.M == m); }

        void Send(SimWorld.Member m, PlayerAction a)
        {
            _ends[a] = 0; _by[a] = m.Name; _requests++;
            m.Game.Local(a);
            if (m == _w.Host && _ends[a] == 0) _ends[a] = 1;   // the host's own actions raise no "accepted"
        }

        static string Id(IEnumerable<int> keys, Random r) { var l = keys.ToList(); return l.Count == 0 || r.Next(12) == 0 ? "424242" : l[r.Next(l.Count)].ToString(); }

        PlayerAction Act()
        {
            var g = _w.Host.Game; var a = new PlayerAction();
            Action<string, string> put = (k, v) => a.Args[k] = v;
            switch (_r.Next(21))
            {
                case 0: case 1: a.Kind = ActionKind.BuildRoom; put("kind", "r" + _r.Next(4)); if (_r.Next(3) == 0) put("at", _r.Next(5) + "," + _r.Next(5)); break;
                case 2: case 3: a.Kind = ActionKind.PlaceItem; put("room", Id(g.Rooms.Keys, _r)); put("kind", "i" + _r.Next(3)); break;
                case 4: a.Kind = ActionKind.SellItem; put("id", Id(g.Items.Keys, _r)); break;
                case 5: a.Kind = ActionKind.HireStaff; put("kind", "s" + _r.Next(3)); break;
                case 6: a.Kind = ActionKind.HireStaff; put("kind", "s" + _r.Next(3)); put("applicant", Id(g.Applicants.Keys, _r)); break;
                case 7: a.Kind = ActionKind.FireStaff; put("id", Id(g.Staff.Keys, _r)); break;
                case 8: a.Kind = ActionKind.DeleteRoom; put("id", Id(g.Rooms.Keys, _r)); break;
                case 9: a.Kind = ActionKind.SetPrice; put("illness", "ill" + _r.Next(4)); put("price", _r.Next(0, 10200).ToString()); break;
                case 10: a.Kind = _r.Next(2) == 0 ? ActionKind.TakeLoan : ActionKind.RepayLoan; break;
                case 11: a.Kind = ActionKind.SetPause; put("paused", _r.Next(6) == 0 ? "1" : "0"); break;
                case 12: a.Kind = ActionKind.SetSpeed; put("speed", _r.Next(0, 5).ToString()); break;
                case 13: a.Kind = ActionKind.RoomSetting; put("room", Id(g.Rooms.Keys, _r)); put("setting", "x" + _r.Next(3)); put("value", _r.Next(9).ToString()); break;
                case 14: a.Kind = ActionKind.OpenCloseRoom; put("room", Id(g.Rooms.Keys, _r)); put("open", _r.Next(2).ToString()); break;
                case 15: a.Kind = ActionKind.ItemMaintenance; put("item", Id(g.Items.Keys, _r)); put("op", _r.Next(2) == 0 ? "upgrade" : "repair"); break;
                case 16: a.Kind = ActionKind.StaffJobs; put("staff", Id(g.Staff.Keys, _r)); break;
                case 17: a.Kind = ActionKind.RenameCharacter; put("kind", "staff"); put("id", Id(g.Staff.Keys, _r)); put("name", "N" + _r.Next(99) + (_r.Next(4) == 0 ? " \u00e9\u4e2d|;=\n" : "")); break;
                case 18: a.Kind = ActionKind.PatientOrder; put("patient", Id(g.Patients.Keys, _r)); break;
                case 19: a.Kind = ActionKind.PatientSendHome; put("patient", Id(g.Patients.Keys, _r)); break;
                default: a.Kind = _r.Next(3) == 0 ? ActionKind.EditRoom : ActionKind.EditLock; put("room", Id(g.Rooms.Keys, _r)); if (a.Kind == ActionKind.EditLock) put("on", _r.Next(3) == 0 ? "0" : "1"); else put("rev", _r.Next(99).ToString()); break;
            }
            return a;
        }

        void Troubles()
        {
            var s = _w.Host.Session; var g = _w.Host.Game; double now = _w.Hub.Now;
            Strangers();
            // the network
            if (P(0.03)) { _w.SetNet(_r.NextDouble() * 0.3, _r.NextDouble() * 0.1, _r.NextDouble() * 0.1, _r.Next(5) == 0 ? 64 * 1024 : 0); Did("net"); }
            if (P(0.03)) { var m = AnyActive(); if (m != null) { _w.Hub.Drop(m.End); Did("drop"); } }
            if (P(0.02)) { var p = _players.FirstOrDefault(x => x.M.Session.State == ClientState.Loading && x.M.End.ConnectionCount > 0); if (p != null) { _w.Hub.Drop(p.M.End); Did("drop-loading"); } }
            if (P(0.008)) { var m = AnyActive(); if (m != null) { m.End.Dark = true; Of(m).DarkSince = now; Did("dead-link"); } }
            // a load that fails or throws
            if (P(0.02)) { var p = _players.FirstOrDefault(x => x.M.Game.PendingLoad != null); if (p != null) { p.M.Game.CompleteLoad(false); Did("load-failed"); } }
            if (P(0.01)) { var m = AnyActive(); if (m != null && !m.Game.DeferLoads) { m.Game.Loaded = () => { m.Game.Loaded = null; throw new InvalidOperationException("the test's load throws"); }; _threw++; Did("load-throws"); } }
            // a copy drifts by itself
            if (P(0.02))
            {
                var m = AnyActive();
                if (m != null)
                {
                    switch (_r.Next(4))
                    {
                        case 0: if (m.Game.Rooms.Count > 0) m.Game.Rooms.Remove(m.Game.Rooms.Keys.First()); break;
                        case 1: m.Game.Staff[900000 + _r.Next(1000)] = "ghost"; break;
                        case 2: m.Game.Prices["ill0"] = -1; break;
                        default: if (m.Game.Patients.Count > 0) { m.Game.Patients.Remove(m.Game.Patients.Keys.First()); _lostPatient.Add(m); } break;
                    }
                    Did("drift");
                }
            }
            // removing players, and allowing them back
            if (P(0.012))
            {
                var p = _players.Where(x => !x.Removed && s.Players.Any(q => q.Index == x.M.Session.LocalIndex && q.Index > 0) && x.M.Session.State != ClientState.Closed).OrderBy(x => _r.Next()).FirstOrDefault();
                if (p != null && s.RemovePlayer(p.M.Session.LocalIndex)) { p.Removed = true; p.RemovedId = s.Removed.Last().Id; Did("removed"); }
            }
            foreach (var p in _players.Where(x => x.Removed && P(0.08)).ToList()) AllowBack(p);
        }

        void AllowBack(Player p)
        {
            if (!_w.Host.Session.AllowBack(p.RemovedId)) Bad("removed player " + p.Name + " cannot be allowed back");
            p.Removed = false; Did("allowed-back");
        }

        void Everyday()
        {
            var s = _w.Host.Session; var g = _w.Host.Game; double now = _w.Hub.Now;
            if (_r.NextDouble() < 0.35 && _awayUntil < 0)
            {
                int i = _r.Next(_players.Count + 1);
                var who = i == 0 ? _w.Host : _players[i - 1].M;
                if (who.Session.State == ClientState.Active) Send(who, Act());
            }
            if (P(1.0) && !g.Paused) { s.Decide("mark", "m", -1, System.Text.Encoding.UTF8.GetBytes("0")); }
            if (P(0.4)) { var m = _r.Next(4) == 0 ? _w.Host : AnyActive(); if (m != null) { m.Session.SendChat("say" + (++_chat)); Did("chat"); } }
            if (P(0.2)) { var m = AnyActive(); if (m != null) { m.Session.SendPing(1, 0, _r.Next(50)); m.Game.Cursor = new TwoPointCoop.Core.Coop.PlayerInfo { CursorX = _r.Next(50), CursorZ = _r.Next(50) }; Did("ping"); } }
            if (P(0.05)) { var m = AnyActive(); if (m != null) { int ix = m.Session.LocalIndex; if (s.SetPermissions(ix, _r.Next(3) == 0 ? (int)PermCategory.All : _r.Next((int)PermCategory.All + 1))) Did("permissions"); } }
            // every resync button
            if (P(0.02))
            {
                var m = AnyActive(); int before = s.Resyncs;
                if (m != null) switch (_r.Next(3))
                {
                    case 0: m.Session.RequestManualResync(); break;
                    case 1: s.ResyncPlayer(m.Session.LocalIndex); break;
                    default: s.ResyncAll(); break;
                }
                Did("resync-button");
            }
            if (P(0.05)) { g.Meta = BitConverter.GetBytes(++_meta); Did("career"); }
            if (_asyncSave && g.PendingSaves == 0 && P(0.3)) g.PendingSaves = _r.Next(1, 4);
            // a digest key each copy changes on its own clock
            if (P(0.03) && _players.All(p => p.SlowAt < 0)) { g.Slow = "s" + (++_slowNo); foreach (var p in _players) { p.SlowTo = g.Slow; p.SlowAt = now + _r.NextDouble() * 20; } Did("slow-key"); }
            foreach (var p in _players) if (p.SlowAt >= 0 && now >= p.SlowAt) { p.M.Game.Slow = p.SlowTo; p.SlowAt = -1; }
            // the host: an autosave, a menu, another level
            if (_awayUntil < 0 && _busyUntil < 0 && P(0.04))
            {
                int k = _r.Next(3);
                if (k == 0) { s.HostBusy(true, "autosave"); _busyUntil = now + _r.NextDouble() * 2; Did("autosave"); }
                else { _newLevel = k == 2; g.InLevelFlag = false; s.HostLevelChanging(_newLevel ? "loading" : "menu"); _awayUntil = now + 0.3 + _r.NextDouble() * (_r.Next(8) == 0 ? 50 : 4); Did(_newLevel ? "new-level" : "menu"); }
            }
            if (_busyUntil >= 0 && now >= _busyUntil) { s.HostBusy(false, ""); _busyUntil = -1; }
            if (_awayUntil >= 0 && now >= _awayUntil) HostBack();
        }

        void HostBack()
        {
            var g = _w.Host.Game;
            if (_newLevel)
            {
                g.Rooms.Clear(); g.Items.Clear(); g.Staff.Clear(); g.Patients.Clear(); g.Settings.Clear(); g.ItemLevels.Clear(); g.Names.Clear(); g.Applicants.Clear();
                g.ClosedRooms.Clear(); g.JobsOff.Clear(); g.Ordered.Clear(); g.Locks.Clear();
                g.Level = "hospital-" + (++_level); g.Money = 500000;
            }
            g.InLevelFlag = true;
            _w.Host.Session.HostLevelReady(!_newLevel);
            _awayUntil = -1;
        }

        readonly Dictionary<SimWorld.Member, double> _strangers = new Dictionary<SimWorld.Member, double>(); int _strangerNo;

        /// <summary>People who are not part of the group: somebody new who plays a while, a wrong password, another mod version, a player's
        /// name borrowed on another computer (no player key, so only the name says who it is).</summary>
        void Strangers()
        {
            if (_strangers.Count > 0) _strangerAt = _w.Hub.Now;
            if (_strangers.Count < 2 && P(0.02))
            {
                int kind = _r.Next(4); string name = kind == 3 ? "T1" : "X" + (++_strangerNo % 7);
                var m = _w.AddClient(name, kind == 3 ? "" : "x" + _strangerNo, g => { g.LocalSim = _authority; g.Authority = _authority; g.Quiet = true; },
                    o => { o.RunId = "stranger" + _strangerNo; o.Password = kind == 1 ? "guess" : _password; if (kind == 2) o.ModVersion = "0.0.9"; });
                _strangers[m] = _w.Hub.Now + 3 + _r.Next(20); Ledger(m, name);
                m.Game.Slow = _w.Host.Game.Slow;
                bool refused = kind == 2 || (kind == 1 && _password != "");
                m.Session.Joined += () => { if (refused) Bad("stranger " + name + " got in with a wrong " + (kind == 1 ? "password" : "version")); Did("stranger-played"); };
                Did("stranger");
            }
            foreach (var kv in _strangers.ToList())
            {
                if (_w.Active(kv.Key) && P(1)) Send(kv.Key, Act());
                if (kv.Value > _w.Hub.Now && kv.Key.Session.State != ClientState.Closed) continue;
                GoAway(kv.Key);
            }
        }

        /// <summary>A stranger is here or left just now (the host may not know yet): may hold a slot, or a player's name.</summary>
        bool StrangerAbout { get { return _w.Hub.Now - _strangerAt < 15; } }
        double _strangerAt = -100;

        void GoAway(SimWorld.Member m)
        {
            _strangers.Remove(m);
            foreach (var a in _by.Where(x => ReferenceEquals(x.Value, m.Name)).Select(x => x.Key).ToList()) _ends[a] = Math.Max(1, _ends[a]);   // who quits no longer asks
            m.Session.Dispose(); _w.Hub.Drop(m.End);
        }

        /// <summary>What the game's runner does: a closed session joins again shortly, a removed player when allowed back.</summary>
        void Runners(double wait)
        {
            foreach (var p in _players)
            {
                var m = p.M;
                if (m.Game.PendingLoad != null && (_r.NextDouble() < 0.04 || wait == 0)) m.Game.CompleteLoad();
                if (m.Session.State != ClientState.Closed || p.Removed) continue;
                if (m.RejectedWith != null && m.RejectedWith.Contains("the game is full") && StrangerAbout) { }   // a stranger has the slot: tries again until they leave
                else if (m.RejectedWith != null && !m.RejectedWith.StartsWith("The host removed you")) Bad(p.Name + " was refused for good: " + m.RejectedWith);
                if (p.BackAt < 0) p.BackAt = _w.Hub.Now + wait * (1 + _r.Next(4));
                if (_w.Hub.Now >= p.BackAt) { Join(p); Did("rejoin"); }
            }
        }

        void Rules()
        {
            var s = _w.Host.Session; double now = _w.Hub.Now;
            var pl = s.Players;
            if (pl.Count > s.Options.MaxPlayers || pl.Select(q => q.Index).Distinct().Count() != pl.Count) Bad("player list: " + string.Join(",", pl.Select(q => q.Index + q.Name).ToArray()));
            foreach (var p in _players)
            {
                var m = p.M;
                if (p.Removed && pl.Any(q => q.Name == p.Name) && !StrangerAbout) Bad("removed player " + p.Name + " is in the game");
                // nobody stuck loading (the test finishes a slow PC's load within seconds)
                if (m.Session.State != ClientState.Loading) p.LoadingSince = -1;
                else if (p.LoadingSince < 0) p.LoadingSince = now;
                else if (now - p.LoadingSince > 200) { Bad(p.Name + " has been loading for 200 s"); p.LoadingSince = now; }
                if (p.DarkSince >= 0 && m.Session.State == ClientState.Closed) p.DarkSince = -1;
                if (p.DarkSince >= 0 && now - p.DarkSince > 340) { Bad(p.Name + " did not notice a dead link in 340 s"); p.DarkSince = now; }
                // the stream: numbered marks arrive one by one between two loads
                if (m.Game.Loads != p.MarkLoads) { p.MarkLoads = m.Game.Loads; p.MarkAt = -1; p.MarkRead = 0; }
                var log = m.Game.DecisionLog;
                for (; p.MarkRead < log.Count; p.MarkRead++)
                {
                    string d = log[p.MarkRead];
                    if (!d.StartsWith("mark|")) continue;
                    int n = int.Parse(d.Substring(d.LastIndexOf('|') + 1));
                    if (p.MarkAt >= 0 && n != p.MarkAt + 1) Bad(p.Name + " got mark " + n + " after " + p.MarkAt);
                    p.MarkAt = n;
                }
                if (Long && log.Count > 20000) { log.Clear(); p.MarkRead = 0; }
            }
            if ((bool)PausedByJoin.GetValue(s) && s.LoadingCount == 0 && !s.LevelAway && !Waiting(s)) Bad("the join pause outlived the join");
            for (; _logRead < _w.Host.Log.Count; _logRead++)
            {
                string l = _w.Host.Log[_logRead];
                if (l.Contains(" threw")) Bad("host: " + l);
                if (_calm && l.Contains("desync with player")) Bad("a desync in a calm session: " + l);
            }
        }

        static readonly FieldInfo Peers = typeof(CoopSession).GetField("_peers", BindingFlags.NonPublic | BindingFlags.Instance);
        /// <summary>A peer the host still owes a save of its new level (neither loading nor active).</summary>
        static bool Waiting(CoopSession s)
        {
            foreach (object p in (IEnumerable)Peers.GetValue(s)) if ((double)p.GetType().GetField("SaveWait").GetValue(p) >= 0) return true;
            return false;
        }

        public void Go()
        {
            while (_w.Hub.Now < _seconds)
            {
                _w.Step();
                if (_chaos && Math.Abs(_w.Hub.Now - 12) < _w.Dt / 2) _w.Chaos(0.04, 0.06);
                Everyday();
                if (!_calm) Troubles();
                Runners(1);
                Rules();
                if (Long) Trim();
            }
            Settle();
        }

        /// <summary>The test's own books, not the session's: an hours-long run keeps only what is still open.</summary>
        void Trim()
        {
            if (_ends.Count < 5000) return;
            foreach (var a in _ends.Where(kv => kv.Value == 1).Select(kv => kv.Key).Take(4000).ToList()) { _ends.Remove(a); _by.Remove(a); _late.Add(a); }
            _w.Clients.RemoveAll(c => c.Session.State == ClientState.Closed && !_players.Any(p => p.M == c));
        }
        readonly HashSet<SimWorld.Member> _lostPatient = new HashSet<SimWorld.Member>();   // the host's decisions about a patient the test deleted find nobody there: not the session's doing
        readonly HashSet<PlayerAction> _late = new HashSet<PlayerAction>();

        /// <summary>What players see besides the level: the host's career progress, and who is in the game with which permissions.</summary>
        string Shown()
        {
            string host = Roster(_w.Host.Session);
            foreach (var p in _players)
            {
                if (Roster(p.M.Session) != host) return " " + p.Name + " player list " + Roster(p.M.Session) + " host " + host;
                var g = p.M.Game;
                if (_w.Host.Game.Meta != null && (g.AppliedMeta.Count == 0 || !g.AppliedMeta[g.AppliedMeta.Count - 1].SequenceEqual(_w.Host.Game.Meta))) return " " + p.Name + " has old career progress";
            }
            return "";
        }
        static string Roster(CoopSession s) { return string.Join(",", s.Players.OrderBy(q => q.Index).Select(q => q.Index + q.Name + ":" + q.Perms).ToArray()); }

        void Settle()
        {
            var s = _w.Host.Session; var g = _w.Host.Game;
            if (_busyUntil >= 0) s.HostBusy(false, "");
            if (_awayUntil >= 0) HostBack();
            _w.Chaos(0, 0);
            foreach (var m in _strangers.Keys.ToList()) GoAway(m);
            foreach (var m in _lostPatient) m.Game.Orphans = 0;
            foreach (var p in _players) { p.M.Game.Loaded = null; if (p.Removed) AllowBack(p); if (p.M.End.Dark) _w.Hub.Drop(p.M.End); }
            _w.SetNet(0.05, 0.01, 0, 0);
            g.PendingSaves = 0; g.SpawnPatients = false; g.SpawnApplicants = false; g.Frozen = true;
            s.RequestPause(false);
            Func<bool> done = () =>
            {
                Runners(0); Rules();
                foreach (var m in _lostPatient) m.Game.Orphans = 0;
                foreach (var p in _players) if (p.SlowAt >= 0) { p.M.Game.Slow = p.SlowTo; p.SlowAt = -1; }
                return s.LoadingCount == 0 && _players.All(p => _w.Active(p.M)) && _w.Differences() == "" && Shown() == "";
            };
            // a resync that did not help before holds the next one back up to RepeatResyncMaxWait
            bool ok = _w.RunUntil(done, 330);
            double took = _w.Hub.Now;
            _w.RunUntil(() => { done(); return false; }, 25);   // every request gets its answer or its timeout
            string diff = _w.Differences() + Shown();
            string tag = (Long ? "long session " + (_seconds / 3600).ToString("0.#") + " h, " : "") + "seed " + _seed + " " + _profile + (_calm ? " calm" : _chaos ? "+chaos" : "") + (_asyncSave ? " async-save" : "") + (_authority ? " authority" : "") + (_password != "" ? " password" : "")
                + ", " + (_players.Count + 1) + " players, " + _requests + " requests, " + s.Resyncs + " resyncs, " + string.Join(" ", _did.Select(kv => kv.Key + ":" + kv.Value).ToArray());
            if (!ok || diff != "") Bad("did not converge: " + diff + " " + string.Join(",", _players.Select(p => p.Name + " " + p.M.Session.State).ToArray()));
            var open = _ends.Where(kv => kv.Value == 0).ToList();
            if (open.Count > 0) Bad(open.Count + " requests never ended: " + string.Join(", ", open.Take(5).Select(kv => _by[kv.Key] + " " + kv.Key.Kind + " #" + kv.Key.RequestId).ToArray()));
            if ((bool)PausedByJoin.GetValue(s)) Bad("the join pause outlived every join");
            foreach (var p in _players) foreach (var l in p.M.Log.Where(x => x.Contains(" threw") && !x.Contains("the test's load throws") && !x.Contains("loading the host's save threw"))) Bad(p.Name + ": " + l);
            if (Long) Tables(s, "host"); 
            if (Long) foreach (var p in _players) Tables(p.M.Session, p.Name);
            Check(_bad.Count == 0, tag);
            if (_bad.Count == 0) return;
            foreach (var b in _bad) Console.WriteLine("     " + b);
            Console.WriteLine("     rerun: COOP_STRESS_ONLY=" + _seed + " COOP_STRESS_SECONDS=" + _seconds + " mono bin/test.exe SessionStress");
            if (!verbose) return;
            foreach (var m in _w.All) { Console.WriteLine("     --- " + m.Name + " log tail"); foreach (var l in m.Log.Skip(Math.Max(0, m.Log.Count - (int)Env("COOP_STRESS_TAIL", 25)))) Console.WriteLine("       " + l); }
        }

        /// <summary>No table of the session grows with the hours played. The occurrence table (one small entry per decided subject, cleared
        /// with each level) and the capped ones are listed with their caps.</summary>
        void Tables(CoopSession s, string who)
        {
            var caps = new Dictionary<string, int> { { "_occ", 200000 }, { "_awayStream", 5000 }, { "Answers", 2048 }, { "AnswerOrder", 2048 } };
            var sizes = new List<KeyValuePair<string, int>>();
            Sizes(s, "", 0, new HashSet<object>(), sizes);
            if (verbose || Env("COOP_STRESS_TABLES", 0) > 0) Console.WriteLine("     " + who + " tables: " + string.Join(", ", sizes.Where(x => x.Value > 20).OrderByDescending(x => x.Value).Take(12).Select(x => x.Key + "=" + x.Value).ToArray()));
            foreach (var x in sizes) { int cap; if (!caps.TryGetValue(x.Key.Substring(x.Key.LastIndexOf('.') + 1), out cap)) cap = 600; if (x.Value > cap) Bad(who + ": table " + x.Key + " holds " + x.Value + " entries"); }
        }

        static void Sizes(object o, string path, int depth, HashSet<object> seen, List<KeyValuePair<string, int>> into)
        {
            if (o == null || depth > 4 || !seen.Add(o)) return;
            for (var t = o.GetType(); t != null && t != typeof(object); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (f.FieldType.IsPrimitive || f.FieldType == typeof(string) || typeof(Delegate).IsAssignableFrom(f.FieldType) || typeof(IGameBridge).IsAssignableFrom(f.FieldType) || typeof(ITransport).IsAssignableFrom(f.FieldType)) continue;
                    object v = f.GetValue(o); if (v == null || v is byte[]) continue;
                    var e = v as IEnumerable; string name = path + f.Name;
                    if (e != null)
                    {
                        int n = 0; object last = null;
                        foreach (object x in e) { n++; last = x; if (x != null && depth < 2 && n <= 8 && x.GetType().Assembly == typeof(CoopSession).Assembly && x.GetType().IsClass) Sizes(x, name + ".", depth + 1, seen, into); }
                        into.Add(new KeyValuePair<string, int>(name, n));
                    }
                    else if (v.GetType().IsClass && v.GetType().Assembly == typeof(CoopSession).Assembly && !(v is PlayerAction)) Sizes(v, name + ".", depth + 1, seen, into);
                }
        }
    }
}
