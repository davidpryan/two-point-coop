using System;
using HarmonyLib;
using TPS.Game;
using Entity = Unity.Entities.Entity;

namespace TpmCoop
{
    /// <summary>Simulation outcomes the full sweep found running independently on every copy, made host-only and replayed as
    /// results (not seeds: their inputs are exhibit and visitor state, which clients only approximate).
    ///
    /// Decisions:
    ///   award.give: award (ExhibitAwardDefinition id), item (exhibit host id)
    ///       ExhibitAwardsManager.InternalProcessAwards picks winners at random (EvaluateAward) and gives them prizes (item traits)
    ///       [IL calls: OnUpdate/TriggerProcessAwards -> InternalProcessAwards -> EvaluateAward, TryGiveAwardToExhibit]. Clients
    ///       no longer run it; each host winner is given on the client with TryGiveAwardToExhibit and its inbox message.
    ///   crime.steal: thief (character host id, 0 if none), item, stolen, ransom, fake
    ///       CrimeManager.ToggleSteal is reached from the thief's animation event, the steal interaction, staff evictions and job
    ///       completion [IL calls]. Thieves are host guests (clients show puppets with no AI), so on a client an exhibit was never
    ///       stolen, and a client's own staff could "recover" exhibits the host still counts as stolen.</summary>
    public static class SimSync
    {
        public static void Register()
        {
            DecisionHub.On("award.give", OnAward);
            DecisionHub.On("crime.steal", OnSteal);
        }

        static void OnAward(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            var def = GameIds.Def<ExhibitAwardDefinition>(r.L());
            long item = r.L();
            var m = ExhibitAwardsManager.Instance;
            Entity e;
            if (m == null || def == null || !GameIds.TryEntity(item, out e)) { CoopPlugin.Say("[coop] award " + subject + " for " + item + " not found"); return; }
            ExhibitAwardWinner w;
            if (m.TryGiveAwardToExhibit(def, e, out w)) ExhibitAwardsManager.SendAwardInboxMessage(ref w);
        }

        static void OnSteal(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            long thief = r.L(), item = r.L();
            bool stolen = r.B(), ransom = r.B(), fake = r.B();
            var m = CrimeManager.Instance;
            var it = GameIds.Item(item);
            if (m == null || it == null) { CoopPlugin.Say("[coop] steal: exhibit " + item + " not found"); return; }
            Entity t = default(Entity);
            if (thief != 0) GameIds.TryEntity(thief, out t);   // the thief's puppet; Entity.Null if it is gone [guess: tolerated]
            m.ToggleSteal(t, it, stolen, ransom, fake);
        }
    }

    // ---- awards

    [HarmonyPatch(typeof(ExhibitAwardsManager), nameof(ExhibitAwardsManager.InternalProcessAwards))]
    static class Sim_AwardsProcess
    {
        static bool Prefix() { return !DecisionHub.BlockLocal; }
    }

    [HarmonyPatch(typeof(ExhibitAwardsManager), nameof(ExhibitAwardsManager.TryGiveAwardToExhibit))]
    static class Sim_AwardGive
    {
        static void Postfix(ExhibitAwardDefinition awardDefinition, Entity winner, bool __result)
        {
            if (!__result || !DecisionHub.HostLive || awardDefinition == null) return;
            try
            {
                long item = GameIds.HostIdOfEntity(winner);
                if (item == 0) return;
                DecisionHub.Emit("award.give", Sys.S(item), new Sys.W().L(GameIds.DefId(awardDefinition)).L(item).ToArray());
            }
            catch (Exception ex) { CoopPlugin.Error("award emit", ex); }
        }
    }

    // ---- theft

    [HarmonyPatch(typeof(CrimeManager), nameof(CrimeManager.ToggleSteal))]
    static class Sim_Steal
    {
        static bool Prefix() { return !DecisionHub.BlockLocal; }

        static void Postfix(Entity criminalEntity, GameItemInstance item, bool stolen, bool forceRansomMessage, bool fakeRevealed)
        {
            if (!DecisionHub.HostLive || item == null) return;
            try
            {
                long it = GameIds.HostId(item);
                if (it == 0) return;
                long thief = GameIds.HostIdOfEntity(criminalEntity);
                DecisionHub.Emit("crime.steal", Sys.S(it), new Sys.W().L(thief).L(it).B(stolen).B(forceRansomMessage).B(fakeRevealed).ToArray());
            }
            catch (Exception ex) { CoopPlugin.Error("steal emit", ex); }
        }
    }
}
