using System;
using System.Collections.Generic;
using System.Globalization;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using PlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

namespace TpcCoop
{
    /// <summary>IGameBridge for Two Point Campus, written against <see cref="ICampusGame"/> so it builds and is tested in the
    /// cloud with no game files (campus/tools/test.sh). Same model as Hospital and Museum: the host's game runs natively and is
    /// the truth; on a client, the game-side intercepts call <see cref="Gate"/>, which turns the local player's action into a
    /// request and tells the intercept to skip the game's own code. The host applies requests through the feature handlers
    /// and every client replays what the host accepted.
    ///
    /// Built in: pause and speed (any player may ask, the host decides), balance, calendar and rating mirrored from the
    /// host, digest. Everything else comes from <see cref="ICampusFeature"/>s.</summary>
    public sealed class CampusBridge : IGameBridge
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        readonly ICampusGame _game;
        readonly ActionTable _table = new ActionTable();
        readonly List<ICampusFeature> _features = new List<ICampusFeature>();

        /// <summary>Live role. The runner sets it when a session starts or ends; Solo means vanilla.</summary>
        public CampusRole Role = CampusRole.Solo;
        /// <summary>This copy's player index (0 = host), set by the runner once the session knows it.</summary>
        public int LocalPlayer;
        /// <summary>Client only: true while the session is getting or has the host's game (Loading or Active). While it is
        /// still connecting, retrying or in the handshake, the local game runs as vanilla. Null = always (tests).</summary>
        public Func<bool> ClientInStep;

        bool ClientGateOpen
        {
            get { var f = ClientInStep; if (f == null) return true; try { return f(); } catch (Exception) { return false; } }
        }

        /// <summary>True while the bridge itself calls game methods (apply, replay, mirror), so the intercepts let those calls
        /// through instead of turning them into requests again.</summary>
        public bool Applying { get; private set; }

        /// <summary>Host: report one host-only outcome (domain, subject, occurrence or -1 to let the session count, payload).
        /// The runner wires it to CoopSession.Decide while a host session runs.</summary>
        public Action<string, string, int, byte[]> DecisionSink;

        public event Action<PlayerAction> LocalAction;

        public CampusBridge(ICampusGame game)
        {
            if (game == null) throw new ArgumentNullException("game");
            _game = game;
            _table.On(ActionKind.SetPause, ApplyPause);
            _table.On(ActionKind.SetSpeed, ApplySpeed);
        }

        /// <summary>Object ids equal on every copy (host stamps actions, clients replay under Pin). Its counter is set by the
        /// game side once the id names are confirmed; until then it does nothing.</summary>
        public readonly CampusIds Ids = new CampusIds();
        /// <summary>Seeded replay of host-only generation (see HostOnly).</summary>
        public HostOnly Seeded { get { return _seeded ?? (_seeded = new HostOnly(this)); } }
        HostOnly _seeded;

        public ICampusGame Game { get { return _game; } }
        public ActionTable Table { get { return _table; } }

        /// <summary>Adds a feature; a feature that throws while registering is left out (logged) and the rest still load.</summary>
        public bool Add(ICampusFeature f)
        {
            try { f.Register(_table); _features.Add(f); return true; }
            catch (Exception ex) { CampusLog.Error("feature " + f.Name, ex); return false; }
        }

        public IList<string> FeatureNames
        {
            get { var l = new List<string>(); foreach (var f in _features) l.Add(f.Name); return l; }
        }

        // ---- intercept side

        /// <summary>Every game-side intercept calls this. Returns true when the game's own code must be skipped.
        /// Solo, or the bridge itself applying: false, nothing raised. Host: the game runs natively and the action is raised
        /// flagged done=1 so the session only broadcasts it. Client (in a session): raised as a request, game code skipped.</summary>
        public bool Gate(ActionKind kind, params string[] kv)
        {
            if (Applying || Role == CampusRole.Solo || LocalAction == null) return false;
            bool host = Role == CampusRole.Host;
            if (host && !InLevel) return false;
            if (!host && !ClientGateOpen) return false;
            var a = new PlayerAction { Kind = kind, Player = LocalPlayer };
            for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
            if (host) { a.Args["done"] = "1"; Ids.HostStamp(a); }
            try { LocalAction(a); } catch (Exception ex) { CampusLog.Error("LocalAction", ex); }
            return !host;
        }

