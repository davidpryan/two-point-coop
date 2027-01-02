using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using UnityEngine;
using CoopRole = TwoPointCoop.Core.Coop.Role;
using CoopPlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;
using NetEntityState = TwoPointCoop.Core.Net.EntityState;

namespace TwoPointCoop.Mod.Bridge
{
    /// <summary>The game side of the co-op session for Two Point Hospital (see docs/BRIDGE.md). One instance, created by Main;
    /// reach it through <see cref="Instance"/>. Everything here runs on the Unity main thread.
    /// In CoopRole.Solo every intercept passes straight through (vanilla). Everything is [IL]: built from code reading, never run.</summary>
    public sealed partial class GameBridge : IGameBridge
    {
        public static GameBridge Instance { get; private set; }

        /// <summary>Set by the session: called on the host for each host-only random outcome (domain, subject, occurrence, payload).</summary>
        public static Action<string, string, int, byte[]> DecisionSink;

        /// <summary>The session sets this when the connection state changes. Defaults from Settings.Role (coop.cfg).</summary>
        public CoopRole Role { get; set; }
        /// <summary>This copy's peer index (0 = host); the session sets it after the handshake.</summary>
        public int LocalPlayer { get; set; }
        public string LocalName { get; set; }

        /// <summary>>0 while the bridge itself drives game code (Apply, decisions, state sync); every intercept passes through then.</summary>
        internal static int ApplyDepth;
        /// <summary>>0 while the game runs a native action whose inner calls must not raise actions of their own (hire -> SetSalary, promote -> SetSalary).</summary>
        internal static int Nested;
        internal static bool Applying { get { return ApplyDepth > 0; } }
        /// <summary>>0 inside MetagameMap.Open: its IsPausedByUser=true is a local fade pause, never a shared SetPause request.</summary>
        internal static int LocalPauseScope;
        /// <summary>Client: the host's sim is stopped by a local pause of the host (menu, map, popup), see Bridge_UpdateTimeScale.</summary>
        internal static bool HostFrozen;
        /// <summary>Client: what holds the host's game (the title of its open message, e.g. an epidemic notice), or "" (a menu, the map).</summary>
        internal static string HostFrozenWhy = "";
        /// <summary>Client: when HostFrozen last turned on (realtime), for the banner's delay.</summary>
        internal static float HostFrozenSince;
        static float _hostStateAt;
        /// <summary>Client: realtime before which no new clock resync is asked (ClockAction.HoldAndResync).</summary>
        static float _clockResyncAt;
        /// <summary>True when a game intercept should act (networked role and not inside our own apply).</summary>
        internal static bool Active { get { return Instance != null && Instance.Role != CoopRole.Solo && ApplyDepth == 0; } }
        internal static bool IsClient { get { return Instance != null && Instance.Role == CoopRole.Client; } }
        internal static bool IsHost { get { return Instance != null && Instance.Role == CoopRole.Host; } }

        public event Action<PlayerAction> LocalAction;

        internal readonly NetIds<Entity> Ids = new NetIds<Entity>();

        public static GameBridge Create()
        {
            if (Instance == null) Instance = new GameBridge();
            Core.Coop.DigestDiffHook.OnDiff = LogDiffDetail;   // src/Mod/Bridge/DiffDetail.cs
            return Instance;
        }

        public static void Dispose()
        {
            Instance = null;
            Defs.Reset();
        }

        GameBridge()
        {
            // Solo until a session is live (docs/REVIEW-bridge.md, H "client role live before joining"): CoopRunner makes this
            // copy Host once it listens; a client becomes Client when it starts loading the host's save (StartJoinLoad).
            // EndSession puts it back to Solo. coop.cfg's role only says which kind of session CoopRunner starts.
            Role = CoopRole.Solo;
            LocalName = "Player";
        }

        // ---- session lifecycle ------------------------------------------------------------------------------------

        /// <summary>CoopRunner: this copy listens as the host from now on.</summary>
        public void BeginHosting()
        {
            Role = CoopRole.Host;
            LocalPlayer = 0;
        }

