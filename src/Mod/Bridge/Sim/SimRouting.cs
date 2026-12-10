using System;
using System.Collections.Generic;
using TH20;
using TwoPointCoop.Core;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    // Patient routing (docs/BRIDGE.md, "Sim outcomes"): which diagnosis room a patient goes to next is a per-copy shuffle
    // (GameAlgorithms.GetNextDiagnosisRoom uses RandomUtils.GlobalRandomInstance), and which room of a type is "best" for a treatment
    // depends on each copy's queues. The host's choice is mirrored through the entity frames: every patient on a diagnosis or treatment
    // trip carries "goto" = <room NetId>:<ReasonUseRoom>. A client whose patient is heading for another room (or nowhere) is sent to the
    // host's room with the game's own GotoRoom once the host's target has been stable a moment (RouteBook, game-free, tests
    // tests/SimRemainingTest.cs). Patients inside a room (being diagnosed or treated), leaving, parked or not in Normal mode are left alone.
    // Queue order inside a room stays per copy (player reorders are the PatientOrder/RoomSetting actions). [IL] only.

    public sealed partial class GameBridge
    {
        /// <summary>The room a patient is walking to or queuing at, for a diagnosis or treatment trip (null otherwise).</summary>
        static Room RouteTarget(Patient p, out int reason)
        {
            reason = (int)p.ReasonUsingRoom;
            if (p.ReasonUsingRoom != ReasonUseRoom.Diagnosis && p.ReasonUsingRoom != ReasonUseRoom.Treatment) return null;
            Room r = p.GoingToRoom ?? p.QueuingAtRoom;
            if (r == null || r.Definition == null || r.Definition.IsHospitalOrBay) return null;
            return r;
        }

        /// <summary>Host: the patient's current trip, for the entity frame.</summary>
        void RouteProps(Patient p, Dictionary<string, string> props)
        {
            int reason;
            Room r = RouteTarget(p, out reason);
            int id = r == null ? 0 : Nid(r);
            if (id != 0) props["goto"] = RouteBook.Encode(id, reason);
        }

        /// <summary>Client (inside ApplyEntities, under the apply flag): follow the host's trip when it differs.</summary>
        void ApplyRouteProps(Patient p, Dictionary<string, string> props)
        {
            int id = Ids.IdOf(p);
            if (id == 0) return;
            string v; int hostRoom = 0, reason = -1;
            if (props.TryGetValue("goto", out v)) RouteBook.Decode(v, out hostRoom, out reason);
            int localReason;
            Room local = RouteTarget(p, out localReason);
            int localId = local == null ? 0 : Ids.IdOf(local);
            // CanRedirect (component lookups) only for a patient that could be redirected at all: this runs for every patient of every frame
            bool can = hostRoom > 0 && localId != hostRoom && CanRedirect(p, id);
            if (!Sim.Routes.ShouldRedirect(id, hostRoom, localId, can, Time.realtimeSinceStartup)) return;
            Room target = Find<Room>(hostRoom);
            if (target == null || !target.IsOpen || target.Definition == null || target.Definition.IsHospitalOrBay) return;
            if (reason != (int)ReasonUseRoom.Diagnosis && reason != (int)ReasonUseRoom.Treatment) return;
            try
            {
                p.GotoRoom(target, (ReasonUseRoom)reason, false);
                Sim.Counters.Applied("route");
                if (Sim.Counters.Count("route", 1) <= 10)
                    Log.Write("BRIDGE sim: patient net=" + id + " sent to the host's room net=" + hostRoom + " (" + Defs.Name(target.Definition) + ", " + (ReasonUseRoom)reason + "; was " + (local == null ? "none" : "net=" + localId) + ")");
            }
            catch (Exception ex) { Log.Error("ApplyRouteProps", ex); }
        }

        static readonly System.Reflection.FieldInfo InterruptableField = HarmonyLib.AccessTools.Field(typeof(Character), "_interruptable");
        /// <summary>Character.Interruptable has a protected getter (0 = interruptable).</summary>
        static bool Interruptable(Character c) { return InterruptableField == null || (int)InterruptableField.GetValue(c) == 0; }

        /// <summary>Free to walk: a normal patient outside any treatment/diagnosis room, not leaving, not parked, not in the check-in.</summary>
        bool CanRedirect(Patient p, int id)
        {
            if (p.CurrentMode != Patient.Mode.Normal || p.IsLeavingHospital() || p.IsThinkingAboutDying() || p.IsThinkingAboutRageQuitting()) return false;
            if (Sim.Departures.IsParked(id) || (p.SatisfyNeedsComponent != null && p.SatisfyNeedsComponent.SatisfyingNeed)) return false;
            if (p.GetComponent<CharacterCheckInComponent>() != null) return false;
            // called into a room (walking to its door, or in the door's Enter interaction): GotoRoom does not clear the room's
            // CharacterEntering when the patient is not queuing there, so the room would wait for it for good and the patient,
            // still "called in", would never be called into the host's room either. The game's own better-room switch skips these too
            // (Patient.Update: Interruptable && !HasBeenCalledIntoRoom()).
            if (p.HasBeenCalledIntoRoom() || !Interruptable(p)) return false;
            Room using_ = p.RoomUsing;
            if (using_ != null && using_.Definition != null && !using_.Definition.IsHospitalOrBay) return false;   // being seen in a room
            if (p.IsAEPatient && p.GetComponent<DisableSelectionComponent>() != null) return false;   // still in an ambulance
            return true;
        }
    }
}
