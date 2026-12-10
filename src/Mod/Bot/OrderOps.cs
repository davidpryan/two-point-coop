using System;
using TH20;
using TwoPointCoop.Mod.Bridge;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Bot step "patient-order treat|queue": a patient order through the same gate as the UI (src/Mod/Bridge/PatientOrders.cs).
    /// treat: the first synced patient that is not leaving is sent for treatment now. queue: the first patient that is not at the front of
    /// a room queue moves to the front. On a client this is a request; the step waits for the host's verdict.</summary>
    public static class OrderOps
    {
        public static StepResult PatientOrder(StepLine s)
        {
            Level l = Game.Level;
            if (l == null) return StepResult.Fail("not in a level");
            string order = s.Arg(0, "treat").ToLowerInvariant();
            if (order != "treat" && order != "queue") return StepResult.Fail("patient-order: treat or queue");
            foreach (Patient p in l.CharacterManager.Patients)
            {
                if (p == null || p.IsLeavingHospital() || p.CurrentMode == Patient.Mode.Dead) continue;
                if (order == "queue" && (p.QueuingAtRoom == null || p.QueuingAtRoom.PositionInQueue(p) <= 0)) continue;
                if (GameBridge.RequestPatientOrder(p, order)) return StepResult.Pass(order + " order for " + p.Name);
                if (GameBridge.ClientLive) continue;   // no NetId yet: try the next one
                if (order == "treat") p.SendToTreatmentRoom(p.Illness.GetTreatmentRoom(p, l.ResearchManager), true);
                else p.QueuingAtRoom.AddToQueue(p, 0);
                return StepResult.Pass(order + " for " + p.Name + " (solo, native)");
            }
            return StepResult.Fail("patient-order " + order + ": no suitable patient");
        }
    }
}
