extern alias unitycore;
using System;
using System.Collections.Generic;
using HarmonyLib;
using EM = TPS.Core.Entities.EntityManager;
using TPS.Core;
using TPS.Core.Entities;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using V3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop
{
    /// <summary>Placing from storage (and every other path that puts a brand new object on the cursor through the inventory).
    ///
    /// The gap: <c>Inventory.PlaceInventoryItem(IInventoryItem, bool)</c> [IL] makes a NEW entity from an inventory record
    /// (InventoryItem_Exhibit: ExhibitRecord; InventoryItem_Item: GameItemDefinitionID) and puts it on the cursor
    /// (CursorModePlaceItem with _placedFromInventory). Callers [asm call graph]: InventoryMenu.OnItemClicked (storage),
    /// RideBuildingMenu_Item.OnClickBuyRide, ExpeditionReward_Exhibit.Claim (place now), RewardExhibit.OnUnlockedAction,
    /// Inventory.AddExhibit. <c>PlaceInventoryItem(Entity)</c> puts back an exhibit that was stored (Inventory.ReturnedEntities),
    /// AnimalAdoptionManager.AdoptAnimal and SponsorshipOffer.StartPlaceItem also use it. The commit is reported as MoveItem inv=1
    /// with the placing copy's id, which no other copy knows, so the item only ever existed on the copy that placed it.
    ///
    /// Fix: MoveItem inv=1 also carries what identifies the stored object (xdef = ExhibitDefinition id and seed of the record,
    /// captured when the record was put on the cursor). A copy that does not know the item id resolves it locally, in order:
    ///  1. a stored exhibit (Inventory.ReturnedEntities) of the same item definition: PlaceInventoryItem(Entity);
    ///  2. a matching record in Inventory.Items (exhibit: xdef + seed, else xdef; item: definition id): PlaceInventoryItem(record);
    ///  3. a plain new item of that definition (Items.Spawn), for objects made outside the inventory (ride buys, adoptions,
    ///     sponsor items) [guess: loses the exhibit's quality, traits and ride upgrades].
    /// Steps 1 and 2 run the game's own inventory bookkeeping with the cursor side turned off: CursorManager.PushMode and
    /// MoveMouseCursorToWorldPosition are skipped while <see cref="Depth"/> &gt; 0, so the other player's cursor and mouse are
    /// never taken. Then Items.MoveTo puts it where the placer put it (it raises Item/Place, which the inventory's own listener
    /// for item records waits for).
    /// The host does this for a client's request (the client cancels its own cursor, which returns its copy of the object to
    /// storage) and reports the result with its own id; clients replay it the same way and map the host's id.
    /// Not live-tested.</summary>
    public static class InventoryPlace
    {
        internal static int Depth;

        /// <summary>For an action that puts a new object on the acting player's cursor (adoption, sponsor item): on every other
        /// copy the object is made (with the host's ids, under GameIds.Pin) but the cursor is left alone. The placement arrives
        /// later as MoveItem with that id. [gap: if the player cancels instead, the object stays unplaced on the other copies]</summary>
        internal static IDisposable Quiet(PlayerAction a)
        {
            var b = MuseumBridge.Instance;
            bool mine = b != null && a != null && a.Player == b.LocalPlayer;
            return new QuietToken(!mine);
        }

        sealed class QuietToken : IDisposable
        {
            bool _on;
            public QuietToken(bool on) { _on = on; if (on) Depth++; }
            public void Dispose() { if (_on) { _on = false; Depth--; } }
        }

        sealed class Rec { public long XDef; public int Seed; public bool HasSeed; }

        // local item id -> the record it was made from (cursor items only live a short while)
        static readonly Dictionary<long, Rec> _made = new Dictionary<long, Rec>();

        /// <summary>Level load: local ids start over, so an old record could describe a new item with the same id.</summary>
        internal static void Reset() { _made.Clear(); }

        static Inventory Inv { get { try { return Inventory.Instance; } catch (Exception) { return null; } } }

        /// <summary>Placing copy: add what identifies the stored object to a MoveItem inv=1.</summary>
        internal static void Describe(GameItemInstance it, PlayerAction a)
        {
            try
            {
                Rec r;
                if (it != null && _made.TryGetValue(it.ID, out r))
                {
                    a.Args["xdef"] = Sys.S(r.XDef);
                    if (r.HasSeed) a.Args["seed"] = Sys.S(r.Seed);
                }
                DescribeRide(it, a);
            }
            catch (Exception ex) { CoopPlugin.Error("inventory place describe", ex); }
        }

        /// <summary>MoveItem inv=1 whose item this copy does not know: find or make the local counterpart (see the class notes).</summary>
        internal static GameItemInstance Resolve(PlayerAction a, FloorAreaInstance area, bool allowNew = true)
        {
            long def = Sys.L(a.Get("def")), xdef = Sys.L(a.Get("xdef"));
            bool hasSeed = a.Get("seed") != "";
            int seed = Sys.I(a.Get("seed"), 0);
            var inv = Inv;
            GameItemInstance it = null;
            try
            {
                if (inv != null && xdef == 0) it = FromReturned(inv, def);
                if (it == null && inv != null) it = FromRecord(inv, def, xdef, hasSeed, seed);
                if (it == null && inv != null && xdef != 0) it = FromReturned(inv, def);
            }
            catch (Exception ex) { CoopPlugin.Error("inventory place resolve", ex); }
            if (it != null) return it;
            if (!allowNew) { CoopPlugin.Say("[coop] inventory place: stored item " + a.Get("item") + " is gone and nothing stored matches def " + def + "; not made"); return null; }
            var d = BuildNet.Def<GameItemDefinition>(def);
            if (d == null || area == null) return null;
            CoopPlugin.Say("[coop] inventory place: nothing stored matches item def " + def + ", making a new one");
            it = Items.Spawn(d, area, BuildNet.V(a.Get("lp")), BuildNet.Fl(a.Get("rot")), BuildNet.I(a.Get("var"), -1), 0, false);
            return ApplyRide(it, a);
        }

        /// <summary>A ride bought from the ride building menu (RideBuildingMenu_Item.OnClickBuyRide [asm 0x2a96b40]) is made on the
        /// spot from a blueprint, not from a stored record: after PlaceInventoryItem the handler sets ECFunctional.Dysfunction = 0x80
        /// (not built yet) and calls ECFunctional.Changed, calls Upgrade(blueprint quality, false) and adds the upgrade's build time to
        /// ECExhibitRide.RideSecondsToBuild. Other copies spawned a plain base ride. The placing copy now sends those three values
        /// (ulvl, dys, rsb) with the place, and a copy that has to make the ride applies them.</summary>
        static void DescribeRide(GameItemInstance it, PlayerAction a)
        {
            if (it == null) return;
            var e = it.Entity;
            ECExhibitRide ride;
            if (!EM.TryGetComponentData<ECExhibitRide>(e, out ride)) return;
            a.Args["ulvl"] = Sys.S(it.UpgradeLevel);
            a.Args["rsb"] = Sys.S(ride.RideSecondsToBuild);
            ECFunctional f;
            if (EM.TryGetComponentData<ECFunctional>(e, out f)) a.Args["dys"] = Sys.S((long)f.Dysfunction);
        }

        /// <summary>Returns the ride to use from here on: Upgrade may replace the item with a new one (UpgradeComplete carries Old
        /// and New; see ItemsExtra upgrade.done), and then the old instance is stale, so the newest item at the same spot is taken.</summary>
        internal static GameItemInstance ApplyRide(GameItemInstance it, PlayerAction a)
        {
            if (it == null || a.Get("rsb") == "") return it;
            try
            {
                var e = it.Entity;
                if (a.Get("dys") != "")
                {
                    ECFunctional f;
                    if (EM.TryGetComponentData<ECFunctional>(e, out f))
                    {
                        f.Dysfunction = (Dysfunction)Sys.L(a.Get("dys"));
                        EM.SetComponentData(e, f);
                        ECFunctional.Changed(e);
                    }
                }
                int lvl = Sys.I(a.Get("ulvl"), 0);
                if (lvl > it.UpgradeLevel)
                {
                    var wp = it.WorldPosition;
                    long before = GameIds.Next;
                    it.Upgrade(lvl, false);
                    if (!TPS.Core.Entities.ManagedEntity.Exists(it) || !it.AddedToWorld)
                    {
                        GameItemInstance made = null;
                        foreach (var n in BuildNet.All<GameItemInstance>())
                            if (n.ID >= before && (n.WorldPosition - wp).sqrMagnitude < 0.01f && (made == null || n.ID < made.ID)) made = n;
                        if (made != null) it = made;
                        else CoopPlugin.Say("[coop] inventory place: the ride was replaced by its upgrade and the new one was not found");
                    }
                }
                e = it.Entity;   // the build time goes on the upgraded ride, not the replaced one
                ECExhibitRide ride;
                if (EM.TryGetComponentData<ECExhibitRide>(e, out ride))
                {
                    ride.RideSecondsToBuild = Sys.I(a.Get("rsb"), ride.RideSecondsToBuild);
                    EM.SetComponentData(e, ride);
                }
            }
            catch (Exception ex) { CoopPlugin.Error("inventory place: ride state", ex); }
            return it;
        }

        /// <summary>MoveItem inv=1 whose item this copy knows: if it is a stored exhibit (Inventory.ReturnedEntities), take it out of
        /// storage the game's way first (PlaceInventoryItem(Entity), cursor side off: removes it from the stored set and turns its
        /// object back on). Before, the move put it in the world while it was still listed in storage.</summary>
        internal static void Unstore(GameItemInstance it)
        {
            try
            {
                var inv = Inv;
                if (inv == null || it == null) return;
                var e = it.Entity;
                var set = inv.ReturnedEntities;
                if (set == null || !set.Contains(e)) return;
                Depth++;
                try { inv.PlaceInventoryItem(e); }
                finally { Depth--; }
            }
            catch (Exception ex) { CoopPlugin.Error("inventory place unstore", ex); }
        }

        /// <summary>Batch 38b: whether the item is a stored exhibit (listed in Inventory.ReturnedEntities).</summary>
        internal static bool IsStored(GameItemInstance it)
        {
            try { var inv = Inv; var set = inv != null && it != null ? inv.ReturnedEntities : null; return set != null && set.Contains(it.Entity); }
            catch (Exception) { return false; }
        }

        static GameItemInstance FromReturned(Inventory inv, long def)
        {
            var set = inv.ReturnedEntities;
            if (set == null) return null;
            Unity.Entities.Entity pick = default(Unity.Entities.Entity);
            bool found = false;
            foreach (var e in set)
            {
                var it = ItemOf(e);
                if (it == null || GameIds.DefId(it.Definition) != def) continue;
                pick = e; found = true; break;
            }
            if (!found) return null;
            Depth++;
            try { inv.PlaceInventoryItem(pick); }
            finally { Depth--; }
            return ItemOf(pick);
        }

        static GameItemInstance FromRecord(Inventory inv, long def, long xdef, bool hasSeed, int seed)
        {
            var list = inv.Items;
            if (list == null) return null;
            IInventoryItem pick = null, loose = null;
            for (int i = 0; i < list.Count && pick == null; i++)
            {
                var r = list[i];
                if (r == null) continue;
                var ex = r.TryCast<InventoryItem_Exhibit>();
                if (ex != null)
                {
                    if (xdef == 0) continue;
                    var rec = ex.ExhibitRecord;
                    if (GameIds.DefId(rec.Definition) != xdef) continue;
                    if (!hasSeed || rec.Seed == seed) pick = r; else if (loose == null) loose = r;
                    continue;
                }
                var ii = r.TryCast<InventoryItem_Item>();
                if (ii != null && xdef == 0 && ii.Item.ID == def) pick = r;
            }
            if (pick == null) pick = loose;
            if (pick == null) return null;
            Unity.Entities.Entity e;
            Depth++;
            try { e = inv.PlaceInventoryItem(pick, true); }
            finally { Depth--; }
            return ItemOf(e);
        }

        static GameItemInstance ItemOf(Unity.Entities.Entity e)
        {
            try
            {
                if (e.Index == 0 && e.Version == 0) return null;
                long id = ManagedEntityQueries.GetManagedID(e);
                var m = id == 0 ? null : GameIds.Find(id);
                return m == null ? null : m.TryCast<GameItemInstance>();
            }
            catch (Exception) { return null; }
        }

        // ---- intercepts

        /// <summary>Remember which record a cursor item was made from.</summary>
        [HarmonyPatch(typeof(Inventory), nameof(Inventory.PlaceInventoryItem), new[] { typeof(IInventoryItem), typeof(bool) })]
        static class Inv_PlaceRecord
        {
            static void Prefix(IInventoryItem item, out Rec __state)
            {
                __state = null;
                try
                {
                    var ex = item == null ? null : item.TryCast<InventoryItem_Exhibit>();
                    if (ex != null) { var rec = ex.ExhibitRecord; __state = new Rec { XDef = GameIds.DefId(rec.Definition), Seed = rec.Seed, HasSeed = true }; }
                }
                catch (Exception ex) { CoopPlugin.Error("Inv_PlaceRecord.Prefix", ex); }
            }

            static void Postfix(Unity.Entities.Entity __result, Rec __state)
            {
                try
                {
                    if (__state == null) return;
                    var it = ItemOf(__result);
                    if (it == null) return;
                    if (_made.Count > 64) _made.Clear();
                    _made[it.ID] = __state;
                }
                catch (Exception ex) { CoopPlugin.Error("Inv_PlaceRecord.Postfix", ex); }
            }
        }

        /// <summary>While a replay places a stored object: no cursor mode and no mouse warp on this copy.</summary>
        [HarmonyPatch(typeof(CursorManager), nameof(CursorManager.PushMode))]
        static class Inv_NoCursor
        {
            static bool Prefix() { return Depth == 0; }
        }

        [HarmonyPatch(typeof(CursorManager), nameof(CursorManager.MoveMouseCursorToWorldPosition))]
        static class Inv_NoMouseWarp
        {
            static bool Prefix() { return Depth == 0; }
        }
    }
}