        /// <summary>Gate for a Campus-only action: ActionKind.GameSpecific with Args["op"] = op.</summary>
        public bool GateOp(string op, params string[] kv)
        {
            var all = new string[kv.Length + 2];
            all[0] = "op"; all[1] = op;
            Array.Copy(kv, 0, all, 2, kv.Length);
            return Gate(ActionKind.GameSpecific, all);
        }

        /// <summary>Host: emit one host-only outcome. No-op unless a host session is live.</summary>
        public void Emit(string domain, string subject, byte[] payload)
        {
            if (Role != CampusRole.Host) return;
            var s = DecisionSink;
            if (s == null) return;
            try { s(domain, subject ?? "", -1, payload); } catch (Exception ex) { CampusLog.Error("emit " + domain, ex); }
        }

        /// <summary>True on a client in a level while the bridge is not applying: host-only generation must be blocked.</summary>
        public bool BlockLocalGeneration { get { return Role == CampusRole.Client && !Applying && ClientGateOpen && InLevel; } }

        // ---- IGameBridge: level

        public bool InLevel { get { return Safe(() => _game.InLevel, false); } }
        public string LevelId { get { return Safe(() => _game.LevelId ?? "", ""); } }
        public string GameVersion { get { return Safe(() => _game.GameVersion ?? "unknown", "unknown"); } }
        public IList<string> InstalledDlc { get { return Safe(() => _game.OwnedDlc ?? new List<string>(), new List<string>()); } }

        // ---- actions

        public bool Apply(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (!InLevel) { refuse = "not in a campus"; return false; }
            // the host's own action, already done natively (Gate): nothing to apply, the session broadcasts it
            if (!replay && Role == CampusRole.Host && a.Get("done") == "1" && a.Player == LocalPlayer) return true;
            if (!replay && Role == CampusRole.Host) Ids.HostStamp(a);
            ActionHandler h;
            if (!_table.TryGet(a, out h)) { refuse = ActionTable.Describe(a) + " is not supported in Two Point Campus co-op yet"; return false; }
            bool was = Applying;
            Applying = true;
            try { return h(a, replay, out refuse); }
            catch (Exception ex) { refuse = "threw: " + ex.Message; CampusLog.Error("apply " + ActionTable.Describe(a), ex); return false; }
            finally { Applying = was; }
        }

        bool ApplyPause(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            string p = a.Get("paused");
            if (p != "0" && p != "1") { refuse = "bad pause value"; return false; }
            _game.PausedByUser = p == "1";
            return true;
        }

        bool ApplySpeed(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            int i;
            if (!int.TryParse(a.Get("index"), NumberStyles.Integer, Inv, out i) || i < 0 || i > 8) { refuse = "bad speed"; return false; }
            if (_game.PausedByUser) _game.PausedByUser = false;
            _game.SpeedIndex = i;
            return true;
        }

        // ---- host state

        public HostState ReadHostState()
        {
            var s = new HostState { LevelId = LevelId };
            if (!InLevel) return s;
            try
            {
                s.Balance = _game.Balance;
                s.SpeedIndex = _game.SpeedIndex;
                s.Paused = _game.PausedByUser;
                _game.ReadCalendar(out s.Year, out s.Month, out s.Day);
                s.Reputation = _game.Rating;
            }
            catch (Exception ex) { CampusLog.Error("read host state", ex); }
            Ids.WriteHostState(s);
            foreach (var f in _features)
            {
                try { f.ReadMirror(s.Extra); } catch (Exception ex) { CampusLog.Error("mirror read " + f.Name, ex); }
            }
            return s;
        }

