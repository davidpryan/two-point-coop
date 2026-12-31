using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Other museum systems: special visitors (VIP, inspections, scheduled visitors), level-wide events, animal adoption,
    /// guided tours, objectives, and host-owned values mirrored through HostState.Extra.
    ///
    /// Actions:
    ///   op adopt.animal: def (ExhibitDefinitionID), seed, sex, quality, care, advert, sick   (AnimalAdoptionManager.AdoptAnimal)
    ///   op adopt.advert: def (ExhibitDefinition id), sex, count                              (AnimalAdoptionManager.RequestAdvert)
    ///   op tour.edit: item (tour item GameItemInstanceID), what (toggle|up|down|break|perm), x, on   (Tour.*)
    /// Decisions (seeded replay): visitor.vip, visitor.inspection, visitor.start, visitor.permanent, event.start, event.stop,
    ///   adopt.generate, adopt.pool; objective.add (definition id).
    /// HostState.Extra: rating (MuseumRatingManager.Rating), act (ActManager.CurrentAct), care (AnimalAdoptionManager.TotalCarePoints),
    ///   pools (applicant pool fingerprint; a lasting mismatch makes the client ask for op applicant.resync),
    ///   rsch (research points per room, Research.cs).</summary>
    public static class MuseumSystems
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Client: true only while the objective.add decision adds the host's objective. Every other new objective on a client
        /// is blocked (Sys_AddObjective), also inside our own replays (an event or act start replayed with Applying=true would add the
        /// objectives the host already sends as objective.add, some of them before the outer replay arrives) and SkipToAct.</summary>
        public static bool ObjectiveDispatch;

        public static void Register()
        {
            HostOnly.On("visitor.vip", (s, r) => { var m = VisitorManager.Instance; if (m != null) m.CreateVIP(); });
            HostOnly.On("visitor.inspection", (s, r) => { var m = VisitorManager.Instance; if (m != null) m.CreateInspection(); });
            HostOnly.On("visitor.start", (s, r) => { var m = VisitorManager.Instance; if (m != null) m.Start(new VisitorDefinitionID(r.L())); });
            HostOnly.On("visitor.permanent", (s, r) => { var m = VisitorManager.Instance; if (m != null) m.TryCreateParkPermanentInspection(r.I()); });
            HostOnly.On("event.start", (s, r) =>
            {
                var m = LevelWideEventsManager.Instance; var d = GameIds.Def<LevelWideEventDefinition>(r.L());
                if (m != null && d != null) m.Start(d); else CoopPlugin.Say("[coop] level event " + s + " not found");
            });
            HostOnly.On("event.stop", (s, r) =>
            {
                var m = LevelWideEventsManager.Instance; var d = GameIds.Def<LevelWideEventDefinition>(r.L());
                if (m != null && d != null) m.Stop(d); else CoopPlugin.Say("[coop] level event stop " + s + " not found");
            });
            HostOnly.On("adopt.generate", (s, r) => { var m = AnimalAdoptionManager.Instance; if (m != null) m.GenerateAdoption(); });
            HostOnly.On("adopt.pool", (s, r) => { var m = AnimalAdoptionManager.Instance; if (m != null) m.RegeneratePool(); });
            DecisionHub.On("objective.add", (s, occ, payload) =>
            {
                var m = LevelObjectivesManager.Instance;
                var r = new Sys.R(payload);
                var d = GameIds.Def<ObjectiveDefinition>(r.L());
                long nid = r.More ? r.L() : 0;
                if (m == null || d == null) { CoopPlugin.Say("[coop] objective " + s + " not found"); return; }
                var none = new Il2CppSystem.Nullable<ObjectiveSaveData>();
                ObjectiveDispatch = true;
                try { using (GameIds.PinCounter(nid)) m.AddObjective(d, ref none); }
                finally { ObjectiveDispatch = false; }
            });

            ActionRegistry.OnOp("adopt.animal", Sys.H(ApplyAdopt));
            ActionRegistry.OnOp("adopt.advert", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                var m = AnimalAdoptionManager.Instance;
                var d = GameIds.Def<ExhibitDefinition>(Sys.L(a.Get("def")));
                if (m == null || d == null) { refuse = "unknown animal"; return false; }
                int sex = Sys.I(a.Get("sex")), count = Sys.I(a.Get("count"), 1);
                // batch 29a: an enum and a count from a peer
                if (sex < -1 || sex > 3 || count < 1 || count > MaxAdvertCount)   // batch 29c: sex range loosened (an advert may pass a 'no preference' value outside Male/Female [guess])
                    { refuse = "bad adoption advert (sex " + a.Get("sex") + ", count " + a.Get("count") + ")"; Sys.Bad(refuse); return false; }
                m.RequestAdvert(d, (ESex)sex, count);
                return true;
            }));
            ActionRegistry.OnOp("tour.edit", Sys.H(ApplyTour));
        }

        // ---- adoption

        /// <summary>Most animals one adoption advert may ask for (batch 29a: a peer's count is checked).</summary>
        const int MaxAdvertCount = 50;

        static bool ApplyAdopt(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var m = AnimalAdoptionManager.Instance;
            if (m == null) { refuse = "no animal adoption here"; return false; }
            // [guess] AdoptAnimal takes the adoption by value-like fields (definition, seed, sex, quality); a rebuilt record with
            // the same fields stands in for the offer. If the game removes the offer by reference, the original stays listed.
            // Offers live in each player's career (Metagame.AnimalAdoptions [IL]): use this copy's own record when it has the same
            // offer, so the game removes it from the list; otherwise a rebuilt record stands in.
            var ad = UiActions.FindAdoption(Sys.L(a.Get("def")), Sys.I(a.Get("seed")));
            if (ad != null) { using (GameIds.Pin(a)) using (InventoryPlace.Quiet(a)) m.AdoptAnimal(ad); return true; }
            if (!replay && !CareerGate.AdoptionOk(Sys.L(a.Get("def")), Sys.I(a.Get("seed")), out refuse)) return false;   // the host's career
            int sexN = Sys.I(a.Get("sex")), qual = Sys.I(a.Get("quality"));
            if (!Sys.Ok<ESex>(sexN) || qual < 0 || qual >= (int)ExhibitQuality.Count)   // batch 29a
            { refuse = "bad adoption (sex " + a.Get("sex") + ", quality " + a.Get("quality") + ")"; Sys.Bad(refuse); return false; }
            ad = new AnimalAdoptionManager.AnimalAdoption();
            ad.DefinitionID = new ExhibitDefinitionID(Sys.L(a.Get("def")));
            ad.Seed = Sys.I(a.Get("seed"));
            ad.Sex = (ESex)Sys.I(a.Get("sex"));
            ad.Quality = (ExhibitQuality)Sys.I(a.Get("quality"));
            ad.CarePoints = Sys.I(a.Get("care"));
            ad.IsAdvert = Sys.B(a.Get("advert"));
            ad.IsSick = Sys.B(a.Get("sick"));
            using (GameIds.Pin(a)) using (InventoryPlace.Quiet(a)) m.AdoptAnimal(ad);   // a new level object: the host's ids; only the adopter's cursor takes it
            return true;
        }

        // ---- tours

        static bool ApplyTour(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var tm = TourManager.Instance;
            Tour t;
            if (tm == null || !tm.TryGetGuideTour(new GameItemInstanceID(Sys.L(a.Get("item"))), out t) || t == null) { refuse = "no such tour"; return false; }
            long x = Sys.L(a.Get("x"));
            bool on = Sys.B(a.Get("on"));
            switch (a.Get("what"))
            {
                case "toggle": t.ToggleExhibit(new TPS.Core.Utils.ManagedEntityID(x)); return true;
                case "up": t.MoveExhibitUp(new TPS.Core.Utils.ManagedEntityID(x)); return true;
                case "down": t.MoveExhibitDown(new TPS.Core.Utils.ManagedEntityID(x)); return true;
                case "break": t.AllowStaffOnBreak(on); return true;
                case "perm": t.SetExpertPermission(new QualificationDefinitionID(x), on); return true;
            }
            refuse = "unknown tour edit " + a.Get("what");
            return false;
        }

        internal static bool TourEdit(Tour t, string what, long x, bool on, out bool nest)
        {
            nest = false;
            long item = 0;
            try { item = GameIds.HostId(t.TourItem); } catch (Exception) { }
            if (item == 0) return true;
            return Sys.RunOp(out nest, "tour.edit", "item", Sys.S(item), "what", what, "x", Sys.S(x), "on", Sys.S(on));
        }

        // ---- host state

        /// <summary>Additive HostState.Extra keys (called from MuseumBridge.ReadHostState / ApplyHostState).</summary>
        // ReadHostState is polled every 50 ms for the critical key, and these values only go out with the 4 Hz host state: they are
        // read at most every 0.2 s and copied from the cache in between (docs/SESSION.md rule 9).
        static readonly Dictionary<string, string> _extra = new Dictionary<string, string>();
        static float _extraAt = -1000f;

        /// <summary>Level load: the cached values are the old level's (read again on the next host state).</summary>
        internal static void ResetCache() { FinanceSummaries.Reset(); _extra.Clear(); _extraAt = -1000f; _lastSal = null; _lastSalAt = -1000f; }

        public static void ReadExtra(Dictionary<string, string> x)
        {
            float now = Sys.Now;
            if (now - _extraAt >= 0.2f || now < _extraAt) { _extraAt = now; _extra.Clear(); ReadExtraNow(_extra); }
            foreach (var kv in _extra) x[kv.Key] = kv.Value;
        }

        static void ReadExtraNow(Dictionary<string, string> x)
        {
            try
            {
                var rm = MuseumRatingManager.Instance;
                if (rm != null) x["rating"] = rm.Rating.ToString("R", Inv);
                var am = ActManager.Instance;
                if (am != null) x["act"] = am.CurrentAct.ToString(Inv);
                var ad = AnimalAdoptionManager.Instance;
                if (ad != null) x["care"] = ad.TotalCarePoints.ToString(Inv);
                x["pools"] = StaffSync.Fingerprint();
                x["sal"] = StaffSalaries();
                x["rsch"] = Research.ReadProgress();
                var fsum = FinanceSummaries.Read();   // batch 37b
                if (fsum != null) x[FinanceSummaries.Key] = fsum;
                var attr = AttrSync.Read();
                if (attr != null) x[AttrSync.Key] = attr;
            }
            catch (Exception ex) { CoopPlugin.Error("host extras read", ex); }
        }

        /// <summary>Salaries are the host's: rank rises (CalculateRank) and the client's career-mode salary rules change them on
        /// each copy by itself (run AO: staff 3526 at 5648 on the host and 2250 on the client, sum.salary 23203 / 22055). The host
        /// state carries "hostId:salary" for every staff member; the client sets any that differ (silently).</summary>
        static string StaffSalaries()
        {
            var sm = StaffManager.Instance;
            if (sm == null || sm.Staff == null) return "";
            var sb = new System.Text.StringBuilder();
            foreach (var st in sm.Staff)
            {
                if (st == null) continue;
                long id = GameIds.HostId(st);
                if (id == 0) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(id.ToString(Inv)).Append(':').Append(st.Salary.ToString(Inv));
            }
            return sb.ToString();
        }

        static int _salFixes;
        // Last applied payload: an unchanged one is skipped (4 host states a second), but still re-applied every 2 s, so a
        // local salary change (career rules, rank) or a staff member whose id maps later is still put back to the host's value.
        static string _lastSal;
        static float _lastSalAt = -1000f;

        static void ApplySalaries(string v)
        {
            if (string.IsNullOrEmpty(v)) return;
            float now = Sys.Now;
            if (v == _lastSal && now - _lastSalAt < 2f && now >= _lastSalAt) return;
            _lastSal = v; _lastSalAt = now;
            foreach (var part in v.Split(' '))
            {
                int c = part.IndexOf(':');
                if (c <= 0) continue;
                long id; int sal;
                if (!long.TryParse(part.Substring(0, c), System.Globalization.NumberStyles.Integer, Inv, out id)) continue;
                if (!int.TryParse(part.Substring(c + 1), System.Globalization.NumberStyles.Integer, Inv, out sal)) continue;
                if (sal < 0) { Sys.Bad("salary " + sal + " for staff " + id); continue; }   // batch 29a
                var st = GameIds.Staff(id);
                if (st == null || st.Salary == sal) continue;
                if (_salFixes++ < 50) CoopPlugin.Say("[coop] salary of staff " + id + ": " + st.Salary + " here, the host's " + sal);
                st.SetSalary(sal, true);
            }
        }

        /// <summary>Batch 29a: each key is applied in its own guard, so one bad or throwing value (a version skew, a malformed
        /// string) no longer skips every key after it (salaries, research, attributes).</summary>
        public static void ApplyExtra(Dictionary<string, string> x)
        {
            if (x == null) return;
            string v;
            Step("rating", () =>
            {
                var rm = MuseumRatingManager.Instance;
                if (rm != null && x.TryGetValue("rating", out v)) { float f = Sys.F(v, rm.Rating); if (f != rm.Rating) rm.Rating = f; }
            });
            Step("act", () =>
            {
                var am = ActManager.Instance;
                if (am == null || !x.TryGetValue("act", out v)) return;
                int act = Sys.I(v, am.CurrentAct);
                if (act <= am.CurrentAct) return;
                // batch 29a: never skip past the level's last act (SkipToAct indexes the act list)
                int acts = -1;
                try { var cfg = am._config; if (cfg != null && cfg.Acts != null) acts = cfg.Acts.Length; } catch (Exception) { }
                if (acts >= 0 && act > acts) { if (_actBad++ < 3) Sys.Bad("act " + act + " (this level has " + acts + ")"); return; }
                // [guess] acts only move forward; SkipToAct runs the act's start-up (objectives) like the host's progression did
                CoopPlugin.Say("[coop] act " + am.CurrentAct + " -> " + act + " (host)"); am.SkipToAct(act);
            });
            Step("care", () =>
            {
                var ad = AnimalAdoptionManager.Instance;
                if (ad != null && x.TryGetValue("care", out v)) { int c = Sys.I(v, ad.TotalCarePoints); if (c != ad.TotalCarePoints) ad.TotalCarePoints = c; }
            });
            Step("pools", () => { if (x.TryGetValue("pools", out v)) StaffSync.CheckFingerprint(v); });
            Step("sal", () => { if (x.TryGetValue("sal", out v)) ApplySalaries(v); });
            Step("rsch", () => { if (x.TryGetValue("rsch", out v)) Research.ApplyProgress(v); });
            Step(FinanceSummaries.Key, () => { if (x.TryGetValue(FinanceSummaries.Key, out v)) FinanceSummaries.Apply(v); });
            Step(AttrSync.Key, () => { if (x.TryGetValue(AttrSync.Key, out v)) AttrSync.Apply(v); });
        }

        static int _actBad, _extraErrors;

        static void Step(string key, Action a)
        {
            try { a(); }
            catch (Exception ex) { if (_extraErrors++ < 10) CoopPlugin.Error("host extras apply (" + key + ")", ex); }
        }
    }

    // ==================================================================== intercepts

    // ---- special visitors: host-only, seeded

    [HarmonyPatch(typeof(VisitorManager), nameof(VisitorManager.CreateVIP))]
    static class Sys_VIP
    {
        static bool Prefix(out HostOnly.St __state) { return HostOnly.Pre(out __state); }
        static void Postfix(HostOnly.St __state) { HostOnly.Post(__state, "visitor.vip", ""); }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    [HarmonyPatch(typeof(VisitorManager), nameof(VisitorManager.CreateInspection))]
    static class Sys_Inspection
    {
        static bool Prefix(out HostOnly.St __state) { return HostOnly.Pre(out __state); }
        static void Postfix(HostOnly.St __state) { HostOnly.Post(__state, "visitor.inspection", ""); }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    [HarmonyPatch(typeof(VisitorManager), nameof(VisitorManager.Start))]
    static class Sys_VisitorStart
    {
        static bool Prefix(out HostOnly.St __state) { return HostOnly.Pre(out __state); }
        static void Postfix(HostOnly.St __state, VisitorDefinitionID visitorDefinitionID)
        {
            HostOnly.Post(__state, "visitor.start", Sys.S(visitorDefinitionID.ID), new Sys.W().L(visitorDefinitionID.ID));
        }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    [HarmonyPatch(typeof(VisitorManager), nameof(VisitorManager.TryCreateParkPermanentInspection))]
    static class Sys_PermanentInspection
    {
        static bool Prefix(out HostOnly.St __state, ref bool __result) { if (HostOnly.Pre(out __state)) return true; __result = false; return false; }
        static void Postfix(HostOnly.St __state, int totalMonths, bool __result)
        {
            if (!__result) __state.Emit = false;
            HostOnly.Post(__state, "visitor.permanent", "", new Sys.W().I(totalMonths));
        }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    // ---- level-wide events

    [HarmonyPatch(typeof(LevelWideEventsManager), nameof(LevelWideEventsManager.Start))]
    static class Sys_EventStart
    {
        static bool Prefix(out HostOnly.St __state) { return HostOnly.Pre(out __state); }
        static void Postfix(HostOnly.St __state, LevelWideEventDefinition definition)
        {
            long id = GameIds.DefId(definition);
            HostOnly.Post(__state, "event.start", Sys.S(id), new Sys.W().L(id));
        }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    [HarmonyPatch(typeof(LevelWideEventsManager), nameof(LevelWideEventsManager.Stop))]
    static class Sys_EventStop
    {
        static bool Prefix(out HostOnly.St __state) { return HostOnly.Pre(out __state); }
        static void Postfix(HostOnly.St __state, LevelWideEventDefinition definition)
        {
            long id = GameIds.DefId(definition);
            HostOnly.Post(__state, "event.stop", Sys.S(id), new Sys.W().L(id));
        }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    // ---- animal adoption

    [HarmonyPatch(typeof(AnimalAdoptionManager), nameof(AnimalAdoptionManager.GenerateAdoption))]
    static class Sys_AdoptGenerate
    {
        static bool Prefix(out HostOnly.St __state, ref bool __result) { if (HostOnly.Pre(out __state)) return true; __result = false; return false; }
        static void Postfix(HostOnly.St __state, bool __result)
        {
            if (!__result) __state.Emit = false;
            HostOnly.Post(__state, "adopt.generate", "");
        }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    [HarmonyPatch(typeof(AnimalAdoptionManager), nameof(AnimalAdoptionManager.RegeneratePool))]
    static class Sys_AdoptPool
    {
        static bool Prefix(out HostOnly.St __state) { return HostOnly.Pre(out __state); }
        static void Postfix(HostOnly.St __state) { HostOnly.Post(__state, "adopt.pool", ""); }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    [HarmonyPatch(typeof(AnimalAdoptionManager), nameof(AnimalAdoptionManager.AdoptAnimal))]
    static class Sys_Adopt
    {
        static bool Prefix(AnimalAdoptionManager.AnimalAdoption adoption, out bool __state)
        {
            __state = false;
            if (adoption == null) return true;
            return Sys.RunOp(out __state, "adopt.animal", "def", Sys.S(adoption.DefinitionID.ID), "seed", Sys.S(adoption.Seed), "sex", Sys.S((int)adoption.Sex),
                "quality", Sys.S((int)adoption.Quality), "care", Sys.S(adoption.CarePoints), "advert", Sys.S(adoption.IsAdvert), "sick", Sys.S(adoption.IsSick));
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(AnimalAdoptionManager), nameof(AnimalAdoptionManager.RequestAdvert))]
    static class Sys_AdoptAdvert
    {
        static bool Prefix(ExhibitDefinition definition, ESex sex, int count)
        {
            if (definition == null) return true;
            return !Sys.Op("adopt.advert", "def", Sys.S(GameIds.DefId(definition)), "sex", Sys.S((int)sex), "count", Sys.S(count));
        }
    }

    /// <summary>The adoption menu does not call AnimalAdoptionManager.RequestAdvert: it has its own copy of the body
    /// (AnimalAdoptionMenu.Method_Private_Void_ExhibitDefinition_ESex_Int32_PDM_0 [asm 0x28b8380]: writes _advertDefinition,
    /// _advertGender, AdvertCount and _advertDuration, then pays the cost), reached through a delegate. Nothing in the game calls
    /// RequestAdvert [riprefs], so the hook above never fired and adverts stayed on the buyer's copy. Same op here.</summary>
    [HarmonyPatch(typeof(TPS.Game.UI.AnimalAdoptionMenu), nameof(TPS.Game.UI.AnimalAdoptionMenu.Method_Private_Void_ExhibitDefinition_ESex_Int32_PDM_0))]
    static class Sys_AdoptAdvertMenu
    {
        static bool Prefix(ExhibitDefinition definition, ESex sex, int count)
        {
            if (definition == null) return true;
            return !Sys.Op("adopt.advert", "def", Sys.S(GameIds.DefId(definition)), "sex", Sys.S((int)sex), "count", Sys.S(count));
        }
    }

    // ---- tours (the player's edits in the tour panel)

    [HarmonyPatch(typeof(Tour), nameof(Tour.ToggleExhibit))]
    static class Sys_TourToggle
    {
        static bool Prefix(Tour __instance, TPS.Core.Utils.ManagedEntityID exhibitID, ref bool __result, out bool __state)
        {
            if (MuseumSystems.TourEdit(__instance, "toggle", exhibitID.ID, false, out __state)) return true;
            __result = true; return false;
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(Tour), nameof(Tour.MoveExhibitUp))]
    static class Sys_TourUp
    {
        static bool Prefix(Tour __instance, TPS.Core.Utils.ManagedEntityID exhibitID, ref bool __result, out bool __state)
        {
            if (MuseumSystems.TourEdit(__instance, "up", exhibitID.ID, false, out __state)) return true;
            __result = true; return false;
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(Tour), nameof(Tour.MoveExhibitDown))]
    static class Sys_TourDown
    {
        static bool Prefix(Tour __instance, TPS.Core.Utils.ManagedEntityID exhibitID, ref bool __result, out bool __state)
        {
            if (MuseumSystems.TourEdit(__instance, "down", exhibitID.ID, false, out __state)) return true;
            __result = true; return false;
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(Tour), nameof(Tour.AllowStaffOnBreak))]
    static class Sys_TourBreak
    {
        static bool Prefix(Tour __instance, bool allowBreak, out bool __state) { return MuseumSystems.TourEdit(__instance, "break", 0, allowBreak, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(Tour), nameof(Tour.SetExpertPermission))]
    static class Sys_TourPerm
    {
        static bool Prefix(Tour __instance, QualificationDefinitionID permission, bool enabled, out bool __state)
        {
            return MuseumSystems.TourEdit(__instance, "perm", permission.ID, enabled, out __state);
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    /// <summary>The tour inspector's expert toggles. Tour.SetExpertPermission is a HashSet add/remove that the compiler inlined
    /// into this closure, so Sys_TourPerm never fires from the UI (it still covers the replay, which calls it directly).</summary>
    [HarmonyPatch(typeof(TPS.Game.UI.WidgetTourExpertPermissions.__c__DisplayClass6_0), nameof(TPS.Game.UI.WidgetTourExpertPermissions.__c__DisplayClass6_0._Set_b__0))]
    static class Sys_TourPermWidget
    {
        static bool Prefix(TPS.Game.UI.WidgetTourExpertPermissions.__c__DisplayClass6_0 __instance, bool set, out bool __state)
        {
            __state = false;
            try
            {
                var w = __instance.__4__this;
                var t = w != null ? w._tour : null;
                if (t == null) return true;
                return MuseumSystems.TourEdit(t, "perm", __instance.specialisation.ID, set, out __state);
            }
            catch (Exception ex) { CoopPlugin.Error("tour expert toggle", ex); return true; }
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    // ---- objectives: new objectives are picked on the host (GetNewConcurrentObjective is random); loads pass saveData

    /// <summary>The random pick of new level objectives. LevelObjectivesManager.AddObjective is no longer hooked: its
    /// ref Nullable&lt;ObjectiveSaveData&gt; parameter breaks the native trampoline and crashed every level load (live PC test).
    /// The random part is LevelObjectivesManager.OnUpdate filling an empty concurrent slot: GetNewConcurrentObjective(index)
    /// picks a definition, and when it is not null OnUpdate calls AddObjective(def, empty save) right away [asm 0x349f875].
    /// Host: a pick made inside OnUpdate goes out as objective.add with the id counter as it is now (AddObjective runs next, so
    /// this is the counter the objective is made with). Client: a pick inside OnUpdate returns null, so the slot stays empty and
    /// only the host's objective.add adds objectives this way. Other new objectives (prestige, end of act, raids, loans, plots,
    /// rewards) come from events every copy sees and now run on each copy [guess: deterministic]. Loads are untouched.</summary>
    [HarmonyPatch(typeof(LevelObjectivesManager), nameof(LevelObjectivesManager.OnUpdate))]
    static class Sys_ObjectiveUpdate
    {
        internal static int Depth;
        static void Prefix() { Depth++; }
        static void Finalizer() { if (Depth > 0) Depth--; }
    }

    [HarmonyPatch(typeof(LevelObjectivesManager), nameof(LevelObjectivesManager.GetNewConcurrentObjective))]
    static class Sys_ObjectivePick
    {
        static bool Prefix(ref ObjectiveDefinition __result)
        {
            if (Sys_ObjectiveUpdate.Depth == 0) return true;
            if (!DecisionHub.ClientLive || MuseumSystems.ObjectiveDispatch) return true;
            __result = null;
            return false;
        }
        static void Postfix(ObjectiveDefinition __result)
        {
            if (Sys_ObjectiveUpdate.Depth == 0 || !DecisionHub.HostLive || __result == null) return;
            try
            {
                long id = GameIds.DefId(__result);
                DecisionHub.Emit("objective.add", Sys.S(id), new Sys.W().L(id).L(GameIds.Next).ToArray());
            }
            catch (Exception ex) { CoopPlugin.Error("objective pick", ex); }
        }
    }
}
