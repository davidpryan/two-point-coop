using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TH20;
using HarmonyLib;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;

namespace TwoPointCoop.Mod.Bridge
{
    // DLC-only player actions (docs/FEATURES.md G15). Kind DlcAction, Args["op"]:
    //   elec: Off the Grid electricity allocation. type = ChallengeElectricity.ElectricityType name (Applicants | PatientFlow; Rooms follows
    //         open/close), value = ABSOLUTE number of units assigned. Host refuses when there is no active electricity challenge or not enough spare.
    //   amb:  ambulance dispatch (assign / reassign / unassign a player ambulance to an emergency), see Sim/SimEmergency.cs.
    //   pest: a client's shot at a mono-beast (pest = key, eid = host game id when the key is not known yet), see Sim/SimPests.cs.
    // Moving a queued patient to another room (CursorMovePatientToQueue) is the PatientOrder "queue" action (PatientOrders.cs).

    public sealed partial class GameBridge
    {
        static ChallengeElectricity ActiveElectricity()
        {
            var cm = Game.Level == null ? null : Game.Level.ChallengeManager; if (cm == null) return null;
            return cm.GetActiveChallengesOfType<ChallengeElectricity>().FirstOrDefault();
        }

        bool ApplyDlcAction(PlayerAction a, out string refuse)
        {
            refuse = null;
            if (a.Get("op") == "amb") return ApplyAmbulanceDispatch(a, out refuse);   // Sim/SimEmergency.cs
            if (a.Get("op") == "pest") return ApplyPestShot(a, out refuse);   // Sim/SimPests.cs
            if (a.Get("op") != "elec") { refuse = "unknown DLC op " + a.Get("op"); return false; }
            var ch = ActiveElectricity();
            if (ch == null) { refuse = "no electricity challenge is running"; return false; }
            ChallengeElectricity.ElectricityType type;
            try { type = (ChallengeElectricity.ElectricityType)Enum.Parse(typeof(ChallengeElectricity.ElectricityType), a.Get("type")); }
            catch (Exception) { refuse = "bad electricity type " + a.Get("type"); return false; }
            if (type == ChallengeElectricity.ElectricityType.Rooms) { refuse = "room electricity follows open/close"; return false; }
            int target = Inv.I(a.Get("value"), -1);
            int cur = ch.GetElectricityAllocation(type);
            if (target < 0) { refuse = "bad value"; return false; }
            if (Role == Core.Coop.Role.Host && target - cur > ch.TotalElectricity - ch.AllocatedElectricity) { refuse = "not enough spare electricity"; return false; }
            for (int i = 0; i < 256 && ch.GetElectricityAllocation(type) < target; i++) if (!ch.IncrementAllocation(type)) break;
            for (int i = 0; i < 256 && ch.GetElectricityAllocation(type) > target; i++) if (!ch.DecrementAllocation(type)) break;
            return true;
        }

        void DlcDigest(IDictionary<string, string> d)
        {
            var ch = ActiveElectricity(); if (ch == null) return;
            d["world.electricity"] = Inv.S(ch.GetElectricityAllocation(ChallengeElectricity.ElectricityType.Applicants)) + "/" + Inv.S(ch.GetElectricityAllocation(ChallengeElectricity.ElectricityType.PatientFlow))
                + "/" + Inv.S(ch.GetElectricityAllocation(ChallengeElectricity.ElectricityType.Rooms)) + "/" + Inv.S(ch.TotalElectricity);   // rooms follow open/close, the total follows generators (S25-D5)
        }
    }

    static class ElectricityGate
    {
        public static bool Raise(ChallengeElectricity ch, ChallengeElectricity.ElectricityType type, int delta)
        {
            try
            {
                if (type == ChallengeElectricity.ElectricityType.Rooms || !GameBridge.Active || !GameBridge.Instance.InLevel) return false;
                int cur = ch.GetElectricityAllocation(type);
                string key = "elec." + type;
                int from = GameBridge.StepBase(key, cur);   // quick clicks: one unit each (the absolute target already sent is the base)
                bool can = delta > 0 ? ch.TotalElectricity - ch.AllocatedElectricity - (from - cur) > 0 : from > 0;
                if (!can) return from != cur;   // the game refuses (nothing to share); while a target travels, never change it locally
                bool blocked = GameBridge.Gate(ActionKind.DlcAction, Intercepts.Args("op", "elec", "type", type.ToString(), "value", Intercepts.S(from + delta)));
                if (blocked) GameBridge.StepSent(key, from + delta);
                return blocked;
            }
            catch (Exception ex) { Log.Error("ElectricityGate", ex); return false; }
        }
    }

    [HarmonyPatch] static class Bridge_ElectricityIncrement
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeElectricity), "IncrementAllocation"); }
        static bool Prefix(ChallengeElectricity __instance, ChallengeElectricity.ElectricityType type, ref bool __result)
        {
            if (!ElectricityGate.Raise(__instance, type, 1)) return true;
            __result = false; return false;
        }
    }

    [HarmonyPatch] static class Bridge_ElectricityDecrement
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeElectricity), "DecrementAllocation"); }
        static bool Prefix(ChallengeElectricity __instance, ChallengeElectricity.ElectricityType type, ref bool __result)
        {
            if (!ElectricityGate.Raise(__instance, type, -1)) return true;
            __result = false; return false;
        }
    }
}