        /// <summary>CoopRunner, when a session ends (closed, rejected, given up, listen failed, mod stopped): nothing of the
        /// co-op role stays live. Role back to Solo, no decision sink, no frozen clock, no remote cursors, a pending join load is
        /// dropped. A client still showing the host's hospital is paused (its own sim would run on unsynced) and keeps its
        /// saves blocked for as long as that hospital is loaded (<see cref="SavesBlocked"/>).</summary>
        public void EndSession(string why)
        {
            CoopRole was = Role;
            CancelJoin(why);
            DeleteScratch(true, !_joinLoadInFlight);   // this process's scratch files (a load still in flight: JoinLoadTick, S24-S3)
            ClearLifecycle();
            Role = CoopRole.Solo;
            LocalPlayer = 0;
            DecisionSink = null;
            Nested = 0;
            EndSessionLeftovers(was, why);
            ResetLevelState("session ended: " + why);
            // nothing keeps the old level alive while this player goes on alone (sweep 21, S21-L4)
            Ids.NewEpoch(null); _numberedLevel = null; _lsmsgLevel = null; ClockLead = 0;
            ClearHostFrozen(null);
            try { Overlay.RetainRemoteCursors(new HashSet<int>()); Overlay.SetEditing(null, -1); } catch (Exception) { }
            if (was == CoopRole.Client && HostLevelShown && InLevel)
            {
                ApplyDepth++;
                try { var gt = Game.GameTime; if (gt != null && !gt.IsPausedByUser) gt.IsPausedByUser = true; }
                catch (Exception ex) { Log.Error("EndSession pause", ex); }
                finally { ApplyDepth--; }
                Log.Write("BRIDGE session ended (" + why + "): the host's hospital stays loaded here, paused and never saved");
            }
        }

        /// <summary>Everything the bridge keeps about the objects of one level (NetIds restart at 1 in a new epoch): sim bookkeeping,
        /// edit locks, the editor's pending sells, patient letters and objective offers. Called when a session ends, when the host
        /// numbers a replaced level (new epoch) and when a client binds a snapshot. A stale edit lock from the old level would
        /// otherwise name an unrelated room of the new one (same NetId) and refuse every action on it.</summary>
        internal void ResetLevelState(string why)
        {
            SimReset(why);
            ClockLead = 0;   // S23-R4: a hold against the old copy's calendar must not outlive a resync or level load
            _occ.Clear();    // S23-G5: decision occurrence counts (Entities.cs Decide) start again with each level; informational on clients
            if (Locks.Count > 0) Log.Write("BRIDGE edit-lock: cleared " + Locks.Count + " lock(s) (" + why + ")");
            // A client that held (or had asked for) a lock when its copy was reloaded (resync: same host level, same NetIds) is not
            // editing any more, but the host still holds the room for it: nobody else could edit or touch that room until this player
            // left. Ask the host to release it once the new copy runs (EditTick; a harmless no-op when the host's level changed).
            int held = Role == CoopRole.Client ? (_lockedLocal != 0 ? _lockedLocal : _releaseRetry) : 0;
            Locks.Clear(); _lockedLocal = 0; _releaseRetry = 0; _releaseTries = 0;
            if (held != 0) { _releaseRetry = held; _releaseAt = Time.realtimeSinceStartup + 2f; Log.Write("BRIDGE edit-lock: copy reloaded while holding room " + held + "; the release will be sent"); }
            ItemHoldReloaded();   // Actions.cs: a client's item hold is released once the new copy runs
            EditSync.PendingSell.Clear(); EditSync.PendingSkip.Clear();
            Steps.Clear(); Optimistic.Clear(); Holds.Clear();
            _movesInFlight.Clear();   // Actions.cs: the reloaded copy has new item objects
            Bridge_SimFinishChallenge.Finishing.Clear();
            TrainingDrops.Reset();   // Training.cs: pupils set aside for a host drop
            OrdersReset();
            ExpiredApplicants.Clear();   // S61-1: applicants the old copy's pools dropped are not hireable on the new one
        }

        // ---- basic facts ----------------------------------------------------------------------------------------

        public bool InLevel { get { return Game.App != null && Game.Level != null && !Game.App.IsLoading; } }
        public string LevelId { get { try { return Game.Level == null ? "" : Game.Level.Config.UniqueId ?? ""; } catch (Exception) { return ""; } } }
        public string GameVersion { get { return Game.VersionString; } }

