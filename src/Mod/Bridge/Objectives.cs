using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Optional objectives (FEATURES G11, docs/BRIDGE.md "Optional objectives"). [IL] only.
    //
    // The level script's "Show Objective Notification" (TH20.BTA.Level.CreateObjectiveOptional) sends a NotificationOptionalObjective on every
    // copy. Accepting it runs LevelScriptManager.CreateObjective("<name>_<new Guid>", ...): a different unique reference on every copy, so the
    // objective could never be matched by its key (ObjectiveKey "u<reference>") and the host-owned objective end (Sim "objective" decision)
    // would never reach the client's copy, while the client's own end is blocked. Now:
    //   * the offer is one of the host's shared letters (src/Mod/Bridge/PatientOrders.cs): clients show the host's offer, not their own;
    //   * the answer is ObjectiveAccept (key, accept, objname, def): host native + broadcast, client request;
    //   * the objective's unique reference is chosen once (by the host, or by the requesting client and used by the host) and every copy
    //     creates it with that name (ObjectiveNameOverride consumed by the CreateObjective prefix below), so its end, rewards and stars follow
    //     the Sim objective decision like any named level objective.
    // Plot challenges (HospitalPlot.StartChallenge: "Plot_<new Guid>") had the same per-copy name; PlotChallenge now carries "objname" too.
    //
    // Training qualifications (FEATURES G12): a pupil's points still grow from this copy's own training room, but on a client they stop just
    // under the total; the qualification is gained when the host's pupil gains it (decision "squal": staff, qualification). The client's
    // own training room then sees the completed slot, removes the pupil and raises OnStaffQualificationComplete as usual.

    public sealed partial class GameBridge
    {
        /// <summary>The unique reference the next LevelScriptManager.CreateObjective must use instead of the one the game made up (a fresh Guid).</summary>
        internal static string ObjectiveNameOverride;

        internal static string NewObjectiveName(string prefix) { return (prefix ?? "") + "_" + Guid.NewGuid().ToString(); }

        /// <summary>Run <paramref name="create"/> (which calls LevelScriptManager.CreateObjective once) with the objective named <paramref name="name"/>.</summary>
        internal static void WithObjectiveName(string name, Action create)
        {
            string was = ObjectiveNameOverride;
            ObjectiveNameOverride = string.IsNullOrEmpty(name) ? null : name;
            try { create(); }
            finally { ObjectiveNameOverride = was; }
        }

        /// <summary>Host: a player's answer to an objective offer (a client's request). Client: the host's answer.</summary>
        bool ApplyObjectiveAccept(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (a.Get("op") == "abandon") return ApplyObjectiveAbandon(a, out refuse);
            string key = a.Get("key");
            bool accept = a.Get("accept") == "1";
            var lsm = Game.Level.LevelScriptManager;
            var offer = FindLetter(key) as NotificationOptionalObjective;
            if (Role == CoopRole.Host)
            {
                if (offer == null) { refuse = "that objective offer is no longer open"; return false; }
                Game.Level.Notifications.Remove(offer);   // as the inbox does; the clients' copies go with letter.rm
                if (!accept) return true;
                var def = Refl.Get(offer, "_objectiveDefinition") as ObjectiveDefinition;
                string name = a.Get("objname");
                if (name.Length == 0) name = NewObjectiveName(Refl.Get(offer, "_objectiveName") as string);
                a.Args["objname"] = name; a.Args["def"] = Defs.Name(def);
                WithObjectiveName(name, () => { if (offer.Delegate != null) offer.Delegate(0); });
                Log.Write("BRIDGE objective offer " + key + " accepted by player " + a.Player + ": " + name);
                return true;
            }
            if (offer != null) Game.Level.Notifications.Remove(offer);
            if (!accept) return true;
            var od = Defs.Find<ObjectiveDefinition>(a.Get("def"));
            string objname = a.Get("objname");
            if (od == null || objname.Length == 0) { refuse = "objective definition " + a.Get("def") + " unknown here"; return false; }
            lsm.CreateObjective(objname, od, true, true, false, true);
            Log.Write("BRIDGE objective " + objname + " started (the host's offer " + key + ")");
            return true;
        }
    }

    // Dismissing an objective or a challenge (ObjectiveMenuItem.OnDismissPressed -> Objective.Abandon / Challenge.Abandon) is a player
    // choice. On a client its end (Finish(Abandoned) / FinishChallenge) is a sim outcome and blocked, so the click did nothing. Now it is
    // ObjectiveAccept op=abandon (key = the objective key of src/Mod/Bridge/Sim/SimProgress.cs): the host abandons its copy natively and the
    // end reaches every client as the usual "objective" / "chend" decision; the replay of the request itself has nothing left to do.
    public sealed partial class GameBridge
    {
        bool ApplyObjectiveAbandon(PlayerAction a, out string refuse)
        {
            refuse = null;
            if (Role != CoopRole.Host) return true;   // the end arrives as the host's objective/chend decision (sent right after this replay since PR 343; either order is handled)
            string key = a.Get("obj");
            LevelObjective o = FindObjective(key);
            if (o == null || o.State == Objective.ObjectiveState.Finished) { refuse = "that objective has already ended"; return false; }
            o.Abandon();
            Log.Write("BRIDGE objective " + key + " abandoned by player " + a.Player);
            return true;
        }
    }

    /// <summary>The dismiss (abandon) button of an objective in the objectives panel. Client: a request; host and solo: native (the host's
    /// end is reported by the Sim chokepoints).</summary>
    [HarmonyPatch] static class Bridge_ObjectiveDismiss
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ObjectiveMenuItem), "OnDismissPressed"); }
        static bool Prefix(ObjectiveMenuItem __instance)
        {
            try
            {
                if (!GameBridge.IsClient || !GameBridge.Active || !GameBridge.Instance.InLevel) return true;
                var o = Refl.Get(__instance, "_objective") as Objective;
                string key = o == null ? null : GameBridge.Instance.ObjKey(o);
                if (key == null) return true;   // not a shared objective: its end is not blocked here
                if (o.State == Objective.ObjectiveState.Finished) return false;
                GameBridge.Gate(ActionKind.ObjectiveAccept, Intercepts.Args("op", "abandon", "obj", key));
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_ObjectiveDismiss", ex); return true; }
        }
    }

    public sealed partial class GameBridge
    {
        internal const string QualDomain = "squal";

        // squal: staff NetId, qualification definition
        internal void EmitQualification(Staff s, QualificationDefinition q)
        {
            int id = Nid(s); string def = Defs.Name(q);
            if (id == 0 || def.Length == 0) return;
            SimGate.HostEmit(QualDomain, def, new W().I(id).S(def).ToArray());
        }

        /// <summary>Client (under the apply flag): the host's pupil gained a qualification.</summary>
        internal bool ApplyQualificationDecision(string domain, byte[] payload)
        {
            if (domain != QualDomain) return ApplyTrainingDecision(domain, payload);   // src/Mod/Bridge/Training.cs
            var r = new R(payload);
            int id = r.I(); string def = r.S();
            Staff s = Find<Staff>(id);
            var q = Defs.Find<QualificationDefinition>(def);
            QualificationSlot slot = s == null || q == null ? null : QualSlot(s, q);
            if (slot == null || slot.IsComplete()) { Sim.Counters.Skipped(QualDomain); if (slot == null) Log.Write("BRIDGE sim: qualification " + def + " for staff net=" + id + ": no such slot here"); return true; }
            s.IncreaseLearning(q, q.TrainingPoints + 1f);   // the game's own completion (happiness, modifiers, in-world message)
            Sim.Counters.Applied(QualDomain);
            Log.Write("BRIDGE sim: staff net=" + id + " gained " + def + " (host)");
            return true;
        }

        internal static QualificationSlot QualSlot(Staff s, QualificationDefinition q)
        {
            var list = Refl.Get(s, "_qualifications") as System.Collections.Generic.List<QualificationSlot>;
            return list == null ? null : list.FirstOrDefault(x => x != null && ReferenceEquals(x.Definition, q));
        }
    }

    /// <summary>Staff.IncreaseLearning (the training room's per-frame learning; true = the qualification was just gained). Client: points stop
    /// just under the total until the host's "squal"; a slot the host already completed answers true once more, so the local training room
    /// lets the pupil go (without the happiness/modifier bonus a second time). Host: reported.</summary>
    [HarmonyPatch] static class Bridge_SimQualification
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Staff), "IncreaseLearning"); }
        static bool Prefix(Staff __instance, QualificationDefinition definition, float points, ref bool __result)
        {
            try
            {
                if (!SimGate.ClientBlocks || definition == null || GameBridge.Instance.Ids.IdOf(__instance) == 0) return true;
                QualificationSlot slot = GameBridge.QualSlot(__instance, definition);
                if (slot == null) return true;
                if (slot.IsComplete()) { __result = true; return false; }
                float total = definition.TrainingPoints, held = total - Math.Max(0.01f, total * 0.001f);
                float now = Math.Max(slot.TrainingPoints, Math.Min(slot.TrainingPoints + points, held));
                if (now != slot.TrainingPoints) Refl.SetProp(slot, "TrainingPoints", now);
                __result = false;
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimQualification", ex); return true; }
        }
        static void Postfix(Staff __instance, QualificationDefinition definition, bool __result)
        {
            try { if (__result && SimGate.HostReports) GameBridge.Instance.EmitQualification(__instance, definition); }
            catch (Exception ex) { Log.Error("Bridge_SimQualification post", ex); }
        }
    }

    /// <summary>Every copy creates a shared objective under the same unique reference (see ObjectiveNameOverride).</summary>
    [HarmonyPatch] static class Bridge_CreateObjectiveName
    {
        static MethodBase TargetMethod() { return P.Find(typeof(LevelScriptManager), "CreateObjective"); }
        static void Prefix(ref string uniqueReference)
        {
            string n = GameBridge.ObjectiveNameOverride;
            if (n == null) return;
            GameBridge.ObjectiveNameOverride = null;   // one objective per override
            uniqueReference = n;
        }
    }

    /// <summary>The answer to an optional objective offer (accept = choice 0; click, dismiss or time-out). Client: a request (a time-out does
    /// nothing, the host's offer times out by itself). Host: native under the chosen name, broadcast.</summary>
    [HarmonyPatch] static class Bridge_OptionalObjectiveAnswer
    {
        static MethodBase TargetMethod() { return P.Find(typeof(NotificationOptionalObjective), "OnDecision"); }
        static bool Prefix(NotificationOptionalObjective __instance, int choice, out bool __state)
        {
            __state = false;
            try
            {
                if (!GameBridge.Active || !GameBridge.Instance.InLevel) return true;
                string offerName = Refl.Get(__instance, "_objectiveName") as string;
                var def = Refl.Get(__instance, "_objectiveDefinition") as ObjectiveDefinition;
                string key = GameBridge.OfferKey(offerName, def);
                if (key == null) return !GameBridge.IsClient;
                if (GameBridge.IsClient && GameBridge.LetterTimeout > 0) { Log.Write("BRIDGE objective offer " + key + " timed out here; the host's offer decides"); return false; }
                bool accept = choice == 0;
                string name = accept ? GameBridge.NewObjectiveName(offerName) : "";
                var args = Intercepts.Args("key", key, "accept", accept ? "1" : "0", "def", Defs.Name(def), "objname", name);
                if (GameBridge.Gate(ActionKind.ObjectiveAccept, args)) return false;
                if (accept) { GameBridge.ObjectiveNameOverride = name; __state = true; }
                return true;
            }
            catch (Exception ex) { Log.Error("Bridge_OptionalObjectiveAnswer", ex); return true; }
        }
        static void Finalizer(bool __state) { if (__state) GameBridge.ObjectiveNameOverride = null; }
    }
}
