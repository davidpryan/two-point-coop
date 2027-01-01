using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    // Patient lifecycle outcomes (docs/BRIDGE.md, "Sim outcomes"): treatment result, death, rage quit, send home, departures, ghosts,
    // vaccination. [IL] only.

    public sealed partial class GameBridge
    {
        // ---- treatment ---------------------------------------------------------------------------------------------------

        // ptreat: patient NetId, outcome (Treatment.Outcome as int)
        internal void EmitTreatment(Patient p, Treatment.Outcome o)
        {
            int id = Nid(p); if (id == 0) return;
            SimGate.HostEmit(SimDomains.Treat, "p", new W().I(id).I((int)o).ToArray());
        }

        void ApplyTreatDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(), outcome = r.I();
            TreatFix fix = Sim.Treatments.OnHost(id, outcome, GameTime.time);   // the arrival time: SimTreatFlow.cs FreshHostOutcome (S32-1)
            Patient p = Find<Patient>(id);
            if (p == null) { Sim.Counters.Skipped(SimDomains.Treat); return; }
            Sim.Counters.Applied(SimDomains.Treat);
            if (fix == TreatFix.SetPending)
            {
                if (p.TreatmentOutcome == Treatment.Outcome.Unknown)
                {
                    p.PendingTreatmentOutcome = (Treatment.Outcome)outcome;
                    SetTreatmentAnimation(p, outcome);
                }
                return;
            }
            CorrectTreatment(p, id, fix, outcome);
        }

        /// <summary>Client (S32-2): the game's setup roll also put its outcome in the "TreatmentOutcome" animation variable of the
        /// patient's and the staff's interactions (SetupStaffPatientInteraction). Put the host's there too: as a pending variable (used
        /// when the interaction starts) and, when the interaction has started, on the animators that have that parameter.</summary>
        void SetTreatmentAnimation(Patient p, int outcome)
        {
            try
            {
                ObjectInteraction pi = p.Interaction ?? p.ReservedInteraction;
                if (pi == null) return;
                RoomItem item = pi.ParentRoomItem;
                SetInteractionOutcome(pi, p, outcome);
                if (item == null) return;
                Room room = item.OwningRoom;
                List<Staff> staff = room == null ? null : room.StaffWorkingInRoom;
                if (staff == null) return;
                foreach (Staff s in staff)
                {
                    ObjectInteraction si = s == null ? null : (s.Interaction ?? s.ReservedInteraction);
                    if (si != null && ReferenceEquals(si.ParentRoomItem, item)) SetInteractionOutcome(si, s, outcome);
                }
            }
            catch (Exception ex) { Log.Error("SetTreatmentAnimation", ex); }
        }

        static void SetInteractionOutcome(ObjectInteraction oi, Character c, int outcome)
        {
            oi.AddPendingVariable("TreatmentOutcome", outcome);
            if (!ReferenceEquals(c.Interaction, oi)) return;   // not started yet: the pending variable is applied when it starts
            SetAnimatorOutcome(c.Animator, outcome);
            if (oi.ParentRoomItem != null && oi.ParentRoomItem.Visual != null) SetAnimatorOutcome(oi.ParentRoomItem.Visual.Animator, outcome);
        }

        static void SetAnimatorOutcome(Animator a, int outcome)
        {
            if (a != null && a.HasParameter("TreatmentOutcome")) a.SetInteger("TreatmentOutcome", outcome);
        }

        /// <summary>The local treatment ended with another outcome than the host's: make it the host's.</summary>
        internal void CorrectTreatment(Patient p, int id, TreatFix fix, int host)
        {
            if (fix == TreatFix.None) return;
            var ho = (Treatment.Outcome)host;
            ApplyDepth++;
            try
            {
                Refl.SetProp(p, "TreatmentOutcome", ho);
                switch (fix)
                {
                    case TreatFix.Kill:
                        if (!p.IsThinkingAboutDying() && p.CurrentMode != Patient.Mode.Dead) Refl.Call(p, "Death");
                        break;
                    case TreatFix.Survive:
                        if (p.CurrentMode == Patient.Mode.Dead) { Log.Write("BRIDGE sim: patient net=" + id + " already dead here but survived on the host (left as is; the host's despawn removes it)"); break; }
                        if (p.IsThinkingAboutDying()) { p.CancelModeChange(); p.GetAttributes().Enabled = true; }
                        p.LeaveHospital(ho == Treatment.Outcome.Cured ? Character.ReasonForLeavingHospital.Cured : Character.ReasonForLeavingHospital.IneffectiveTreatment);
                        break;
                    case TreatFix.Relabel:
                        Refl.SetProp(p, "ReasonForLeaving", ho == Treatment.Outcome.Cured ? Character.ReasonForLeavingHospital.Cured : Character.ReasonForLeavingHospital.IneffectiveTreatment);
                        break;
                }
                Log.Write("BRIDGE sim: patient net=" + id + " treatment corrected to the host's " + TreatOutcome.Name(host) + " (" + fix + ")");
            }
            catch (Exception ex) { Log.Error("CorrectTreatment", ex); }
            finally { ApplyDepth--; }
        }

        // ---- death, rage quit ---------------------------------------------------------------------------------------------

        internal static bool Dying(Patient p) { return p.CurrentMode == Patient.Mode.Dead || p.IsThinkingAboutDying(); }
        internal static bool Quitting(Patient p) { return p.CurrentMode == Patient.Mode.RageQuit || p.IsThinkingAboutRageQuitting(); }

        void ApplyPatientModeDecision(byte[] payload, bool death)
        {
            int id = new R(payload).I();
            string dom = death ? SimDomains.Death : SimDomains.RageQuit;
            Patient p = Find<Patient>(id);
            if (p == null || Sim.Departures.IsParked(id) || (death ? Dying(p) : Quitting(p))) { Sim.Counters.Skipped(dom); return; }
            if (death) Refl.Call(p, "Death"); else p.RageQuit();
            Sim.Counters.Applied(dom);
        }

        // ---- send home, vaccinate (player actions) ---------------------------------------------------------------------

        bool ApplySendHome(PlayerAction a, out string refuse)
        {
            refuse = null;
            Patient p = Find<Patient>(a.Get("patient"));
            if (p == null) { refuse = "unknown patient " + a.Get("patient"); return false; }
            if (Role == CoopRole.Host)
            {
                // S39-I1: a send-home the game would ignore here (dying / storming out pending, dead, already sent) is refused, not
                // broadcast: a client whose patient is not dying yet would send it home on that copy only
                string why = SendHomeRefusal(p);
                if (why != null) { refuse = why; return false; }
            }
            p.SendHome();
            return true;
        }

        /// <summary>Why the game's Patient.SendHome would do nothing for this patient now; null when it takes (SendHomeRule).</summary>
        internal static string SendHomeRefusal(Patient p)
        {
            object pending = null;
            try { pending = Refl.Get(p, "_modeChange"); } catch (Exception) { }
            return SendHomeRule.Refusal((int)p.CurrentMode, pending == null ? "" : pending.GetType().Name);
        }

        /// <summary>Host: whether a Vaccinate the game would ignore (already vaccinated, or a character the epidemic never
        /// vaccinates) must be refused instead of broadcast (S39-I2). Null when it takes.</summary>
        internal static string VaccinateRefusal(ChallengeEpidemic ep, Character c)
        {
            if (ChallengeEpidemic.CharacterCantBeVaccinated(c)) return "that character cannot be vaccinated";
            if (ep.IsVaccinated(c)) return "already vaccinated";
            return null;
        }

        bool ApplyVaccinate(PlayerAction a, out string refuse)
        {
            refuse = null;
            Character c = Find<Character>(a.Get("char"));
            if (c == null) { refuse = "unknown character " + a.Get("char"); return false; }
            // the running epidemic, not one that ended and waits for its debrief answer (it stays in the list with no vaccines left)
            var eps = Game.Level.LevelScriptManager.ActiveObjectives.OfType<ChallengeEpidemic>().ToList();
            ChallengeEpidemic ep = eps.FirstOrDefault(e => e.State != Objective.ObjectiveState.Finished) ?? eps.FirstOrDefault();
            if (ep == null) { refuse = "no epidemic is running"; return false; }
            if (Role == CoopRole.Host && !ep.VaccinesAvailable()) { refuse = "no vaccines left"; return false; }
            if (Role == CoopRole.Host) { refuse = VaccinateRefusal(ep, c); if (refuse != null) return false; }
            ep.VaccinateCharacter(c);
            return true;
        }

        // ---- departures (client parking) --------------------------------------------------------------------------------

        /// <summary>Client: the local sim removed a host-numbered character the host still has. Hide it and stop its behaviour until the
        /// host's despawn arrives (ApplyDespawnDecision), so patient counts follow the host's stream.</summary>
        internal void Park(Character c, int id, string why)
        {
            if (!Sim.Departures.Park(id, Time.realtimeSinceStartup, why)) return;
            Sim.Parked[id] = c;
            Sim.Counters.Blocked("depart");
            try { c.EnableBehaviour(false); } catch (Exception ex) { Log.Error("Park behaviour", ex); }
            try { if (c.Visual != null) c.Visual.SetActive(false); } catch (Exception ex) { Log.Error("Park visual", ex); }
            if (Sim.Counters.Count("depart", 0) <= 5) Log.Write("BRIDGE sim: net=" + id + " left here first (" + why + "); parked until the host's despawn");
        }

        /// <summary>Client: give up waiting for a parked character and remove it locally.</summary>
        /// <param name="hostHasIt">the host's frames still list it: the next frame recreates it, with the identity and spawn seed kept
        /// here, as the same stream patient (not a fresh frame-made one with a new look and name)</param>
        internal void ReleaseParked(int id, string why, bool hostHasIt = false)
        {
            Character c;
            if (!Sim.Parked.TryGetValue(id, out c)) c = Find<Character>(id);
            Sim.Parked.Remove(id);
            Ids.Remove(id);
            Sim.Treatments.Forget(id); Sim.Routes.Forget(id); TreatFlowForget(id);   // the books are per patient and would only grow
            byte[] seed; Sim.SpawnSeeds.TryGetValue(id, out seed); Sim.SpawnSeeds.Remove(id);
            var pt = c as Patient;
            if (hostHasIt && pt != null)
            {
                try
                {
                    CharacterName n = pt.CharacterName;
                    Sim.Returning[id] = new ReturningPatient { Sex = (int)pt.Gender, First = n.FirstName.Term ?? "", Last = n.LastName.Term ?? "", User = n.GetUserSpecifiedName() ?? "", Seed = seed };
                }
                catch (Exception ex) { Log.Error("ReleaseParked identity", ex); }
            }
            if (c == null || Game.Level == null) return;
            ApplyDepth++;
            try { Game.Level.CharacterManager.DestroyCharacter(c); }
            catch (Exception ex) { Log.Error("ReleaseParked", ex); }
            finally { ApplyDepth--; }
            Log.Write("BRIDGE sim: parked net=" + id + " removed locally (" + why + ")");
        }

        /// <summary>Client: a parked character the host's frames still list after the park limit: turn its behaviour and visual back on
        /// where the host has it, keeping its state (S29-P4). If its own sim removes it again it is parked again. False when it is gone.</summary>
        internal bool UnparkInPlace(int id, Vector3 pos, string why)
        {
            Character c;
            if (!Sim.Parked.TryGetValue(id, out c)) c = Find<Character>(id);
            if (c == null || c.HasBeenDestroyed() || Game.Level == null) return false;
            // only a patient parked mid-visit comes back in place: one that already walked out, was sent home or died here keeps that
            // mode, is never snapped again (KeepLocalWalk) and would stand frozen or park again; recreate it as before (S30-1)
            var pt = c as Patient;
            if (pt != null) { bool gone = true; try { gone = pt.IsLeavingHospital() || pt.CurrentMode == Patient.Mode.Dead; } catch (Exception) { } if (gone) return false; }
            Sim.Parked.Remove(id);
            ApplyDepth++;
            try
            {
                try { if (c.Visual != null) c.Visual.SetActive(true); } catch (Exception ex) { Log.Error("Unpark visual", ex); }
                try { c.EnableBehaviour(true); } catch (Exception ex) { Log.Error("Unpark behaviour", ex); }
                try { c.Position = pos; } catch (NullReferenceException) { }
            }
            finally { ApplyDepth--; }
            Log.Write("BRIDGE sim: parked net=" + id + " unparked in place (" + why + "; " + (c is Patient ? ((Patient)c).CurrentMode.ToString() : "") + ")");
            return true;
        }

        /// <summary>Client: the host despawned this NetId (called by ApplyDespawnDecision before it destroys the character).</summary>
        internal void SimDespawned(int id)
        {
            try { TreatDespawnCheck(id); } catch (Exception ex) { Log.Error("TreatDespawnCheck", ex); }   // S35-T1, before the books forget it
            Sim.Departures.Despawn(id);
            Sim.Parked.Remove(id);
            Sim.SpawnSeeds.Remove(id); Sim.Returning.Remove(id);
            Sim.Treatments.Forget(id);
            Sim.Routes.Forget(id);
            Sim.FrameMade.Remove(id);
            TreatFlowForget(id);
        }

        // ---- ghosts --------------------------------------------------------------------------------------------------

        /// <summary>The character the last private SpawnGhost made (set in its postfix).</summary>
        internal static Character LastGhost;

        // ghost: ghost NetId, owner NetId (0 = none), sex, first, last, user name, position, rotation y, definition
        internal void EmitGhost(Character ghost, Character owner)
        {
            if (ghost == null) return;
            int id = Nid(ghost); if (id == 0) return;
            CharacterName n = ghost.CharacterName;
            byte[] pl = new W().I(id).I(owner == null ? 0 : Ids.IdOf(owner)).I((int)ghost.Gender).S(n.FirstName.Term ?? "").S(n.LastName.Term ?? "").S(n.GetUserSpecifiedName() ?? "")
                .V3(ghost.Position).F(ghost.Rotation.eulerAngles.y).S(Defs.Name(ghost.Definition)).ToArray();
            SimGate.HostEmit(SimDomains.Ghost, owner == null ? "random" : "owner", pl);
        }

        void ApplyGhostDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(), owner = r.I(), sex = r.I(); string first = r.S(), last = r.S(), user = r.S(); Vector3 pos = r.V3(); float rot = r.F(); string def = r.S();
            if (Find<Character>(id) != null) { Sim.Counters.Skipped(SimDomains.Ghost); return; }
            var name = new CharacterName { FirstName = new LocalisedString(first), LastName = new LocalisedString(last) };
            if (!string.IsNullOrEmpty(user)) name.SetUserSpecifiedName(user);
            GhostDefinition gd = Defs.Find<GhostDefinition>(def) ?? Defs.Find<CharacterDefinition>(def) as GhostDefinition;
            MethodInfo spawn = Refl.Method(typeof(CharacterManager), "SpawnGhost", typeof(Character.Sex), typeof(CharacterName), typeof(Vector3), typeof(Quaternion), typeof(GhostDefinition));
            var g = spawn.Invoke(Game.Level.CharacterManager, new object[] { (Character.Sex)sex, name, pos, Quaternion.Euler(0f, rot, 0f), gd }) as Character;
            if (g == null) { Sim.Counters.Skipped(SimDomains.Ghost); return; }
            Ids.Bind(id, g);
            Character o = owner > 0 ? Find<Character>(owner) : null;
            if (o != null) g.GetOrAddComponent<DeathRecordComponent>().Initialise(o);
            Sim.Counters.Applied(SimDomains.Ghost);
        }
    }

    // ---- patches -------------------------------------------------------------------------------------------------------

    /// <summary>The treatment roll (GameAlgorithms.CalculateTreatmentOutcome). In 1.30.0 the game calls it from
    /// SetupStaffPatientInteraction when the treatment interactions are set up (sets PendingTreatmentOutcome; early) and from
    /// DiagnosisTreatmentComponent.ProcessTreatment at the END only when PendingTreatmentOutcome is still Unknown (S32-2). Host: when no
    /// setup roll came, SimTreatFlow.cs rolls it early (while DoctorSeePatient runs the treatment) and ProcessTreatment's call returns
    /// that kept outcome (no second draw); every real roll is reported (ptreat). Client: use the host's for this treatment session when
    /// it has arrived (FreshHostOutcome: not an earlier session's), else roll locally (the treatment end waits up to TreatHoldSeconds
    /// for the host's; corrected afterwards).</summary>
    [HarmonyPatch] static class Bridge_SimTreatOutcome
    {
        static MethodBase TargetMethod() { return P.Find(typeof(GameAlgorithms), "CalculateTreatmentOutcome"); }
        static bool Prefix(Patient patient, Staff staff, Room room, ref Treatment.Outcome __result, out bool __state)
        {
            __state = false;
            try
            {
                if (patient == null) return true;
                if (SimGate.HostReports)
                {
                    Treatment.Outcome early;
                    if (GameBridge.EarlyRolling || !GameBridge.Instance.TakeEarlyRoll(patient, staff, room, out early)) return true;
                    __result = early; __state = true;   // already reported when it was rolled
                    return false;
                }
                if (!SimGate.ClientBlocks) return true;
                var b = GameBridge.Instance; int id = b.Ids.IdOf(patient);
                int h = id == 0 ? -1 : b.FreshHostOutcome(id);
                if (h < 0) return true;
                __result = (Treatment.Outcome)h; __state = true;
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimTreatOutcome", ex); return true; }
        }
        static void Postfix(Patient patient, Treatment.Outcome __result, bool __state)
        {
            try
            {
                if (patient == null) return;
                if (SimGate.HostReports) { if (!__state) GameBridge.Instance.EmitTreatment(patient, __result); return; }
                if (SimGate.ClientBlocks && !__state)
                {
                    int id = GameBridge.Instance.Ids.IdOf(patient);
                    if (id != 0) GameBridge.Instance.Sim.Treatments.Rolled(id, (int)__result);
                }
            }
            catch (Exception ex) { Log.Error("Bridge_SimTreatOutcome post", ex); }
        }
    }

    /// <summary>Client: note the outcome the game applied; a host death may run its Death() here, a local-only death may not.</summary>
    [HarmonyPatch] static class Bridge_SimTreated
    {
        internal static Patient AllowDeath;
        static MethodBase TargetMethod() { return P.Find(typeof(Patient), "Treated"); }
        static void Prefix(Patient __instance, Treatment.Outcome outcome)
        {
            try
            {
                if (!SimGate.ClientBlocks) return;
                var b = GameBridge.Instance; int id = b.Ids.IdOf(__instance);
                if (id != 0 && outcome == Treatment.Outcome.Death && b.Sim.Treatments.HostOutcome(id) == TreatOutcome.Death) AllowDeath = __instance;
            }
            catch (Exception ex) { Log.Error("Bridge_SimTreated", ex); }
        }
        static void Finalizer() { AllowDeath = null; }   // Treated threw: no stale Patient held (sweep 21, S21-L7)
        static void Postfix(Patient __instance, Treatment.Outcome outcome)
        {
            AllowDeath = null;
            try
            {
                if (!SimGate.ClientBlocks) return;
                var b = GameBridge.Instance; int id = b.Ids.IdOf(__instance);
                if (id == 0) return;
                b.TreatSessionEnded(id, GameTime.time);
                b.NoteTreatedHere(id, (int)outcome);   // S35-T1 diagnostics
                int effective = (int)outcome;
                if (outcome == Treatment.Outcome.Death && !GameBridge.Dying(__instance))
                {
                    // a local-only fatal roll: Death() was blocked, the patient walks out as an ineffective treatment until the host says
                    effective = TreatOutcome.Ineffective;
                    Refl.SetProp(__instance, "TreatmentOutcome", Treatment.Outcome.Ineffective);
                }
                TreatFix fix = b.Sim.Treatments.Treated(id, effective);
                if (fix != TreatFix.None) b.CorrectTreatment(__instance, id, fix, b.Sim.Treatments.HostOutcome(id));
            }
            catch (Exception ex) { Log.Error("Bridge_SimTreated post", ex); }
        }
    }

    /// <summary>Patient death (health reached 0, or a fatal treatment). Client: blocked unless it is the host's (decision replay, or the
    /// host's fatal outcome inside Treated). Host: reported when the patient started dying.</summary>
    [HarmonyPatch] static class Bridge_SimDeath
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Patient), "Death"); }
        static bool Prefix(Patient __instance, out bool __state)
        {
            __state = true;
            try
            {
                if (SimGate.HostReports) { __state = GameBridge.Dying(__instance); return true; }
                if (!SimGate.ClientBlocks || ReferenceEquals(Bridge_SimTreated.AllowDeath, __instance) || GameBridge.Instance.Ids.IdOf(__instance) == 0) return true;
                SimGate.Blocked(SimDomains.Death, "patient net=" + GameBridge.Instance.Ids.IdOf(__instance));
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimDeath", ex); return true; }
        }
        static void Postfix(Patient __instance, bool __state)
        {
            try
            {
                if (__state || !SimGate.HostReports || !GameBridge.Dying(__instance)) return;
                int id = GameBridge.Instance.Nid(__instance);
                if (id != 0) SimGate.HostEmit(SimDomains.Death, "p", new W().I(id).ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_SimDeath post", ex); }
        }
    }

    /// <summary>Rage quit (happiness 0, waited too long for a room, debug). Same pattern as death.</summary>
    [HarmonyPatch] static class Bridge_SimRageQuit
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Patient), "RageQuit"); }
        static bool Prefix(Patient __instance, out bool __state)
        {
            __state = true;
            try
            {
                if (SimGate.HostReports) { __state = GameBridge.Quitting(__instance); return true; }
                if (!SimGate.ClientBlocks || GameBridge.Instance.Ids.IdOf(__instance) == 0) return true;
                SimGate.Blocked(SimDomains.RageQuit, "patient net=" + GameBridge.Instance.Ids.IdOf(__instance));
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimRageQuit", ex); return true; }
        }
        static void Postfix(Patient __instance, bool __state)
        {
            try
            {
                if (__state || !SimGate.HostReports || !GameBridge.Quitting(__instance)) return;
                int id = GameBridge.Instance.Nid(__instance);
                if (id != 0) SimGate.HostEmit(SimDomains.RageQuit, "p", new W().I(id).ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_SimRageQuit post", ex); }
        }
    }

    /// <summary>Send home: the patient menu, the inspector and the diagnosis/treatment decision notifications (answer or time-out).
    /// A player action (PatientSendHome): host native + broadcast, client request.</summary>
    [HarmonyPatch] static class Bridge_SimSendHome
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Patient), "SendHome"); }
        static bool Prefix(Patient __instance)
        {
            try
            {
                if (!GameBridge.Active || !GameBridge.Instance.InLevel) return true;
                int id = GameBridge.Instance.Nid(__instance);
                if (id == 0) return true;   // a client-only leftover: not the host's patient
                if (__instance.CurrentMode == Patient.Mode.Dead || __instance.CurrentMode == Patient.Mode.SentHome) return true;   // the game ignores it
                if (!GameBridge.IsClient)
                {
                    // S39-I1: the host's own click on a patient the game will not send home (dying / storming out pending): native no-op, not broadcast
                    string why = GameBridge.SendHomeRefusal(__instance);
                    if (why != null) { Log.Write("BRIDGE host send home of net=" + id + " not sent: " + why); return true; }
                }
                return !GameBridge.Gate(ActionKind.PatientSendHome, Intercepts.Args("patient", Intercepts.S(id)));
            }
            catch (Exception ex) { Log.Error("Bridge_SimSendHome", ex); return true; }
        }
    }

    /// <summary>Vaccination click (cursor, patient/staff menus and inspectors all end here). A player action (Vaccinate).</summary>
    [HarmonyPatch] static class Bridge_SimVaccinate
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeEpidemic), "VaccinateCharacter"); }
        static bool Prefix(ChallengeEpidemic __instance, Character character)
        {
            try
            {
                if (!GameBridge.Active || character == null) return true;
                if (!GameBridge.IsClient && GameBridge.VaccinateRefusal(__instance, character) != null) return true;   // S39-I2: the game ignores it; not broadcast
                int id = GameBridge.Instance.Nid(character);
                if (id == 0)
                {
                    if (!GameBridge.IsClient) return true;   // host: a visitor/trainer (no NetId): native, not broadcast
                    Log.Write("BRIDGE vaccinate refused here: " + character + " is not a synced character (visitors are not networked)");
                    return false;
                }
                return !GameBridge.Gate(ActionKind.Vaccinate, Intercepts.Args("char", Intercepts.S(id)));
            }
            catch (Exception ex) { Log.Error("Bridge_SimVaccinate", ex); return true; }
        }
    }

    /// <summary>Character removal (left the map, died, time tunnel, ghost caught). Client: a host-numbered patient is parked instead,
    /// until the host's despawn. Host: a ghost's removal is reported (patients already are, Bridge_DestroyCharacter).</summary>
    [HarmonyPatch] static class Bridge_SimDestroyCharacter
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "DestroyCharacter"); }
        static bool Prefix(Character character)
        {
            try
            {
                // patients only: ghosts are not in entity frames (a parked ghost could only time out) and a ghost caught here first is cosmetic
                if (!SimGate.ClientBlocks || !(character is Patient)) return true;
                var b = GameBridge.Instance;
                int id = b.Ids.IdOf(character);
                if (id == 0 || b.Sim.Departures.IsTombstoned(id)) return true;
                if (!b.Sim.Departures.IsParked(id)) b.Park(character, id, "patient " + ((Patient)character).CurrentMode);
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimDestroyCharacter", ex); return true; }
        }
        static void Postfix(Character character)
        {
            try
            {
                // ghosts and numbered visitors (VIPs, Sim/SimChallenges.cs); patients are reported by Bridge_DestroyCharacter, staff by fire/resign
                if (character == null || character is Patient || character is Staff) return;
                var b = GameBridge.Instance;
                if (SimGate.HostReports) { if (b.Ids.IdOf(character) != 0) b.EmitDespawn(character); }
                else if (SimGate.ClientBlocks && b.Ids.IdOf(character) != 0)
                    b.Ids.Remove(character);   // a numbered visitor (VIP) that left here first: the entity frames would keep snapping a destroyed object (Transform gone: an exception per frame)
            }
            catch (Exception ex) { Log.Error("Bridge_SimDestroyCharacter post", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_SimSpawnGhost
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "SpawnGhost"); }
        static void Postfix(Character __result) { GameBridge.LastGhost = __result; }
    }

    /// <summary>A dead patient's ghost (the chance is rolled in CharacterEvents.PatientDied on each copy): host-owned.</summary>
    [HarmonyPatch] static class Bridge_SimGhostFromCharacter
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "SpawnGhostFromCharacter"); }
        static bool Prefix()
        {
            if (!SimGate.ClientBlocks) { GameBridge.LastGhost = null; return true; }
            SimGate.Blocked(SimDomains.Ghost, "from a patient");
            return false;
        }
        static void Postfix(Character owner)
        {
            try { if (SimGate.HostReports) GameBridge.Instance.EmitGhost(GameBridge.LastGhost, owner); }
            catch (Exception ex) { Log.Error("Bridge_SimGhostFromCharacter", ex); }
        }
    }

    /// <summary>Random ghosts (ghost challenge, ownerless ghosts): host-owned.</summary>
    [HarmonyPatch] static class Bridge_SimRandomGhost
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "SpawnRandomGhost"); }
        static bool Prefix()
        {
            if (!SimGate.ClientBlocks) { GameBridge.LastGhost = null; return true; }
            SimGate.Blocked(SimDomains.Ghost, "random");
            return false;
        }
        static void Postfix()
        {
            try { if (SimGate.HostReports) GameBridge.Instance.EmitGhost(GameBridge.LastGhost, null); }
            catch (Exception ex) { Log.Error("Bridge_SimRandomGhost", ex); }
        }
    }
}