        public void ApplyHostState(HostState s)
        {
            if (Role != CampusRole.Client || !InLevel || s == null) return;
            Ids.ReadHostState(s);
            bool was = Applying;
            Applying = true;
            try
            {
                // each value on its own: one that fails (a renamed or retyped member) must not stop the others
                try { if (_game.Balance != s.Balance) _game.Balance = s.Balance; } catch (Exception ex) { MirrorError("balance", ex); }
                try { if (_game.SpeedIndex != s.SpeedIndex) _game.SpeedIndex = s.SpeedIndex; } catch (Exception ex) { MirrorError("speed", ex); }
                try { if (_game.PausedByUser != s.Paused) _game.PausedByUser = s.Paused; } catch (Exception ex) { MirrorError("pause", ex); }
                foreach (var f in _features)
                {
                    try { f.ApplyMirror(s.Extra); } catch (Exception ex) { MirrorError(f.Name, ex); }
                }
            }
            finally { Applying = was; }
        }

        readonly Dictionary<string, int> _mirrorErrors = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>Host state arrives several times a second: log each failing value a few times, not forever.</summary>
        void MirrorError(string what, Exception ex)
        {
            int n; _mirrorErrors.TryGetValue(what, out n); _mirrorErrors[what] = n + 1;
            if (n < 3) CampusLog.Error("mirror " + what + (n == 2 ? " (further errors not logged)" : ""), ex);
        }

        // ---- decisions and entities

        public void ApplyDecision(string domain, string subject, int occurrence, byte[] payload)
        {
            if (Role == CampusRole.Host || !InLevel) return;
            DecisionHandler h;
            if (!_table.TryGetDecision(domain, out h)) { CampusLog.Say("[coop] decision: unknown domain " + domain); return; }
            bool was = Applying;
            Applying = true;
            try { h(subject, occurrence, payload); }
            catch (Exception ex) { CampusLog.Error("decision " + domain + "/" + subject + "#" + occurrence, ex); }
            finally { Applying = was; }
        }

        /// <summary>Not yet: students and staff are not snapshotted (plan step 6).</summary>
        public IList<EntityState> ReadEntities() { return new List<EntityState>(); }
        public void ApplyEntities(IList<EntityState> host) { }

        public IDictionary<string, string> Digest()
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!InLevel) return d;
            // Only values that follow the ordered action/decision stream (docs/SESSION.md rule 5): no balance, speed, pause or
            // date. Host state mirrors those a few times a second and they lag on purpose; the balance moves every frame, so a
            // client's copy is briefly behind at almost every digest and three in a row would resync it for nothing.
            foreach (var f in _features)
            {
                try { f.Digest(d); } catch (Exception ex) { CampusLog.Error("digest " + f.Name, ex); }
            }
            return d;
        }

        // ---- join

        public byte[] SaveSnapshot()
        {
            if (!InLevel) return null;
            try { return _game.SaveLevel(); }
            catch (Exception ex) { CampusLog.Error("SaveSnapshot", ex); return null; }
        }

        public void LoadSnapshot(byte[] save, Action<bool> done)
        {
            // after every load of the host's save (join or resync) the level's counter is the host's again: forget the old
            // exception map and move this copy's own objects to the high range
            Action<bool> after = ok =>
            {
                if (ok && Role == CampusRole.Client) { Ids.Reset(); Ids.EnterClientRange(); }
                if (done != null) done(ok);
            };
            try { _game.LoadLevel(save, after); }
            catch (Exception ex) { CampusLog.Error("LoadSnapshot", ex); if (done != null) done(false); }
        }

        // ---- cursors (not yet)

        public void ShowCursors(IList<PlayerInfo> players) { }
        public PlayerInfo LocalCursor() { return new PlayerInfo { Index = LocalPlayer }; }

        static T Safe<T>(Func<T> f, T dflt)
        {
            try { return f(); } catch (Exception) { return dflt; }
        }
    }
}
