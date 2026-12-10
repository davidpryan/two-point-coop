using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TH20.UI;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    // Ambulance emergencies (docs/BRIDGE.md, "Sim outcomes"). [IL] only.
    //   * The emergency itself is a challenge: created from the host's schedule or CreateNewChallenge decision with the host's random state
    //     (SimChallenges.cs), its counters copied from the host once a second (chstate), its end and reward the host's (chend).
    //   * Player dispatch (AmbulanceSelectionMenu assign / reassign / unassign) is a player action: DlcAction op=amb, item = the ambulance's
    //     room item NetId (player ambulances are keyed by their item; their journey ids are a per-process static counter), emerg =
    //     EmergencyKey (config + unique suffix; EmergencyID starts with a localised name), mode = AssignButtonMode. Host native + broadcast, client request; the replay runs the same three calls.
    //   * The patients a player ambulance brings back are the host's: CreateAmbulancePatients makes them on the host only (patient
    //     decisions), then "ambpat" names the ambulance item and the patients. A client keeps them hidden in the ambulance the way
    //     CreateAmbulancePatients does, and hands them to its own ambulance with that item when it reaches the emergency
    //     (CreateAmbulancePatients on a client returns them); an ambulance already on its way back takes them aboard at once; one that has
    //     unloaded (or never goes: its trip was futile on this copy) lets them out at the hospital, at once or after 120 s (AmbulanceLoads).
    //   * Rival departments' collections change only the emergency's counters: a client's rival collects nothing (the host's counts arrive
    //     in chstate). Rival ambulances still drive their routes on every copy (map only), and the rival league table is per copy.

    public sealed partial class GameBridge
    {
        static PlayerAmbulanceDepartment PlayerAmbulances()
        {
            var cm = Game.Level == null ? null : Game.Level.ChallengeManager;
            return cm == null ? null : cm.PlayerAmbulanceDepartment;
        }

        static PlayerAmbulance AmbulanceOfItem(RoomItem it)
        {
            var d = PlayerAmbulances();
            if (d == null || d.Ambulances == null || it == null) return null;
            return d.Ambulances.OfType<PlayerAmbulance>().FirstOrDefault(a => ReferenceEquals(a.AmbulanceItem, it));
        }

        static PlayerAmbulance AmbulanceOfJourney(int journey)
        {
            var d = PlayerAmbulances();
            if (d == null || d.Ambulances == null || journey < 0) return null;
            return d.Ambulances.OfType<PlayerAmbulance>().FirstOrDefault(a => a.ID == journey);
        }

        /// <summary>An emergency's name on every copy: config + the ChallengeManager's unique suffix. (EmergencyID itself starts with the
        /// config's localised name, which differs between players in different languages.)</summary>
        internal static string EmergencyKey(ChallengeAmbulanceEmergency em)
        {
            string id = em == null ? null : em.EmergencyID;
            if (string.IsNullOrEmpty(id)) return null;
            int us = id.LastIndexOf('_');
            return Defs.Name(em.Definition) + "#" + (us >= 0 ? id.Substring(us + 1) : id);
        }

        static ChallengeAmbulanceEmergency EmergencyById(string key)
        {
            var cm = Game.Level == null ? null : Game.Level.ChallengeManager;
            return cm == null || string.IsNullOrEmpty(key) ? null : cm.GetActiveChallengesOfType<ChallengeAmbulanceEmergency>().FirstOrDefault(e => EmergencyKey(e) == key);
        }

        // ---- dispatch (DlcAction op=amb) ---------------------------------------------------------------------------------------

        internal bool ApplyAmbulanceDispatch(PlayerAction a, out string refuse)
        {
            refuse = null;
            RoomItem it = Find<RoomItem>(a.Get("item"));
            PlayerAmbulance amb = AmbulanceOfItem(it);
            ChallengeAmbulanceEmergency em = EmergencyById(a.Get("emerg"));
            if (amb == null) { refuse = "unknown ambulance " + a.Get("item"); return false; }
            if (em == null) { refuse = "that emergency is over"; return false; }
            var mode = (AmbulanceSelectionMenu.AssignButtonMode)Inv.I(a.Get("mode"), -1);
            bool host = Role == CoopRole.Host;
            switch (mode)
            {
                case AmbulanceSelectionMenu.AssignButtonMode.Assign:
                    if (host && !amb.CanBeAssignedTo(em, false)) { refuse = "that ambulance cannot go there now"; return false; }
                    if (!host && amb.CurrentState != Ambulance.State.Idle)
                    {
                        // The host found it idle; here it is still busy (its trip back runs on this copy's clock). SetEmergency on a busy
                        // ambulance would replace the emergency it is serving mid-trip: queue it instead, it leaves when it is back.
                        if (ReferenceEquals(amb.AmbulanceEmergency, em)) return true;
                        amb.QueueNewEmergency(em);
                        Log.Write("BRIDGE sim: the host's dispatch of ambulance item net=" + a.Get("item") + " queued here (" + amb.CurrentState + ")");
                        return true;
                    }
                    em.AssignAmbulance(amb);
                    amb.BeginGettingReady();
                    return true;
                case AmbulanceSelectionMenu.AssignButtonMode.Reassign:
                    amb.QueueNewEmergency(em);
                    return true;
                case AmbulanceSelectionMenu.AssignButtonMode.Unassign:
                    amb.UnassignNowOrOnReturn(em);
                    return true;
                default: refuse = "bad dispatch mode " + a.Get("mode"); return false;
            }
        }

        // ---- the host's ambulance patients -------------------------------------------------------------------------------------

        // ambpat: ambulance item NetId, emergency id, n, patient NetIds
        internal void EmitAmbulancePatients(int journey, string emergencyId, List<Patient> patients)
        {
            PlayerAmbulance amb = AmbulanceOfJourney(journey);
            int item = amb == null ? 0 : Nid(amb.AmbulanceItem);
            if (item == 0 || patients == null) { Log.Write("BRIDGE sim: ambulance patients of journey " + journey + " not sent (no ambulance item)"); return; }
            var w = new W().I(item).S(emergencyId ?? "").I(patients.Count);
            foreach (Patient p in patients) w.I(Nid(p));
            SimGate.HostEmit(SimMoreDomains.AmbulancePatients, "p", w.ToArray());
        }

        void ApplyAmbulancePatientsDecision(byte[] payload)
        {
            var r = new R(payload);
            int item = r.I(); string emerg = r.S(); int n = r.I();
            var ids = new List<int>();
            for (int i = 0; i < n; i++) ids.Add(r.I());
            foreach (int id in ids) { Patient p = Find<Patient>(id); if (p != null) Board(p); }   // hidden aboard, as CreateAmbulancePatients leaves them
            PlayerAmbulance amb = AmbulanceOfItem(Find<RoomItem>(item));
            Ambulance.State st = amb == null ? Ambulance.State.Idle : amb.CurrentState;
            if (amb != null && st >= Ambulance.State.AtEmergency && st <= Ambulance.State.UnloadingStaff && amb.PatientsCollected != null)
            {
                foreach (int id in ids) { Patient p = Find<Patient>(id); if (p != null && !amb.PatientsCollected.Contains(p)) amb.PatientsCollected.Add(p); }
                Sim.Loads.Late += ids.Count;
                Log.Write("BRIDGE sim: " + ids.Count + " ambulance patients of the host taken aboard ambulance item net=" + item + " (already on its way back here)");
            }
            else if (amb != null && (st >= Ambulance.State.UnloadingPatients && st <= Ambulance.State.ReturnOrIdleDecision))
            {
                foreach (int id in ids) LetOut(Find<Patient>(id), amb);
                Log.Write("BRIDGE sim: " + ids.Count + " ambulance patients of the host let out at ambulance item net=" + item + " (it has unloaded here)");
            }
            else
            {
                Sim.Loads.Add(item, ids, Time.realtimeSinceStartup);
                Log.Write("BRIDGE sim: " + ids.Count + " ambulance patients of the host (emergency " + emerg + ") wait for ambulance item net=" + item + " (" + (amb == null ? "no such ambulance here" : st.ToString()) + ")");
            }
            Sim.Counters.Applied(SimMoreDomains.AmbulancePatients);
        }

        /// <summary>Client: CreateAmbulancePatients for this copy's ambulance (local journey id): the host's patients waiting for it.</summary>
        internal List<Patient> ClientAmbulancePatients(int journey)
        {
            var list = new List<Patient>();
            try
            {
                PlayerAmbulance amb = AmbulanceOfJourney(journey);
                int item = amb == null ? 0 : Ids.IdOf(amb.AmbulanceItem);
                if (item == 0) return list;
                foreach (int id in Sim.Loads.Take(item)) { Patient p = Find<Patient>(id); if (p != null) list.Add(p); }
                if (list.Count > 0) Log.Write("BRIDGE sim: ambulance item net=" + item + " picks up the host's " + list.Count + " patients");
            }
            catch (Exception ex) { Log.Error("ClientAmbulancePatients", ex); }
            return list;
        }

        /// <summary>Client, every frame: loads no ambulance of this copy came for are let out at the hospital.</summary>
        void SimLoadsTick(float now)
        {
            if (Sim.Loads.Count == 0) return;
            foreach (var kv in Sim.Loads.Expired(now))
            {
                PlayerAmbulance amb = AmbulanceOfItem(Find<RoomItem>(kv.Key));
                foreach (int id in kv.Value) LetOut(Find<Patient>(id), amb);
                Log.Write("BRIDGE sim: " + kv.Value.Count + " ambulance patients of the host let out (no ambulance came for them here)");
            }
        }

        /// <summary>What CreateAmbulancePatients does to a new ambulance patient: not selectable, no highlight, no icon, behaviour off.</summary>
        static void Board(Patient p)
        {
            if (p.GetComponent<DisableSelectionComponent>() != null) return;
            Refl.Call(p.AddComponent<DisableSelectionComponent>(), "InitializeComponent");   // internal to the game: what CreateAmbulancePatients calls
            Refl.Call(p.AddComponent<DisableHighlightComponent>(), "InitializeComponent");
            p.AddComponent<DisableStatusIconComponent>();
            p.EnableBehaviour(false);
        }

        /// <summary>What the ambulance's unloading does for one patient (PlayerAmbulance.ProcessUnloadingPatients + OnAnimationEndEvent),
        /// without the animation. The routing mirror and the entity frames bring it to the host's room and position.</summary>
        void LetOut(Patient p, PlayerAmbulance amb)
        {
            if (p == null || p.HasBeenDestroyed()) return;
            ApplyDepth++;
            try
            {
                p.CreateVisuals();
                if (amb != null && amb.AmbulanceItem != null) p.Position = amb.AmbulanceItem.WorldPosition;
                p.RemoveComponents<DisableSelectionComponent>();
                p.RemoveComponents<DisableHighlightComponent>();
                p.RemoveComponents<DisableStatusIconComponent>();
                p.SetArrivedAndDisembarked();
                p.ExcludeDiagnosisRoom(RoomDefinition.Type.GPOffice);
                p.EnableBehaviour(true);
                p.NavPath.PutBackInNavWorld();
                if (p.FullyDiagnosed()) p.SendToTreatmentRoom(p.Illness.GetTreatmentRoom(p, Game.Level.ResearchManager), true);
                else p.SendToNextDiagnosisRoom(3);
            }
            catch (Exception ex) { Log.Error("LetOut", ex); }
            finally { ApplyDepth--; }
        }
    }

    /// <summary>The dispatch row's assign / reassign / unassign button (the only UI path that sends a player ambulance). DlcAction op=amb.</summary>
    [HarmonyPatch] static class Bridge_AmbulanceDispatch
    {
        static MethodBase TargetMethod() { return P.Find(typeof(AmbulanceSelectionMenu), "OnRowAssignClicked"); }
        static bool Prefix(AmbulanceSelectionMenu __instance, RibbonDispatchRow row, AmbulanceSelectionMenu.AssignButtonMode mode)
        {
            try
            {
                if (!GameBridge.Active || !GameBridge.Instance.InLevel || row == null) return true;
                var em = Refl.Get(__instance, "_ambulanceEmergency") as ChallengeAmbulanceEmergency;
                var amb = row.Ambulance as PlayerAmbulance;
                if (em == null || amb == null || mode == AmbulanceSelectionMenu.AssignButtonMode.Inactive) return true;
                int item = GameBridge.Instance.Nid(amb.AmbulanceItem);
                if (item == 0) return true;
                return !GameBridge.Gate(ActionKind.DlcAction, Intercepts.Args("op", "amb", "item", Intercepts.S(item), "emerg", GameBridge.EmergencyKey(em), "mode", Intercepts.S((int)mode)));
            }
            catch (Exception ex) { Log.Error("Bridge_AmbulanceDispatch", ex); return true; }
        }
    }

    /// <summary>Host: the patients a player ambulance collected (created by the CreatePatient calls inside, each a patient decision) are
    /// named with the ambulance's item. The client half is Bridge_AmbulancePatients (Intercepts.cs): it returns the host's patients.</summary>
    [HarmonyPatch] static class Bridge_SimAmbulancePatientsReport
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "CreateAmbulancePatients"); }
        static void Postfix(List<Patient> __result, int ambulanceID, string emergencyID)
        {
            try { if (SimGate.HostReports && __result != null && __result.Count > 0) GameBridge.Instance.EmitAmbulancePatients(ambulanceID, emergencyID, __result); }
            catch (Exception ex) { Log.Error("Bridge_SimAmbulancePatientsReport", ex); }
        }
    }

    /// <summary>A rival ambulance collects patients at the scene: only the emergency's counters change, and those are the host's (chstate).</summary>
    [HarmonyPatch] static class Bridge_SimRivalCollects
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeAmbulanceEmergency), "RivalCollectsPatients"); }
        static bool Prefix(ref int __result)
        {
            if (!SimGate.ClientBlocks) return true;
            SimGate.Blocked("rivalcollect", "rival ambulance");
            __result = 0;
            return false;
        }
    }
}
