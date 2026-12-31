using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using PlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

namespace TpmCoop
{
    /// <summary>IGameBridge for Two Point Museum (skeleton). Covers what the first co-op milestone needs:
    /// shared pause and speed (any player may ask; the host decides), host-owned balance and ticket price mirrored to
    /// clients, and a digest for drift. Everything else is refused with "not yet".
    ///
    /// Model (same as Hospital): the host's game runs natively and is the truth. On a client, Patches.cs blocks the local
    /// player's pause/speed/price changes and turns them into requests; the host applies them through the game's own
    /// methods and the result comes back in HostState.
    ///
    /// Join: the host's level is saved through the game's own save code to a scratch file and streamed (Join/Snapshot.cs);
    /// the client loads it through the game's own level load from wherever it is (Join/JoinFlow.cs) without touching its
    /// own career or slots (Join/SaveGuard.cs).
    ///
    /// Singletons: managers derive from TPS.Core.StaticGameSystem&lt;T&gt; (static Instance). GameTime is not one; see <see cref="Time"/>.</summary>
    public sealed class MuseumBridge : IGameBridge, ISnapshotSeq
    {
        public static MuseumBridge Instance { get; private set; }
        /// <summary>The level's GameTime. Set by the GameTime.Init postfix and cleared on Destroy; when that hook never fires (live
        /// run 4 of the bisect: the museum ran but "GameTime ready" was never logged), it is found through the loaded level's
        /// LevelAnalyticsManager._gameTime [guess: that manager keeps the level's clock] and tied to that level.</summary>
        public static GameTime Time
        {
            get
            {
                try
                {
                    var lm = LevelManager.Instance;
                    var lvl = lm != null ? lm.Level : null;
                    if (lvl == null) return _timeLevel == IntPtr.Zero ? _time : null;
                    if (_time != null && (_timeLevel == IntPtr.Zero || _timeLevel == lvl.Pointer)) return _time;
                    if (lm.LoadingLevel) return null;
                    var la = lvl.LevelAnalyticsManager;
                    var t = la != null ? la._gameTime : null;
                    if (t == null) return null;
                    _time = t; _timeLevel = lvl.Pointer;
                    if (!_timeFallbackSaid) { _timeFallbackSaid = true; CoopPlugin.Say("[coop] GameTime found through the level (the Init hook did not fire)"); }
                    return _time;
                }
                catch (Exception) { return _timeLevel == IntPtr.Zero ? _time : null; }
            }
            set { _time = value; _timeLevel = IntPtr.Zero; }
        }
        static GameTime _time;
        static IntPtr _timeLevel;
        static bool _timeFallbackSaid;

        /// <summary>True while the bridge itself calls game methods, so the intercepts let those calls through.</summary>
        public static bool Applying;

        /// <summary>The action being applied (for traces): "Kind op from player N", and whether it is another player's.</summary>
        public static string ApplyingWhat = "";
        public static bool ApplyingForeign;

        readonly string _version;
        public int LocalPlayer = -1;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Host: report one host-only random outcome to the session (set by Runner while a session runs; null otherwise).
        /// Args: domain, subject, occurrence (per domain+subject, counted by the caller), payload.</summary>
        public static Action<string, string, int, byte[]> DecisionSink;

        /// <summary>Raised by game-side code that sees the client drifted (Runner wires it to Session.RequestResync).</summary>
        public event Action<string> ResyncWanted;

        public void RequestResync(string why)
        {
            var h = ResyncWanted;
            if (h != null) { try { h(why); } catch (Exception ex) { CoopPlugin.Error("ResyncWanted", ex); } }
        }

        MuseumBridge(string version) { _version = version; }
        public static void Create(string version) { if (Instance == null) Instance = new MuseumBridge(version); }

        public event Action<PlayerAction> LocalAction;

        /// <summary>Every action intercept calls this. Returns true when the game's own code must be skipped.
        /// Solo / bridge applying: false, nothing raised. Host (as Hospital's GameBridge.Gate): the game runs natively and the
        /// action is raised flagged done=1 (Apply is then a no-op on the host, the session only broadcasts it), stamped with the
        /// id counter (GameIds.HostStamp) so clients create the same ids. Client: raised as a request, game code skipped.</summary>
        public bool Gate(ActionKind kind, params string[] kv)
        {
            if (Applying || LocalAction == null) return false;
            bool host = Runner.IsHost && InLevel;
            if (!host && !Runner.IsClient) return false;
            var a = new PlayerAction { Kind = kind, Player = LocalPlayer };
            for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
            if (host) { a.Args["done"] = "1"; GameIds.HostStamp(a); }
            else if (ClientRequests.Repeat(a)) return true;   // batch 30c: a double click's second request is not sent
            CoopPlugin.Say("[coop] " + (host ? "host action " : "request ") + kind + " " + string.Join(",", kv));
            try { LocalAction(a); } catch (Exception ex) { CoopPlugin.Error("LocalAction", ex); }
            return !host;
        }

