using System;
using System.Collections.Generic;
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
    ///       stolen, and a client's own staff could "recover" exhibits the host still counts as stolen.
    ///   bankrupt.repo: item (exhibit host id)
    ///       Bankruptcy starts from BankruptcyManager.OnBalanceUpdated, and the balance is mirrored, so every copy went bankrupt and
    ///       opened its own repossession menu. Clients no longer run OnBalanceUpdated; the host's repossessions
    ///       (ReposessExhibit -> RemoveExhibit [asm]) are replayed.
    ///   dice.result: item, number
    ///       The exhibit dice roll is made in ESExhibitDice's update job, then ESExhibitDice.OnUpdate calls
    ///       ECPExhibitDice.SetDiceResult, which applies the number as an item trait and attribute change [asm]. On clients that
    ///       call is blocked; the host's number is written to ECExhibitDice.Number and SetDiceResult is called.
    /// Personal goals (guest goals) are completed only on the host: PersonalGoalManager.OnComplete writes ECGuest and raises
    /// Guest/PersonalGoalComplete [asm], and guests are host-only.</summary>
    public static class SimSync
    {
        public static void Register()
        {
            DecisionHub.On("award.give", OnAward);
            DecisionHub.On("crime.steal", OnSteal);
            DecisionHub.On("bankrupt.repo", OnRepossess);
            DecisionHub.On("dice.result", OnDice);
        }

        static void OnRepossess(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            long item = r.L();
            var m = BankruptcyManager.Instance;
            Entity e;
            if (m == null || !GameIds.TryEntity(item, out e)) { CoopPlugin.Say("[coop] repossession: exhibit " + item + " not found"); return; }
            m.ReposessExhibit(e);
        }

        static void OnDice(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            long item = r.L();
            int number = r.I();
            var it = GameIds.Item(item);
            ECPExhibitDice d = null;
            if (it == null || it.Definition == null || !it.Definition.GetComponent<ECPExhibitDice>(out d) || d == null) { CoopPlugin.Say("[coop] dice " + item + " not found"); return; }
            // batch 29a: the roll picks a dice result; one past every side and result the dice has is refused
            int sides = 0;
            try { sides = Math.Max(d.NumSides, d._effects != null ? d._effects.Length : 0); } catch (Exception) { }
            if (number < 0 || (sides > 0 && number > sides)) { Sys.Bad("dice " + item + " rolled " + number + " (" + sides + " sides)"); return; }
            Entity e = it.Entity;
            ECExhibitDice c;
            if (!TPS.Core.Entities.EntityManager.TryGetComponentData<ECExhibitDice>(e, out c)) return;
            c.Number = number;   // the roll the host's ESExhibitDice job made; SetDiceResult turns it into the trait [asm]
            TPS.Core.Entities.EntityManager.SetComponentData<ECExhibitDice>(e, c);
            d.SetDiceResult(e);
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

    // ---- bankruptcy

    [HarmonyPatch(typeof(BankruptcyManager), nameof(BankruptcyManager.OnBalanceUpdated))]
    static class Sim_BankruptBalance
    {
        static bool Prefix() { return !DecisionHub.BlockLocal; }
    }

    [HarmonyPatch(typeof(BankruptcyManager), nameof(BankruptcyManager.ReposessExhibit))]
    static class Sim_Repossess
    {
        static bool Prefix() { return !DecisionHub.BlockLocal; }

        static void Postfix(Entity exhibitEntity)
        {
            if (!DecisionHub.HostLive) return;
            try
            {
                long it = GameIds.HostIdOfEntity(exhibitEntity);
                if (it != 0) DecisionHub.Emit("bankrupt.repo", Sys.S(it), new Sys.W().L(it).ToArray());
            }
            catch (Exception ex) { CoopPlugin.Error("repossession emit", ex); }
        }
    }

    /// <summary>Host: the repossession itself. ReposessExhibit is never called in this build: its body was inlined into
    /// OnBankruptcyMenuClosed (sell value -> ModifyBalance -> RemoveExhibit for each selected exhibit), so the host's picks are
    /// read from the selection set before the menu-closed handler runs and announced after it.</summary>
    [HarmonyPatch(typeof(BankruptcyManager), nameof(BankruptcyManager.OnBankruptcyMenuClosed))]
    static class Sim_RepossessMenuClosed
    {
        static bool Prefix(BankruptcyManager __instance, out List<long> __state)
        {
            __state = null;
            if (DecisionHub.BlockLocal) return false;
            if (!DecisionHub.HostLive) return true;
            try
            {
                var set = __instance._exhibitForRepossession;
                if (set == null) return true;
                __state = new List<long>();
                foreach (var e in set) { long it = GameIds.HostIdOfEntity(e); if (it != 0) __state.Add(it); }
            }
            catch (Exception ex) { CoopPlugin.Error("repossession snapshot", ex); }
            return true;
        }

        static void Postfix(List<long> __state)
        {
            if (__state == null || !DecisionHub.HostLive) return;
            foreach (var it in __state) DecisionHub.Emit("bankrupt.repo", Sys.S(it), new Sys.W().L(it).ToArray());
        }
    }

    // ---- personal goals

    [HarmonyPatch(typeof(PersonalGoalManager), nameof(PersonalGoalManager.OnComplete))]
    static class Sim_PersonalGoal
    {
        static bool Prefix() { return !DecisionHub.BlockLocal; }
    }

    // ---- exhibit dice

    [HarmonyPatch(typeof(ESExhibitDice), nameof(ESExhibitDice.OnUpdate))]
    static class Sim_DiceUpdate
    {
        public static int Depth;
        static void Prefix(out bool __state) { __state = Sys.Active; if (__state) Depth++; }
        static void Finalizer(bool __state) { if (__state && Depth > 0) Depth--; }
    }

    [HarmonyPatch(typeof(ECPExhibitDice), nameof(ECPExhibitDice.SetDiceResult))]
    static class Sim_DiceResult
    {
        static bool Prefix() { return Sim_DiceUpdate.Depth == 0 || !DecisionHub.BlockLocal; }

        static void Postfix(Entity entity)
        {
            if (Sim_DiceUpdate.Depth == 0 || !DecisionHub.HostLive) return;
            try
            {
                long it = GameIds.HostIdOfEntity(entity);
                ECExhibitDice c;
                if (it == 0 || !TPS.Core.Entities.EntityManager.TryGetComponentData<ECExhibitDice>(entity, out c)) return;
                DecisionHub.Emit("dice.result", Sys.S(it), new Sys.W().L(it).I(c.Number).ToArray());
            }
            catch (Exception ex) { CoopPlugin.Error("dice emit", ex); }
        }
    }
}
