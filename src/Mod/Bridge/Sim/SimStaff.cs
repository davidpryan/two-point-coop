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
            Log.Write("BRIDGE sim: staff challenge " + def + " for net=" + id + " started (host)");   // Sweep 21: pins an s<staff> one copy lacks
        }
    }

    // ---- resignation threats --------------------------------------------------------------------------------------------
    //
    // A resignation threat (StaffChallengeResignation, "r<staff>:<def>") was made by each copy's own WorkLifeBalanceManager
    // .UpdateResignations (GameTime.time since this copy's last one, this copy's happiness order), and it starts when this copy's
    // warning letter is removed (time-out or click). Only its end was the host's. PC run 263 (random-long, bad link): the client's
    // threat for doctor 168 ran ahead (its own Failed blocked 5 times) while the host's had not started; slow.objectives client 3,
    // host 2 for over 30 s, a resync. Now the host makes it and starts it: "rthreat" subject "new" (staff, definition) creates it
    // on the client (AddComponent + Setup, as the game does) and "start" (staff) starts it there; a client's own UpdateResignations
    // and its own Start of a threat are blocked.

    internal static class ThreatDomain { public const string Name = "rthreat"; }

    public sealed partial class GameBridge
    {
        internal void EmitThreat(string which, Staff s, ObjectiveDefinition def)
        {
            int id = Nid(s);
            if (id == 0) return;
            SimGate.HostEmit(ThreatDomain.Name, which, new W().S(which).I(id).S(Defs.Name(def)).ToArray());
            Log.Write("BRIDGE sim: resignation threat " + which + " for staff net=" + id + " (sent)");
        }

        // rthreat: "new"/"start", staff NetId, objective definition
        void ApplyThreatDecision(byte[] payload)
        {
            var r = new R(payload);
            string which = r.S(); int id = r.I(); string def = r.S();
            Staff s = Find<Staff>(id);
            var comp = s == null ? null : s.GetComponent<StaffThreatingToLeaveComponent>();
            if (which == "new")
            {
                var od = Defs.Find<ObjectiveDefinition>(def);
                if (s == null || od == null || comp != null) { Sim.Counters.Skipped(ThreatDomain.Name); Log.Write("BRIDGE sim: resignation threat for net=" + id + " skipped (" + (s == null ? "no such staff" : od == null ? "definition " + def + " unknown" : "already threatening") + ")"); return; }
                s.AddComponent<StaffThreatingToLeaveComponent>().Setup(od);
                var wl = Game.Level.WorkLifeBalanceManager;
                var waiting = wl == null ? null : Refl.Get(wl, "_staffThreatingToLeave") as List<Staff>;
                if (waiting != null) waiting.Remove(s);   // as the host's UpdateResignations did
                Sim.Counters.Applied(ThreatDomain.Name);
                Log.Write("BRIDGE sim: staff net=" + id + " threatens to resign (host)");
                return;
            }
            StaffChallengeResignation ch = comp == null ? null : comp.Challenge;
            if (ch == null || ch.State != Objective.ObjectiveState.Unstarted) { Sim.Counters.Skipped(ThreatDomain.Name); Log.Write("BRIDGE sim: resignation threat start for net=" + id + " skipped (" + (ch == null ? "no threat here" : ch.State.ToString()) + ")"); return; }
            // its warning letter still up here: removing it starts the threat (OnNotificationRemoved), as on the host
            var intro = Refl.Get(ch, "_introMessage") as NotificationMessage;
            if (intro != null) Game.Level.Notifications.Remove(intro);
            if (ch.State == Objective.ObjectiveState.Unstarted) ch.Start();
            Sim.Counters.Applied(ThreatDomain.Name);
            Log.Write("BRIDGE sim: resignation threat for staff net=" + id + " started (host)");
        }
    }

    /// <summary>WorkLifeBalanceManager.UpdateResignations picks the next unhappy staff member to threaten resignation. Client: blocked (the
    /// host's "rthreat new" makes the threat); host: StaffThreatingToLeaveComponent.Setup reports it.</summary>
    [HarmonyPatch] static class Bridge_SimThreatPick
    {
        static MethodBase TargetMethod() { return P.Find(typeof(WorkLifeBalanceManager), "UpdateResignations"); }
        static bool Prefix() { return !SimGate.ClientBlocks; }
    }

    [HarmonyPatch] static class Bridge_SimThreatNew
    {
        static MethodBase TargetMethod() { return P.Find(typeof(StaffThreatingToLeaveComponent), "Setup"); }
        static void Postfix(StaffThreatingToLeaveComponent __instance, ObjectiveDefinition definition)
        {
            try
            {
                var ch = __instance.Challenge;
                if (!SimGate.HostReports || ch == null || ch.Staff == null) return;
                GameBridge.Instance.EmitThreat("new", ch.Staff, definition);
            }
            catch (Exception ex) { Log.Error("Bridge_SimThreatNew", ex); }
        }
    }

    /// <summary>Objective.Start of a resignation threat (its warning letter was removed). Client: blocked unless the host's "rthreat start"
    /// is applying; host: reported. Other objectives pass untouched.</summary>
    [HarmonyPatch] static class Bridge_SimThreatStart
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Objective), "Start"); }
        static bool Prefix(Objective __instance, out bool __state)
        {
            __state = false;
            try
            {
                var rs = __instance as StaffChallengeResignation;
                if (rs == null) return true;
                if (SimGate.HostReports) { __state = rs.State == Objective.ObjectiveState.Unstarted; return true; }
                if (!SimGate.ClientBlocks || rs.Staff == null || GameBridge.Instance.Ids.IdOf(rs.Staff) == 0) return true;
                SimGate.Blocked(ThreatDomain.Name, "start, staff net=" + GameBridge.Instance.Ids.IdOf(rs.Staff));
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimThreatStart", ex); return true; }
        }
        static void Postfix(Objective __instance, bool __state)
        {
            try
            {
                var rs = __instance as StaffChallengeResignation;
                if (!__state || rs == null || !SimGate.HostReports || rs.Staff == null) return;
                GameBridge.Instance.EmitThreat("start", rs.Staff, rs.Definition);
            }
            catch (Exception ex) { Log.Error("Bridge_SimThreatStart post", ex); }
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
                if (id != 0 && def != "") { SimGate.HostEmit(SimDomains.StaffChallenge, def, new W().S(def).I(id).ToArray()); Log.Write("BRIDGE sim: staff challenge " + def + " for net=" + id + " (sent)"); }
            }
            catch (Exception ex) { Log.Error("Bridge_SimStaffChallengeStart", ex); }
        }
    }
}
