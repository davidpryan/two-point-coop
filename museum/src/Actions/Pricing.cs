using System;
using HarmonyLib;
using TPS.Core.Entities;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Shop/cafe/donation prices and cafe menus (the ticket price is TimeAndPrice's SetPrice).
    ///
    /// Actions:
    ///   op price.global: cfg (GeneralPricingConfig id), price                     (GlobalPrices.SetPrice)
    ///   op price.item: cfg, item (ManagedEntity id of the priced item), price     (ECIndividualPricing.SetPrice)
    /// Host-side checks (batch 34a): a client's price must lie in MinPrice..MaxPrice of its config (<see cref="PriceOk"/>).
    ///   op cafe.slot: room (RoomInstance id), slot, food (CafeFoodOptionDefinition id)  (CafeUtils.SetFoodOptionDefinitionInSlot)
    /// Entities are carried as their ManagedEntity id [IL: ManagedEntityDirectory.TryGetReference(Entity) / TryGetEntity(long)].</summary>
    public static class Pricing
    {
        public static void Register()
        {
            ActionRegistry.OnOp("price.global", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                var fm = FinanceManager.Instance;
                var cfg = Sys.Def<GeneralPricingConfig>(Sys.L(a.Get("cfg")));
                if (fm == null || fm.GlobalPrices == null || cfg == null) { refuse = "unknown price"; return false; }
                int price = Sys.I(a.Get("price"));
                if (!replay && !PriceOk(cfg, price, out refuse)) return false;   // batch 34a
                fm.GlobalPrices.SetPrice(cfg, price);
                return true;
            }));
            ActionRegistry.OnOp("price.item", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                var cfg = Sys.Def<GeneralPricingConfig>(Sys.L(a.Get("cfg")));
                Unity.Entities.Entity e;
                if (cfg == null || !GameIds.TryEntity(Sys.L(a.Get("item")), out e)) { refuse = "unknown item price"; return false; }
                // run AG: the client exited silently (-36863) right after this op from gaps-sweep: the ids here were local
                // ManagedEntityDirectory ids, so the client's replay could price some other entity; SetPrice on an entity
                // without the component writes native memory unchecked
                bool has = false; try { has = TPS.Core.Entities.EntityManager.Exists(e) && TPS.Core.Entities.EntityManager.HasComponent<ECIndividualPricing>(e); } catch (Exception) { }
                if (!has) { refuse = "that has no price of its own"; return false; }
                int price = Sys.I(a.Get("price"));
                if (!replay && !PriceOk(cfg, price, out refuse)) return false;   // batch 34a
                ECIndividualPricing.SetPrice(cfg, e, price);
                return true;
            }));
            ActionRegistry.OnOp("cafe.slot", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                var food = Sys.Def<CafeFoodOptionDefinition>(Sys.L(a.Get("food")));
                Unity.Entities.Entity e;
                if (!GameIds.TryEntity(Sys.L(a.Get("room")), out e) || !UiActions.Has<EDBCafeFoodOptionSlot>(e)) { refuse = "not a cafe"; return false; }
                int slot = Sys.I(a.Get("slot"));
                if (!UiActions.CafeSlotOk(e, slot, out refuse)) return false;   // batch 29a
                CafeUtils.SetFoodOptionDefinitionInSlot(e, slot, food);
                return true;
            }));
        }

        /// <summary>batch 34a: a client's price must lie in the config's own range (the price widget's MinPrice..MaxPrice). A config
        /// without a range (MaxPrice not above MinPrice) only refuses a negative price. Host-side only: replays take the host's value.</summary>
        internal static bool PriceOk(GeneralPricingConfig cfg, int price, out string refuse)
        {
            refuse = null;
            int lo = 0, hi = int.MaxValue;
            try { if (cfg.MaxPrice > cfg.MinPrice) { lo = cfg.MinPrice; hi = cfg.MaxPrice; } } catch (Exception) { }
            if (price >= lo && price <= hi) return true;
            refuse = "price " + Sys.S(price) + " is outside " + Sys.S(lo) + ".." + (hi == int.MaxValue ? "" : Sys.S(hi));
            return false;
        }

        internal static long IdOfEntity(Unity.Entities.Entity e)
        {
            // host ids, as every other op (the handlers look them up with GameIds.TryEntity)
            try { return GameIds.HostIdOfEntity(e); }
            catch (Exception) { return 0; }
        }
    }

    [HarmonyPatch(typeof(GlobalPrices), nameof(GlobalPrices.SetPrice))]
    static class Price_Global
    {
        static bool Prefix(GeneralPricingConfig config, int price)
        {
            if (config == null) return true;
            return !Sys.Op("price.global", "cfg", Sys.S(Sys.DefId(config)), "price", Sys.S(price));
        }
    }

    [HarmonyPatch(typeof(ECIndividualPricing), nameof(ECIndividualPricing.SetPrice))]
    static class Price_Item
    {
        static bool Prefix(GeneralPricingConfig config, Unity.Entities.Entity entity, int price)
        {
            if (config == null || !Sys.Active) return true;
            long id = Pricing.IdOfEntity(entity);
            if (id == 0) return true;
            return !Sys.Op("price.item", "cfg", Sys.S(Sys.DefId(config)), "item", Sys.S(id), "price", Sys.S(price));
        }
    }

    [HarmonyPatch(typeof(CafeUtils), nameof(CafeUtils.SetFoodOptionDefinitionInSlot))]
    static class Price_CafeSlot
    {
        static bool Prefix(Unity.Entities.Entity roomEntity, int slotIndex, CafeFoodOptionDefinition definition)
        {
            if (!Sys.Active) return true;
            long id = Pricing.IdOfEntity(roomEntity);
            if (id == 0) return true;
            return !Sys.Op("cafe.slot", "room", Sys.S(id), "slot", Sys.S(slotIndex), "food", Sys.S(Sys.DefId(definition)));
        }
    }
}