        /// <summary>Gate for a GameSpecific op (Args["op"] = op).</summary>
        public bool GateOp(string op, params string[] kv)
        {
            var all = new string[kv.Length + 2];
            all[0] = "op"; all[1] = op;
            Array.Copy(kv, 0, all, 2, kv.Length);
            return Gate(ActionKind.GameSpecific, all);
        }

        // ---- level

        public bool InLevel
        {
            get
            {
                try
                {
                    var lm = LevelManager.Instance;
                    return lm != null && lm.Level != null && !lm.LoadingLevel && Time != null;
                }
                catch (Exception) { return false; }
            }
        }

        public string LevelId
        {
            get
            {
                try { var lm = LevelManager.Instance; return lm != null && lm.Level != null && lm.LevelConfig != null ? lm.LevelConfig.LevelID.ID.ToString(Inv) : ""; }
                catch (Exception) { return ""; }
            }
        }

        public string GameVersion { get { return _version; } }

        /// <summary>The content packs this copy owns ("pack 1"), or null when the game cannot tell (then nothing is compared at a join).</summary>
        public IList<string> InstalledDlc { get { return Dlc.Installed(); } }

        // ---- actions

        public bool Apply(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (!InLevel) { refuse = "not in a museum"; return false; }
            DigestCounts.Invalidate();
            // host, its own action already done natively by the game (Gate): nothing to apply, the session broadcasts it
            if (!replay && a.Get("done") == "1" && a.Player == LocalPlayer) return true;
            if (!replay && Runner.IsHost && !a.Args.ContainsKey(GameIds.ArgKey)) GameIds.HostStamp(a);
            Applying = true;
            try
            {
                ActionHandler h;
                if (!ActionRegistry.TryGet(a, out h))
                {
                    refuse = (a.Kind == ActionKind.GameSpecific ? "op '" + a.Get("op") + "'" : a.Kind.ToString()) + " is not supported in Two Point Museum co-op yet";
                    return false;
                }
                // runs AG-AJ2: copies died silently (no dump, LogOutput's buffered tail lost); the flushed autotest log names
                // each op before it runs, so the last line shows what was being applied
                Testing.Bot.Trace("[coop] apply " + (replay ? "replay " : "") + a.Kind + (a.Kind == ActionKind.GameSpecific ? " " + a.Get("op") : "") + " from player " + a.Player);
                ApplyingWhat = a.Kind + (a.Kind == ActionKind.GameSpecific ? " " + a.Get("op") : "") + " from player " + a.Player;
                ApplyingForeign = a.Player != LocalPlayer;
                bool ok;
                try { ok = h(a, replay, out refuse); }
                finally { ApplyingForeign = false; ApplyingWhat = ""; }
                if (!replay && Runner.IsHost && a.Player != LocalPlayer)   // a client's request: the logs showed nothing of it before
                    CoopPlugin.Say("[coop] host applied request " + a.Kind + (a.Kind == ActionKind.GameSpecific ? " " + a.Get("op") : "") + " from player " + a.Player
                                   + (ok ? "" : ": refused (" + refuse + ")"));
                if (replay && !ok)   // run AE: a replay the client could not apply left no trace at all
                    Testing.Bot.Trace("[coop] replay " + a.Kind + (a.Kind == ActionKind.GameSpecific ? " " + a.Get("op") : "") + " from player " + a.Player + " NOT applied: " + refuse);
                return ok;
            }
            catch (Exception ex) { refuse = "threw: " + ex.Message; CoopPlugin.Error("apply " + a.Kind, ex); return false; }
            finally { Applying = false; }
        }

        // ---- host state

        public HostState ReadHostState()
        {
            PatchTrace.Note("bridge ReadHostState");
            var s = new HostState { LevelId = LevelId };
            if (!InLevel) return s;
            var fm = FinanceManager.Instance;
            if (fm != null) s.Balance = fm.Balance;
            s.SpeedIndex = Time.TimeScaleIndex;
            s.Paused = Time.IsPausedByUser;
            var tp = TicketPriceManager.Instance;
            if (tp != null) s.Extra["ticket"] = tp.TicketPrice.ToString(Inv);
            s.Extra["t"] = GameTime.time.ToString("R", Inv);
            Calendar.Read(s.Extra);   // batch 30d: the client's Timeline follows the host's
            PatchTrace.Note("bridge ReadHostState ids");
            GameIds.WriteHostState(s);
            PatchTrace.Note("bridge ReadHostState extra");
            MuseumSystems.ReadExtra(s.Extra);
            PatchTrace.Note("bridge ReadHostState done");
            return s;
        }

