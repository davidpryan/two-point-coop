extern alias unitycore;
using System;
using HarmonyLib;
using TPS.Core;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using V3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop
{
    /// <summary>Items: place new (shop, exhibits, decorations), move existing / place from inventory, sell / release.
    ///
    /// Actions (ids are ManagedEntity.ID, see BuildNet):
    ///  * PlaceItem  item=&lt;id, host-assigned&gt; def=&lt;GameItemDefinition.ID&gt; area=&lt;FloorAreaInstance.ID&gt; lp=x,y,z rot=&lt;local yaw&gt; var=&lt;variation&gt;
    ///  * MoveItem   item def area lp rot [inv=1 placed from inventory, xdef seed: the stored record (InventoryPlace.cs)]
    ///  * SellItem   item [mode=release for animals]
    /// Items placed while a room is in build mode are not sent here: they travel with the room (Building.cs).
    ///
    /// Intercepts [IL names]: CursorModePlaceItem.PlaceItem (client click), CursorModePlaceItem.OnPlaceItem (host commit
    /// [guess: the commit after the reachability wait]), BuildLogic.SellItem / ReleaseAnimal (both sides).</summary>
    public static class Items
    {
        public static void Register()
        {
            ActionRegistry.On(ActionKind.PlaceItem, ApplyPlace);
            ActionRegistry.On(ActionKind.MoveItem, ApplyMove);
            ActionRegistry.On(ActionKind.SellItem, ApplySell);
        }

        /// <summary>Depth of room-level operations (sell/build a room): item sells inside them are part of that action.</summary>
        public static int InRoomOp;

        public static void Describe(GameItemInstance it, FloorAreaInstance area, PlayerAction a)
        {
            a.Args["item"] = GameIds.Str(it);
            a.Args["def"] = BuildNet.S(BuildNet.DefId(it.Definition));
            a.Args["area"] = BuildNet.S(BuildNet.Id(area ?? it.FloorArea));
            a.Args["lp"] = BuildNet.V(it.LocalPosition);
            a.Args["wp"] = BuildNet.V(it.WorldPosition);
            a.Args["rot"] = BuildNet.F(it.LocalRotation);
            a.Args["var"] = BuildNet.S(it.VariationID);
            ItemsExtra.DescribeLook(it, a);   // swatch + tint picked on the cursor (ItemsExtra.cs)
        }

        // ---- handlers

        static bool ApplyPlace(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            long hostId = replay ? BuildNet.L(a.Get("item")) : 0;
            if (replay && BuildNet.Item(hostId) != null) return true;   // already here (a repeat)
            var def = BuildNet.Def<GameItemDefinition>(BuildNet.L(a.Get("def")));
            if (def == null) { refuse = "unknown item definition " + a.Get("def"); return false; }
            var area = BuildNet.Area(BuildNet.L(a.Get("area")));
            if (area == null) { refuse = "unknown floor area " + a.Get("area"); return false; }
            if (!replay && !Building.AreaUsable(area, out refuse)) { CoopPlugin.Say("[coop] place item in area " + a.Get("area") + " refused: " + refuse); return false; }
            if (!replay && !Funds.Check(def.Cost, "that item", out refuse)) return false;
            if (!replay && !CareerGate.ItemOk(def, out refuse)) return false;
            if (!replay && a.Get("usewp") != "1" && !Geom.ItemPosOk(area, BuildNet.V(a.Get("lp")), "place item", out refuse)) return false;   // batch 40a
            var it = Spawn(def, area, BuildNet.V(a.Get("lp")), BuildNet.Fl(a.Get("rot")), BuildNet.I(a.Get("var"), -1), hostId, !replay);
            if (it == null) { refuse = "the game could not create the item"; return false; }
            ItemsExtra.ApplyLook(it, a);
            Final(a, it, replay);   // clients create it with the host's id and final position
            return true;
        }

        static bool ApplyMove(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            long id = BuildNet.L(a.Get("item"));
            var it = BuildNet.Item(id);
            var area = BuildNet.Area(BuildNet.L(a.Get("area")));
            if (area == null) { refuse = "unknown floor area " + a.Get("area"); return false; }
            if (!replay && !Building.AreaUsable(area, out refuse)) { CoopPlugin.Say("[coop] move item " + a.Get("item") + " refused: " + refuse); return false; }
            if (!replay && a.Get("usewp") != "1" && !Geom.ItemPosOk(area, BuildNet.V(a.Get("lp")), "move item", out refuse)) return false;   // batch 40a
            // Batch 36a: out of a room the host has open in edit mode (its native completion works from its blueprint)
            if (!replay && it != null && Building.HostEditingArea(it.FloorArea)) { refuse = "the host is editing that room"; CoopPlugin.Say("[coop] move item " + a.Get("item") + " refused: " + refuse); return false; }
            if (it != null && a.Get("inv") == "1") InventoryPlace.Unstore(it);
            else if (it == null && a.Get("inv") == "1")
            {
                // Host: a client names an object from the host's id range (a stored exhibit both copies know) that is gone here,
                // e.g. sold from storage meanwhile. Resolve would place another stored exhibit or make a free new item instead.
                // A new cursor object of the client's own has an id in the client-local range (GameIds.EnterClientRange).
                // Batch 29c: loosened. Whether the host's id lookup finds an exhibit that sits in storage is unverified, so such an
                // id still resolves from storage (same kind); only the last step, making a free new item, is refused for it.
                bool gone = !replay && id > 0 && id < GameIds.ClientLocalBase && id < GameIds.Next;
                // a new object from storage, a ride buy, an adoption...: only the placing copy knows its id (InventoryPlace.cs)
                it = InventoryPlace.Resolve(a, area, !gone);
                if (it == null && gone) { refuse = "that stored item is gone"; return false; }
                if (it != null && replay) BuildNet.Bind(id, it);
            }
            if (it == null) { refuse = "no item " + a.Get("item"); return false; }
            MoveTo(it, area, BuildNet.V(a.Get("lp")), BuildNet.Fl(a.Get("rot")));
            Final(a, it, replay);
            return true;
        }

        /// <summary>A client's request names the area under its cursor, and its local position may be relative to another
        /// area (usewp=1): place by world position then. On the host, rewrite the args with the final result.</summary>
        static void Final(PlayerAction a, GameItemInstance it, bool replay)
        {
            if (a.Get("usewp") == "1")
            {
                try { it.WorldPosition = BuildNet.V(a.Get("wp")); it.SyncItemGameObjectWithPosition(); }
                catch (Exception ex) { CoopPlugin.Error("place by world position", ex); }
            }
            if (replay) return;
            Geom.ItemLanded(it, "item " + (a.Kind == ActionKind.MoveItem ? "move" : "place"));   // batch 40a: warn only
            string inv = a.Get("inv");
            Describe(it, null, a);
            a.Args.Remove("usewp");
            if (inv != "") a.Args["inv"] = inv;
        }

        static bool ApplySell(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            var it = BuildNet.Item(BuildNet.L(a.Get("item")));
            if (it == null)
            {
                if (replay) return true;   // gone already here
                refuse = "no item " + a.Get("item"); return false;
            }
            if (!replay && !it.CanBeSold && a.Get("mode") != "release") { refuse = "that item cannot be sold"; return false; }
            if (!replay && Building.HostEditingArea(it.FloorArea)) { refuse = "the host is editing that room"; CoopPlugin.Say("[coop] sell item " + a.Get("item") + " refused: " + refuse); return false; }   // Batch 36a
            bool release = a.Get("mode") == "release";
            if (release) BuildLogic.ReleaseAnimal(it, true, false, false, true);
            else BuildLogic.SellItem(it, true, false, false, true);
            if (SoldGone(it)) return true;
            // Batch 29b [asm]: SellItem is only a class-init check and a tail call to ExecuteSellItem with the same arguments;
            // ReleaseAnimal raises one GameEvent and then tail-calls ExecuteReleaseAnimal the same way. Neither opens a prompt,
            // so there is nothing to close, and the batch 27a second Execute call only ran the same sale again (a double pay if
            // the item left the world late). It is gone: a sale that did not happen is refused (host) or logged (replay).
            if (replay) { CoopPlugin.Say("[coop] sell replay: item " + a.Get("item") + " is still placed here"); return true; }
            refuse = "the sale did not go through on the host"; return false;
        }

        static bool SoldGone(GameItemInstance it)
        {
            try { return !TPS.Core.Entities.ManagedEntity.Exists(it) || !it.AddedToWorld; }
            catch (Exception) { return true; }
        }

        // ---- game-side operations used by the handlers (one place to fix after the first live test)

        /// <summary>Create a placed, purchased item without the cursor [guess: InitParams + AddToWorld + Register + Item/Place
        /// event is what CursorModePlaceItem's commit amounts to]. hostId != 0 asks for that id (replay).</summary>
        public static GameItemInstance Spawn(GameItemDefinition def, FloorAreaInstance area, V3 lp, float rot, int variation, long hostId, bool charge)
        {
            var p = GameItemInstance.InitParams.Defaults();
            p.Definition = def;
            p.FloorArea = area;
            p.LocalPosition = lp;
            p.LocalRotationYaw = rot;
            if (variation >= 0) p.VariationID = new Il2CppSystem.Nullable<int>(variation);
            p.SavedID = BuildNet.SavedId(hostId);
            var it = GameItemInstance.Create(ref p);
            if (it == null) return null;
            BuildNet.Bind(hostId, it);
            try
            {
                if (it.FloorArea == null || it.FloorArea.Pointer != area.Pointer) it.SetFloorArea(area, true, true);
                it.SetLocalPosition(lp, true, true);
                it.LocalRotation = rot;
                it.SyncItemGameObjectWithPosition();
                if (!it.AddedToWorld) it.AddToWorld();
                if (!it.IsRegistered) it.Register();
            }
            catch (Exception ex) { CoopPlugin.Error("spawn item setup " + it.ID, ex); }
            bool bought = it.HasBeenPurchased;
            RaisePlace(it, null, new V3(0, 0, 0), 0f);
            if (!it.HasBeenPurchased)
            {
                // nothing in the Place handlers charged for it: do it here (the host's balance is the truth; clients mirror it)
                if (charge && !bought) BuildNet.Charge(it.Cost, FinanceManager.BudgetType.ItemsBuildExpense);
                it.HasBeenPurchased = true;
            }
            return it;
        }

        /// <summary>Move an existing (or inventory) item [guess: remove from world, reposition, re-add, Item/Place].</summary>
        public static void MoveTo(GameItemInstance it, FloorAreaInstance area, V3 lp, float rot)
        {
            var oldArea = it.FloorArea;
            V3 owp = it.WorldPosition;
            float orot = it.WorldRotation;
            if (it.AddedToWorld) it.RemoveFromWorld();
            if (oldArea == null || oldArea.Pointer != area.Pointer) it.SetFloorArea(area, true, true);
            it.SetLocalPosition(lp, true, true);
            it.LocalRotation = rot;
            it.SyncItemGameObjectWithPosition();
            it.AddToWorld();
            RaisePlace(it, oldArea, owp, orot);
        }

        public static void RaisePlace(GameItemInstance it, FloorAreaInstance oldArea, V3 owp, float orot)
        {
            var e = new GameEvent.Item.Place();
            e.Item = it;
            e.PlacedBy = ItemPlacedBy.Player;
            e.OriginalParentFloorArea = oldArea;
            e.OriginalWorldPosition = owp;
            e.OriginalWorldRotation = orot;
            try { GameEv.Raise(e); }
            catch (Exception ex)
            {
                CoopPlugin.Error("raise Item/Place (falling back to BuildLogic.OnGameItemPlace)", ex);
                try { BuildLogic.Instance.OnGameItemPlace(ref e); } catch (Exception ex2) { CoopPlugin.Error("OnGameItemPlace", ex2); }
            }
        }

        internal static bool InRoomBuild()
        {
            try { return BuildLogic.IsInRoomBuildMode(); } catch (Exception) { return false; }
        }
    }

    // ---- intercepts

    /// <summary>Client: the click that places the item on the cursor becomes a PlaceItem/MoveItem request. A moved item goes
    /// back where it was (the host's replay moves it); a new item stays on the cursor for the next placement unless the
    /// cursor was single-place.</summary>
    [HarmonyPatch(typeof(CursorModePlaceItem), nameof(CursorModePlaceItem.PlaceItem))]
    static class Item_PlaceClick
    {
        static bool Prefix(CursorModePlaceItem __instance)
        {
            try
            {
                if (!BuildNet.ClientGate || Items.InRoomBuild()) return true;
                var it = __instance.Item;
                if (it == null || !__instance.IsItemValidForPlacement()) return true;   // the game shows its own reason
                bool inv = __instance._placedFromInventory;
                bool existing = inv || __instance._editMode == CursorModePlaceItem.EditMode.Existing;
                var a = BuildNet.New(existing ? ActionKind.MoveItem : ActionKind.PlaceItem);
                FloorAreaInstance area = null;
                try { area = __instance.GetAreaPlacingIn(it.WorldPosition); } catch (Exception) { }
                Items.Describe(it, area, a);
                if (area != null && (it.FloorArea == null || it.FloorArea.Pointer != area.Pointer)) a.Args["usewp"] = "1";
                if (!existing) a.Args.Remove("item");   // the host assigns the id
                if (inv) { a.Args["inv"] = "1"; InventoryPlace.Describe(it, a); }
                if (!BuildNet.Request(a)) return true;
                if (existing || __instance._forceSinglePlace) BuildNet.Later(() => BuildLogic.CancelPlacement());
                return false;
            }
            catch (Exception ex) { CoopPlugin.Error("Item_PlaceClick", ex); return true; }
        }
    }

    /// <summary>Host: report a committed placement (new item, moved item, item from inventory).</summary>
    [HarmonyPatch(typeof(CursorModePlaceItem), nameof(CursorModePlaceItem.OnPlaceItem))]
    static class Item_PlaceCommit
    {
        sealed class St { public GameItemInstance Item; public bool Existing, Inv; }

        static void Prefix(CursorModePlaceItem __instance, bool bPlacementCancelled, out object __state)
        {
            __state = null;
            try
            {
                if (bPlacementCancelled || !BuildNet.HostCapture || Items.InRoomOp > 0 || Items.InRoomBuild()) return;
                var it = __instance.Item;
                if (it == null) return;
                bool inv = __instance._placedFromInventory;
                __state = new St { Item = it, Inv = inv, Existing = inv || __instance._editMode == CursorModePlaceItem.EditMode.Existing };
            }
            catch (Exception ex) { CoopPlugin.Error("Item_PlaceCommit.Prefix", ex); }
        }

        static void Postfix(bool bPlacementCancelled, object __state)
        {
            try
            {
                var st = __state as St;
                if (st == null || bPlacementCancelled) return;
                var it = st.Item;
                if (it == null || it.FloorArea == null) return;
                var a = BuildNet.New(st.Existing ? ActionKind.MoveItem : ActionKind.PlaceItem);
                Items.Describe(it, null, a);
                if (st.Inv) { a.Args["inv"] = "1"; InventoryPlace.Describe(it, a); }
                BuildNet.Report(a);
            }
            catch (Exception ex) { CoopPlugin.Error("Item_PlaceCommit.Postfix", ex); }
        }
    }

    /// <summary>Shared by SellItem/ExecuteSellItem and ReleaseAnimal/ExecuteReleaseAnimal (batch 29b [asm]: each outer call tail-calls its Execute one). The game may show a prompt in the
    /// outer method and run the Execute one from its callback, or call one inside the other [guess: no IL bodies], so: only
    /// the outermost call counts, the client gates it, and the host reports only once the item really left the world.</summary>
    internal static class SellGate
    {
        static int _depth;

        sealed class St { public GameItemInstance Item; public long Id; public bool Outer; }

        public static bool Prefix(GameItemInstance item, bool soldByPlayer, string mode, out object state)
        {
            var st = new St { Outer = _depth == 0 };
            state = st;
            _depth++;
            try
            {
                if (!st.Outer || item == null || !soldByPlayer || Items.InRoomOp > 0 || Items.InRoomBuild()) return true;
                if (!item.AddedToWorld) return true;
                if (!item.HasBeenPurchased)
                {
                    // a new item still on the cursor: a local cancel. Outside placement mode an unpurchased item is one the level
                    // came with (never bought), and selling it must still go through the host.
                    bool cursor = false;
                    try { cursor = BuildLogic.IsInItemPlacementMode(); } catch (Exception) { }
                    if (cursor) return true;
                }
                if (BuildNet.HostCapture) { st.Item = item; st.Id = item.ID; return true; }
                if (!BuildNet.ClientGate) return true;
                var a = BuildNet.New(ActionKind.SellItem);
                a.Args["item"] = GameIds.Str(item);
                if (mode != null) a.Args["mode"] = mode;
                if (!BuildNet.Request(a)) return true;
                // sold from the cursor (picked up, then delete): put it back; the host's replay sells it
                bool placing = false;
                try { placing = BuildLogic.IsInItemPlacementMode(); } catch (Exception) { }
                if (placing) BuildNet.Later(() => BuildLogic.CancelPlacement());
                return false;
            }
            catch (Exception ex) { CoopPlugin.Error("SellGate", ex); return true; }
        }

        /// <summary>Finalizer body: ends what <see cref="Prefix"/> counted (runs even when the sell throws).</summary>
        public static void Unwind(object state)
        {
            if (state != null && _depth > 0) _depth--;
        }

        public static void ResetDepth() { _depth = 0; }

        public static void Postfix(object state, string mode)
        {
            var st = state as St;
            if (st == null || st.Id == 0) return;
            try
            {
                bool gone = !TPS.Core.Entities.ManagedEntity.Exists(st.Item) || !st.Item.AddedToWorld;
                if (!gone) return;   // a confirmation prompt opened instead; its Execute call reports later
                var a = BuildNet.New(ActionKind.SellItem);
                a.Args["item"] = BuildNet.S(st.Id);
                if (mode != null) a.Args["mode"] = mode;
                BuildNet.Report(a);
            }
            catch (Exception ex) { CoopPlugin.Error("SellGate.Postfix", ex); }
        }
    }

    [HarmonyPatch(typeof(BuildLogic), nameof(BuildLogic.SellItem))]
    static class Item_Sell
    {
        static bool Prefix(GameItemInstance item, bool soldByPlayer, out object __state) { return SellGate.Prefix(item, soldByPlayer, null, out __state); }
        static void Postfix(object __state) { SellGate.Postfix(__state, null); }
        static void Finalizer(object __state) { SellGate.Unwind(__state); }
    }

    [HarmonyPatch(typeof(BuildLogic), nameof(BuildLogic.ExecuteSellItem))]
    static class Item_ExecuteSell
    {
        static bool Prefix(GameItemInstance item, bool soldByPlayer, out object __state) { return SellGate.Prefix(item, soldByPlayer, null, out __state); }
        static void Postfix(object __state) { SellGate.Postfix(__state, null); }
        static void Finalizer(object __state) { SellGate.Unwind(__state); }
    }

    [HarmonyPatch(typeof(BuildLogic), nameof(BuildLogic.ReleaseAnimal))]
    static class Item_Release
    {
        static bool Prefix(GameItemInstance item, bool soldByPlayer, out object __state) { return SellGate.Prefix(item, soldByPlayer, "release", out __state); }
        static void Postfix(object __state) { SellGate.Postfix(__state, "release"); }
        static void Finalizer(object __state) { SellGate.Unwind(__state); }
    }

    [HarmonyPatch(typeof(BuildLogic), nameof(BuildLogic.ExecuteReleaseAnimal))]
    static class Item_ExecuteRelease
    {
        static bool Prefix(GameItemInstance item, bool soldByPlayer, out object __state) { return SellGate.Prefix(item, soldByPlayer, "release", out __state); }
        static void Postfix(object __state) { SellGate.Postfix(__state, "release"); }
        static void Finalizer(object __state) { SellGate.Unwind(__state); }
    }
}
