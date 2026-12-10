using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;
using TwoPointCoop.Core;

namespace TwoPointCoop.Mod.Bridge
{
    // Staff outcomes (docs/BRIDGE.md, "Sim outcomes"): resignations and staff challenges (demands) are host-owned; happiness, energy
    // and xp are mirrored through the entity frames (SimProps / ApplySimProps). [IL] only.

    public sealed partial class GameBridge
    {
        void ApplyResignDecision(byte[] payload)
        {
            int id = new R(payload).I();
            Staff s = Find<Staff>(id);
            if (s == null || s.CurrentMode == Staff.Mode.Resigned) { Sim.Counters.Skipped(SimDomains.Resign); return; }
            s.Resign();
            Sim.Counters.Applied(SimDomains.Resign);
            Log.Write("BRIDGE sim: staff net=" + id + " resigned (host)");
        }

        // staffch: definition, staff NetId
        void ApplyStaffChallengeDecision(byte[] payload)
        {
            var r = new R(payload);
            string def = r.S(); int id = r.I();
            Staff s = Find<Staff>(id);
            object mgr = Game.Level == null ? null : Refl.Get(Game.Level.LevelScriptManager, "_staffChallengeManager");
            if (s == null || mgr == null) { Sim.Counters.Skipped(SimDomains.StaffChallenge); Log.Write("BRIDGE sim: staff challenge " + def + " for net=" + id + ": staff or manager unknown here"); return; }
            var avail = Refl.Get(mgr, "_availableChallenges") as List<StaffChallengeDefinition>;
            StaffChallengeDefinition d = avail == null ? null : avail.FirstOrDefault(x => Defs.Name(x) == def);
            if (d == null) d = Defs.Find<StaffChallengeDefinition>(def) ?? Defs.Find<ObjectiveDefinition>(def) as StaffChallengeDefinition;
            if (d == null) { Sim.Counters.Skipped(SimDomains.StaffChallenge); Log.Write("BRIDGE sim: staff challenge " + def + " unknown here"); return; }
            if (Game.Level.LevelScriptManager.StaffChallenges.Any(c => ReferenceEquals(c.Staff, s) && ReferenceEquals(c.Definition, d))) { Sim.Counters.Skipped(SimDomains.StaffChallenge); return; }
            Refl.Method(mgr.GetType(), "OnChallengeStart", typeof(StaffChallengeDefinition), typeof(Staff)).Invoke(mgr, new object[] { d, s });
            Sim.Counters.Applied(SimDomains.StaffChallenge);
        }
    }

    /// <summary>Staff resignation (StaffChallengeResignation after an unmet demand, debug). Client: blocked; host: reported.</summary>
    [HarmonyPatch] static class Bridge_SimResign
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Staff), "Resign"); }
        static bool Prefix(Staff __instance, out bool __state)
        {
            __state = false;
            try
            {
                if (SimGate.HostReports) { __state = __instance.CurrentMode != Staff.Mode.Resigned && __instance.AttributesEnabled; return true; }
                if (!SimGate.ClientBlocks || GameBridge.Instance.Ids.IdOf(__instance) == 0) return true;
                SimGate.Blocked(SimDomains.Resign, "staff net=" + GameBridge.Instance.Ids.IdOf(__instance));
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimResign", ex); return true; }
        }
        static void Postfix(Staff __instance, bool __state)
        {
            try
            {
                // Resign() disables the attributes only when its mode change was accepted
                if (!__state || !SimGate.HostReports || __instance.AttributesEnabled) return;
                int id = GameBridge.Instance.Nid(__instance);
                if (id != 0) SimGate.HostEmit(SimDomains.Resign, "s", new W().I(id).ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_SimResign post", ex); }
        }
    }

    /// <summary>A new staff challenge (demand, training request...): the staff member and definition are rolled by each copy's
    /// StaffChallengeManager.GenerateChallenge. Client: blocked; host: reported, the client starts the same one.</summary>
    [HarmonyPatch] static class Bridge_SimStaffChallengeStart
    {
        static MethodBase TargetMethod() { return P.Find(typeof(StaffChallengeManager), "OnChallengeStart"); }
        static bool Prefix(StaffChallengeDefinition definition, Staff staff)
        {
            if (!SimGate.ClientBlocks) return true;
            SimGate.Blocked(SimDomains.StaffChallenge, Defs.Name(definition));
            return false;
        }
        static void Postfix(StaffChallengeDefinition definition, Staff staff)
        {
            try
            {
                if (!SimGate.HostReports || staff == null) return;
                int id = GameBridge.Instance.Nid(staff);
                string def = Defs.Name(definition);
                if (id != 0 && def != "") SimGate.HostEmit(SimDomains.StaffChallenge, def, new W().S(def).I(id).ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_SimStaffChallengeStart", ex); }
        }
    }
}
