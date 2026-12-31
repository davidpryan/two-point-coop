extern alias unitycore;
using System;
using HarmonyLib;
using TPS.Core;
using TPS.Core.Entities;
using TPS.Game;
using TPS.Game.UI;
using TwoPointCoop.Core.Coop;
using V3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop
{
    /// <summary>Selling (or releasing) from the storage menu.
    ///
    /// <c>InventoryMenu.Sell(int buttonID)</c> [asm 0x2941750], button 0 = confirm, does it all inline from menu state:
    /// _currentItem (InventoryMenu_Item), _confirmedSellPrice, _confirmedAmount, _releasingAnimal. A sale adds the price with
    /// <c>FinanceManager.ModifyBalance(price, BudgetType 23)</c>; a release raises <c>WildlifeAnimal/ReleasedAnimal</c>
    /// {Animal, CarePoints = price}. Then <c>InventoryMenu_Item.RemoveItem(amount)</c> [asm 0x2946660] removes it by
    /// _inventoryItemType: exhibits, exhibit items and utilities (0-2) through <c>Inventory.RemoveExhibit(Entity)</c> of
    /// _returnedItem; cargo (4) through <c>ExpeditionManager.RemoveCargoItem(id, amount)</c>; perks (3) from the player's
    /// career (Metagame perk set + PerksManager.ConsumePerk). None of it was hooked: the stored object stayed on the other
    /// copies, and a client's sale money was lost (the host's balance is the truth).
    ///
    /// op inv.sell t id n price rel: RunOp for types 0-2 and 4 (the host runs it, then every copy removes the same object).
    /// op inv.cash price: perks belong to each player's career, so a client sells its own perk locally and only the money goes
    /// to the host. Not live-tested.</summary>
    public static class InventorySell
    {
        const int SaleBudgetType = 23;   // the constant Sell passes [asm]

        public static void Register()
        {
            ActionRegistry.OnOp("inv.sell", Sys.H(ApplySell));
            ActionRegistry.OnOp("inv.cash", Sys.H(ApplyCash));
        }

        static void AddMoney(long amount)
        {
            if (amount <= 0 || !Runner.IsHost) return;
            try
            {
                var fm = FinanceManager.Instance;
                if (fm != null) fm.ModifyBalance(amount, (FinanceManager.BudgetType)SaleBudgetType, new Il2CppSystem.Nullable<V3>(), null, null, false, false);
            }
            catch (Exception ex) { CoopPlugin.Error("storage sale money", ex); }
        }

        static bool ApplySell(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            int t = Sys.I(a.Get("t"), -1);
            long id = Sys.L(a.Get("id"));
            int n = Sys.I(a.Get("n"), 1);
            int price = Sys.I(a.Get("price"));
            bool rel = Sys.B(a.Get("rel"));
            if (t == 4)
            {
                var em = ExpeditionManager.Instance;
                if (em == null) { refuse = "no expeditions here"; return false; }
                if (!replay)
                {
                    // two sells of the same cargo (both players, or a double press) must not pay twice: the host checks it still
                    // holds that many before it pays
                    int have = 0;
                    bool known;
                    try { known = em.TryGetCargoCount(new ExpeditionBonusModuleID(id), out have); }
                    catch (Exception ex) { CoopPlugin.Error("storage sale cargo count", ex); known = false; }
                    if (!known || have < n) { refuse = "that cargo is no longer in storage"; return false; }
                    AddMoney(price);
                }
                em.RemoveCargoItem(new ExpeditionBonusModuleID(id), n);
                return true;
            }
            if (t < 0 || t > 2) { refuse = "unknown storage item type " + t; return false; }
            var me = GameIds.Ent(id);
            if (me == null) { if (replay) return true; refuse = "that stored item is not here"; return false; }
            var inv = Inventory.Instance;
            if (inv == null) { refuse = "no storage here"; return false; }
            var e = me.Entity;
            if (!replay && !Stored(inv, me))
            {
                // the other player placed it from storage meanwhile: selling it now would pay and remove an exhibit in the museum
                refuse = "that item is no longer in storage"; return false;
            }
            if (rel)
            {
                var ev = new TPS.Game.GameEvent.WildlifeAnimal.ReleasedAnimal();
                ev.Animal = e;
                ev.CarePoints = price;
                GameEv.RaiseImmediate(ref ev);
            }
            else if (!replay) AddMoney(price);
            inv.RemoveExhibit(e);
            return true;
        }

        /// <summary>Still in storage: listed in ReturnedEntities, or at least not placed in the world [guess: a stored exhibit is
        /// removed from the world while it sits in storage].</summary>
        static bool Stored(Inventory inv, ManagedEntity me)
        {
            try
            {
                var set = inv.ReturnedEntities;
                if (set != null && set.Contains(me.Entity)) return true;
                var it = me.TryCast<GameItemInstance>();
                return it == null || !it.AddedToWorld;
            }
            catch (Exception) { return true; }
        }

        static bool ApplyCash(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (!replay) AddMoney(Sys.I(a.Get("price")));
            return true;
        }

        internal static bool GateSell(InventoryMenu m, int buttonID, out bool nest)
        {
            nest = false;
            if (buttonID != 0 || !Sys.Active || m == null) return true;
            try
            {
                var item = m._currentItem;
                if (item == null) return true;
                int t = (int)item._inventoryItemType;
                int price = m._confirmedSellPrice, n = m._confirmedAmount;
                bool rel = m._releasingAnimal;
                long id;
                if (t >= 0 && t <= 2) id = GameIds.HostId(item._returnedItem);
                else if (t == 4) id = GameIds.DefId(item._cargoItem);
                else
                {
                    // career items (perks...): sold locally; a client sends the money to the host
                    if (Runner.IsClient && !rel && price > 0)
                    {
                        // batch 30c: the perk goes here at once and only the money is asked for; when the session cannot ask now
                        // (loading, resyncing, the host changing level) the refusal came after the perk was gone. Not sold then.
                        var s = Runner.Session;
                        if (s == null || s.State != ClientState.Active || s.HostAway)
                        {
                            try { m.CloseSellPopUp(); } catch (Exception) { }
                            try { Ui.CoopUi.Toast("Can't sell that right now: your game is not in step with the host. Try again in a moment.", ToastKind.Warn); } catch (Exception) { }
                            return false;
                        }
                        // the host would refuse the money after the perk is gone
                        if (!Permissions.Has(s.PermissionsOf(s.LocalIndex), PermCategory.Build))
                        {
                            try { m.CloseSellPopUp(); } catch (Exception) { }
                            try { Ui.CoopUi.Toast("Can't sell that: " + Permissions.NotAllowed + Permissions.Describe(PermCategory.Build) + ".", ToastKind.Warn); } catch (Exception) { }
                            return false;
                        }
                        Sys.Op("inv.cash", "price", Sys.S(price));
                    }
                    return true;
                }
                if (id == 0 && Runner.IsHost)
                {
                    // batch 29c: loosened. A stored record (an exhibit that was never placed has no _returnedItem) has no shared id;
                    // the host's own sale runs locally as before 27a (its money is the shared money; the client's storage keeps the
                    // record, as it always did). Only a client's sale, whose money would be lost, is refused.
                    CoopPlugin.Say("[coop] storage sell (host): type " + t + " has no shared id; sold here only");
                    return true;
                }
                if (id == 0)
                {
                    // no shared id for the stored object (no _returnedItem, or one this copy cannot name): a local sale would
                    // leave the object on the other copies and, on a client, lose the money. Refuse it in a session.
                    CoopPlugin.Say("[coop] storage sell: type " + t + " has no shared id; refused");
                    try { m.CloseSellPopUp(); } catch (Exception) { }
                    try { Ui.CoopUi.Toast("This stored item cannot be sold in co-op (no shared id)", ToastKind.Warn); } catch (Exception) { }
                    return false;
                }
                bool run = Sys.RunOp(out nest, "inv.sell", "t", Sys.S(t), "id", Sys.S(id), "n", Sys.S(n), "price", Sys.S(price), "rel", Sys.S(rel));
                if (!run) { try { m.CloseSellPopUp(); } catch (Exception) { } }
                return run;
            }
            catch (Exception ex) { CoopPlugin.Error("storage sell intercept", ex); return true; }
        }
    }

    [HarmonyPatch(typeof(InventoryMenu), nameof(InventoryMenu.Sell))]
    static class Inv_Sell
    {
        static bool Prefix(InventoryMenu __instance, int buttonID, ref bool __result, out bool __state)
        {
            bool run = InventorySell.GateSell(__instance, buttonID, out __state);
            if (!run) __result = true;
            return run;
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }
}