        public IList<string> InstalledDlc
        {
            get
            {
                var res = new SortedSet<string>(StringComparer.Ordinal);
                try
                {
                    var dm = Game.App == null ? null : Game.App.DLCManager;
                    if (dm != null)
                        foreach (var item in dm.AvailableItems)
                        {
                            DLCItemDefinition d = item.Instance;
                            if (d != null && dm.IsDLCInstalled(d)) res.Add(d.AppID.ToString());
                        }
                }
                catch (Exception ex) { Log.Error("InstalledDlc", ex); }
                return res.ToList();
            }
        }

        // ---- local actions ----------------------------------------------------------------------------------------

        /// <summary>Raise a LocalAction. The session stamps Player and RequestId.</summary>
        internal void Raise(ActionKind kind, Dictionary<string, string> args, byte[] blob, bool done)
        {
            var a = new PlayerAction { Player = LocalPlayer, Kind = kind, Blob = blob };
            if (args != null) foreach (var kv in args) a.Args[kv.Key] = kv.Value;
            if (done) a.Args["done"] = "1";
            else OptimisticSent(a);   // client: a refusal of a slider drag puts back where the drag began (Actions.cs)
            Log.Write("BRIDGE local action " + kind + (done ? " (done natively)" : " (blocked)") + " " + string.Join(" ", a.Args.Select(kv => kv.Key + "=" + kv.Value).ToArray()));
            var h = LocalAction;
            if (h != null) { try { h(a); } catch (Exception ex) { Log.Error("LocalAction handler", ex); } }
        }

        /// <summary>The one gate every action intercept uses. Returns true when the game's own code must be skipped.
        /// Solo: false, nothing raised. Host: the game runs natively, the action is raised flagged done=1 (so Apply on the host
        /// is a no-op and the session only broadcasts). Client: raised, game code skipped.</summary>
        internal static bool Gate(ActionKind kind, Dictionary<string, string> args, byte[] blob = null)
        {
            if (!Active || Nested > 0) return false;
            try
            {
                if (Instance.Role == CoopRole.Host)
                {
                    if (Instance.HostBlockedByLock(kind, args)) return true;   // a client is editing that room
                    if (RefusesLeaving(kind, args)) return true;               // the host's own click on someone walking out
                    Instance.Raise(kind, args, blob, true); return false;
                }
                if (RefusesLeaving(kind, args)) return true;                   // S39-F1: the client already sees them walking out
                Instance.Raise(kind, args, blob, false);
                return true;
            }
            catch (Exception ex) { Log.Error("Gate " + kind, ex); return false; }
        }

        /// <summary>Any copy: a fire, break, training, salary or jobs click on a staff member this copy already sees leaving is not done (host) or not
        /// sent (client). Host: its own clicks run natively and were never checked. PC runs, coop-random-long on 0.14.52: the host fired a
        /// janitor, then put them on a course as a pupil; when the course started, that copy's janitor went from Fired to Trained and
        /// counted as staff again, at a different moment on each copy ("people.staff: host=36 here=37", 24 resyncs). The host's
        /// repeated fires of one janitor also ran OnStaffFired's ~15 subscribers each time. Client (S39-F1, coop-random-badlink on
        /// 0.14.71): fires and resignations only come from the host, so a staff member leaving here is leaving there too; each repeat
        /// fire of a janitor already walking out cost a round trip and a host refusal ("that staff member is already leaving", 4 on
        /// each side). Logged once per staff member and kind, then counted (LeavingRefusals).</summary>
        static bool RefusesLeaving(ActionKind kind, Dictionary<string, string> args)
        {
            foreach (string id in CoopText.LeavingCheckIds(kind, args))
            {
                Staff s = Instance.Find<Staff>(id);
                if (s != null && IsLeaving(s))
                {
                    LeavingRefusals++;
                    bool first = _leavingLogged.Add(kind + ":" + id);
                    if (first)
                        Log.Write("BRIDGE " + (Instance.Role == CoopRole.Host ? "host" : "client") + " " + kind + " not " + (Instance.Role == CoopRole.Host ? "done" : "sent")
                            + ": staff #" + id + " is already leaving (repeats not logged; " + LeavingRefusals + " so far)");
                    // A salary or jobs click on a client used to do nothing and say nothing (PC run on 0.14.77, coop-pairs: a Nurse the host
                    // had just fired). Tell the player, once per staff member and kind; fire / break / train stay quiet as before (the
                    // player sees them walking out). The bot's request tracker counts it as a refusal.
                    if (Instance.Role == CoopRole.Client)
                    {
                        if (first && (kind == ActionKind.SetSalary || kind == ActionKind.StaffJobs))
                            try { TwoPointCoop.Mod.CoopUi.Toast("That staff member is already leaving.", ToastKind.Info); } catch (Exception) { }
                        var h = LeavingNotSent; if (h != null) h(kind, "staff #" + id + " is already leaving (not sent)");
                    }
                    return true;
                }
            }
            return false;
        }

