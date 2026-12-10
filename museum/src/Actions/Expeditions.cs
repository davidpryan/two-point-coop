using System;
using System.Collections.Generic;
using HarmonyLib;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Expeditions: launch, dilemma answers, and the host's random outcomes (dilemma pick, reward pick).
    /// An expedition is named by its POI definition id [IL: ExpeditionManager.TryGetExpeditionForLocation(WorldMapLocationPOIDefinition)].
    ///
    /// Actions:
    ///   op exped.start: loc (WorldMapLocationDefinition id), poi (POI definition id), item (GameItemInstanceID), approach, cargo,
    ///                   exhibit (ExhibitDefinitionID), type, staff (comma list of host staff ids, one per AssignedStaff slot, 0 = empty)
    ///                                                              (ExpeditionManager.AddExpedition)
    ///   op exped.dilemma: poi, choice                              (Expedition.SetDilemmaChoice)
    /// Decisions:
    ///   exped.dilemma: poi, host Random seed, chosen dilemma id    (ExpeditionManager.ChooseDilemma)
    ///   exped.reward: poi, host Random seed, reward id             (ExpeditionManager.SelectReward)
    /// Both are called by each copy's own expedition sim at about the same game time. A client that reaches the call after the
    /// host's decision arrived runs it under the host's Random state (same pick [guess]); one that gets there first runs it
    /// locally, and for dilemmas the host's id then overwrites Expedition.DilemmaID. Reward picks that ran first are only logged.</summary>
    public static class Expeditions
    {
        public static void Register()
        {
            ActionRegistry.OnOp("exped.start", Sys.H(ApplyStart));
            ActionRegistry.OnOp("exped.dilemma", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                var e = Find(Sys.L(a.Get("poi")), out refuse);
                if (e == null) return false;
                e.SetDilemmaChoice(Sys.I(a.Get("choice")));
                return true;
            }));
            DecisionHub.On("exped.dilemma", OnDilemmaDecision);
            DecisionHub.On("exped.reward", OnRewardDecision);
        }

        internal static Expedition Find(long poiDefId, out string refuse)
        {
            refuse = null;
            var em = ExpeditionManager.Instance;
            var def = Sys.Def<WorldMapLocationPOIDefinition>(poiDefId);
            Expedition e;
            if (em != null && def != null && em.TryGetExpeditionForLocation(def, out e) && e != null) return e;
            refuse = "no expedition at that location";
            return null;
        }

        static bool ApplyStart(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var em = ExpeditionManager.Instance;
            var wm = WorldMap.Instance;
            var loc = Sys.Def<WorldMapLocationDefinition>(Sys.L(a.Get("loc")));
            WorldMapLocationPOI poi = null;
            if (em == null || wm == null || loc == null || !wm.GetWorldMapLocationPOI(new WorldMapLocationPOIDefinitionID(Sys.L(a.Get("poi"))), out poi) || poi == null)
            { refuse = "unknown expedition location"; return false; }
            Expedition existing;
            if (!replay && em.TryGetExpeditionForLocation(poi, out existing) && existing != null) { refuse = "an expedition is already there"; return false; }
            var s = new ExpeditionSettings(loc, poi, new GameItemInstanceID(Sys.L(a.Get("item"))));
            s.Approach = (EExpeditionApproach)Sys.I(a.Get("approach"));
            s.CargoModule = new ExpeditionBonusModuleID(Sys.L(a.Get("cargo")));
            s.ChosenExhibit = new ExhibitDefinitionID(Sys.L(a.Get("exhibit")));
            s.ExpeditionType = (EExpeditionType)Sys.I(a.Get("type"));
            var ids = a.Get("staff").Split(new[] { ',' }, StringSplitOptions.None);
            var slots = s.AssignedStaff;
            if (slots != null)
                for (int i = 0; i < slots.Length && i < ids.Length; i++)
                {
                    long host = Sys.L(ids[i]);
                    if (host == 0 || slots[i] == null) continue;
                    var st = Sys.Staff(host);
                    if (st == null) { refuse = "an assigned staff member is gone"; if (!replay) return false; continue; }
                    slots[i].Staff = new StaffInstanceID(Sys.IdOf(st));
                }
            em.AddExpedition(s);
            return true;
        }

        // ---- host outcomes

        static readonly Dictionary<long, byte[]> _dilemmaSeed = new Dictionary<long, byte[]>();
        static readonly Dictionary<long, byte[]> _rewardSeed = new Dictionary<long, byte[]>();
        internal static readonly HashSet<long> RanLocally = new HashSet<long>();
        internal static readonly Dictionary<long, long> LastDilemma = new Dictionary<long, long>();

        static void OnDilemmaDecision(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            long poi = r.L(); byte[] seed = new Sys.W().I(r.I()).I(r.I()).I(r.I()).I(r.I()).ToArray(); long dilemma = r.L();
            if (RanLocally.Remove(poi))
            {
                string why;
                var e = Find(poi, out why);
                if (e != null && e.DilemmaID.ID != dilemma) { e.DilemmaID = new ExpeditionDilemmaID(dilemma); CoopPlugin.Say("[coop] expedition " + poi + ": dilemma set to the host's " + dilemma); }
                return;
            }
            _dilemmaSeed[poi] = seed;
        }

        static void OnRewardDecision(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            long poi = r.L(); byte[] seed = new Sys.W().I(r.I()).I(r.I()).I(r.I()).I(r.I()).ToArray(); long reward = r.L();
            if (RanLocally.Remove(-poi)) { CoopPlugin.Say("[coop] expedition " + poi + ": reward picked locally before the host's (" + reward + ")"); return; }
            _rewardSeed[poi] = seed;
        }

        /// <summary>Client prefix: swap in the host's Random state if its decision is here. Returns the state to restore.</summary>
        internal static byte[] UseSeed(bool reward, long poi)
        {
            var map = reward ? _rewardSeed : _dilemmaSeed;
            byte[] seed;
            if (!map.TryGetValue(poi, out seed)) { RanLocally.Add(reward ? -poi : poi); return null; }
            map.Remove(poi);
            byte[] saved = HostOnly.Seed();
            HostOnly.SetSeed(seed);
            return saved;
        }
    }

    [HarmonyPatch(typeof(ExpeditionManager), nameof(ExpeditionManager.AddExpedition))]
    static class Exp_Add
    {
        static bool Prefix(ExpeditionSettings settings, out bool __state)
        {
            __state = false;
            if (settings == null) return true;
            try
            {
                var poi = settings.POI;
                var staff = new List<string>();
                var slots = settings.AssignedStaff;
                if (slots != null) for (int i = 0; i < slots.Length; i++) staff.Add(slots[i] != null ? Sys.S(StaffIds.Host(slots[i].Staff.ID)) : "0");
                return Sys.RunOp(out __state, "exped.start",
                    "loc", Sys.S(Sys.DefId(settings.Location)), "poi", Sys.S(poi != null ? Sys.DefId(poi.Definition) : 0), "item", Sys.S(settings.ItemID.ID),
                    "approach", Sys.S((int)settings.Approach), "cargo", Sys.S(settings.CargoModule.ID), "exhibit", Sys.S(settings.ChosenExhibit.ID),
                    "type", Sys.S((int)settings.ExpeditionType), "staff", string.Join(",", staff));
            }
            catch (Exception ex) { CoopPlugin.Error("expedition start intercept", ex); return true; }
        }
        static void Postfix(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(ExpeditionManager), nameof(ExpeditionManager.RemoveExpedition))]
    static class Exp_Removed
    {
        static void Postfix(Expedition expedition)
        {
            try { if (expedition != null && expedition.POI != null) Expeditions.LastDilemma.Remove(Sys.DefId(expedition.POI)); } catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Expedition), nameof(Expedition.SetDilemmaChoice))]
    static class Exp_Dilemma
    {
        static bool Prefix(Expedition __instance, int choiceIndex)
        {
            if (__instance.POI == null) return true;
            return !Sys.Op("exped.dilemma", "poi", Sys.S(Sys.DefId(__instance.POI)), "choice", Sys.S(choiceIndex));
        }
    }

    [HarmonyPatch(typeof(ExpeditionManager), nameof(ExpeditionManager.ChooseDilemma))]
    static class Exp_ChooseDilemma
    {
        static void Prefix(WorldMapLocationPOIDefinition definition, out byte[] __state)
        {
            __state = null;
            long poi = Sys.DefId(definition);
            if (DecisionHub.HostLive) { __state = HostOnly.Seed(); return; }
            if (!DecisionHub.BlockLocal) return;
            __state = Expeditions.UseSeed(false, poi);
        }
        static void Postfix(WorldMapLocationPOIDefinition definition, ExpeditionDilemmaID __result, byte[] __state)
        {
            if (__state == null) return;
            if (DecisionHub.HostLive)
            {
                long last;   // UpdateDilemma may ask again for the same expedition: announce changes only
                if (Expeditions.LastDilemma.TryGetValue(Sys.DefId(definition), out last) && last == __result.ID) return;
                Expeditions.LastDilemma[Sys.DefId(definition)] = __result.ID;
                var w = new Sys.W().L(Sys.DefId(definition));
                var r = new Sys.R(__state); w.I(r.I()).I(r.I()).I(r.I()).I(r.I());
                DecisionHub.Emit("exped.dilemma", Sys.S(Sys.DefId(definition)), w.L(__result.ID).ToArray());
                return;
            }
            HostOnly.SetSeed(__state);   // give the client its own Random state back
        }
    }

    [HarmonyPatch(typeof(ExpeditionManager), nameof(ExpeditionManager.SelectReward))]
    static class Exp_SelectReward
    {
        static void Prefix(WorldMapLocationPOI poi, out byte[] __state)
        {
            __state = null;
            long id = poi != null ? Sys.DefId(poi.Definition) : 0;
            if (DecisionHub.HostLive) { __state = HostOnly.Seed(); return; }
            if (!DecisionHub.BlockLocal || id == 0) return;
            __state = Expeditions.UseSeed(true, id);
        }
        static void Postfix(WorldMapLocationPOI poi, IExpeditionRewardInstance __result, byte[] __state)
        {
            if (__state == null) return;
            long id = poi != null ? Sys.DefId(poi.Definition) : 0;
            if (DecisionHub.HostLive)
            {
                var w = new Sys.W().L(id);
                var r = new Sys.R(__state); w.I(r.I()).I(r.I()).I(r.I()).I(r.I());
                long rid = 0;
                try { if (__result != null) rid = __result.RewardID; } catch (Exception) { }
                DecisionHub.Emit("exped.reward", Sys.S(id), w.L(rid).ToArray());
                return;
            }
            HostOnly.SetSeed(__state);
        }
    }
}
