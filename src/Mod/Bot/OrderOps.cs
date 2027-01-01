using System;
using TH20;
using TwoPointCoop.Mod.Bridge;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Bot step "patient-order treat|queue|diag|treatdec": a patient order through the same gate as the UI (src/Mod/Bridge/PatientOrders.cs).
    /// treat: the first synced patient that is not leaving is sent for treatment now. queue: the first patient that is not at the front of
    /// a room queue moves to the front. On a client this is a request; the step waits for the host's verdict.</summary>
    public static class OrderOps
    {
        public static StepResult PatientOrder(StepLine s)
        {
            Level l = Game.Level;
            if (l == null) return StepResult.Fail("not in a level");
            string order = s.Arg(0, "treat").ToLowerInvariant();
            if (order == "diag" || order == "treatdec") return Letter(s, l, order == "diag", (int)s.OptNum("choice", 2));
            if (order != "treat" && order != "queue" && order != "requeue") return StepResult.Fail("patient-order: treat, queue, requeue, diag or treatdec");
            int all = 0, leaving = 0, unqueued = 0, front = 0, noId = 0, rqLone = 0, rqRecep = 0, rqInRoom = 0, rqGoing = 0;
            foreach (Patient p in l.CharacterManager.Patients)
            {
                if (p == null) continue;
                all++;
                if (p.IsLeavingHospital() || p.CurrentMode == Patient.Mode.Dead) { leaving++; continue; }
                if (order == "queue" && !QueuedBehind(p)) { if (p.QueuingAtRoom != null || AtReception(p)) front++; else unqueued++; continue; }
                if (order == "requeue" && !HasSiblingQueue(p, l))
                {
                    if (InRoomQueue(p)) rqLone++; else if (AtReception(p)) rqRecep++; else if (p.RoomUsing != null) rqInRoom++; else if (p.GoingToRoom != null) rqGoing++; else unqueued++;
                    continue;
                }
                if (GameBridge.RequestPatientOrder(p, order)) return StepResult.Pass(order + " order for " + p.Name);
                if (GameBridge.ClientLive) { noId++; continue; }   // no NetId yet: try the next one
                if (order == "requeue") return StepResult.Skip("requeue needs a session (solo has no request to send)");
                if (order == "treat") p.SendToTreatmentRoom(p.Illness.GetTreatmentRoom(p, l.ResearchManager), true);
                else if (p.QueuingAtRoom != null && p.QueuingAtRoom.PositionInQueue(p) > 0) p.QueuingAtRoom.AddToQueue(p, 0);
                else { var ci = p.GetComponent<CharacterCheckInComponent>(); if (ci != null && ci.Reception != null) ci.Reception.ChangeQueuePosition(p, 0); }
                return StepResult.Pass(order + " for " + p.Name + " (solo, native)");
            }
            // what the patients were doing, so a run that found none tells a quiet hospital (test setup) from a queue this copy lacks
            // requeue (PC run 297: "0 first in a queue, 0 in no queue" with 12 patients, counters the queue order fills): where they were
            if (order == "requeue")
                return Steps.Waiting(s, "patient-order requeue: no patient queuing for a room that has a second room of its type (" + all + " patients: " + leaving + " leaving, "
                    + rqLone + " queuing where no second room exists, " + rqRecep + " at a reception, " + rqInRoom + " in a room, " + rqGoing + " walking to a room, "
                    + unqueued + " elsewhere" + (noId > 0 ? ", " + noId + " without a NetId" : "") + ")");
            return Steps.Waiting(s, "patient-order " + order + ": no suitable patient (" + all + " patients: " + leaving + " leaving, " + front
                + " first in a queue, " + unqueued + " in no queue" + (noId > 0 ? ", " + noId + " without a NetId" : "") + ")");
        }

        static bool AtReception(Patient p)
        {
            var ci = p.GetComponent<CharacterCheckInComponent>();
            return ci != null && ci.Reception != null && ci.Reception.GetQueuePosition(p) >= 0;
        }

        /// <summary>Digest keys "queued" / "requeueable": patients not leaving who queue for a room (not a reception), with
        /// sibling=true only those patient-order requeue can move (another room of the same type exists).</summary>
        internal static int CountQueued(Level l, bool sibling)
        {
            int count = 0;
            foreach (Patient p in l.CharacterManager.Patients)
            {
                if (p == null || p.IsLeavingHospital() || p.CurrentMode == Patient.Mode.Dead) continue;
                if (sibling ? HasSiblingQueue(p, l) : InRoomQueue(p)) count++;
            }
            return count;
        }

        static bool InRoomQueue(Patient p)
        {
            Room from = p.QueuingAtRoom;
            if (from == null || from.Definition == null) return false;
            var ci = p.GetComponent<CharacterCheckInComponent>();
            return ci == null || ci.Reception == null || ci.Reception.GetQueuePosition(p) < 0;
        }

        /// <summary>Queuing for a room (not a reception) while another room of the same type exists.</summary>
        static bool HasSiblingQueue(Patient p, Level l)
        {
            if (!InRoomQueue(p)) return false;
            Room from = p.QueuingAtRoom;
            foreach (Room r in l.WorldState.AllRooms)
                if (!ReferenceEquals(r, from) && r.Definition != null && r.Definition._type == from.Definition._type) return true;
            return false;
        }

        /// <summary>Not at the front of a reception queue or a room's queue.</summary>
        static bool QueuedBehind(Patient p)
        {
            var ci = p.GetComponent<CharacterCheckInComponent>();
            if (ci != null && ci.Reception != null && ci.Reception.GetQueuePosition(p) > 0) return true;
            return p.QueuingAtRoom != null && p.QueuingAtRoom.PositionInQueue(p) > 0;
        }

        /// <summary>queue-at [RoomType=GPOffice] [n=3] (every copy): sends the first n free patients (NetId order: not leaving, not called
        /// into a room, not in a room with a queue, not at a reception; patients already in its queue count) to the open room of that type with the lowest NetId (none open: wait) the
        /// way the game does (Patient.GotoRoom, reason Diagnosis) and puts them in its queue at once (Room.AddToQueue; the behaviour's own
        /// AddToQueue on arrival is then a no-op). Queues are local sim, so each copy queues its own; no request is sent. Gives
        /// coop-events a queued patient for patient-order requeue within a second (PC run 297: no patient queued in 20 s).</summary>
        public static StepResult QueueAt(StepLine s)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            var b = GameBridge.Instance;
            string type = s.Arg(0, "GPOffice");
            int want = Math.Max(1, (int)s.OptNum("n", 3));
            if (Steps.CurFirst) QueueAtLogged = false;
            // S45-2: PC run 316 (0.14.80) refused all 18 picks 8 ms after gp2-built: Room.AddToQueue (decompile) only queues at an OPEN
            // room (a room in a blueprint edit, just rebuilt or closed by a player or the electricity challenge is not), and GotoRoom
            // itself always succeeds. So: the lowest-NetId open room of that type; none open is a wait (note says why), not a refusal.
            Room room = null, anyRoom = null; int bestId = int.MaxValue;
            foreach (Room r in l.WorldState.AllRooms)
            {
                if (r == null || r.Definition == null || r.Definition.IsHospitalOrBay || r.Definition.IsHospitalUnbuilt) continue;
                if (!string.Equals(r.Definition._type.ToString(), type, StringComparison.OrdinalIgnoreCase)) continue;
                if (anyRoom == null) anyRoom = r;
                int id = b == null ? 0 : b.Ids.IdOf(r);
                if (id <= 0) id = int.MaxValue - 1;
                if (r.IsOpen && (room == null || id < bestId)) { room = r; bestId = id; }
            }
            if (anyRoom == null) return StepResult.Fail("queue-at: no built " + type);
            if (room == null)
            {
                // Room.Open does nothing while an electricity challenge runs without spare allocation (Room.CanBeOpened), and the
                // challenge closes every room when it starts (S46-1): name that reason when it is the one
                string why = anyRoom.CanBeOpened() ? "in an edit, just built or closed" : "electricity challenge active, no spare allocation";
                return QueueAtWait(s, "queue-at: every " + type + " is closed (" + why + "); waiting for one to open");
            }
            // S44-2: PC run 310 found none with the old "in no room, no queue, not walking" pick: of 19 patients 13 had a RoomUsing (the
            // hospital building itself: wandering, sitting, waiting) and 5 were walking to a room. Now: any patient not leaving or dead,
            // not called into a room, not in a room with a queue (a diagnosis/treatment room; the building, a corridor, toilets or cafe
            // are fine), not at a reception; walking to or queuing at another room is fine (GotoRoom leaves that queue). NetId order.
            var idle = new System.Collections.Generic.List<Patient>();
            int already = 0, nLeaving = 0, nCalled = 0, nInRoom = 0, nRecep = 0;
            foreach (Patient p in l.CharacterManager.Patients)
            {
                if (p == null) continue;
                if (p.IsLeavingHospital() || p.CurrentMode == Patient.Mode.Dead) { nLeaving++; continue; }
                if (ReferenceEquals(p.QueuingAtRoom, room)) { already++; continue; }
                if (p.RoomCalledInto != null) { nCalled++; continue; }
                if (InServiceRoom(p.RoomUsing)) { nInRoom++; continue; }
                if (AtReception(p)) { nRecep++; continue; }
                idle.Add(p);
            }
            idle.Sort((x, y) => (b == null ? 0 : b.Nid(x)).CompareTo(b == null ? 0 : b.Nid(y)));
            int done = already;
            string refusal = null;
            foreach (Patient p in idle)
            {
                if (done >= want) break;
                p.GotoRoom(room, ReasonUseRoom.Diagnosis, true);
                room.AddToQueue(p);
                if (ReferenceEquals(p.QueuingAtRoom, room)) { done++; continue; }
                if (refusal == null)
                    refusal = !room.IsOpen ? "the room closed" : p.QueuingAtRoom != null ? "still queuing at " + p.QueuingAtRoom : ReferenceEquals(p.RoomCalledInto, room) ? "already being called in" : "not in the queue right after AddToQueue (mode " + p.CurrentMode + ")";
            }
            if (refusal != null && !QueueAtLogged) { QueueAtLogged = true; TestBot.Out("queue-at: the game refused a patient at " + room + ": " + refusal); }
            if (done == 0) return QueueAtWait(s, "queue-at: no idle patient to queue at " + type + " (" + l.CharacterManager.Patients.Count + " patients: "
                + nLeaving + " leaving, " + nCalled + " called into a room, " + nInRoom + " in a diagnosis/treatment room, " + nRecep + " at a reception, "
                + idle.Count + " tried" + (refusal != null ? "; refused: " + refusal : "") + ")");
            return StepResult.Pass("queued " + done + " patient(s) at " + type + " (queue " + room.QueueLength + ")");
        }

        static bool QueueAtLogged;

        static StepResult QueueAtWait(StepLine s, string why)
        {
            if (Steps.CurCtx != null) Steps.CurCtx.Note = why;
            return Steps.Waiting(s, why);
        }

        /// <summary>A room whose interaction must not be broken: one with a queue (GP's office, pharmacy, diagnosis or treatment room);
        /// not the hospital building, a corridor or a room without a queue.</summary>
        static bool InServiceRoom(Room r)
        {
            if (r == null || r.Definition == null) return false;
            return r.Definition._type != RoomDefinition.Type.Hospital && r.Definition._hasQueue;
        }

        /// <summary>seed-letter [n=0] (host): the game's own "no diagnosis room" path (Patient.AwaitDiagnosisRoom: a diagnosis decision
        /// letter, the patient waits for the room) for the n-th patient who is not leaving, so a letter exists on demand; the mod
        /// mirrors it to the clients as for a natural one.</summary>
        public static StepResult SeedLetter(StepLine s)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            if (GameBridge.ClientLive) return StepResult.Skip("host-side step");
            int want = (int)s.OptNum("n", 0), seen = 0;
            foreach (Patient p in l.CharacterManager.Patients)
            {
                if (p == null || p.IsLeavingHospital() || p.CurrentMode == Patient.Mode.Dead) continue;
                if (seen++ < want) continue;
                Refl.Call(p, "AwaitDiagnosisRoom");
                return StepResult.Pass("diagnosis letter for " + p.Name);
            }
            return Steps.Waiting(s, "seed-letter: no patient in the hospital");
        }

        /// <summary>seed-objective (host): an optional objective offer on demand, built the way the level script's "Show Objective Notification"
        /// (TH20.BTA.Level.CreateObjectiveOptional) builds one: a NotificationOptionalObjective with a named message definition that has
        /// accept/decline choices and an objective definition not yet achieved. Level 906 offered none in 180 s in either PC run, so
        /// ObjectiveAccept never ran. The mod mirrors the offer to the clients as for a natural one.</summary>
        public static StepResult SeedObjective(StepLine s)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            if (GameBridge.ClientLive) return StepResult.Skip("host-side step");
            NotificationMessages.Definition md = null; string mdn = ""; int mdRank = -1;
            foreach (object o in Defs.All(typeof(NotificationMessages.Definition)))
            {
                var d = o as NotificationMessages.Definition; string nm = Defs.Name(d);
                if (d == null || nm.Length == 0 || d.Choices == null || d.Choices.Length < 2) continue;
                // prefer an optional-objective message, then any objective one; never a fail-state text ("Bankruptcy Notice": PC run)
                if (nm.IndexOf("Fail", StringComparison.OrdinalIgnoreCase) >= 0 || nm.IndexOf("GameOver", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                // its dialog must take a plain letter: a star-award / level-objective dialog casts the message to its own type and throws
                // (PC run: "1 Star Hospital", InvalidCastException in StarAwardNotificationUI.Setup)
                if (nm.IndexOf("Star", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                bool plain = d.DialogPrefab == null;
                if (!plain)
                {
                    try { if (d.DialogPrefab.GetComponentInChildren<LevelObjectiveNotificationUI>(true) != null) continue; } catch (Exception) { continue; }
                }
                int rank = (nm.IndexOf("Optional", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : nm.IndexOf("Objective", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0) + (plain ? 10 : 0);
                if (md == null || rank > mdRank) { md = d; mdn = nm; mdRank = rank; }
                if (rank == 12) break;
            }
            ObjectiveDefinition od = null; string odn = "";
            foreach (object o in Defs.All(typeof(ObjectiveDefinition)))
            {
                var d = o as ObjectiveDefinition; string nm = Defs.Name(d);
                if (d == null || nm.Length == 0) continue;
                try { if (d.HasGoalBeenAchieved(l)) continue; } catch (Exception) { continue; }
                bool opt = nm.IndexOf("Optional", StringComparison.OrdinalIgnoreCase) >= 0;
                if (opt || od == null) { od = d; odn = nm; }
                if (opt) break;
            }
            if (md == null) return StepResult.Fail("no named message definition with two choices");
            if (od == null) return StepResult.Fail("no objective definition that is not achieved yet");
            l.Notifications.Send(new NotificationOptionalObjective(md, "BotOffer", l.LevelScriptManager, od, l));
            return StepResult.Pass("offered optional objective " + odn + " (message " + mdn + ")");
        }

        /// <summary>diag / treatdec [choice=N]: answers the first diagnosis or treatment decision letter in this copy's inbox through the
        /// letter's own handler (OnDiagnosisDecision / OnTreatmentDecision), as the letter's buttons do; a client's answer is a request.
        /// Letters come when a patient needs a room that is not built (a diagnosis letter at low certainty, a treatment letter).</summary>
        static StepResult Letter(StepLine s, Level l, bool diag, int choice)
        {
            var n = l.Notifications; if (n == null) return StepResult.Fail("no notifications");
            var all = new System.Collections.Generic.List<NotificationMessage>(n.NotificationMessages);
            var pop = Refl.Get(n, "_popupMessages") as System.Collections.Generic.List<NotificationMessage>;
            if (pop != null) all.AddRange(pop);
            if (n.OpenMessage != null) all.Add(n.OpenMessage);
            foreach (NotificationMessage m in all)
            {
                if (m == null || m.HasBeenDestroyed()) continue;
                if (diag ? !(m is NotificationDiagnosisDecision) : !(m is NotificationTreatmentDecision)) continue;
                Refl.Call(m, diag ? "OnDiagnosisDecision" : "OnTreatmentDecision", choice);
                return StepResult.Pass((diag ? "diagnosis" : "treatment") + " letter answered " + choice);
            }
            return Steps.Waiting(s, "no " + (diag ? "diagnosis" : "treatment") + " decision letter waiting (" + all.Count + " notifications)");
        }
    }
}