        /// <summary>Client: a click RefusesLeaving did not send (kind, reason), for the bot's request tracker.</summary>
        internal static event Action<ActionKind, string> LeavingNotSent;

        /// <summary>Clicks refused by RefusesLeaving this session (one log line per staff member and kind).</summary>
        internal static int LeavingRefusals;
        static readonly HashSet<string> _leavingLogged = new HashSet<string>(StringComparer.Ordinal);

        // ---- host state -------------------------------------------------------------------------------------------

        public HostState ReadHostState()
        {
            int fb = FrameBudget.Enter(FrameBudget.S.HostState);   // S35-F1
            try { return ReadHostStateBody(); }
            finally { FrameBudget.Exit(fb); }
        }

        HostState ReadHostStateBody()
        {
            var s = new HostState { Epoch = Ids.Epoch, LevelId = LevelId };
            try
            {
                var fm = Game.FinanceManager; if (fm != null) s.Balance = fm.Balance;
                var tm = Game.TimelineManager;
                if (tm != null)
                {
                    s.Year = tm.Year; s.Month = tm.Month; s.Day = tm.Day;
                    s.Extra["totalDays"] = Inv.S(tm.TotalGameDaysPassed);
                    s.Extra["totalMonths"] = Inv.S(tm.TotalGameMonthsPassed);
                    s.Extra["totalYears"] = Inv.S(tm.TotalGameYearsPassed);
                    s.Extra["elapsed"] = Inv.S((float)Refl.Get(tm, "_elapsedTime"));
                }
                var gt = Game.GameTime;
                if (gt != null)
                {
                    s.SpeedIndex = gt.TimeScaleIndex; s.Paused = gt.IsPausedByUser;
                    // stopped for a reason other than the shared user pause (pause-time menu, map, popup): clients must stop too
                    s.Extra["frozen"] = !gt.IsPausedByUser && Time.timeScale == 0f ? "1" : "0";
                    // what holds it, for the clients' banner (PC run 0.14.28: an epidemic notice froze both games with no word why)
                    s.Extra["frozenWhy"] = s.Extra["frozen"] == "1" && gt.IsSuperPaused ? OpenMessageTitle() : "";
                }
                var mg0 = Game.Level == null ? null : Game.Level.Metagame;
                if (mg0 != null) s.Extra["kudosh"] = Inv.S(mg0.TotalSilver());
                var rep = Game.Level == null ? null : Game.Level.ReputationTracker;
                if (rep != null) s.Reputation = Mathf.RoundToInt(rep.OverallReputation * 1000f);
                SimReadState(s);   // reputation totals, hospital level points (src/Mod/Bridge/Sim)
            }
            catch (Exception ex) { Log.Error("ReadHostState", ex); }
            return s;
        }

        /// <summary>Client: take the host's balance, date, speed and user pause. Balance is written through the Balance setter
        /// (fires OnBalanceUpdated only, no income/expense events). Reputation is derived by each copy's own sim, not applied.</summary>
        public void ApplyHostState(HostState s)
        {
            int fb = FrameBudget.Enter(FrameBudget.S.HostState);   // S35-F1
            try { ApplyHostStateBody(s); }
            finally { FrameBudget.Exit(fb); }
        }

        void ApplyHostStateBody(HostState s)
        {
            if (s == null || Role == CoopRole.Host || !InLevel) return;
            float advance = 0f;
            ApplyDepth++;
            try
            {
                var fm = Game.FinanceManager;
                if (fm != null && fm.Balance != s.Balance) fm.Balance = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, s.Balance));

