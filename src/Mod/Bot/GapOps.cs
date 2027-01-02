using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TH20;
using TwoPointCoop.Mod.Bridge;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Steps for the paths no PC run had exercised (docs/GAPS-REVIEW.md, Sweep 16, T1-T9): the yearly review and its awards,
    /// bankruptcy, tutorials, machine explosions and fires, course completion, research completion, career stars, patient deaths and
    /// auto-promotion. Host-side steps run the game's own method, so the mod's chokepoint hooks send the decision exactly as a natural
    /// outcome would; a client's copy of the step skips. [IL]: built from the 1.30.0 decompile, not yet run in the game.</summary>
    internal static class GapOps
    {
        static Level Lv { get { return Game.Level; } }
        static bool Host { get { return !GameBridge.ClientLive; } }
        static bool On(string opt, bool cur)
        {
            string v = opt.ToLowerInvariant();
            if (v.Length == 0) return cur;
            return v == "on" || v == "1" || v == "true";
        }

        /// <summary>unattended [review=on|off] [bankrupt=on|off] [tutorials=on|off] (every copy): undo parts of
        /// Ops.PrepareForUnattended, which turns the yearly review, bankruptcy and tutorials off for every run (T1, T2, T7).</summary>
        public static StepResult Unattended(StepCtx c)
        {
            StepLine s = c.Line;
            DebugVars.AllowYearlyReview.Value = On(s.Opt("review"), DebugVars.AllowYearlyReview.Value);
            DebugVars.DisableBankruptcyFailure.Value = !On(s.Opt("bankrupt"), !DebugVars.DisableBankruptcyFailure.Value);
            DebugVars.DisableTutorialMessages.Value = !On(s.Opt("tutorials"), !DebugVars.DisableTutorialMessages.Value);
            return StepResult.Pass("yearly review " + (DebugVars.AllowYearlyReview.Value ? "on" : "off") + ", bankruptcy " +
                (DebugVars.DisableBankruptcyFailure.Value ? "off" : "on") + ", tutorials " + (DebugVars.DisableTutorialMessages.Value ? "off" : "on"));
        }

        /// <summary>set-date month=&lt;0-11&gt; day=&lt;0-based, or negative from the month's end&gt; (every copy, while paused at a barrier): moves the calendar inside the
        /// year (TimelineManager._month/_day, as the console's SetMonthOfYear/SetDayOfMonth do) so the year end comes within a few game days.
        /// Day and month totals stay as they are, so the clock sync (which compares total days) sees no jump; every copy must run it.</summary>
        public static StepResult SetDate(StepCtx c)
        {
            Level l = Lv; if (l == null || l.TimelineManager == null) return StepResult.Fail("not in a level");
            var tm = l.TimelineManager;
            int month = (int)c.Line.OptNum("month", tm.Month), day = (int)c.Line.OptNum("day", tm.Day);
            if (month < 0 || month > 11) return StepResult.Fail("month must be 0-11");
            int dim = GameDate.GetDaysInMonth(month);
            if (day < 0) day += dim;   // day=-3: three days before the month ends
            if (day < 0 || day >= dim) return StepResult.Fail("day must be 0-" + (dim - 1) + " for month " + month);
            string before = tm.Day + "/" + tm.Month + "/" + tm.Year;
            Refl.Set(tm, "_month", month); Refl.Set(tm, "_day", day);
            return StepResult.Pass("calendar " + before + " -> " + tm.Day + "/" + tm.Month + "/" + tm.Year + " (day/month/year, 0-based; " +
                tm.TotalGameDaysPassed + " days, " + tm.TotalGameYearsPassed + " years passed)" + (l.GameTime.IsPausedByUser ? "" : "; not paused: run it at a paused barrier"));
        }

        /// <summary>close-yearly-review [years=1] (every copy, needs unattended review=on): waits until this copy's yearly review popup
        /// is up, then presses its close button (ViewYearlyReviewMenu.OnCloseMenuClicked: HospitalAwardsManager.ProcessEndOfYearAwardsSilently,
        /// which calls DidWinAward and pays the awards). On a client the mod holds the popup until the host's award results arrive (AwardsHold),
        /// so the wait covers the hold. Passes once TotalGameYearsPassed reached years= and the popup was closed; a popup that already moved
        /// on to the overview's awards ceremony (its countdown ran out) is closed and logged.</summary>
        public static StepResult CloseYearlyReview(StepCtx c)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            if (!DebugVars.AllowYearlyReview.Value) return StepResult.Fail("the yearly review is off: run 'unattended review=on' first");
            int years = (int)c.Line.OptNum("years", 1), now = l.TimelineManager.TotalGameYearsPassed;
            var menu = l.HUD.FindMenu<ViewYearlyReviewMenu>();
            if (menu != null && !menu.IsClosed() && !menu.IsClosing())
            {
                Refl.Call(menu, "OnCloseMenuClicked");
                return StepResult.Pass("closed the yearly review of year " + now + " (awards processed silently)" + AwardsNote());
            }
            if (now >= years)
            {
                var overview = l.HUD.FindMenu<TH20.UI.OverviewMenu>();
                if (overview != null && !overview.IsClosed() && !overview.IsClosing())
                {
                    string closed = Steps.ClosePauseTimeMenus();
                    if (!overview.IsClosed()) overview.CloseMenuImmediately();
                    return StepResult.Pass("the review had moved on to the overview (awards ceremony); closed " + (closed.Length > 0 ? closed : "OverviewMenu") + AwardsNote());
                }
            }
            c.Note = "waiting for the yearly review popup (years passed " + now + ", want " + years + ")" + AwardsNote();
            return StepResult.Pending;
        }

        static string AwardsNote()
        {
            var b = GameBridge.Instance;
            if (b == null || b.Role != TwoPointCoop.Core.Coop.Role.Client) return "";
            return "; host award results for year " + b.HostAwardsYear;
        }

        /// <summary>answer-message [choice] [like=text] (host or solo): waits for the message dialogue that holds the game superPaused
        /// (a letter such as the foreclosure notice) and answers it with choice (default: its definition's default choice).</summary>
        public static StepResult AnswerMessage(StepCtx c)
        {
            if (Lv == null) return StepResult.Fail("not in a level");
            if (!Host) return StepResult.Skip("host-side step (a client's dialogue follows the host's answer)");
            string title = Steps.OpenMessageTitle(), like = c.Line.Opt("like");
            if (title.Length == 0 || (like.Length > 0 && title.IndexOf(like, StringComparison.OrdinalIgnoreCase) < 0))
            {
                c.Note = "waiting for a message dialogue" + (like.Length > 0 ? " like '" + like + "'" : "") + (title.Length > 0 ? " (open: '" + title + "')" : "");
                return StepResult.Pending;
            }
            int choice; if (!int.TryParse(c.Line.Arg(0), out choice)) choice = -1;
            string answered = Steps.AnswerOpenMessage(choice);
            // null: no dialogue object behind the title; "? X": answering threw. Neither answered anything (Sweep 21 S21-T2)
            if (answered == null) return StepResult.Fail("message '" + title + "' is shown but no open message was found to answer");
            if (answered.StartsWith("? ", StringComparison.Ordinal)) return StepResult.Fail("answering '" + title + "' threw: " + answered.Substring(2));
            return StepResult.Pass("answered " + answered);
        }

        /// <summary>break-item [ItemDefName|any] [level=100] (host): wears a machine down (RoomItem.MaintenanceLevel.SetValue with
        /// callbacks). Past ItemSetOnFireThreshold it catches fire ("ifire"); at 100 it explodes ("iexpl") and becomes a wreck ("iwreck"),
        /// all through RoomItemFlammableComponent's own callbacks, which the mod's hooks report (T3).</summary>
        public static StepResult BreakItem(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            if (!Host) return StepResult.Skip("host-side step (breakdowns are the host's decision)");
            string want = s.Arg(0, "any");
            float level = (float)s.OptNum("level", 100);
            RoomItem pick = null;
            foreach (Room r in GameBridge.SyncedRooms(l.WorldState, l))
            {
                foreach (RoomItem it in r.FloorPlan == null ? new List<RoomItem>() : r.FloorPlan.Items.ToList())
                {
                    if (it == null || it.MaintenanceLevel == null || it.GetComponent<RoomItemFlammableComponent>() == null) continue;
                    if (want != "any" && Defs.Name(it.Definition).IndexOf(want, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    pick = it; break;
                }
                if (pick != null) break;
            }
            if (pick == null) return Steps.Waiting(s, "no flammable machine" + (want != "any" ? " like '" + want + "'" : "") + " in a built room");
            float before = pick.MaintenanceLevel.Value();
            int id = GameBridge.Instance == null ? 0 : GameBridge.Instance.Nid(pick);
            pick.MaintenanceLevel.SetValue(level, true);
            var fl = pick.GetComponent<RoomItemFlammableComponent>();
            return StepResult.Pass(Defs.Name(pick.Definition) + " net=" + id + " wear " + before.ToString("0", CultureInfo.InvariantCulture) + " -> " +
                level.ToString("0", CultureInfo.InvariantCulture) + (fl != null && fl.IsOnFire ? ", on fire" : ""));
        }

        /// <summary>kill-patient (host): Patient.Death on the first live patient (the game's own death; the mod's "pdeath" decision tells
        /// the clients, T8).</summary>
        public static StepResult KillPatient(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            if (!Host) return StepResult.Skip("host-side step (deaths are the host's decision)");
            Patient p = l.CharacterManager.Patients.FirstOrDefault(x => x != null && x.CurrentMode != Patient.Mode.Dead && x.CurrentMode != Patient.Mode.RageQuit);
            if (p == null) return Steps.Waiting(s, "no live patient");
            int id = GameBridge.Instance == null ? 0 : GameBridge.Instance.Nid(p);
            Refl.Call(p, "Death");
            return StepResult.Pass("patient net=" + id + " " + p.Name + ": mode now " + p.CurrentMode);
        }

        /// <summary>finish-training (host): the first pupil of a running course gains the course's qualification at once
        /// (Staff.IncreaseLearning with the full points, what the training room does each frame); the mod's "squal" completes it on the
        /// clients, who hold their copy just under the total until then (T4).</summary>
        public static StepResult FinishTraining(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            if (!Host) return StepResult.Skip("host-side step (course completion is the host's decision)");
            foreach (Room r in GameBridge.SyncedRooms(l.WorldState, l))
            {
                var logic = r.GetComponent<RoomLogicTrainingRoom>();
                if (logic == null || logic.Qualification == null || logic.Pupils == null) continue;
                foreach (Staff p in logic.Pupils.ToList())
                {
                    QualificationSlot slot = GameBridge.QualSlot(p, logic.Qualification);
                    if (slot == null || slot.IsComplete()) continue;
                    bool done = p.IncreaseLearning(logic.Qualification, logic.Qualification.TrainingPoints);
                    return StepResult.Pass("pupil net=" + (GameBridge.Instance == null ? 0 : GameBridge.Instance.Nid(p)) + " " + Defs.Name(logic.Qualification) + ": complete " + done);
                }
            }
            return Steps.Waiting(s, "no pupil in a running course (train-staff first; the pupil may still be walking to the desk)");
        }

        /// <summary>finish-research (host): ResearchManager.CompleteResearchProject on the first assigned, unfinished project (what the
        /// research room calls when the points are in); the mod's "research" decision completes it on the clients (T5).</summary>
        public static StepResult FinishResearch(StepLine s)
        {
            Level l = Lv; if (l == null || l.ResearchManager == null) return StepResult.Fail("not in a level with research");
            if (!Host) return StepResult.Skip("host-side step (research completion is the host's decision)");
            // Prefer a one-off project: its completion shows in slow.research; a repeatable one (the sandbox money grants) does not.
            ResearchProject pick = l.ResearchManager.GetAllProjectsForLevel(l).Where(p => p != null && !p.IsComplete() && p.Assigned != null && p.Assigned.Count > 0)
                .OrderBy(p => p.Definition.Repeatable ? 1 : 0).FirstOrDefault();
            if (pick == null) return Steps.Waiting(s, "no assigned research project (research select first)");
            string name = Defs.Name(pick.Definition);
            // What ResearchProject.AddPoints does when the last points arrive: fill the points, complete, and reset a repeatable
            // project to 0 (so IsComplete reads false again for those, e.g. Research_General_Money_Sandbox).
            bool repeatable = pick.Definition.Repeatable;
            pick.SetComplete();
            l.ResearchManager.CompleteResearchProject(pick);
            if (repeatable) pick.ResearchedPoints = 0f;
            return StepResult.Pass("completed research " + name + (repeatable ? " (repeatable: points reset, as the game does)" : " (complete " + pick.IsComplete() + ")"));
        }

        /// <summary>award-star [index=0] (host, career levels): Metagame.AwardStar as the level script's goals do; the mod's "star" decision
        /// awards it on the clients (T6). Skips in a sandbox, which has no hospital record.</summary>
        public static StepResult AwardStar(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            if (!Host) return StepResult.Skip("host-side step (stars are the host's decision)");
            if (l.App.GameMode is GameModeSandbox || l.Metagame == null) return StepResult.Skip("not a career level (no star record)");
            int idx = (int)s.OptNum("index", 0);
            var rec = l.Metagame.GetHospitalRecord(l.Config, true);
            if (rec == null) return StepResult.Skip("this metagame has no record of the level");
            if (rec.HasStarBeenAwarded(idx)) return StepResult.Pass("star " + idx + " was already awarded");
            l.Metagame.AwardStar((MetagameHospitalRecord.StarIndex)idx, l.Config, false);
            return StepResult.Pass("awarded star " + idx + " for " + l.Config.UniqueId);
        }

        /// <summary>auto-promote [StaffType] (host): a fully trained staff member reaches the rank's maximum XP and Staff.AutoPromote runs
        /// (what ReadyForPromotion does under the StaffPromotion policy); the mod's "autopromote" decision promotes it on the clients (T9).</summary>
        public static StepResult AutoPromote(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            if (!Host) return StepResult.Skip("host-side step (auto-promotion is the host's decision)");
            string type = s.Arg(0, "any");
            Staff st = l.CharacterManager.StaffMembers.FirstOrDefault(x => x != null && x.IsFullyTrained && x.Rank < 4 && x.RankDefinition != null &&
                (type == "any" || x.Definition._type.ToString().Equals(type, StringComparison.OrdinalIgnoreCase)));
            if (st == null) return StepResult.Skip("no fully trained staff member below the top rank" + (type != "any" ? " of type " + type : "") + " (every qualification slot full and complete)");
            int before = st.Rank;
            if (!st.HasMaxXP && st.XP != null) st.XP.SetValue(st.RankDefinition.MaximumXP, true);
            if (st.Rank == before) st.AutoPromote();
            return StepResult.Pass(st.Definition._type + " net=" + (GameBridge.Instance == null ? 0 : GameBridge.Instance.Nid(st)) + " rank " + before + " -> " + st.Rank);
        }
        /// <summary>The first bin definition a raccoon attack raids (ChallengeRacoonAttackConfig.BinItems), for place-item racoon-bin.</summary>
        internal static RoomItemDefinition RacoonBinDef()
        {
            foreach (object o in Defs.All(typeof(ChallengeRacoonAttackConfig)))
            {
                var cfg = o as ChallengeRacoonAttackConfig;
                if (cfg == null || cfg.BinItems == null) continue;
                foreach (var si in cfg.BinItems)
                {
                    RoomItemDefinition d = null;
                    try { d = si == null ? null : si.Instance; } catch (Exception) { }
                    if (d != null && !Defs.DlcMissing(d)) return d;
                }
            }
            // PC run 260: no config resolved a bin here ("unknown item 'racoon-bin'"), so the attack never had anything to raid. Fall back to
            // the plain bin, the base game's commonest bin and the one a raccoon attack raids in a sandbox.
            RoomItemDefinition plain = Defs.All(typeof(RoomItemDefinition)).OfType<RoomItemDefinition>()
                .FirstOrDefault(d => d != null && !Defs.DlcMissing(d) && string.Equals(Defs.Name(d), "Bin", StringComparison.OrdinalIgnoreCase));
            if (plain == null)
                plain = Defs.All(typeof(RoomItemDefinition)).OfType<RoomItemDefinition>()
                    .Where(d => d != null && !Defs.DlcMissing(d) && Defs.Name(d).EndsWith("Bin", StringComparison.OrdinalIgnoreCase) && Defs.Name(d).IndexOf("Food", StringComparison.OrdinalIgnoreCase) < 0)
                    .OrderBy(d => Defs.Name(d).Length).FirstOrDefault();
            if (plain != null) TestBot.Out("racoon-bin: no raccoon-attack config named its bins here; using " + Defs.Name(plain));
            return plain;
        }

        /// <summary>racoon-raid (host, after start-challenge type=RacoonAttack): makes the running raccoon attack raid its next bin now
        /// (ChallengeRacoonAttack._timeUntilNextAttack = 0, so its own UpdateChallenge calls AttackNextBin, which the mod reports as
        /// "racoon"; T10). The challenge picks bins only when it is created, so place bins first (place-item racoon-bin); with none it
        /// finishes at once and this step fails with the bin names it wanted.</summary>
        public static StepResult RacoonRaid(StepLine s)
        {
            Level l = Lv; if (l == null || l.ChallengeManager == null) return StepResult.Fail("not in a level");
            if (!Host) return StepResult.Skip("host-side step (raids are the host's decision)");
            ChallengeRacoonAttack ch = ExtraOps.ActiveChallenges(l).OfType<ChallengeRacoonAttack>().FirstOrDefault();
            if (ch == null)
            {
                var bin = RacoonBinDef();
                return Steps.Waiting(s, "no running raccoon attack (start-challenge type=RacoonAttack; it ends at once without bins of type " + (bin == null ? "?" : Defs.Name(bin)) + ")");
            }
            var bins = Refl.Get(ch, "_binsToAttack") as System.Collections.IList;
            var racoons = Refl.Get(ch, "_racoons") as System.Collections.IList;
            int out0 = racoons == null ? 0 : racoons.Count;
            // PC run 297: the attack's own timer plus our first raid sent raccoons to every target bin before the second raid step,
            // so "no bins left" with raccoons out means the raids (the host's "racoon" decisions) already happened: that is what the step proves
            if ((bins == null || bins.Count == 0) && out0 > 0) return StepResult.Pass("every target bin already raided: " + out0 + " raccoon(s) out, none left to make due");
            if (bins == null || bins.Count == 0) return StepResult.Fail("the raccoon attack has no bins left to raid (0 raccoons out)");
            Refl.Set(ch, "_timeUntilNextAttack", 0f);
            return StepResult.Pass("raid due now: " + bins.Count + " bin(s) left, " + (racoons == null ? 0 : racoons.Count) + " raccoon(s) out");
        }

        static bool IsTraineeDesk(RoomItem it) { try { return it != null && it.HasInterationWithName("Trainee"); } catch (Exception) { return false; } }

        /// <summary>The trainee desk of a built training room, for place-item trainee-desk (a second desk lets train-drop take one away
        /// without leaving the room invalid, which would cancel the course instead).</summary>
        /// <summary>"generator" for place-item: the cheapest item this copy can place that generates electricity (ChallengeElectricity counts
        /// one unit per such item), so coop-dlc's electricity steps have spare units to assign (PC run 253: 0/0, every elec step skipped).</summary>
        internal static RoomItemDefinition GeneratorDef()
        {
            return TwoPointCoop.Mod.Bridge.Defs.All(typeof(RoomItemDefinition)).OfType<RoomItemDefinition>()
                .Where(d => d != null && d.GeneratesElectricity && !TwoPointCoop.Mod.Bridge.Defs.DlcMissing(d))
                .OrderBy(d => d.GetCost()).FirstOrDefault();
        }

        internal static RoomItemDefinition TraineeDeskDef()
        {
            Level l = Lv; if (l == null) return null;
            foreach (Room r in l.WorldState.AllRooms)
            {
                if (r == null || r.FloorPlan == null || r.GetComponent<RoomLogicTrainingRoom>() == null) continue;
                RoomItem d = r.FloorPlan.Items.FirstOrDefault(IsTraineeDesk);
                if (d != null && d.Definition is RoomItemDefinition) return (RoomItemDefinition)d.Definition;
            }
            return null;
        }

        /// <summary>train-drop (host): a running course whose room is full loses one trainee desk (sold through the cursor's delete event,
        /// as a player's sale), so RoomLogicTrainingRoom.RemoveExtraPupils drops a pupil at random; the mod sends that drop as "tdrop" and
        /// the client removes the same pupil (T4). Needs two desks or more and as many pupils as the room holds (train-staff trainees=2).</summary>
        public static StepResult TrainDrop(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            if (!Host) return StepResult.Skip("host-side step (a dropped pupil is the host's decision)");
            string why = "no running course";
            foreach (Room r in GameBridge.SyncedRooms(l.WorldState, l))
            {
                var logic = r.GetComponent<RoomLogicTrainingRoom>();
                if (logic == null || logic.Qualification == null || logic.Pupils == null || logic.Pupils.Count == 0 || r.FloorPlan == null) continue;
                var desks = r.FloorPlan.Items.Where(IsTraineeDesk).ToList();
                int pupils = logic.Pupils.Count, cap = r.FloorPlan.MaxCapacity;
                if (desks.Count < 2) { why = "the training room has " + desks.Count + " trainee desk(s); place-item trainee-desk in=Training first"; continue; }
                if (pupils < cap) { why = "the course has " + pupils + " pupil(s) for " + cap + " places; a drop needs a full room (train-staff trainees=" + cap + ")"; continue; }
                RoomItem desk = desks[desks.Count - 1];
                l.BuildEvents.OnCursorDeleteObject.InvokeSafe(desk);
                return StepResult.Pass("sold a trainee desk in " + r.Definition._type + ": places " + cap + " -> " + r.FloorPlan.MaxCapacity + ", pupils " + pupils + " -> " + logic.Pupils.Count);
            }
            return Steps.Waiting(s, why);
        }

        /// <summary>research-reward [points=50] (every copy, before finish-research): the assigned project's definition gains a reward of
        /// research points for no particular project (RewardResearchPoints with no project), as some objective and challenge rewards have.
        /// Giving it picks a project at random, which the host decides ("rpick", T5) inside the research completion's reward scope; the
        /// client takes the host's pick when it replays the completion. Every copy must add the same reward to the same definition.</summary>
        public static StepResult ResearchReward(StepLine s)
        {
            Level l = Lv; if (l == null || l.ResearchManager == null) return StepResult.Fail("not in a level with research");
            ResearchProject p = l.ResearchManager.GetAllProjectsForLevel(l).FirstOrDefault(x => x != null && !x.IsComplete() && x.Assigned != null && x.Assigned.Count > 0);
            if (p == null) return Steps.Waiting(s, "no assigned research project (research select first)");
            var def = p.Definition;
            var have = def.Rewards ?? new IReward[0];
            if (have.OfType<RewardResearchPoints>().Any(rw => !((FullInspector.SharedInstance<ResearchProjectDefinition>)Refl.Get(rw, "_project")).NotNull()))
                return StepResult.Pass(Defs.Name(def) + " already gives random research points");
            var reward = new RewardResearchPoints();
            Refl.Set(reward, "_points", (float)s.OptNum("points", 50));
            // _project stays null: RewardResearchPoints.Apply reads it with the null-safe NotNull() and passes no project
            var list = new List<IReward>(have) { reward };
            def.Rewards = list.ToArray();
            return StepResult.Pass(Defs.Name(def) + ": added a reward of " + s.OptNum("points", 50) + " research points to a random project (" + list.Count + " rewards)");
        }

        // ---------------------------------------------------------------- DLC paths (T12): each skips when this copy lacks the content
        // (the PC test copies have no DLC), so coop-dlc is ready for copies or players that have it.

        /// <summary>tunnel-switch [era=Prehistory|Medieval|Present|Future] [time=5] (host, A Stitch in Time): the first time tunnel room
        /// switches era (RoomTimeTunnelComponent.SwitchEra, what a patient's preparation does); the host's once-a-second tunnel check
        /// sends "ttunnel" and the client's copy follows (TunnelMirror).</summary>
        public static StepResult TunnelSwitch(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            if (!Host) return StepResult.Skip("host-side step (the tunnel era is the host's)");
            RoomTimeTunnelComponent tc = null; Room room = null;
            foreach (Room r in GameBridge.SyncedRooms(l.WorldState, l)) { tc = r.GetComponent<RoomTimeTunnelComponent>(); if (tc != null) { room = r; break; } }
            if (tc == null) return StepResult.Skip("no time tunnel room here (A Stitch in Time DLC; build-room TimeTunnel first)");
            if (tc.IsSwitchingEra()) return Steps.Waiting(s, "the tunnel is switching already");
            IllnessEraType cur = (IllnessEraType)Refl.Get(tc, "_eraType"), want;
            string w = s.Opt("era");
            if (w.Length > 0) { try { want = (IllnessEraType)Enum.Parse(typeof(IllnessEraType), w, true); } catch (Exception) { return StepResult.Fail("unknown era '" + w + "'"); } }
            else want = cur == IllnessEraType.Future ? IllnessEraType.Prehistory : (IllnessEraType)((int)cur + 1);
            bool ok = tc.SwitchEra(want, (float)s.OptNum("time", 5));
            return StepResult.Pass("tunnel room net=" + (GameBridge.Instance == null ? 0 : GameBridge.Instance.Nid(room)) + " era " + cur + " -> " + want + " (switch started " + ok + ")");
        }

        /// <summary>alien-flash (host, Close Encounters): the first alien patient's disguise slips now (AlienComponent.SetAlienAppearancePending,
        /// what its daily countdown does); the mod sends "alienfx" and the client's alien flashes too. Waits (wait=, default 20 s) for an
        /// alien to arrive.</summary>
        public static StepResult AlienFlash(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            if (!Host) return StepResult.Skip("host-side step (alien flashes are the host's roll)");
            Patient p = l.CharacterManager.Patients.FirstOrDefault(x => x != null && x.GetComponent<AlienComponent>() != null);
            if (p == null)
            {
                // aliens need Close Encounters and arrive on their own: none after the wait is "not here", not a co-op failure (PC run 253)
                StepResult w = Steps.Waiting(s, "no alien patient arrived (Close Encounters DLC; aliens arrive on their own)");
                return w.Outcome == Outcome.Fail ? StepResult.Skip(w.Message) : w;
            }
            Refl.Call(p.GetComponent<AlienComponent>(), "SetAlienAppearancePending", true);
            return StepResult.Pass("alien patient net=" + (GameBridge.Instance == null ? 0 : GameBridge.Instance.Nid(p)) + " " + p.Name + ": flash pending");
        }

        /// <summary>elec &lt;Applicants|PatientFlow&gt; up|down: one unit more or less electricity for that use, through the game's own
        /// ChallengeElectricity.IncrementAllocation / DecrementAllocation (the panel's buttons). A client's click is a DlcAction "elec" request.
        /// Needs a running electricity challenge (start-challenge type=Electricity: its EcoCity config starts in a sandbox without DLC).</summary>
        public static StepResult Elec(StepLine s)
        {
            Level l = Lv; if (l == null || l.ChallengeManager == null) return StepResult.Fail("not in a level");
            var ch = l.ChallengeManager.GetActiveChallengesOfType<ChallengeElectricity>().FirstOrDefault();
            if (ch == null) return Steps.Waiting(s, "no running electricity challenge (start-challenge type=Electricity first)");
            ChallengeElectricity.ElectricityType type;
            try { type = (ChallengeElectricity.ElectricityType)Enum.Parse(typeof(ChallengeElectricity.ElectricityType), s.Arg(0, "Applicants"), true); }
            catch (Exception) { return StepResult.Fail("usage: elec Applicants|PatientFlow up|down"); }
            if (type == ChallengeElectricity.ElectricityType.Rooms) return StepResult.Fail("room electricity follows open/close; use Applicants or PatientFlow");
            bool up = s.Arg(1, "up").ToLowerInvariant() != "down";
            int before = ch.GetElectricityAllocation(type);
            if (up && ch.TotalElectricity - ch.AllocatedElectricity <= 0) return StepResult.Skip("no spare electricity to assign (" + ch.AllocatedElectricity + "/" + ch.TotalElectricity + ")");
            if (!up && before <= 0) return StepResult.Skip("nothing assigned to " + type + " to take back");
            bool r = up ? ch.IncrementAllocation(type) : ch.DecrementAllocation(type);
            return StepResult.Pass(type + " " + (up ? "up" : "down") + ": " + before + " -> " + ch.GetElectricityAllocation(type) + (GameBridge.ClientLive ? " (asked the host)" : "") + " (game returned " + r + ")");
        }

        /// <summary>Text digest keys for the gap paths: "stars" (the star indexes this copy's metagame awarded for the running level;
        /// career only) and "research-done" (the completed research projects of the level, by definition name).</summary>
        public static bool TryDigest(string key, out string text)
        {
            text = null;
            Level l = Lv; if (l == null) return false;
            switch (key.ToLowerInvariant())
            {
                case "stars":
                {
                    var rec = l.Metagame == null || l.App.GameMode is GameModeSandbox ? null : l.Metagame.GetHospitalRecord(l.Config, true);
                    if (rec == null) { text = "none"; return true; }
                    var won = new List<string>();
                    for (int i = 0; i < 3; i++) if (rec.HasStarBeenAwarded(i)) won.Add(i.ToString(CultureInfo.InvariantCulture));
                    text = string.Join(",", won.ToArray());
                    return true;
                }
                case "research-done":
                {
                    if (l.ResearchManager == null) { text = "none"; return true; }
                    var done = l.ResearchManager.GetAllProjectsForLevel(l).Where(p => p != null && p.IsComplete()).Select(p => Defs.Name(p.Definition)).OrderBy(x => x, StringComparer.Ordinal).ToArray();
                    text = string.Join(",", done);
                    return true;
                }
            }
            return false;
        }
    }
}
