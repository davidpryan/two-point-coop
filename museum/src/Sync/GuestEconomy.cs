extern alias unitycore;
using System;
using HarmonyLib;
using TPS.Core.Entities;
using TPS.Game;
using V3 = unitycore::UnityEngine.Vector3;
using GameObject = unitycore::UnityEngine.GameObject;
using Budget = TPS.Game.FinanceManager.BudgetType;

namespace TpmCoop
{
    /// <summary>
    /// Money that guests make counts on the host only. The host's balance reaches clients through HostState (MuseumBridge), so a
    /// client's own guest income would only make its balance jump between mirrors and fill its monthly summaries with money the
    /// host never had. On a client in a live session, outside a bridge apply, these are skipped [IL: FinanceManager signatures]:
    /// * (no longer: ModifyBalance / ModifyBalanceAsEarned, see below)
    /// * <c>EarnFromItem</c> (shop/food/ride income from a character using an item) always.
    /// [guess] every guest payment reaches one of these managed methods (Burst code cannot call managed code, so ECS purchases
    /// must come back through a managed system or a GameEvent listener that calls them). Expenses are left alone here.
    /// Ratings: MuseumRatingManager.Rating is mirrored from the host (MuseumSystems.ApplyExtra), so frozen puppets cannot move it.
    /// </summary>
    public static class GuestEconomy
    {
        static int _skipped;

        public static bool GuestIncome(Budget t)
        {
            switch (t)
            {
                case Budget.Donation: case Budget.ItemsIncome: case Budget.TicketSales: case Budget.GiftShop: case Budget.FoodSales:
                case Budget.Tours: case Budget.RideTickets: case Budget.VIPSale: case Budget.TrackRide:
                    return true;
                default: return false;
            }
        }

        static bool ClientLocal
        {
            get
            {
                if (!Runner.IsClient || MuseumBridge.Applying || GuestSync.Factory > 0) return false;
                var b = MuseumBridge.Instance;
                return b != null && b.InLevel;
            }
        }

        static bool IsGuest(ManagedEntity e)
        {
            try { return e != null && e.TryCast<GuestInstance>() != null; } catch (Exception) { return false; }
        }

        /// <summary>True: skip this balance change on this client.</summary>
        public static bool Skip(long amount, Budget type, ManagedEntity source)
        {
            if (!ClientLocal) return false;
            if (!GuestIncome(type) && !IsGuest(source)) return false;
            if (_skipped++ < 10) CoopPlugin.Say("[coop] guests: local " + type + " " + amount + " not counted (host's balance is mirrored)");
            return true;
        }

        public static bool SkipItem(Budget type)
        {
            if (!ClientLocal) return false;
            if (_skipped++ < 10) CoopPlugin.Say("[coop] guests: local item income " + type + " not counted");
            return true;
        }
    }

    // FinanceManager.ModifyBalance (both overloads) and ModifyBalanceAsEarned are no longer hooked: their
    // Nullable<Vector3> position parameter breaks the native trampoline (live PC test), and the game has no Nullable-free
    // method under them. A client's own guest income from those paths now reaches its local balance until the next host state
    // (4 per second) overwrites it, and it shows in the client's own monthly summary. EarnFromItem is still skipped.

    [HarmonyPatch(typeof(FinanceManager), nameof(FinanceManager.EarnFromItem))]
    static class GuestEconomy_EarnFromItem
    {
        static bool Prefix(Budget budgetType) { return !GuestEconomy.SkipItem(budgetType); }
    }
}