        public void ApplyHostState(HostState s)
        {
            if (!InLevel || s == null) return;
            try { GameIds.ReadHostState(s); } catch (Exception ex) { CoopPlugin.Error("apply host state ids", ex); }
            Applying = true;
            try
            {
                var fm = FinanceManager.Instance;
                if (fm != null && fm.Balance != s.Balance) fm.Balance = s.Balance;
                // a speed index this copy's GameTime does not have (bad packet, other build) is ignored, not written
                var scales = Time.TimeScales;
                bool okSpeed = s.SpeedIndex >= 0 && (scales == null || s.SpeedIndex < scales.Length);
                if (okSpeed && Time.TimeScaleIndex != s.SpeedIndex) Time.TimeScaleIndex = s.SpeedIndex;
                if (Time.IsPausedByUser != s.Paused) Time.IsPausedByUser = s.Paused;
                string v;
                var tp = TicketPriceManager.Instance;
                if (tp != null && s.Extra.TryGetValue("ticket", out v))
                {
                    int price = I(v, tp.TicketPrice);
                    if (price != tp.TicketPrice) tp.SetTicketPrice(price);
                }
                MuseumSystems.ApplyExtra(s.Extra);
                Calendar.Apply(s.Extra, Time);
            }
            catch (Exception ex) { CoopPlugin.Error("apply host state", ex); }
            finally { Applying = false; }
        }

        // ---- not yet: decisions, entities

        public void ApplyDecision(string domain, string subject, int occurrence, byte[] payload)
        {
            if (Runner.IsHost || !InLevel) return;
            DigestCounts.Invalidate();
            bool was = Applying;
            Applying = true;
            try
            {
                if (!DecisionHub.Dispatch(domain, subject, occurrence, payload))
                    CoopPlugin.Say("[coop] decision: unknown domain " + domain);
            }
            catch (Exception ex) { CoopPlugin.Error("decision " + domain, ex); }
            finally { Applying = was; }
        }
        /// <summary>Host: guests (and staff positions) for the entity stream (Sync/Guests.cs).</summary>
        public IList<EntityState> ReadEntities()
        {
            PatchTrace.Note("bridge ReadEntities");
            var list = new List<EntityState>();
            if (!InLevel) return list;
            GuestSync.Read(list);
            PatchTrace.Note("bridge ReadEntities done");
            return list;
        }

        /// <summary>Client: host guests become puppets, missing ones are made, gone ones removed (Sync/Guests.cs).</summary>
        public void ApplyEntities(IList<EntityState> host)
        {
            if (Runner.IsHost || !InLevel) return;
            GuestSync.Apply(host);
        }

        public IDictionary<string, string> Digest()
        {
            PatchTrace.Note("bridge Digest");
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!InLevel) return d;
            // Stream-ordered values only (docs/SESSION.md rule 5): balance, speed and paused are host-mirrored and lag on purpose, so
            // comparing them here resynced clients for nothing (seen in Campus). The test bot adds them for its own compares (Testing/Steps).
            var tp = TicketPriceManager.Instance;
            if (tp != null) d["ticket"] = tp.TicketPrice.ToString(Inv);
            DigestCounts.Write(d);   // n.rooms, n.items, n.staff, n.exped, n.loans, n.research (cached, at most once per second)
            return d;
        }

        // ---- join (Join/Snapshot.cs, Join/JoinFlow.cs)

        public byte[] SaveSnapshot()
        {
            PatchTrace.Note("bridge SaveSnapshot");
            if (!InLevel) return null;
            try { return Snapshot.HostSave(); }
            catch (Exception ex) { CoopPlugin.Error("SaveSnapshot", ex); Snapshot.AbortRedirect(); return null; }
        }

        /// <summary>The stream number the bytes SaveSnapshot last returned were captured at (two-step save; Core replays what came after).</summary>
        public long SnapshotSeq { get { return Snapshot.LastSeq; } }

        public void LoadSnapshot(byte[] save, Action<bool> done) { JoinFlow.Begin(save, done); }

        // ---- cursors (Ui/LocalView.cs reads this copy's, Ui/Overlay.cs draws the others')

        public void ShowCursors(IList<PlayerInfo> players) { Ui.Overlay.Players = players; }

        public PlayerInfo LocalCursor()
        {
            var p = new PlayerInfo { Index = LocalPlayer };
            try { Ui.LocalView.Fill(p); } catch (Exception) { }
            return p;
        }

        public static int I(string s, int dflt)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, Inv, out v) ? v : dflt;
        }
    }
}
