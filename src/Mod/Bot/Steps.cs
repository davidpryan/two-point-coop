using System;
using System.Globalization;
using System.Linq;
using TH20;
using UnityEngine;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>The step vocabulary. See docs/AUTOTEST.md for the table with confidence per step.</summary>
    public static class Steps
    {
        public static float DefaultTimeout(string verb)
        {
            switch (verb)
            {
                case "new-sandbox": case "load-level": return 240f;
                case "wait-until": return 180f;
                case "wait-days": return 900f;
                case "random-actions": return 1800f;
                case "hire": case "reject-applicant": case "hire-hold": case "fill-applicants": case "ready-promotion": return 120f;
                case "drop-staff": case "hire-place": case "edit-room-accept": return 30f;
                case "wait-session": return 600f;
                case "barrier": return 300f;
                case "expect-report": return 30f;
                case "manual-resync": case "join-pause-toggle": return 300f;
                case "expect": return 120f;      // waits through a join/resync load
                case "expect-same-digest": return 30f;
                case "wait-seconds": return 100000f;
                case "wait-reload": case "wait-clients": case "quickload": return 300f;
                case "leave-session": return 120f;
                case "keep-solo": return 120f;     // waits through the client's reconnect attempts
                case "vaccinate": case "train-staff": return 90f;
                default: return 30f;
            }
        }

        /// <summary>A failure here makes every later step pointless, so the rest of the scenario is skipped.</summary>
        public static bool IsCritical(string verb) { return verb == "new-sandbox" || verb == "load-level" || verb == "wait-until"; }

        /// <summary>Steps that change the game get a frame to settle before the next one runs.</summary>
        public static bool YieldAfter(string verb) { return verb != "log" && verb != "expect" && verb != "digest"; }

        /// <summary>Elapsed seconds of the step being polled, for StepLine-only ops that wait for a precondition (Waiting).</summary>
        internal static float CurElapsed;
        internal static bool CurFirst;   // the current step's first poll (set with CurElapsed)
        internal static StepCtx CurCtx;   // the current step (set with CurElapsed), for steps that take only the line (c.Note)

        /// <summary>A precondition is not there yet (no pest, no letter, no patient): keep polling until wait= (default 20 s), then fail;
        /// with expect=either the other player may have taken it first, so it skips.</summary>
        internal static StepResult Waiting(StepLine s, string why)
        {
            double wait = s.OptNum("wait", 20);
            // wait<=1 (random-actions sub-steps): on the first poll, with nothing in flight here (Requests.Settled), the target will not
            // turn up within a second, so give up now instead of holding the block for a second per missing target (Sweep 24 S24-T2)
            if (CurElapsed < wait && !(wait <= 1 && CurFirst && Requests.Settled)) return StepResult.Pending;
            // Skip, not Pass: Requested would then wait for a request that was never sent
            if (string.Equals(s.Opt("expect"), "either", StringComparison.OrdinalIgnoreCase)) return StepResult.Skip(why + " (the other player took it first)");
            return StepResult.Fail(why + " after " + wait.ToString("0", CultureInfo.InvariantCulture) + " s");
        }

        public static StepResult Run(StepCtx c)
        {
            StepLine s = c.Line;
            CurElapsed = c.Elapsed;
            CurFirst = c.First;
            CurCtx = c;
            switch (s.Verb)
            {
                case "log": TestBot.Out("LOG " + string.Join(" ", s.Args.ToArray()).Replace("%role", Settings.Role.ToString())); return StepResult.Pass();
                case "wait-seconds":
                {
                    double secs = ParseNum(s.Arg(0), 1);
                    return c.Elapsed >= secs ? StepResult.Pass() : StepResult.Pending;
                }
                case "wait-days": return WaitDays(c);
                case "wait-until": return WaitUntil(c);
                case "new-sandbox": return Ops.NewSandbox(c);
                case "load-level": return Ops.LoadLevel(c);
                case "set-money": return SetMoney(s);
                // On a client these go through the same chokepoints as a human (see Ops) and become requests; Requested waits for the verdict.
                case "build-room": return Requested(c, () => NeedLevel(s, Ops.BuildRoom), "rooms", 1, false);
                case "place-item": return Requested(c, () => NeedLevel(s, Ops.PlaceItem), null, 0, false);
                case "hire": return Requested(c, () => Ops.Hire(c), "staff", 1, false);
                case "sell-item": return Requested(c, () => NeedLevel(s, Ops.SellItem), null, 0, false);
                case "fire-staff": return Requested(c, () => NeedLevel(s, Ops.FireStaff), null, 0, false);
                case "set-price": return Requested(c, () => NeedLevel(s, EconomyOps.SetPrice), null, 0, false);
                case "set-salary": return Requested(c, () => NeedLevel(s, EconomyOps.SetSalary), null, 0, false);
                case "delete-room": return Requested(c, () => NeedLevel(s, EconomyOps.DeleteRoom), "rooms", -1, false);
                case "buy-plot": return Requested(c, () => NeedLevel(s, EconomyOps.BuyPlot), null, 0, false);
                case "sell-plot": return Requested(c, () => NeedLevel(s, EconomyOps.SellPlot), null, 0, false);
                case "patient-order": return Requested(c, () => NeedLevel(s, OrderOps.PatientOrder), null, 0, false);
                case "speed": return Requested(c, () => Speed(s), null, 0, true);
                case "pause": return Requested(c, () => Pause(s), null, 0, true);
                case "quicksave": return QuickSave(s);
                case "quicksave-refused": return LifecycleOps.QuickSaveRefused(c);
                case "leave-session": return LifecycleOps.Leave(c);
                case "keep-solo": return LifecycleOps.KeepSolo(c);
                case "join-host": return LifecycleOps.JoinHost(c);
                case "kill-link": return LifecycleOps.KillLink(c);
                case "wait-clients": return LifecycleOps.WaitClients(c);
                case "wait-reload": return LifecycleOps.WaitReload(c);
                case "quickload": return LifecycleOps.QuickLoad(c);
                case "sandbox-apply": return LifecycleOps.SandboxApply(c);
                case "saves-mark": return LifecycleOps.SavesMark(c);
                case "expect-saves-unchanged": return LifecycleOps.SavesUnchanged(c);
                case "expect": return Expect(c);
                case "digest": TestBot.Out(Digest.Line()); return StepResult.Pass();
                case "dump-defs": Ops.DumpDefs(); return StepResult.Pass();
                case "quit": return Sync.QuitReady(c);
                case "include": case "section": return StepResult.Pass();   // handled by Scenario.Expand at load; never run
                // Steps that need the co-op session (owned by src/Core/Coop). Skipped until it exists.
                case "wait-session": return WaitSession(c);
                case "expect-peer": return ExpectPeer(c);
                case "expect-same-digest": return ExpectSameDigest(c);
                case "barrier": return Sync.Barrier(c);
                case "report-desync": return UxOps.ReportDesync(c);
                case "expect-report": return UxOps.ExpectReport(c);
                case "ui-ping": return UxOps.UiPing(c);
                case "expect-ui": return UxOps.ExpectUi(c);
                case "hold-ready": return UxOps.HoldReady(c);
                case "join-pause-toggle": return UxOps.JoinPauseToggle(c);
                case "manual-resync": return UxOps.ManualResync(c);
                case "expect-no-resync": return Sync.NoResync(c);
                case "wait-resync": return Sync.WaitResync(c);
                case "mark-resyncs": return Sync.MarkResyncs(c);
                case "drift-objective": return NeedLevel(s, EventOps.DriftObjective);
                case "room-setting": return Requested(c, () => ActionOps.RoomSetting(s), null, 0, false);
                case "edit-room": return ActionOps.EditRoom(c);
                case "edit-room-accept": return JoinEdgeOps.EditAccept(c);
                case "edit-room-delete": return JoinEdgeOps.EditDelete(c);
                case "pick-up-staff": return JoinEdgeOps.PickUpStaff(c);
                case "drop-staff": return JoinEdgeOps.DropStaff(c);
                case "hire-hold": return JoinEdgeOps.HireHold(c);
                case "fill-applicants": return JoinEdgeOps.FillApplicants(c);
                case "hire-place": return JoinEdgeOps.HirePlace(c);
                case "pick-up-item": return JoinEdgeOps.PickUpItem(c);
                case "messages-mark": return ExtraOps.MessagesMark(c);
                case "expect-message": return ExtraOps.ExpectMessage(c);
                case "set-perms": return ExtraOps.SetPerms(c);
                case "chat": return ExtraOps.Chat(c);
                case "set-password": return ExtraOps.SetPassword(c);
                case "slow-key-seconds": return ExtraOps.SlowKeySeconds(c);
                case "start-challenge": return ExtraOps.StartChallenge(c);
                case "end-challenge": return ExtraOps.EndChallenge(c);
                case "reopen-rooms": return ActionOps.ReopenRooms(s);
                case "send-home": return Requested(c, () => NeedLevel(s, ExtraOps.SendHome), null, 0, false);
                case "vaccinate": return Requested(c, () => NeedLevel(s, ExtraOps.Vaccinate), null, 0, false);
                case "random-actions": return RandomOps.Run(c);
                case "spawn-pest": return NeedLevel(s, EventOps.SpawnPest);
                case "seed-letter": return NeedLevel(s, OrderOps.SeedLetter);
                case "queue-at": return NeedLevel(s, OrderOps.QueueAt);
                case "seed-objective": return NeedLevel(s, OrderOps.SeedObjective);
                case "ready-promotion": return EventOps.ReadyPromotion(c);
                case "plot-challenge": return Requested(c, () => NeedLevel(s, EventOps.PlotChallenge), null, 0, false);
                case "close-level-message": return Requested(c, () => NeedLevel(s, EventOps.CloseLevelMessage), null, 0, false);
                case "shoot-pest": return Requested(c, () => NeedLevel(s, EventOps.ShootPest), null, 0, false);
                case "challenge-answer": return Requested(c, () => NeedLevel(s, EventOps.ChallengeAnswer), null, 0, false);
                case "resign": return NeedLevel(s, EventOps.Resign);
                case "award-kudosh": return NeedLevel(s, EventOps.AwardKudosh);
                case "kudosh-unlock": return Requested(c, () => NeedLevel(s, EventOps.KudoshUnlock), null, 0, false);
                case "room-who": return Requested(c, () => NeedLevel(s, ExtraOps.RoomWho), null, 0, false);
                // on a client the place is a MoveItem request: wait for the host's verdict, so a refused move no longer reads "moved"
                case "move-item":
                    if (c.Line.Opt("expect").ToLowerInvariant() == "refused") return JoinEdgeOps.MoveItem(c);
                    if (JoinEdgeOps.IsSameSpot(c)) return JoinEdgeOps.SameSpotCheck(c, () => Requested(c, () => JoinEdgeOps.MoveItem(c), null, 0, false));
                    return Requested(c, () => JoinEdgeOps.MoveItem(c), null, 0, false);
                case "room-open": return Requested(c, () => ActionOps.RoomOpen(s), null, 0, false);
                case "item-maint": return Requested(c, () => ActionOps.ItemMaint(s), null, 0, false);
                case "staff-jobs": return Requested(c, () => ActionOps.StaffJobs(s), null, 0, false);
                case "work-life": return Requested(c, () => ActionOps.WorkLife(s), null, 0, false);
                case "reject-applicant": return Requested(c, () => ActionOps.RejectApplicant(c), null, 0, false);
                case "staff-break": return Requested(c, () => ActionOps.StaffBreak(s), null, 0, false);
                case "staff-outfit": return Requested(c, () => ActionOps.StaffOutfit(s), null, 0, false);
                case "rename": return Requested(c, () => ActionOps.Rename(s), null, 0, false);
                case "promote": return Requested(c, () => ActionOps.Promote(s), null, 0, false);
                case "train-staff": return Requested(c, () => ActionOps.TrainStaff(s), null, 0, false);
                case "assign-staff": return Requested(c, () => ActionOps.AssignStaff(s), null, 0, false);
                case "research": return Requested(c, () => ActionOps.Research(c), null, 0, false);
                case "marketing": return Requested(c, () => ActionOps.Marketing(s), null, 0, false);
                case "loan": return Requested(c, () => ActionOps.Loan(s), null, 0, false);
                case "policy": return Requested(c, () => ActionOps.Policy(s), null, 0, false);
                case "policy-ui": return Requested(c, () => ActionOps.PolicyUi(s), null, 0, false);   // S43-2: through the policy menu
                case "cosmetic": return Requested(c, () => ActionOps.Cosmetic(s), null, 0, false);
                case "accept-objective": return Requested(c, () => ActionOps.AcceptObjective(s), null, 0, false);
                case "open-hospital": return NeedLevel(s, Ops.OpenHospital);
                // gap steps (docs/GAPS-REVIEW.md Sweep 16): GapOps.cs
                case "unattended": return GapOps.Unattended(c);
                case "set-date": return GapOps.SetDate(c);
                case "close-yearly-review": return GapOps.CloseYearlyReview(c);
                case "answer-message": return GapOps.AnswerMessage(c);
                case "break-item": return NeedLevel(s, GapOps.BreakItem);
                case "kill-patient": return NeedLevel(s, GapOps.KillPatient);
                case "finish-training": return NeedLevel(s, GapOps.FinishTraining);
                case "finish-research": return NeedLevel(s, GapOps.FinishResearch);
                case "award-star": return NeedLevel(s, GapOps.AwardStar);
                case "auto-promote": return NeedLevel(s, GapOps.AutoPromote);
                case "racoon-raid": return NeedLevel(s, GapOps.RacoonRaid);
                case "train-drop": return NeedLevel(s, GapOps.TrainDrop);
                case "research-reward": return NeedLevel(s, GapOps.ResearchReward);
                case "tunnel-switch": return NeedLevel(s, GapOps.TunnelSwitch);
                case "alien-flash": return NeedLevel(s, GapOps.AlienFlash);
                case "elec": return Requested(c, () => NeedLevel(s, GapOps.Elec), null, 0, false);
                default: return StepResult.Fail("unknown step '" + s.Verb + "'");
            }
        }

        /// <summary>Host and solo: just the operation. Client: run it once (it raises the request through the bridge's gate), then wait
        /// for the host's verdict; with <c>expect=refused</c> a refusal is the pass. <paramref name="effectKey"/>/<paramref name="delta"/>:
        /// also wait for that digest key to rise by delta here (the host's replay). allowNone: no request is fine (already in that state).</summary>
        static StepResult Requested(StepCtx c, Func<StepResult> op, string effectKey, int delta, bool allowNone)
        {
            if (!TwoPointCoop.Mod.Bridge.GameBridge.ClientLive) return op();
            if (!c.Get<bool>("sent"))
            {
                int mark = Requests.Mark; double before = 0;
                if (effectKey != null) Digest.TryGet(effectKey, out before);
                StepResult r = op();
                if (r.Outcome != Outcome.Pass) return r;
                c.State["sent"] = true; c.State["mark"] = mark; c.State["target"] = before + delta; c.State["msg"] = r.Message;
            }
            return Requests.Await(c, c.Get<int>("mark"), c.Line.Verb + " (" + c.Get<string>("msg", "") + ")", allowNone, effectKey, c.Get<double>("target"));
        }

        delegate StepResult LevelStep(StepLine s);
        static StepResult NeedLevel(StepLine s, LevelStep f)
        {
            return Ops.InLevel() ? f(s) : StepResult.Fail("not in a level (use new-sandbox / load-level and wait-until in-level first)");
        }

        static double ParseNum(string t, double dflt)
        {
            double d; return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : dflt;
        }

        /// <summary>Measures real in-game time: whole days (TotalGameDaysPassed) plus the clock inside the day (Hour/Minutes), so a step
        /// started mid-day still waits N full days (GameAlgorithmsConfig.SecondsPerDay = 4 game seconds, so a day is short at low speeds too).</summary>
        static StepResult WaitDays(StepCtx c)
        {
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            double now = Digest.GameHours(Game.Level);
            if (c.First) c.State["start"] = now;
            double start = c.Get<double>("start");
            double want = ParseNum(c.Line.Arg(0), 1);
            if (now - start >= want * 24.0) return StepResult.Pass("game hours " + start.ToString("0.#", CultureInfo.InvariantCulture) + " -> " + now.ToString("0.#", CultureInfo.InvariantCulture) + " (day " + Game.Level.TimelineManager.TotalGameDaysPassed + ", " + c.Elapsed.ToString("0.0", CultureInfo.InvariantCulture) + " real s)");
            // No clock progress for a while: say why (the log used to show only the timeout), and clear a user pause, which nothing
            // else in an unattended run would ever lift (a pause toggled by a client's request or a stray hotkey stalled wait-days 2 for 600 s).
            if (now > c.Get<double>("lastNow", double.MinValue) + 1e-6) { c.State["lastNow"] = now; c.State["lastT"] = c.Elapsed; }
            // Dialogues and menus that hold the clock are handled after ~2.5 s (they never clear by themselves in an unattended run, and
            // waiting 20 s turned 15 s blocks into 35 s); a user pause is lifted only after 20 s (it may be a deliberate, mirrored pause).
            else if (c.Elapsed - c.Get<float>("lastT") > 2.5f)
            {
                bool longStuck = c.Elapsed - c.Get<float>("lastT") > 20f;
                GameTime gt = Game.GameTime;
                string menus = PauseTimeMenus();
                string why = "clock stuck for " + (c.Elapsed - c.Get<float>("lastT")).ToString("0", CultureInfo.InvariantCulture) + " s: pausedByUser=" + gt.IsPausedByUser + " superPaused=" + gt.IsSuperPaused + " pausedByMenu=" + gt.IsPausedByMenu + " timeScaleIndex=" + gt.TimeScaleIndex
                    + " pauseTimeMenuOpen=" + Game.Level.HUD.IsPauseTimeMenuOpen + (menus.Length > 0 ? " menus=" + menus : "");
                c.Note = why;
                if (!c.Get<bool>("logged")) { c.State["logged"] = true; TestBot.Out("wait-days: " + why); }
                // a training menu left open by a bot hire pauses by menu, and nothing closes it in an unattended run
                if (gt.IsPausedByMenu && Ops.CloseTrainingMenus() > 0) { c.State["lastT"] = c.Elapsed; c.State["logged"] = false; TestBot.Out("wait-days: closed an open training menu"); }
                if (longStuck && gt.IsPausedByUser && c.Line.Opt("keep-paused") != "1") { gt.IsPausedByUser = false; c.State["lastT"] = c.Elapsed; c.State["logged"] = false; TestBot.Out("wait-days: lifted the user pause"); }
                // an open message dialogue (challenge offers such as Challenge_Epidemic) superPauses the game, and its timeout counts game
                // time, so it never times out: answer it with its default choice as a time-out would. Host or solo only: a client's
                // answer comes from the host (ChallengeGate), and the host's answer closes the client's dialogue.
                if (gt.IsSuperPaused && !Bridge.GameBridge.IsClient && c.Line.Opt("keep-paused") != "1")
                {
                    string answered = AnswerOpenMessage();
                    if (answered != null) { c.State["lastT"] = c.Elapsed; c.State["logged"] = false; TestBot.Out("wait-days: answered the open message " + answered + " with its default choice"); }
                }
                // a menu that pauses time (star award, inbox, research, cutscene...) waits for a click nobody makes in an unattended run
                // (when none is found by type, retry only every 20 s so the log is not flooded)
                if (Game.Level.HUD.IsPauseTimeMenuOpen && c.Line.Opt("keep-paused") != "1" && c.Elapsed - c.Get<float>("menuTry", -100f) > 20f)
                {
                    string closed = ClosePauseTimeMenus();
                    if (closed.Length > 0) { c.State["lastT"] = c.Elapsed; c.State["logged"] = false; }
                    else c.State["menuTry"] = c.Elapsed;
                    TestBot.Out("wait-days: closed the time-pausing menu(s) " + (closed.Length > 0 ? closed : "(none found by type)"));
                }
            }
            return StepResult.Pending;
        }

        /// <summary>Answers the message dialogue that holds the game superPaused with its definition's default choice (what a time-out
        /// does); returns its type and default, or null when none is open.</summary>
        internal static string AnswerOpenMessage(int choiceOverride = -1)
        {
            try
            {
                var n = Game.Level.Notifications;
                NotificationMessage m = n == null ? null : Bridge.Refl.Get(Bridge.Refl.Get(n, "_messagePresenter"), "_currentOpenMessage") as NotificationMessage;
                if (m == null) return null;
                int choice = choiceOverride >= 0 ? choiceOverride : m.Definition.DefaultChoice;
                n.Remove(m);
                if (m.Delegate != null) m.Delegate(choice);
                string text = ""; try { text = " '" + m.GetTitleText() + "': '" + m.GetMessageText() + "'"; } catch (System.Exception) { }
                return m.GetType().Name + text + " (choice " + choice + ")";
            }
            catch (System.Exception ex) { return "? " + ex.GetType().Name + ": " + ex.Message; }
        }

        /// <summary>The title of the message dialogue that holds the game superPaused, or "" when none is open.</summary>
        internal static string OpenMessageTitle() { return Bridge.GameBridge.OpenMessageTitle(); }

        /// <summary>Open menus that pause the game clock (IPauseTimeMenu), by type name, comma separated.</summary>
        static string PauseTimeMenus()
        {
            var names = new System.Collections.Generic.List<string>();
            try
            {
                foreach (MenuBase m in Game.Level.HUD.FindAllMenus<MenuBase>(false) ?? new MenuBase[0])
                    if (m is IPauseTimeMenu && !m.IsClosed() && !m.IsClosing()) names.Add(m.GetType().Name);
            }
            catch (System.Exception ex) { names.Add("? " + ex.GetType().Name); }
            return string.Join(",", names.ToArray());
        }

        internal static string ClosePauseTimeMenus()
        {
            var names = new System.Collections.Generic.List<string>();
            try
            {
                foreach (MenuBase m in Game.Level.HUD.FindAllMenus<MenuBase>(false) ?? new MenuBase[0])
                    if (m is IPauseTimeMenu && !m.IsClosed() && !m.IsClosing()) { names.Add(m.GetType().Name); m.CloseMenuImmediately(); }
            }
            catch (System.Exception ex) { names.Add("? " + ex.GetType().Name + ": " + ex.Message); }
            return string.Join(",", names.ToArray());
        }

        static StepResult WaitUntil(StepCtx c)
        {
            string cond = c.Line.Arg(0).ToLowerInvariant();
            switch (cond)
            {
                case "in-level": return Ops.InLevel() ? StepResult.Pass() : StepResult.Pending;
                case "main-menu": return Ops.AtMainMenu() ? StepResult.Pass() : StepResult.Pending;
                case "sandbox-ready": return Ops.SandboxMapReady() ? StepResult.Pass() : StepResult.Pending;
                case "session": return WaitSession(c);
            }
            // "<digest key> <op> <value>"
            double have;
            if (!Digest.TryGet(cond, out have))
            {
                if (!Ops.InLevel()) return StepResult.Pending;
                return StepResult.Fail("unknown condition '" + cond + "'");
            }
            double want = ParseNum(c.Line.Arg(2), 0);
            if (Digest.Compare(have, c.Line.Arg(1, ">="), want)) return StepResult.Pass(cond + "=" + have);
            // skip-after=N: a precondition a later step checks itself (and skips without) -- give up with SKIP, not FAIL, after N s
            double skipAfter = c.Line.OptNum("skip-after", -1);
            if (skipAfter >= 0 && c.Elapsed >= skipAfter) return StepResult.Skip(cond + "=" + have + " after " + skipAfter.ToString("0", CultureInfo.InvariantCulture) + " s");
            return StepResult.Pending;
        }

        static int? _moneyPin;   // set-money <v> hold: the balance is kept at v or below until the next set-money

        internal static void ReleaseMoney() { _moneyPin = null; }

        /// <summary>Each frame (host): ordinary income (treatments, room payments) arriving while a refusal is tested would
        /// otherwise raise the balance past the price before the client's request comes in.</summary>
        internal static void HoldMoney()
        {
            if (_moneyPin == null || !Ops.InLevel()) return;
            if (Game.Level.FinanceManager.Balance > _moneyPin.Value) Game.Level.FinanceManager.Balance = _moneyPin.Value;
        }

        static StepResult SetMoney(StepLine s)
        {
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            if (SandboxSaveManager.CurrentSettings == null) return StepResult.Skip("set-money is sandbox only (no sandbox settings are active)");
            int v;
            if (!int.TryParse(s.Arg(0), out v)) return StepResult.Fail("usage: set-money <int> [hold]");
            _moneyPin = s.Arg(1, "") == "hold" ? v : (int?)null;
            int before = Game.Level.FinanceManager.Balance;
            Game.Level.FinanceManager.Balance = v;     // [IL] public setter, fires OnBalanceUpdated
            return StepResult.Pass(before + " -> " + Game.Level.FinanceManager.Balance + (_moneyPin == null ? "" : " (held until the next set-money)"));
        }

        static StepResult Speed(StepLine s)
        {
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            int idx;
            if (!int.TryParse(s.Arg(0), out idx)) return StepResult.Fail("usage: speed <index>");
            GameTime gt = Game.GameTime;
            gt.IsPausedByUser = false;
            gt.TimeScaleIndex = idx;
            return StepResult.Pass("TimeScaleIndex=" + gt.TimeScaleIndex + " (requested " + idx + ", clamped by the game) timeScale=" + Time.timeScale);
        }

        static StepResult Pause(StepLine s)
        {
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            string v = s.Arg(0).ToLowerInvariant();
            if (v == "twice")
            {
                // S63-2: two presses of the pause button before the host answers the first (client: the second asks for the opposite)
                Game.GameTime.TogglePause(); Game.GameTime.TogglePause();
                return StepResult.Pass("TogglePause x2, IsPausedByUser=" + Game.GameTime.IsPausedByUser);
            }
            if (v != "on" && v != "off") return StepResult.Fail("usage: pause on|off|twice");
            Game.GameTime.IsPausedByUser = v == "on";
            return StepResult.Pass("IsPausedByUser=" + Game.GameTime.IsPausedByUser);
        }

        static StepResult QuickSave(StepLine s)
        {
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            if (Game.App.GameMode != null && !Game.App.GameMode.AllowGameToBeSaved()) return StepResult.Skip("game mode does not allow saving right now");
            Game.App.QuickSaveInstantly();       // [IL] synchronous, writes to the copy's own save folder
            return StepResult.Pass("QuickSaveInstantly returned");
        }

        static StepResult Expect(StepCtx c)
        {
            StepLine s = c.Line;
            if (Settings.Role != Role.Solo)
            {
                // a co-op copy that is joining or being resynced (loading the host's save) is not in a level for a moment: wait for it
                // once the session has ended (e.g. the host quit), a copy still in its level checks its own game: that is what
                // "the client keeps a playable game" means; without a level there is nothing to wait for
                string fatal = Net.CoopRunner.FatalError;
                if (fatal != null && !Ops.InLevel()) return StepResult.Fail("co-op session stopped: " + fatal);
                var cs = Net.CoopRunner.Session;
                bool ready = fatal != null || (Ops.InLevel() && cs != null && cs.State == TwoPointCoop.Core.Coop.ClientState.Active);
                if (!ready) { c.Note = "waiting for a level in step (" + (cs == null ? "no session" : cs.State.ToString()) + "); " + Net.CoopRunner.Phase; return StepResult.Pending; }
            }
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            string key = s.Arg(0); string op = s.Arg(1, "=");
            double want = ParseNum(s.Arg(2), double.NaN), have;
            if (double.IsNaN(want)) return StepResult.Fail("usage: expect <key> <op> <number>  (keys: " + string.Join(", ", Digest.Keys) + ")");
            if (!Digest.TryGet(key, out have)) return StepResult.Fail("unknown digest key '" + key + "'");
            bool ok;
            try { ok = Digest.Compare(have, op, want); } catch (ArgumentException ex) { return StepResult.Fail(ex.Message); }
            string m = key + "=" + have.ToString("0.##", CultureInfo.InvariantCulture) + " " + op + " " + want.ToString("0.##", CultureInfo.InvariantCulture);
            return ok ? StepResult.Pass(m) : StepResult.Fail(m);
        }

        // ---- co-op steps (src/Mod/Net/CoopRunner owns the session)

        /// <summary>Host: passes once at least one client is Active (loaded the save and in step). Client: passes once it is
        /// Active and in the host's level. Fails at once when the runner stopped for good (port in use, refused, gave up);
        /// a timeout names the phase that stalled (CoopRunner.Phase).</summary>
        static StepResult WaitSession(StepCtx c)
        {
            if (Settings.Role == Role.Solo) return StepResult.Skip("role=solo");
            string fatal = Net.CoopRunner.FatalError;
            if (fatal != null) return StepResult.Fail("co-op session stopped: " + fatal);
            c.Note = Net.CoopRunner.Phase;
            if (Settings.Role == Role.Client && TestBot.PrewarmSandbox && Bridge.GameBridge.Instance != null) Bridge.GameBridge.Instance.PrewarmSandbox();   // one-shot
            var s = Net.CoopRunner.Session;
            if (s == null) return StepResult.Pending;
            if (Settings.Role == Role.Host)
            {
                int want = (int)c.Line.OptNum("clients", 1);
                c.Note = s.ActivePlayers.Count + "/" + want + " client(s) active; " + Net.CoopRunner.Phase;
                return s.ActivePlayers.Count >= want ? StepResult.Pass(s.ActivePlayers.Count + " client(s) active: players " + string.Join(",", s.ActivePlayers.Select(i => i.ToString()).ToArray())) : StepResult.Pending;
            }
            return s.State == TwoPointCoop.Core.Coop.ClientState.Active && Ops.InLevel() ? StepResult.Pass("joined as player " + s.LocalIndex + ", in level " + Game.Level.UniqueID) : StepResult.Pending;
        }

        /// <summary>expect-peer N: at least N players in the game, host included (host: itself + Active clients; client: the
        /// host's player list).</summary>
        static StepResult ExpectPeer(StepCtx c)
        {
            var s = Net.CoopRunner.Session;
            if (s == null) return StepResult.Fail("no co-op session");
            int want = (int)ParseNum(c.Line.Arg(0), 2);
            int have = Settings.Role == Role.Host ? s.ActivePlayers.Count + 1 : s.Players.Count;
            c.Note = have + " player(s); " + Net.CoopRunner.Phase;
            return have >= want ? StepResult.Pass(have + " players") : StepResult.Pending;
        }

        static StepResult ExpectSameDigest(StepCtx c) { return Sync.SameDigest(c); }
    }
}