                var tm = Game.TimelineManager;
                if (tm != null) ApplyHostClock(tm, s, out advance);
                var gt = Game.GameTime;
                if (gt != null)
                {
                    if (gt.TimeScaleIndex != s.SpeedIndex) gt.TimeScaleIndex = s.SpeedIndex;
                    if (gt.IsPausedByUser != s.Paused) gt.IsPausedByUser = s.Paused;
                    bool frozen = s.Extra.ContainsKey("frozen") && s.Extra["frozen"] == "1";
                    _hostStateAt = Time.realtimeSinceStartup;
                    string why; HostFrozenWhy = frozen && s.Extra.TryGetValue("frozenWhy", out why) && why != null ? why : "";
                    if (frozen != HostFrozen) { HostFrozen = frozen; if (frozen) HostFrozenSince = Time.realtimeSinceStartup; Refl.Call(gt, "UpdateTimeScale"); }
                }
            }
            catch (Exception ex) { Log.Error("ApplyHostState", ex); }
            try { MirrorKudosh(s); } catch (Exception ex) { Log.Error("MirrorKudosh", ex); }
            try { SimApplyState(s); } catch (Exception ex) { Log.Error("SimApplyState", ex); }
            finally { ApplyDepth--; }
            if (advance > 0f) AdvanceClock(advance);
        }

        /// <summary>Client behind the host's calendar (its own pause menu, map, a hitch): run its own TimelineManager forward so each
        /// midnight it missed fires OnTimelineUpdated (daily/monthly logic). Not under the apply flag: that logic acts as the sim of this
        /// copy does, with every client block of the bridge in force.</summary>
        void AdvanceClock(float seconds)
        {
            try
            {
                var tm = Game.TimelineManager; if (tm == null) return;
                int days = tm.TotalGameDaysPassed;
                ClockLead = 0f;
                tm.Update(seconds);
                if (tm.TotalGameDaysPassed != days) Log.Write("BRIDGE clock: this copy was " + seconds.ToString("0.#") + " s behind the host; ran its own timeline through " + (tm.TotalGameDaysPassed - days) + " missed day(s)");
            }
            catch (Exception ex) { Log.Error("AdvanceClock", ex); }
        }

        /// <summary>Client (sandbox or career join): keep the join metagame's kudosh equal to the host's (it is host state: earned at level
        /// end or spent on unlocks there). Only the number; unlocks the host bought are not carried (see docs/BRIDGE.md).</summary>
        void MirrorKudosh(HostState s)
        {
            string v; if (!s.Extra.TryGetValue("kudosh", out v)) return;
            var mg = Game.Level == null ? null : Game.Level.Metagame;
            // S28-K1: career joins too (the in-memory metagame the host's level was loaded into, never saved). A client's own
            // AwardSilver (level-end kudosh, BTA) left it above the host's until CareerMirror resent, which it does only when the
            // host's progress bytes change. Both set the host's TotalSilver, so they never pull against each other.
            if (mg == null || _join == null || !ReferenceEquals(mg, _join.Sandbox ? _joinMetagame : _hostMetagame)) return;
            int host = Inv.I(v), diff = host - mg.TotalSilver();
            if (diff == 0) return;
            mg.AwardSilver(diff);
            Log.Write("BRIDGE kudosh mirrored from the host: " + (diff > 0 ? "+" : "") + diff + " -> " + mg.TotalSilver() + " (host " + host + ")");
        }

        /// <summary>Client: game seconds its calendar is ahead of the host's across a midnight; Bridge_ClockHold keeps the calendar
        /// still until it is spent. 0 on the host.</summary>
        internal static float ClockLead;

        /// <summary>Correct the client's calendar from the host's. The comparison is on absolute game time (total days * seconds
        /// per day + seconds into the day), not on the date: the hs a client holds is always a little old, so right after each
        /// midnight the client is on day N+1 while the last hs still says day N. The old "date differs -> copy it" rule set the client
        /// back across midnight every day, so TimelineManager fired OnTimelineUpdated (daily/monthly logic) twice for the same day.
        /// Now a small lead or lag (ClockSync.Tolerance) is left alone in both directions, and the calendar never goes back across a midnight (S22-C1).</summary>
        static void ApplyHostClock(TimelineManager tm, HostState s, out float advance)
        {
            advance = 0f;
            string td, el, v;
            float hostElapsed = s.Extra.TryGetValue("elapsed", out el) ? Inv.F(el) : 0f;
            float mine = (float)Refl.Get(tm, "_elapsedTime");
            bool jump;
            if (s.Extra.TryGetValue("totalDays", out td))
            {
                // docs/LIFECYCLE.md "Client-only pauses": behind the host -> run this copy's own timeline forward (its daily and monthly
                // logic fires for every midnight it missed); ahead inside the day -> set the seconds back; ahead across a midnight -> wait.
                ClockPlan plan = ClockSync.Plan(Inv.I(td), hostElapsed, tm.TotalGameDaysPassed, mine, GameAlgorithms.Config.SecondsPerDay);
                bool hold = plan.Action == ClockAction.Hold || plan.Action == ClockAction.HoldAndResync;
                float lead = hold ? (float)plan.Seconds : 0f;   // Bridge_ClockHold drains it from the calendar's time
                if (lead > 0f && ClockLead <= 0f) Log.Write("BRIDGE clock: this copy is " + lead.ToString("0.#") + " s ahead of the host across a midnight; holding its calendar");
                ClockLead = lead;
                // a lead the host will not make up soon: the calendar still never goes back (month/year end would run twice, S22-C1);
                // the host's save replaces this copy instead (asked at most every 30 s; the host rate-limits resyncs as well)
                if (plan.Action == ClockAction.HoldAndResync && Instance != null && Time.realtimeSinceStartup >= _clockResyncAt)
                {
                    _clockResyncAt = Time.realtimeSinceStartup + 30f;
                    Instance.WantResync("clock: this copy is " + (lead / Math.Max(1f, GameAlgorithms.Config.SecondsPerDay)).ToString("0.#") + " days ahead of the host");
                }
                if (plan.Action == ClockAction.None || hold) return;
                if (plan.Action == ClockAction.Advance) { advance = (float)plan.Seconds; return; }
                if (plan.Action == ClockAction.SetElapsed) { Refl.Set(tm, "_elapsedTime", (float)plan.Seconds); return; }
                jump = true;
            }
            else jump = ClockSync.FallbackJump(s.Year, s.Month, s.Day, hostElapsed, tm.Year, tm.Month, tm.Day, mine, GameAlgorithms.Config.SecondsPerDay);   // forward or inside the day only
            if (!jump) return;
            Refl.Set(tm, "_day", s.Day); Refl.Set(tm, "_month", s.Month); Refl.Set(tm, "_year", s.Year);
            if (s.Extra.TryGetValue("totalDays", out v)) Refl.Set(tm, "_totalGameDaysPassed", Inv.I(v));
            if (s.Extra.TryGetValue("totalMonths", out v)) Refl.Set(tm, "_totalGameMonthsPassed", Inv.I(v));
            if (s.Extra.TryGetValue("totalYears", out v)) Refl.Set(tm, "_totalGameYearsPassed", Inv.I(v));
            if (el != null) Refl.Set(tm, "_elapsedTime", hostElapsed);
        }

        /// <summary>The title of the message dialogue that holds the game superPaused, or "" when none is open.</summary>
        internal static string OpenMessageTitle()
        {
            try
            {
                var n = Game.Level == null ? null : Game.Level.Notifications;
                NotificationMessage m = n == null ? null : Refl.Get(Refl.Get(n, "_messagePresenter"), "_currentOpenMessage") as NotificationMessage;
                return m == null ? "" : (m.GetTitleText() ?? "");
            }
            catch (Exception) { return ""; }
        }

        /// <summary>Client, once per frame: a frozen flag must not outlive the session (it closed while the host sat in a menu).
        /// Within a live session only the host's own "frozen" flag clears it: the old 3 s limit let a client on a slow link (late
        /// host states, -Net bad-link) run on alone while the host sat in its pause menu, get days ahead, and then have its date set
        /// back, so month and year end ran twice there (Sweep 22, S22-C1). EndSession clears the flag too; this is the last resort
        /// for a session that never notices its host went (nothing heard for the session's longest silence limit).</summary>
        /// <summary>Clear the host-frozen flag and give the game its time scale back. Also on the "away" and "reload" lifecycle events
        /// (S23-R3): host states are not applied while the host is away or a snapshot is coming, so its "not frozen" never arrives.</summary>
        internal static void ClearHostFrozen(string why)
        {
            if (!HostFrozen) return;
            HostFrozen = false; HostFrozenWhy = "";
            if (why != null) Log.Write("BRIDGE host frozen flag cleared: " + why);
            try { var gt = Game.GameTime; if (gt != null) Refl.Call(gt, "UpdateTimeScale"); } catch (Exception) { }
        }

        internal void HostFrozenWatchdog()
        {
            if (!HostFrozen) return;
            float quiet = Time.realtimeSinceStartup - _hostStateAt;
            if (Role == CoopRole.Client && quiet < (float)CoopSession.BusySilenceSeconds) return;
            HostFrozen = false;
            Log.Write("BRIDGE host frozen flag cleared: " + (Role == CoopRole.Client ? "nothing from the host for " + quiet.ToString("0") + " s" : "no session"));
            try { var gt = Game.GameTime; if (gt != null) Refl.Call(gt, "UpdateTimeScale"); } catch (Exception) { }
        }

        /// <summary>Staff who were fired or resigned and are walking out (each copy removes them when its own walk ends).</summary>
        internal static bool IsLeaving(Staff s)
        {
            try { return s != null && (s.HasBeenFired() || s.HasResigned()); } catch (Exception) { return false; }
        }

        /// <summary>The staff count every copy agrees on: not a held new hire, not someone walking out after a fire or resignation.</summary>
        internal static int StaffCountInStep(CharacterManager cm)
        {
            Staff held = HeldNewHire(); int n = 0;
            foreach (Staff s in cm.StaffMembers) if (!ReferenceEquals(s, held) && !IsLeaving(s)) n++;
            return n;
        }

        /// <summary>The host's new hire while it is still on the cursor (CharacterEvents.OnStaffHireEvent spawns it into StaffMembers
        /// at pickup; HireStaff is raised only at the drop). Not yet a synced object: kept out of the digest and the entity frames.</summary>
        internal static Staff HeldNewHire()
        {
            try
            {
                var cm = Game.CursorManager; CursorStaffHeld held;
                if (cm == null || !cm.TryGetActiveMode<CursorStaffHeld>(out held) || held == null) return null;
                return (bool)Refl.Get(held, "_newCharacter") ? Refl.Get(held, "_staff") as Staff : null;
            }
            catch (Exception) { return null; }
        }

        // ---- digest ---------------------------------------------------------------------------------------------

        public IDictionary<string, string> Digest()
        {
            int fb = FrameBudget.Enter(FrameBudget.S.Digest);   // S35-F1
            try { return DigestBody(); }
            finally { FrameBudget.Exit(fb); }
        }

        IDictionary<string, string> DigestBody()
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                // Only values that follow the ordered action/decision stream (docs/SESSION.md rule 5): no balance,
                // day, speed, reputation or positions, which lag on purpose and would read as false desyncs.
                var ws = Game.WorldState;
                if (ws != null)
                {
                    // Same walk as DigestHashes: a room in blueprint edit (out of AllRooms on the editor's copy only) is counted, and an
                    // item being moved (off its floor plan on the mover's copy only) counts where it was picked up. Otherwise the counts
                    // differed for as long as a move or an edit lasted and three in a row resynced that player.
                    RoomItem held; FloorPlan heldFrom;
                    var walk = DigestRooms(out held, out heldFrom);
                    int rooms = 0, items = 0, hosp = 0;   // hosp: items on the hospital (corridor) floor plans, all placed by actions
                    foreach (Room r in walk)
                    {
                        bool corridor = r.Definition != null && (r.Definition.IsHospitalOrBay || r.Definition.IsHospitalUnbuilt);
                        if (!corridor) rooms++;
                        if (r.FloorPlan == null || r.FloorPlan is BlueprintFloorPlan) continue;
                        int n = SimItems.CountPersistent(r.FloorPlan);   // not sim-spawned clutter (SimItems.cs)
                        if (corridor) hosp += n; else items += n;
                    }
                    if (held != null && heldFrom != null && !heldFrom.Items.Contains(held) && SimItems.Counted(held))
                    {
                        Room o = heldFrom.OwningRoom;
                        if (o != null && o.Definition != null && (o.Definition.IsHospitalOrBay || o.Definition.IsHospitalUnbuilt)) hosp++; else items++;
                    }
                    List<Vector3> mpos; List<float> mrot;
                    foreach (var mv in InFlightMoves(out mpos, out mrot))
                    {
                        if (ReferenceEquals(mv.Key, held) || !SimItems.Counted(mv.Key)) continue;
                        Room o = mv.Value.OwningRoom;
                        if (o != null && o.Definition != null && (o.Definition.IsHospitalOrBay || o.Definition.IsHospitalUnbuilt)) hosp++; else items++;
                    }
                    d["world.rooms"] = Inv.S(rooms); d["world.items"] = Inv.S(items);
                    d["world.hospital-items"] = Inv.S(hosp);
                }
                RoomSettingsDigest(d); DlcDigest(d);   // world.roomsettings, world.electricity (RoomSettings.cs, DlcActions.cs)
                // Staff count follows hire/fire actions; the host's held new hire (on the cursor, not hired yet) is left out.
                // people.patients used to be left out (local departures made it differ for minutes and forced resyncs); see below.
                var cm = Game.Level == null ? null : Game.Level.CharacterManager;
                // Staff who were fired or resigned walk out on their own copy's sim: each copy drops them from StaffMembers when its own
                // walk ends (seconds apart, more at speed 3; PC coop-suite 0.14.15 had people.staff 10/11 twice after a fire). Counted
                // from the fire/resign on (the host's action or decision), the same moment on every copy.
                if (cm != null) d["people.staff"] = Inv.S(StaffCountInStep(cm));
                // Patients follow the stream now: spawns and despawns are host decisions, a client parks what its own sim removes
                // first (src/Mod/Bridge/Sim/SimPatients.cs), and outcomes (treatment, death, rage quit, send home) are the host's.
                if (cm != null) d["people.staffjobs"] = StaffJobsDigest();   // exclusions + rank per staff (StaffManagement.cs)
                if (cm != null) d["people.patients"] = Inv.S(StreamPatientCount());
                DigestHashes(d);   // item/research/plot/loan/salary hashes of request-first state (DigestHashes.cs)
                SlowDigest(d);   // slow.objectives, slow.quals: compared only once a difference lasts (SlowDigest.cs, Core SlowKeys.cs)
                if (cm != null) TreatedDigest(d, cm);   // slow.treated: NetId and outcome of treated stream patients (Sim/SimTreatFlow.cs, S29-P5)
            }
            catch (Exception ex) { Log.Error("Digest", ex); }
            return d;
        }

        // ---- cursors ------------------------------------------------------------------------------------------------

        public CoopPlayerInfo LocalCursor()
        {
            int fb = FrameBudget.Enter(FrameBudget.S.Ui);   // S35-F1
            try { return LocalCursorBody(); }
            finally { FrameBudget.Exit(fb); }
        }

        CoopPlayerInfo LocalCursorBody()
        {
            var p = new CoopPlayerInfo { Index = LocalPlayer, Name = LocalName, Held = HeldLabel.Current(), Doing = LocalActivity.Current };
            try
            {
                var cm = Game.CursorManager;
                if (cm != null) { Vector3 w = cm.WorldPosition; p.CursorX = w.x; p.CursorY = w.y; p.CursorZ = w.z; }
            }
            catch (Exception) { }
            return p;
        }

        public void ShowCursors(IList<CoopPlayerInfo> players)
        {
            int fb = FrameBudget.Enter(FrameBudget.S.Ui);   // S35-F1
            try { ShowCursorsBody(players); }
            finally { FrameBudget.Exit(fb); }
        }

        void ShowCursorsBody(IList<CoopPlayerInfo> players)
        {
            var keep = new HashSet<int>();
            if (players != null)
                foreach (CoopPlayerInfo p in players)
                {
                    if (p == null || p.Index == LocalPlayer) continue;
                    keep.Add(p.Index);
                    Overlay.SetRemoteCursor(p.Index, new Vector3(p.CursorX, p.CursorY, p.CursorZ), PresenceText.CursorLabel(p), string.IsNullOrEmpty(p.Name) ? "Player " + (p.Index + 1) : p.Name, PresenceText.HasSpot(p));
                }
            Overlay.RetainRemoteCursors(keep);
            Overlay.SetEditing(players, LocalPlayer);
        }
    }
}
