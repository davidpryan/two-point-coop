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
                        return n > 0 ? StepResult.Pass("moved " + n + " expedition(s) to 97% of their time") : StepResult.Skip("no running expedition to move on");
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
                        return StepResult.Pending;
                    }
                    default: return StepResult.Fail("usage: exped start|skip|answer [choice] [within=s]|claim");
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
            for (int i = 0; i < need && filled < free.Count; i++) if (slots[i] != null) { slots[i].Staff = new StaffInstanceID(GameIds.Id(free[filled])); filled++; }
            if (filled < need) return StepResult.Skip("an expedition needs " + need + " staff, " + free.Count + " free");
            c.State["before"] = Expeds(em).Count;
            string desc = PoiName(poi.Definition) + " from helipad " + GameIds.HostId(pad) + " with " + filled + " staff, cost " + s.CalculateCost();
            c.State["started"] = desc;
            em.AddExpedition(s);
            c.Note = "AddExpedition: " + desc;
            return StepResult.Pending;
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
            var parts = Expeds(em).Select(e => (e.POI != null ? e.POI.ID : 0) + ":" + e.Stage).ToList();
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
                default: return StepResult.Fail("unknown gap force " + what);
            }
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
                parts.Add(GameIds.HostId(st) + ":" + (q == null ? "-" : StaffSync.QualLevel(q, 0).ToString(Inv)));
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
            if (lm._allLevels != null) foreach (var l in lm._allLevels) if (l != null && l.name.IndexOf("andbox", StringComparison.OrdinalIgnoreCase) < 0) all.Add(l);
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
    }
}
