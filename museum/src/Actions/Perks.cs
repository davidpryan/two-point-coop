using System;
using HarmonyLib;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Perks: choosing a perk for a slot of an exhibit, item or staff member, and removing one.
    ///
    /// The perk UI raises GameEvent/PerkEvent/Add (Definition, Entity, Slot) and PerkEvent/Remove (Entity, Slot); PerksManager's
    /// listeners OnAddPerk / OnRemovePerk do the work (consume the perk, start the install job) [IL names]. Those listeners are the
    /// intercept: client = request and skip, host = run and report. The target is an ECS entity, sent as the host id of its managed
    /// object [IL: ManagedEntityQueries.GetManagedID] and turned back with ManagedEntity.Entity on each copy.
    ///
    /// Actions (op: args):
    ///   perk.add: owner (host id), slot, perk (PerkDefinitionID)
    ///   perk.remove: owner, slot
    /// The install itself (a staff job, PerkEvent/Install) runs as simulation on every copy [guess: both copies have the job, since
    /// both replayed the add]. Perk inventory (PerksManager._consumables) changes through the same replays and expedition rewards.
    /// [guess] Harmony on a listener whose parameter is a by-ref blittable struct: Il2CppInterop passes the pointer; not run yet.</summary>
    public static class Perks
    {
        public static void Register()
        {
            ActionRegistry.OnOp("perk.add", Sys.H(ApplyAdd));
            ActionRegistry.OnOp("perk.remove", Sys.H(ApplyRemove));
        }

        static bool Target(PlayerAction a, out Unity.Entities.Entity ent, out string refuse)
        {
            refuse = null;
            if (!GameIds.TryEntity(Sys.L(a.Get("owner")), out ent)) { refuse = "the perk's item or staff member is gone"; return false; }
            if (PerksManager.Instance == null) { refuse = "no perks here"; return false; }
            // batch 29a: a slot from a peer (an item or staff member has a handful; -1 is left to the game)
            int slot = Sys.I(a.Get("slot"));
            if (slot < -1 || slot > 63) { refuse = "bad perk slot " + a.Get("slot"); Sys.Bad(refuse); return false; }
            return true;
        }

        static bool ApplyAdd(PlayerAction a, bool replay, out string refuse)
        {
            Unity.Entities.Entity ent;
            if (!Target(a, out ent, out refuse)) return false;
            var e = new TPS.Game.GameEvent.PerkEvent.Add();
            e.Definition = new PerkDefinitionID(Sys.L(a.Get("perk")));
            e.Entity = ent;
            e.Slot = Sys.I(a.Get("slot"));
            using (GameIds.Pin(a)) PerksManager.Instance.OnAddPerk(ref e);
            return true;
        }

        static bool ApplyRemove(PlayerAction a, bool replay, out string refuse)
        {
            Unity.Entities.Entity ent;
            if (!Target(a, out ent, out refuse)) return false;
            var e = new TPS.Game.GameEvent.PerkEvent.Remove();
            e.Entity = ent;
            e.Slot = Sys.I(a.Get("slot"));
            PerksManager.Instance.OnRemovePerk(ref e);
            return true;
        }
    }

    [HarmonyPatch(typeof(PerksManager), nameof(PerksManager.OnAddPerk))]
    static class Perk_Add
    {
        static bool Prefix(ref TPS.Game.GameEvent.PerkEvent.Add e, out bool __state)
        {
            __state = false;
            if (!Sys.Active) return true;
            try
            {
                long owner = GameIds.HostIdOfEntity(e.Entity);
                if (owner == 0) return true;   // not a managed object: leave it to the game (not synced)
                return Sys.RunOp(out __state, "perk.add", "owner", Sys.S(owner), "slot", Sys.S(e.Slot), "perk", Sys.S(e.Definition.ID));
            }
            catch (Exception ex) { CoopPlugin.Error("perk add intercept", ex); return true; }
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(PerksManager), nameof(PerksManager.OnRemovePerk))]
    static class Perk_Remove
    {
        static bool Prefix(ref TPS.Game.GameEvent.PerkEvent.Remove e, out bool __state)
        {
            __state = false;
            if (!Sys.Active) return true;
            try
            {
                long owner = GameIds.HostIdOfEntity(e.Entity);
                if (owner == 0) return true;
                return Sys.RunOp(out __state, "perk.remove", "owner", Sys.S(owner), "slot", Sys.S(e.Slot));
            }
            catch (Exception ex) { CoopPlugin.Error("perk remove intercept", ex); return true; }
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }
}
