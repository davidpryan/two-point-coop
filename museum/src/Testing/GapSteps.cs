extern alias unitycore;
using System;
using System.Collections.Generic;
using System.Linq;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop.Testing
{
    /// <summary>Steps for the untested areas in museum/GAPS.md: expeditions (U3), long-play progress (U4), luck and repossession
    /// (U6), host load with a client connected (U8). Each one goes through the game method a player or the simulation reaches,
    /// so the co-op patches see it as they would in play; a step that cannot find what it needs says why (Skip), so a PC run
    /// shows what the museum lacked rather than a bare failure.</summary>
    public static partial class Steps
    {
        // ---- U3: expeditions

        /// <summary>exped start|skip|answer [choice]|claim. start: the first unlocked POI with no expedition, from the first
        /// helipad, with the lowest-id free staff in every slot (ExpeditionManager.AddExpedition, what the launch button reaches;
        /// on a client the Exp_Add patch makes it a request). skip: moves every running expedition to 97% of its time on this copy
        /// (run it on both copies; a test shortcut for the months an expedition takes). answer: picks a dilemma choice
        /// (SetDilemmaChoice, as the dilemma popup does); Skip if none came within the timeout. claim: claims the first reward of the
        /// first expedition waiting for one, to the inventory (what the reward scene's exit does, Exp_Claim).</summary>
        static StepResult Exped(StepCtx c)
        {
            if (!Settled(c)) return StepResult.Pending;
            var em = ExpeditionManager.Instance;
            var wm = WorldMap.Instance;
            if (em == null || wm == null) return StepResult.Fail("no ExpeditionManager/WorldMap");
            string what = c.Line.Arg(0, "start").ToLowerInvariant();
            try
            {
                switch (what)
                {
                    case "start": return ExpedStart(c, em, wm);
                    case "skip":
                    {
                        int n = 0;
                        foreach (var e in Expeds(em))
                        {
                            if (e.Stage != EExpeditionStage.InProgress && e.Stage != EExpeditionStage.Travelling) continue;
                            double t = e.Duration * 0.97;
                            if (e.Time < t) { e.Time = t; n++; }
                        }
                        if (n > 0) return StepResult.Pass("moved " + n + " expedition(s) to 97% of their time");
                        // run AV: the expedition was still Loading (staff boarding) when skip ran; wait for it to take off
                        c.Note = "no expedition in flight yet (" + ExpedReport(em) + ")";
                        LoadingDiag(c, em);
                        return c.Elapsed > c.Line.OptNum("within", 120) ? StepResult.Skip("no running expedition to move on (" + ExpedReport(em) + ")") : StepResult.Pending;
                    }
                    case "answer":
                    {
                        int choice = Sys.I(c.Line.Arg(1, "0"));
                        foreach (var e in Expeds(em))
                            if (e.IsWaitingForDilemmaChoice()) { e.SetDilemmaChoice(choice); return StepResult.Pass("answered the dilemma at " + PoiName(e) + " with choice " + choice); }
                        c.Note = "no expedition waiting for a dilemma answer (" + ExpedReport(em) + ")";
                        return c.Elapsed > c.Line.OptNum("within", 60) ? StepResult.Skip("no dilemma came (" + ExpedReport(em) + ")") : StepResult.Pending;
                    }
                    case "claim":
                    {
                        foreach (var e in Expeds(em))   // a dilemma can come while we wait: answer it, or the reward never comes
                            if (e.IsWaitingForDilemmaChoice() && c.Get<double>("answered", -100) + 10 < c.Elapsed) { e.SetDilemmaChoice(0); c.State["answered"] = c.Elapsed; Bot.Out("exped claim: answered a dilemma at " + PoiName(e) + " with choice 0"); }
                        foreach (var e in Expeds(em))
                        {
                            if (e.Stage != EExpeditionStage.Reward || e.Rewards == null || e.Rewards.Count == 0) continue;
                            var ev = new TPS.Game.GameEvent.ExpeditionEvent.RewardClaimed();
                            ev.Expedition = e;
                            ev.Reward = e.Rewards[0];
                            ev.MoveToInventory = true;
                            var args = Expeditions.ClaimArgs(ev);
                            if (args == null) return StepResult.Fail("no claim args for " + PoiName(e));
                            bool nest;
                            if (!Sys.Run(out nest, ActionKind.GameSpecific, args)) return StepResult.Pass("claim requested at " + PoiName(e));
                            try { em.OnRewardClaimed(ref ev); }
                            finally { Sys.Unnest(nest); }
                            return StepResult.Pass("claimed the reward at " + PoiName(e));
                        }
                        c.Note = "no expedition waiting for a claim (" + ExpedReport(em) + ")";
                        LoadingDiag(c, em);
                        // run AV: a claim that never came outlasted the host's 300 s barrier and aborted the scenario
                        return c.Elapsed > c.Line.OptNum("within", 200) ? StepResult.Skip("no reward to claim (" + ExpedReport(em) + ")") : StepResult.Pending;
                    }
                    case "cancel":   // whatever is still out (Expedition.Cancel, the inspector's cancel; Exp_Cancel sends it)
                    {
                        int n = 0;
                        foreach (var e in Expeds(em)) if (e.CanCancel()) { e.Cancel(); n++; }
                        return n > 0 ? StepResult.Pass("cancelled " + n + " expedition(s)") : StepResult.Skip("nothing to cancel (" + ExpedReport(em) + ")");
                    }
                    default: return StepResult.Fail("usage: exped start|skip [within=s]|answer [choice] [within=s]|claim [within=s]|cancel");
                }
            }
            catch (Exception ex) { return StepResult.Fail("exped " + what + " threw: " + ex.Message); }
        }

        static StepResult ExpedStart(StepCtx c, ExpeditionManager em, WorldMap wm)
        {
            if (c.State.ContainsKey("started"))
            {
                int now = Expeds(em).Count;
                if (now > c.Get<int>("before")) return StepResult.Pass("expedition running (" + ExpedReport(em) + ")");
                c.Note = "waiting for the expedition to start (" + c.Get<string>("started") + ")";
                return StepResult.Pending;
            }
            GameItemInstance pad = null;
            foreach (var it in GameIds.All<GameItemInstance>())
                if (it != null && it.FloorArea != null && UiActions.Has<ECExpeditionItem>(it.Entity) && (pad == null || GameIds.HostId(it) < GameIds.HostId(pad))) pad = it;
            if (pad == null) return StepResult.Skip("no helipad (ECExpeditionItem) in this museum");
            WorldMapLocationPOI poi = null; WorldMapLocation loc = null;
            var keys = new List<long>();
            foreach (var kv in wm._locationPOIs) keys.Add(kv.Key.ID);
            keys.Sort();
            foreach (long k in keys)
            {
                var id = new WorldMapLocationPOIDefinitionID(k);
                WorldMapLocationPOI p; WorldMapLocation l; Expedition ex;
                if (!wm.IsPOIUnlocked(id) || !wm.GetWorldMapLocationPOI(id, out p) || p == null) continue;
                if (!wm.GetWorldMapLocation(id, out l) || l == null || !l.Unlocked) continue;
                if (em.TryGetExpeditionForLocation(p, out ex) && ex != null) continue;
                poi = p; loc = l; break;
            }
            if (poi == null) return StepResult.Skip("no unlocked expedition location free (" + keys.Count + " POIs)");
            var s = new ExpeditionSettings(loc.Definition, poi, new GameItemInstanceID(GameIds.Id(pad)));
            var busy = new HashSet<long>();
            foreach (var e in Expeds(em)) if (e.Staff != null) foreach (var sid in e.Staff) busy.Add(sid.ID);
            var free = new List<StaffInstance>();
            var sm = StaffManager.Instance;
            if (sm != null && sm.Staff != null) foreach (var st in sm.Staff)
            {
                if (st == null) continue;
                long hid = GameIds.HostId(st);
                if (hid >= GameIds.ClientLocalBase || StaffSync.IsFired(hid) || busy.Contains(GameIds.Id(st))) continue;
                free.Add(st);
            }
            free.Sort((a, b) => GameIds.HostId(a).CompareTo(GameIds.HostId(b)));
            var slots = s.AssignedStaff;
            int filled = 0, need = slots == null ? 0 : slots.Length;
            // run BA: one crew member (the lowest free id, any job) never boarded on either copy, so the expedition stayed Loading.
            // Fill each slot as the team UI does: only staff its RequiredStaff accepts (IsValidForExpedition), each used once.
            var used = new HashSet<long>();
            var why = new List<string>();
            for (int i = 0; i < need; i++)
            {
                var slot = slots[i];
                if (slot == null) continue;
                StaffInstance pick = null;
                foreach (var st in free)
                {
                    if (used.Contains(GameIds.Id(st))) continue;
                    bool ok;
                    try { ok = slot.RequiredStaff == null || slot.RequiredStaff.IsValidForExpedition(st); } catch (Exception) { ok = false; }
                    if (ok) { pick = st; break; }
                }
                if (pick == null) { why.Add(slot.RequiredStaff != null ? slot.RequiredStaff.Type + "/rank" + slot.RequiredStaff.MinimumRank : "?"); continue; }
                used.Add(GameIds.Id(pick));
                slot.Staff = new StaffInstanceID(GameIds.Id(pick));
                filled++;
            }
            if (filled < need) return StepResult.Skip("an expedition needs " + need + " staff, " + free.Count + " free, none valid for " + string.Join(", ", why.ToArray()));
            c.State["before"] = Expeds(em).Count;
            string desc = PoiName(poi.Definition) + " from helipad " + GameIds.HostId(pad) + " with " + filled + " staff, cost " + s.CalculateCost();
            c.State["started"] = desc;
            em.AddExpedition(s);
            c.Note = "AddExpedition: " + desc;
            return StepResult.Pending;
        }

        /// <summary>Runs AX-AY: an expedition stayed Loading 0% on both copies for minutes. The Expedition ctor gives each staff
        /// member a leave-level behaviour to the helipad (SetupStaffBehaviour); ESExecuteTaskOnExpedition boards them
        /// (AddStaffToExpedition), and Expedition.Update reads the pad's ExpeditionItemVisualComponent animator state and the staff's
        /// nav island. This traces, at most every 30 s, which of those is not moving: staff boarded or not and how far from the pad,
        /// and the pad's visual state, so the next run says why.</summary>
        static void LoadingDiag(StepCtx c, ExpeditionManager em)
        {
            if (c.Elapsed < c.Get<double>("diagAt", 0)) return;
            c.State["diagAt"] = c.Elapsed + 30;
            foreach (var e in Expeds(em))
            {
                if (e.Stage != EExpeditionStage.Loading) continue;
                var sb = new System.Text.StringBuilder("[coop] exped loading " + PoiName(e) + " t=" + e.Time.ToString("0.0", Inv) + "/" + e.Duration.ToString("0", Inv) + ":");
                try
                {
                    GameItemInstance pad = null;
                    var pe = GameIds.Find(e.ItemID.ID);
                    if (pe != null) pad = pe.TryCast<GameItemInstance>();
                    if (pad == null) sb.Append(" pad " + e.ItemID.ID + " missing;");
                    else
                    {
                        var pp = pad.Position;
                        sb.Append(" pad " + e.ItemID.ID + " fa=" + (pad.FloorArea != null ? GameIds.HostId(pad.FloorArea).ToString(Inv) : "none"));
                        var go = pad.GameObject;
                        var vis = go == null ? null : go.GetComponentInChildren<ExpeditionItemVisualComponent>(true);
                        if (vis == null) sb.Append(" no visual;");
                        else
                        {
                            EExpeditionItemState st; float at;
                            vis.GetState(out st, out at);
                            // no animator details: referencing UnityEngine.AnimationModule broke the PC build (run AZ, CS0656)
                            sb.Append(" visual " + st + "@" + at.ToString("0.00", Inv) + " active=" + vis.isActiveAndEnabled + ";");
                        }
                        if (e.Staff != null) foreach (var sid in e.Staff)
                        {
                            if (sid.ID == 0) continue;
                            bool on = e._staffOnExpedition != null && e._staffOnExpedition.Contains(sid);
                            var se = GameIds.Find(sid.ID);
                            var s = se == null ? null : se.TryCast<StaffInstance>();
                            if (s == null) { sb.Append(" staff " + sid.ID + " missing"); continue; }
                            var sp = s.Position;
                            float d = (float)Math.Sqrt((sp.x - pp.x) * (sp.x - pp.x) + (sp.z - pp.z) * (sp.z - pp.z));
                            sb.Append(" staff " + GameIds.HostId(s) + (on ? " on" : " off") + " d=" + d.ToString("0.0", Inv) + " vis=" + s.IsVisible());
                        }
                    }
                }
                catch (Exception ex) { sb.Append(" diag threw: " + ex.Message); }
                Bot.Trace(sb.ToString());
            }
        }

        static List<Expedition> Expeds(ExpeditionManager em)
        {
            var res = new List<Expedition>();
            if (em._expeditions != null) foreach (var kv in em._expeditions) if (kv.Value != null) res.Add(kv.Value);
            return res;
        }

        static string PoiName(Expedition e) { return e == null || e.POI == null ? "?" : PoiName(e.POI); }
        static string PoiName(WorldMapLocationPOIDefinition d) { return d == null ? "?" : d.name + "(" + d.ID + ")"; }

        static string ExpedReport(ExpeditionManager em)
        {
            var parts = Expeds(em).Select(e => PoiName(e) + ":" + e.Stage + " " + (e.Duration > 0 ? (100 * e.Time / e.Duration).ToString("0", Inv) : "?") + "%").ToArray();
            return parts.Length == 0 ? "none running" : string.Join(", ", parts);
        }

        /// <summary>Digest value: every expedition as poi:stage, sorted (the same on both copies once a start or claim lands).</summary>
        static string ExpedDigest()
        {
            var em = ExpeditionManager.Instance;
            if (em == null) return null;
            var parts = Expeds(em).Select(e => (e.POI != null ? e.POI.ID : 0).ToString(Inv) + ":" + e.Stage).ToList();
            parts.Sort(StringComparer.Ordinal);
            return string.Join(",", parts.ToArray());
        }

        // ---- U4 / U6: host-side progress and luck, forced

        /// <summary>The force cases for gaps U4 and U6 (host only; called from Force). Fails for a name it does not know.</summary>
        static StepResult ForceGap(StepCtx c, string what)
        {
            switch (what)
            {
                case "staff-xp":   // a level-up: lots of XP in the staff member's specialisation (Qualifications.Increase, Lvl_Up emits staff.level)
                {
                    var st = GameIds.Staff(Sys.L(Resolve(c.Line.Arg(1, "$staff")) ?? "0"));
                    if (st == null || st.Qualifications == null) return StepResult.Fail("no staff member " + c.Line.Arg(1, "$staff"));
                    var q = st.Qualifications.Specialisation;
                    if (q == null || q.Definition == null) return StepResult.Skip("staff " + GameIds.HostId(st) + " has no specialisation");
                    int before = StaffSync.QualLevel(q, 0);
                    st.Qualifications.Increase(st, new QualificationDefinitionID(q.Definition.ID), (float)c.Line.OptNum("xp", 100000));
                    return StepResult.Pass("staff " + GameIds.HostId(st) + " " + q.Definition.name + " level " + before + " -> " + StaffSync.QualLevel(q, 0));
                }
                case "staff-xp-local":   // client: its own Qualifications.Increase must be skipped (batch 26c), level and XP unchanged
                {
                    var st = GameIds.Staff(Sys.L(Resolve(c.Line.Arg(1, "$staff")) ?? "0"));
                    if (st == null || st.Qualifications == null) return StepResult.Fail("no staff member " + c.Line.Arg(1, "$staff"));
                    var q = st.Qualifications.Specialisation;
                    if (q == null || q.Definition == null) return StepResult.Skip("staff " + GameIds.HostId(st) + " has no specialisation");
                    int before = StaffSync.QualLevel(q, 0); float xpBefore = q.XP != null ? q.XP.TotalXP : 0f;
                    st.Qualifications.Increase(st, new QualificationDefinitionID(q.Definition.ID), (float)c.Line.OptNum("xp", 100000));
                    int after = StaffSync.QualLevel(q, 0); float xpAfter = q.XP != null ? q.XP.TotalXP : 0f;
                    string what2 = "staff " + GameIds.HostId(st) + " level " + before + " -> " + after + ", xp " + xpBefore + " -> " + xpAfter;
                    if (!Runner.IsClient) return StepResult.Skip("not a client (" + what2 + ")");
                    return after == before && xpAfter <= xpBefore + 0.001f ? StepResult.Pass("blocked: " + what2) : StepResult.Fail("client gained XP itself: " + what2);
                }
                case "research":   // finish every active research project (ResearchManager.Contribute, the research room's own call)
                {
                    var rm = ResearchManager.Instance; if (rm == null) return StepResult.Fail("no ResearchManager");
                    int n = 0;
                    foreach (var room in GameIds.All<RoomInstance>())
                    {
                        if (room == null) continue;
                        ResearchProjectDefinition def;
                        if (rm.GetActiveProject(room, out def) == null) continue;
                        rm.Contribute((float)c.Line.OptNum("points", 1000000), room); n++;
                    }
                    return n > 0 ? StepResult.Pass("contributed to " + n + " research project(s)") : StepResult.Skip("no research project running");
                }
                case "award":   // the first award to the lowest-id exhibit (ExhibitAwardsManager.TryGiveAwardToExhibit; Sim_Award emits award.give)
                {
                    var am = ExhibitAwardsManager.Instance; if (am == null) return StepResult.Fail("no ExhibitAwardsManager");
                    var ex = Exhibit(); if (ex == null) return StepResult.Skip("no exhibit placed");
                    string id = Resolve("$def:ExhibitAwardDefinition:" + c.Line.Arg(1, "0"));
                    var def = id == null ? null : GameIds.Def<ExhibitAwardDefinition>(Sys.L(id));
                    if (def == null) return StepResult.Fail("no ExhibitAwardDefinition " + c.Line.Arg(1, "0"));
                    ExhibitAwardWinner w;
                    return StepResult.Pass("TryGiveAwardToExhibit(" + def.name + ", " + GameIds.HostId(ex) + ")=" + am.TryGiveAwardToExhibit(def, ex.Entity, out w));
                }
                case "repossess":   // the lowest-id exhibit taken by the repo man (BankruptcyManager.ReposessExhibit; Sim_Repo emits bankrupt.repo)
                {
                    var bm = BankruptcyManager.Instance; if (bm == null) return StepResult.Fail("no BankruptcyManager");
                    var ex = Exhibit(); if (ex == null) return StepResult.Skip("no exhibit placed");
                    bm.ReposessExhibit(ex.Entity);
                    return StepResult.Pass("ReposessExhibit(" + GameIds.HostId(ex) + ")");
                }
                case "steal": case "unsteal":   // the lowest-id exhibit stolen, then back (CrimeManager.ToggleSteal; Sim_Steal emits crime.steal)
                {
                    var cm = CrimeManager.Instance; if (cm == null) return StepResult.Fail("no CrimeManager");
                    var ex = Exhibit(); if (ex == null) return StepResult.Skip("no exhibit placed");
                    bool stolen = what == "steal";
                    cm.ToggleSteal(default(Unity.Entities.Entity), ex, stolen, false, false);   // no criminal: the client's replay already takes Entity.Null
                    return StepResult.Pass("ToggleSteal(" + GameIds.HostId(ex) + ", stolen=" + stolen + ")");
                }
                case "visitor":   // a special visitor starts (VisitorManager.Start; Sys_VisitorStart posts visitor.start)
                {
                    var vm = VisitorManager.Instance; if (vm == null) return StepResult.Fail("no VisitorManager");
                    string id = Resolve("$def:VisitorDefinition:" + c.Line.Arg(1, "0"));
                    if (id == null) return StepResult.Skip("no VisitorDefinition " + c.Line.Arg(1, "0"));
                    var vid = new VisitorDefinitionID(Sys.L(id));
                    if (vm.IsRunning(vid)) return StepResult.Skip("visitor " + id + " already running");
                    vm.Start(vid);
                    return StepResult.Pass("VisitorManager.Start(" + id + "), running=" + vm.IsRunning(vid));
                }
                case "permanent-inspection":   // VisitorManager.TryCreateParkPermanentInspection(months); posts visitor.permanent when it returns true
                {
                    var vm = VisitorManager.Instance; if (vm == null) return StepResult.Fail("no VisitorManager");
                    int months = (int)c.Line.OptNum("months", 12);
                    return StepResult.Pass("TryCreateParkPermanentInspection(" + months + ")=" + vm.TryCreateParkPermanentInspection(months));
                }
                case "items-list":   // the host's placed-item list, as sent when a client's n.items differs (ItemRepair; items.list)
                    ItemRepair.ForceSend();
                    return StepResult.Pass("items.list sent");
                case "year-end":   // host: the level's year-end awards now (EndOfYearAwards.OnYearEnd; Awards_YearEnd emits awards.year)
                {
                    var am = EndOfYearAwards.Instance; if (am == null) return StepResult.Fail("no EndOfYearAwards in this level");
                    var tl = Timeline.Instance; if (tl == null) return StepResult.Fail("no Timeline");
                    int year = (int)c.Line.OptNum("year", tl.Year);
                    am.OnYearEnd(year);
                    return StepResult.Pass("OnYearEnd(" + year + "): " + AwardsDigest());
                }
                case "awards-close":   // client: what closing the ceremony / answering the awards message reaches (GiveRewards; its prefix asks awards.claim)
                {
                    if (!Runner.IsClient) return StepResult.Skip("not a client");
                    var am = EndOfYearAwards.Instance; if (am == null) return StepResult.Fail("no EndOfYearAwards in this level");
                    if (Awards._given) return StepResult.Skip("rewards of this year-end already given on this copy (" + AwardsDigest() + ")");
                    if (c.Line.Opt("via", "rewards") == "message")
                        return StepResult.Pass("OnMessageChoice(" + (int)c.Line.OptNum("choice", 0) + ")=" + am.OnMessageChoice((int)c.Line.OptNum("choice", 0)) + ": " + AwardsDigest());
                    am.GiveRewards();
                    return StepResult.Pass("GiveRewards (awards.claim asked): " + AwardsDigest());
                }
                case "calendar-skew":   // shift this copy's calendar by N days (Calendar.cs: behind = catch-up, ahead = hold)
                {
                    var tl = Timeline.Instance; if (tl == null) return StepResult.Fail("no Timeline");
                    double days;
                    if (!double.TryParse(c.Line.Arg(1, "1"), System.Globalization.NumberStyles.Float, Inv, out days) || double.IsNaN(days) || double.IsInfinity(days) || days == 0)
                        return StepResult.Fail("usage: force calendar-skew <days, not 0> (host: > 0 only; client: > 0 ahead, < 0 behind within the day)");
                    double spd = Timeline.SecondsPerDay;
                    if (!(spd > 0)) return StepResult.Fail("Timeline.SecondsPerDay=" + spd);
                    double me = tl._elapsedDayTime;
                    string before = "day " + tl.TotalDays + " +" + me.ToString("0.0", Inv) + "s";
                    if (days > 0)
                    {
                        // forward only through _elapsedDayTime: the game's own OnUpdate runs the days with every listener (at most a month)
                        double max = Math.Max(1, Timeline.DaysPerMonth);
                        if (days > max) days = max;
                        tl._elapsedDayTime = me + days * spd;
                        return StepResult.Pass((Runner.IsClient ? "client ahead" : "host ahead, client behind") + " by " + days.ToString("0.##", Inv) + " day(s) from " + before + " (s/day " + spd.ToString("0.#", Inv) + ")");
                    }
                    // back only within the day: a day, month or year boundary already run cannot be undone by fields
                    if (!Runner.IsClient) return StepResult.Fail("calendar-skew < 0 on the host would wind its calendar back; run it on the client");
                    double back = Math.Min(-days * spd, me);
                    if (back < 2.0) return StepResult.Skip("only " + me.ToString("0.0", Inv) + "s into the day: nothing to wind back");
                    tl._elapsedDayTime = me - back;
                    return StepResult.Pass("client behind by " + (back / spd).ToString("0.##", Inv) + " day(s) within " + before + (back < -days * spd ? " (clamped to the start of the day)" : ""));
                }
                case "hire-hold":   // host: a test reservation, then every reservation re-sent as hire.hold, as after a join (HirePlace.ResendHolds)
                {
                    if (!Runner.IsHost) return StepResult.Skip("not a live host");
                    HirePlace.Reserve(TestHoldKey, 0);
                    DigestCounts.Invalidate();
                    int n = HirePlace.ResendHolds();
                    if (n < 0) return StepResult.Fail("ResendHolds: not a live host session");
                    return StepResult.Pass(n + " hire.hold(s) sent (incl. test reservation " + TestHoldKey + "), in flight " + HirePlace.InFlight());
                }
                case "hire-hold-end":   // host: the test reservation freed everywhere (HirePlace.CancelOwn sends hire.cancel)
                {
                    if (!Runner.IsHost) return StepResult.Skip("not a live host");
                    HirePlace.CancelOwn(TestHoldKey);
                    return StepResult.Pass("hire.cancel " + TestHoldKey + ", in flight " + HirePlace.InFlight());
                }
                default: return StepResult.Fail("unknown gap force " + what);
            }
        }

        /// <summary>The applicant key force hire-hold reserves: no applicant has this name, so no hire can take it.</summary>
        const string TestHoldKey = "coop-test-hold";

        /// <summary>Digest value: the end-of-year placings as five bits (museum, workplace, guests, rising, discovery) and whether
        /// this year-end's rewards were given here (Awards._given), e.g. "01001/1".</summary>
        internal static string AwardsDigest()
        {
            var am = EndOfYearAwards.Instance;
            if (am == null) return "-";
            var d = am.AwardData;
            return (d.MuseumOfTheYear ? "1" : "0") + (d.BestWorkplace ? "1" : "0") + (d.GuestsChoice ? "1" : "0") + (d.RisingStar ? "1" : "0")
                + (d.DiscoveryOfTheYear ? "1" : "0") + "/" + (Awards._given ? "1" : "0");
        }

        static GameItemInstance Exhibit()
        {
            GameItemInstance best = null;
            foreach (var it in GameIds.All<GameItemInstance>())
                if (it != null && it.FloorArea != null && UiActions.Has<ECExhibit>(it.Entity) && GameIds.HostId(it) < GameIds.ClientLocalBase && (best == null || GameIds.HostId(it) < GameIds.HostId(best))) best = it;
            return best;
        }

        /// <summary>Digest value: every staff member's specialisation level as id:level, sorted (U4 level-ups).</summary>
        static string StaffLevels()
        {
            var sm = StaffManager.Instance;
            if (sm == null || sm.Staff == null) return null;
            var parts = new List<string>();
            foreach (var st in sm.Staff)
            {
                if (st == null || st.Qualifications == null) continue;
                var q = st.Qualifications.Specialisation;
                parts.Add(GameIds.HostId(st).ToString(Inv) + ":" + (q == null ? "-" : StaffSync.QualLevel(q, 0).ToString(Inv)));
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(",", parts.ToArray());
        }

        // ---- U8: the host loads its quicksave with a client connected

        /// <summary>quickload (host): LevelManager.QuickLoad, what the quickload key reaches. Passes once the museum is loaded again;
        /// what the client does about it is checked by the steps after it.</summary>
        static StepResult QuickLoad(StepCtx c)
        {
            if (!c.State.ContainsKey("asked"))
            {
                if (!InLevel) return StepResult.Pending;
                var lm = LevelManager.Instance;
                if (lm == null) return StepResult.Fail("no LevelManager");
                c.State["asked"] = c.Elapsed;
                lm.QuickLoad();
                c.Note = "QuickLoad() asked";
                return StepResult.Pending;
            }
            if (!c.State.ContainsKey("left")) { if (!InLevel) c.State["left"] = c.Elapsed; else if (c.Elapsed - c.Get<double>("asked") > 30) return StepResult.Fail("QuickLoad() never left the level in 30 s"); return StepResult.Pending; }
            c.Note = "loading the quicksave";
            return InLevel ? StepResult.Pass("back in the museum after " + (c.Elapsed - c.Get<double>("asked")).ToString("0", Inv) + " s; co-op: " + Runner.Status) : StepResult.Pending;
        }

        // ---- U1: the host plays a career level

        /// <summary>career-level [level=n|id=N] (after ensure-career): from the career map, loads a career level as the map's
        /// own level select does (MetagameMapManager.ExecuteLoadLevel, StartOrContinue). n = index (from 0) into the game's levels
        /// sorted by id, sandbox levels left out (default 0); id = a LevelID. Passes at once if the career already went into a
        /// level. Logs every level it could pick, so a PC run shows the choice.</summary>
        static StepResult CareerLevel(StepCtx c)
        {
            if (c.State.ContainsKey("asked"))
            {
                c.Note = "loading " + c.Get<string>("asked");
                return InLevel ? StepResult.Pass("in the career level " + c.Get<string>("asked") + " after " + c.Elapsed.ToString("0", Inv) + " s") : StepResult.Pending;
            }
            if (InLevel) return StepResult.Pass("already in a level (the new career went straight in)");
            var app = GameApp.Instance; var lm = LevelManager.Instance; var mm = MetagameMapManager.Instance;
            var gm = app == null ? null : app.GameMode;
            if (gm != null && gm.TryCast<GameModeFrontend>() != null && !c.State.ContainsKey("continued") && app.SaveSystem.MostRecentMetagameSaveSlotIndex >= 0 && c.Elapsed > 3)
            {
                c.State["continued"] = true;
                gm.Cast<GameModeFrontend>().OnContinueSaveSlot(app.SaveSystem.MostRecentMetagameSaveSlotIndex);
                c.Note = "continuing the career from the main menu";
                return StepResult.Pending;
            }
            if (gm == null || gm.TryCast<GameModeCareer>() == null || mm == null || lm == null || app.IsLoading) { c.Note = "waiting for the career map"; return StepResult.Pending; }
            if (c.Elapsed < 5) { c.Note = "career map up; settling"; return StepResult.Pending; }
            var all = new List<LevelConfig>();
            if (lm._allLevels != null) foreach (var l in lm._allLevels) if (l != null && l.name.IndexOf("andbox", StringComparison.OrdinalIgnoreCase) < 0
                && l.name.IndexOf("Blank", StringComparison.OrdinalIgnoreCase) < 0) all.Add(l);   // run BG: level=0 was 1000=Config_Level_Blank, which never loads
            all.Sort((a, b) => a.LevelID.ID.CompareTo(b.LevelID.ID));
            Bot.Out("career-level: levels " + string.Join(", ", all.Select(l => l.LevelID.ID + "=" + l.name).ToArray()));
            LevelConfig cfg = null;
            long want = (long)c.Line.OptNum("id", -1);
            if (want >= 0) cfg = all.FirstOrDefault(l => l.LevelID.ID == want);
            else { int n = (int)c.Line.OptNum("level", 0); if (n >= 0 && n < all.Count) cfg = all[n]; }
            if (cfg == null) return StepResult.Fail("no such career level (" + all.Count + " levels)");
            c.State["asked"] = cfg.LevelID.ID + "=" + cfg.name;
            mm.ExecuteLoadLevel(cfg, LevelLoadMode.StartOrContinue);
            return StepResult.Pending;
        }

        // ---- U8: a join with another mod version

        /// <summary>fake-version &lt;v&gt;|off: the version this copy claims at its next join or host (Runner.FakeVersion).</summary>
        static StepResult FakeVersion(StepCtx c)
        {
            string v = c.Line.Arg(0, "off");
            Runner.FakeVersion = v == "off" ? null : v;
            return StepResult.Pass(v == "off" ? "real version " + CoopPlugin.Version + " again" : "claiming version " + v + " from the next session on");
        }

        // ---- U7: player actions with geometry (staff zones, queue lanes, ride track, drawn walls/fences)

        /// <summary>draw zone|queue|track|wall: one edit of each kind, made the way the game's own cursor ends it, so the
        /// co-op intercept sends it (client: a request; host: a report).
        ///  zone:  a new staff zone over the lowest-id room's tiles (StaffZonesManager.CreateZone, then what Zone_DragEnd sends).
        ///  queue: the lowest-id queue lane with 2+ nodes loses its last node (the before/after snapshot of Queues.cs).
        ///  track: the lowest-id track support one step higher (TrackRideUtils.SetTrackSupportHeight, Track_Height).
        ///  tint:  the lowest-id coaster's track colour set to a colour picked from the seed (or reset with reset=1): op track
        ///         kind=tint, as the colour picker menu's OnColorPicked/ResetColor send it (batch 41a).
        ///  wall:  a copy of the lowest-id drawn (procedural) item 4 units along x, or else the first procedural definition drawn
        ///         4 units long beside the lowest-id item (op proc, as ItemX_ProcCommit sends it).
        /// Skips when the museum has nothing of that kind.</summary>
        static StepResult Draw(StepCtx c)
        {
            if (!Settled(c)) return StepResult.Pending;
            string what = c.Line.Arg(0).ToLowerInvariant();
            try
            {
                switch (what)
                {
                    case "zone": return DrawZone();
                    case "queue": return DrawQueue();
                    case "track": return DrawTrack();
                    case "tint": return DrawTint(c);
                    case "wall": return DrawWall(c);
                    default: return StepResult.Fail("usage: draw zone|queue|track|tint|wall");
                }
            }
            catch (Exception ex) { return StepResult.Fail("draw " + what + " threw: " + ex.Message); }
        }

        static StepResult DrawZone()
        {
            var zm = StaffZonesManager.Instance; if (zm == null) return StepResult.Fail("no StaffZonesManager");
            string rid = Resolve("$room");
            var room = rid == null ? null : GameIds.Room(Sys.L(rid));
            var fa = room == null ? null : room.FloorArea;
            if (fa == null || fa.TilesSelf == null) return StepResult.Skip("no room to put a zone on");
            var z = zm.CreateZone();
            if (z == null) return StepResult.Fail("CreateZone returned nothing");
            var td = z.ZoneTileData;
            td.SetTilesAndAnchor(fa.TilesSelf, fa.LocalAnchorGrid);
            td.SetPositionY(fa.LocalPosition.y);
            td.UpdateTileCachedData(true);
            td.UpdateFocusWorldPosition();
            z.DestroyZoneVisual();
            z.CreateZoneVisual();
            Sys.Capture(ActionKind.GameSpecific, StaffExtras.ZoneArgs(z));
            return StepResult.Pass("zone " + z.ZoneID + " over room " + rid + " (" + TileCount(fa) + " tiles) sent");
        }

        static StepResult DrawQueue()
        {
            InteractionLocator best = null; Queues.State bestSt = null; long bestKey = long.MaxValue; string bestName = null;
            foreach (var loc in BuildNet.All<InteractionLocator>())
            {
                try
                {
                    var b = loc == null ? null : loc.AuthoredQueueBuilder;
                    var st = b == null ? null : Queues.Read(b);
                    if (st == null || st.Count < 2 || loc._item == null) continue;
                    long key = GameIds.HostId(loc._item);
                    string nm = loc.TransformName ?? "";
                    if (key < bestKey || (key == bestKey && string.CompareOrdinal(nm, bestName) < 0)) { best = loc; bestSt = st; bestKey = key; bestName = nm; }
                }
                catch (Exception) { }
            }
            if (best == null) return StepResult.Skip("no queue lane with 2+ nodes");
            var parts = bestSt.Nodes.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            var cut = new Queues.State { Nodes = string.Join(";", parts.Take(parts.Length - 1).ToArray()), Count = parts.Length - 1, Fence = bestSt.Fence, Lane = bestSt.Lane };
            var snap = Queues.Before(best);
            if (snap == null) return StepResult.Fail("no queue snapshot (not in a live session?)");
            Queues.Write(best.AuthoredQueueBuilder, cut);
            Queues.After(snap);
            return StepResult.Pass("queue of item " + bestKey + " (" + bestName + "): " + parts.Length + " -> " + cut.Count + " nodes");
        }

        static StepResult DrawTrack()
        {
            GameItemInstance best = null; int h = 0;
            foreach (var it in GameIds.All<GameItemInstance>())
            {
                if (it == null || it.FloorArea == null) continue;
                ECTrackSupport d;
                if (!TPS.Core.Entities.EntityManager.TryGetComponentData<ECTrackSupport>(it.Entity, out d)) continue;
                if (best == null || GameIds.HostId(it) < GameIds.HostId(best)) { best = it; h = d.Height; }
            }
            if (best == null) return StepResult.Skip("no ride track support in this museum");
            TrackRideUtils.SetTrackSupportHeight(best, h + 1, false);
            return StepResult.Pass("track support " + GameIds.HostId(best) + " height " + h + " -> " + (h + 1));
        }

        static StepResult DrawTint(StepCtx c)
        {
            GameItemInstance best = null;
            foreach (var it in GameIds.All<GameItemInstance>())
            {
                if (it == null || it.FloorArea == null || RideTint.Saved(it) == null) continue;
                if (best == null || GameIds.HostId(it) < GameIds.HostId(best)) best = it;
            }
            if (best == null) return StepResult.Skip("no coaster in this museum");
            bool reset = c.Line.OptNum("reset", 0) != 0;
            int k = (int)(DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond % 97);
            float r = (k % 7) / 6f, g = (k % 5) / 4f, b = (k % 3) / 2f;
            string was = RideTint.Saved(best);
            string how = RideTint.Pick(best, !reset, r, g, b);
            return StepResult.Pass("coaster " + GameIds.HostId(best) + " track colour " + was + " -> " + (reset ? "reset" : r.ToString("0.00", Inv) + "," + g.ToString("0.00", Inv) + "," + b.ToString("0.00", Inv)) + " (" + how + ")");
        }

        static StepResult DrawWall(StepCtx c)
        {
            var s = Runner.Session;
            if (s == null) return StepResult.Fail("draw wall needs a co-op session");
            GameItemInstance src = null;
            foreach (var it in GameIds.All<GameItemInstance>())
                if (it != null && it.FloorArea != null && it.HasBeenPurchased && it.ProceduralBuilder != null && IsDrawn(it) && GameIds.HostId(it) < GameIds.ClientLocalBase && (src == null || GameIds.HostId(it) < GameIds.HostId(src))) src = it;
            var a = BuildNet.Op("proc");
            float off = (float)c.Line.OptNum("dx", 4);
            string how;
            if (src != null)
            {
                ItemsExtra.DescribeProc(src, a);
                var pa = BuildNet.V(a.Get("a")); var pb = BuildNet.V(a.Get("b"));
                pa.x += off; pb.x += off;
                a.Args["a"] = BuildNet.V(pa); a.Args["b"] = BuildNet.V(pb);
                how = "a copy of drawn item " + GameIds.HostId(src);
            }
            else
            {
                GameItemDefinition def = null;
                var all = unitycore::UnityEngine.Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<GameItemDefinition>());
                if (all != null) foreach (var o in all)
                {
                    var d = o == null ? null : o.TryCast<GameItemDefinition>();
                    if (d != null && d.IsProcedural && d.ID != 0 && (def == null || d.ID < def.ID)) def = d;
                }
                var near = PlacedItem(false);
                if (def == null || near == null) return StepResult.Skip("no drawn item and " + (def == null ? "no procedural definition" : "no item to draw beside"));
                var p0 = near.WorldPosition; p0.x += off;
                var p1 = p0; p1.x += 4f;
                a.Args["def"] = BuildNet.S(def.ID);
                a.Args["area"] = BuildNet.S(BuildNet.Id(near.FloorArea));
                a.Args["rot"] = "0";
                a.Args["wp"] = BuildNet.V(p0);
                a.Args["a"] = BuildNet.V(p0); a.Args["b"] = BuildNet.V(p1);
                how = def.name + " (" + (def.IsProceduralWall ? "wall" : "fence") + ") beside item " + GameIds.HostId(near);
            }
            a.Args.Remove("item");
            if (Bot.Role == "client") { var b = MuseumBridge.Instance; if (b != null) a.Player = b.LocalPlayer; }
            s.Submit(a);
            return StepResult.Pass("drew " + how + " (op proc sent)");
        }

        // run AX: "drawn item 9" had a ProceduralBuilder but was no drawn wall or fence (stage.perf called it no stage either)
        static bool IsDrawn(GameItemInstance it) { try { return it.Definition != null && it.Definition.IsProcedural; } catch (Exception) { return false; } }

        /// <summary>Digest values for U7: zones (id:tiles), queues (item/locator:nodes), track (support:height).</summary>
        static string ZonesDigest()
        {
            var zm = StaffZonesManager.Instance;
            if (zm == null || zm._zones == null) return null;
            var parts = new List<string>();
            foreach (var kv in zm._zones)
            {
                var z = kv.Value; if (z == null) continue;
                var t = z.Tiles; int n = 0;
                if (t != null) for (int y = 0; y < t.Height; y++) for (int x = 0; x < t.Width; x++) if (t[x, y]) n++;
                parts.Add(z.ZoneID.ToString(Inv) + ":" + n.ToString(Inv));
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(",", parts.ToArray());
        }

        static string QueuesDigest()
        {
            var parts = new List<string>();
            foreach (var loc in BuildNet.All<InteractionLocator>())
            {
                try
                {
                    var st = loc == null || loc.AuthoredQueueBuilder == null ? null : Queues.Read(loc.AuthoredQueueBuilder);
                    if (st == null || loc._item == null) continue;
                    parts.Add(GameIds.HostId(loc._item).ToString(Inv) + "/" + (loc.TransformName ?? "") + ":" + st.Count.ToString(Inv));
                }
                catch (Exception) { }
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(",", parts.ToArray());
        }

        /// <summary>Digest value for batch 41a: each coaster's saved track colour (station:colour or none).</summary>
        static string TintDigest()
        {
            var parts = new List<string>();
            foreach (var it in GameIds.All<GameItemInstance>())
            {
                if (it == null || it.FloorArea == null) continue;
                var t = RideTint.Saved(it);
                if (t != null) parts.Add(GameIds.HostId(it).ToString(Inv) + ":" + t);
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(",", parts.ToArray());
        }

        /// <summary>Digest value for sweep 42: each dice exhibit's number (item:number), set by the host's dice.result.</summary>
        static string DiceDigest()
        {
            var parts = new List<string>();
            foreach (var it in GameIds.All<GameItemInstance>())
            {
                if (it == null || it.FloorArea == null) continue;
                ECExhibitDice dc;
                try { if (!TPS.Core.Entities.EntityManager.TryGetComponentData<ECExhibitDice>(it.Entity, out dc)) continue; } catch (Exception) { continue; }
                parts.Add(GameIds.HostId(it).ToString(Inv) + ":" + dc.Number.ToString(Inv));
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(",", parts.ToArray());
        }

        static string TrackDigest()
        {
            var parts = new List<string>();
            foreach (var it in GameIds.All<GameItemInstance>())
            {
                if (it == null || it.FloorArea == null) continue;
                ECTrackSupport d;
                if (TPS.Core.Entities.EntityManager.TryGetComponentData<ECTrackSupport>(it.Entity, out d)) parts.Add(GameIds.HostId(it).ToString(Inv) + ":" + d.Height.ToString(Inv));
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(",", parts.ToArray());
        }
    }
}
