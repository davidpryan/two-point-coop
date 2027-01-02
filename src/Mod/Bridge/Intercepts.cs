using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    // Game intercepts for the co-op bridge. Rules for every patch here:
    //  * Role.Solo (or no bridge) and our own Apply/decision calls (GameBridge.Applying) pass straight through: vanilla behaviour.
    //  * Host: the game runs natively; the action is raised flagged done=1 so the session only broadcasts it.
    //  * Client: the prefix raises the action and skips the game's code; the host's answer arrives through Apply.
    //  * Nothing may throw into the game: every body is wrapped, a failure means "let the game do it".
    // Patch classes carry [HarmonyPatch] + TargetMethod so tools/hook-inventory checks them; Main applies them with
    // Intercepts.Install (tolerant: one bad target is logged, the rest still install).

    internal static class Intercepts
    {
        public static int Install(Harmony h)
        {
            int ok = 0;
            foreach (Type t in typeof(Intercepts).Assembly.GetTypes().Where(t => t.Namespace == "TwoPointCoop.Mod.Bridge" && t.GetCustomAttributes(typeof(HarmonyPatch), true).Length > 0))
            {
                try { h.CreateClassProcessor(t).Patch(); ok++; }
                catch (Exception ex) { Log.Error("bridge patch " + t.Name + " failed (that intercept is inactive)", ex); }
            }
            Log.Write("Bridge intercepts installed: " + ok);
            return ok;
        }

        public static string S(int v) { return Inv.S(v); }
        public static Dictionary<string, string> Args(params string[] kv)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i + 1 < kv.Length; i += 2) d[kv[i]] = kv[i + 1];
            return d;
        }

        /// <summary>The first method of <paramref name="host"/> (or a type nested in it, e.g. a lambda display class) whose IL
        /// reads field <paramref name="f"/> (ldfld/ldsfld token scan). Used to patch UI lambdas the compiler names
        /// "&lt;Method&gt;b__N_M", whose exact names are not stable across builds. Throws when none is found (the patch is skipped).</summary>
        public static MethodBase ClosureReading(Type host, FieldInfo f)
        {
            int tok = f.MetadataToken;
            var types = new List<Type> { host }; types.AddRange(host.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public));
            foreach (Type t in types)
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!m.Name.Contains("b__") || m.Module != f.Module) continue;
                    MethodBody body = m.GetMethodBody(); if (body == null) continue;
                    byte[] il = body.GetILAsByteArray();
                    for (int i = 0; i + 4 < il.Length; i++)
                        if ((il[i] == 0x7B || il[i] == 0x7E) && BitConverter.ToInt32(il, i + 1) == tok) return m;
                }
            throw new MissingMethodException(host.FullName + ": no lambda reads " + f.Name);
        }

        /// <summary>The menu object behind a UI lambda: the lambda's own instance, or the display class's captured "this".</summary>
        public static object LambdaOwner(object inst)
        {
            if (inst == null) return null;
            FieldInfo outer = inst.GetType().GetField("<>4__this", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return outer != null ? outer.GetValue(inst) : inst;
        }

        /// <summary>Sell one placed item (all sell paths funnel here). True = skip the game's own sell.</summary>
        /// <summary>Display name of a room / item for the who-did-what feed (the object is gone by the time the action is shown). "" when unknown.</summary>
        public static string RoomLabel(Room r) { try { string n = r == null || r.Definition == null ? null : r.Definition.GetLocalisedName(); return string.IsNullOrEmpty(n) || n.StartsWith("<!-", StringComparison.Ordinal) ? "" : n; } catch (Exception) { return ""; } }
        public static string ItemLabel(RoomItem it) { try { var d = it == null ? null : it.Definition as RoomItemDefinition; string n = d == null ? null : d.ToLocalisedString(); return string.IsNullOrEmpty(n) || n.StartsWith("<!-", StringComparison.Ordinal) ? "" : n; } catch (Exception) { return ""; } }

        public static bool SellItem(RoomItem item)
        {
            if (!GameBridge.Active || item == null) return false;
            Room room = item.OwningRoom;
            if (room == null || item is LandscapeRoomItem || !(item.Definition is RoomItemDefinition)) return false;
            var b = GameBridge.Instance;
            int id = b.Nid(item);
            if (id == 0) { Log.Write("BRIDGE sell blocked: item has no NetId (not synced yet)"); return GameBridge.IsClient; }
            bool block = GameBridge.Gate(ActionKind.SellItem, Args("item", S(id), "nm", ItemLabel(item)));
            if (!block && GameBridge.IsHost) b.Ids.Remove(item);
            return block;
        }
    }

    /// <summary>Client: the authoritative balance is the host's (HostState), so the client must never change _balance itself. But
    /// ModifyBalance also does the presentation/statistics side (OnMoneyEarned, Room.OnRevenueEarned + OnMoneyEarnedInRoom,
    /// OnRegularExpense/OnSporadicExpense, the +/- popup) and blocking it whole dropped all of that. So on a client the prefix runs
    /// those parts itself (same conditions and order as the game) and skips only the _balance write and OnBalanceUpdated (the
    /// host's value reaches the Balance setter, which fires OnBalanceUpdated). Subscribers of OnBalanceUpdated (fail state,
    /// metagame bank stats, menus) therefore never see a client-local drifting balance.</summary>
    [HarmonyPatch] static class Bridge_ModifyBalance
    {
        static FieldInfo fAmount, fEarned, fRegular, fRoom, fPos;
        static MethodBase TargetMethod() { return P.Find(typeof(FinanceManager), "ModifyBalance"); }
        static bool Prefix(FinanceManager __instance, object modifyParams)
        {
            if (!GameBridge.IsClient) return true;
            try
            {
                if (fAmount == null)
                {
                    Type t = modifyParams.GetType();
                    fRoom = Refl.Field(t, "Room"); fPos = Refl.Field(t, "InWorldMessagePosition");
                    fEarned = Refl.Field(t, "ConsiderAsEarned"); fRegular = Refl.Field(t, "ConsiderAsRegularExpense");
                    fAmount = Refl.Field(t, "Amount");
                }
                int amount = (int)fAmount.GetValue(modifyParams);
                var level = Game.Level;
                if (amount == 0 || level == null || (__instance.Balance <= level.Config.FailStateBalanceGameOver && !DebugVars.DisableBankruptcyFailure.Value)) return false;
                bool earned = (bool)fEarned.GetValue(modifyParams), regular = (bool)fRegular.GetValue(modifyParams);
                var room = (Room)fRoom.GetValue(modifyParams);
                var pos = (Vector3?)fPos.GetValue(modifyParams);
                if (amount > 0 && earned)
                {
                    __instance.OnMoneyEarned.InvokeSafe(amount, pos);
                    if (room != null) { room.OnRevenueEarned(amount); __instance.OnMoneyEarnedInRoom.InvokeSafe(amount, room); }
                }
                if (amount < 0)
                {
                    if (regular) __instance.OnRegularExpense.InvokeSafe(-amount);
                    else __instance.OnSporadicExpense.InvokeSafe(-amount);
                }
                if (pos.HasValue && level.InWorldMessages != null)
                    level.InWorldMessages.ShowMessage(StringUtils.FormatCurrency(amount), pos.Value, 2f, amount >= 0 ? InWorldMessages.MessageType.Income : InWorldMessages.MessageType.Cost);
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_ModifyBalance", ex); return false; }   // never write a client-local balance
        }
    }

    // ---- rooms ----------------------------------------------------------------------------------------------------------

    /// <summary>Client: the accept of a new/edited room blueprint. Raises BuildRoom/EditRoom with the blueprint and turns the local
    /// accept into a cancel (the room appears when the host's replay arrives). Host: see Bridge_ApplyRoomChanges.</summary>
    [HarmonyPatch] static class Bridge_TransitionToNullState
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildingLogic), "TransitionToNullState"); }
        static void Prefix(BuildingLogic __instance, ref bool applyChanges)
        {
            try
            {
                if (!applyChanges || !GameBridge.IsClient || !GameBridge.Active) return;
                string state = Refl.Get(__instance, "_currentState").ToString();
                object st; Room edited = null; ActionKind kind;
                if (state == "NewRoom") { st = Refl.Get(__instance, "_newRoomState"); kind = ActionKind.BuildRoom; }
                else if (state == "EditRoomBlueprint") { st = Refl.Get(__instance, "_editRoomBlueprintState"); kind = ActionKind.EditRoom; edited = (Room)Refl.Get(st, "RoomBeingEdited"); }
                else return;   // EditRoomObjects: items go through PlaceItem
                var bp = (FloorPlan)Refl.Get(st, "BlueprintFloorPlan");
                var plan = RoomPlan.Capture(bp, Refl.Get(st, "WallVisualOverride"), Refl.Get(st, "FloorVisualOverride"),
                    edited == null ? null : (Func<RoomItem, int>)(it => EditSync.SourceId(it, edited)), EditSync.TakeSkip());
                var args = new Dictionary<string, string>();
                string sell = EditSync.TakeSell(); if (sell.Length > 0) args["sell"] = sell;   // other floor plans' items the accept sold
                if (edited != null)
                {
                    int rid = GameBridge.Instance.Nid(edited);
                    if (rid == 0) { Log.Write("BRIDGE edit-room dropped: room has no NetId"); applyChanges = false; return; }
                    args["room"] = Inv.S(rid);
                }
                GameBridge.Gate(kind, args, plan.ToBytes());
                applyChanges = false;
            }
            catch (Exception ex) { Log.Error("Bridge_TransitionToNullState", ex); }
        }
    }

    /// <summary>Host: after the game committed a room (its own accept, or our Apply: skipped), number it and tell the session.</summary>
    [HarmonyPatch] static class Bridge_ApplyRoomChanges
    {
        sealed class St { public byte[] Blob; public RoomPlan Plan; public string Sell; public bool Edit; public List<RoomItem> OldItems; }
        static MethodBase TargetMethod() { return P.Find(typeof(BuildingLogic), "ApplyRoomChanges"); }
        static void Prefix(Room roomBeingEdited, FloorPlan newFloorPlan, object wallVisualOverride, object floorVisualOverride, out object __state)
        {
            __state = null;
            try
            {
                if (!GameBridge.IsHost || !GameBridge.Active) return;
                var st = new St { Edit = roomBeingEdited.FloorPlan != null };
                if (st.Edit) st.OldItems = new List<RoomItem>(roomBeingEdited.FloorPlan.Items);
                st.Plan = RoomPlan.Capture(newFloorPlan, wallVisualOverride, floorVisualOverride,
                    st.Edit ? (Func<RoomItem, int>)(it => EditSync.SourceId(it, roomBeingEdited)) : null, EditSync.TakeSkip());
                st.Blob = st.Plan.ToBytes();
                st.Sell = EditSync.TakeSell();
                __state = st;
            }
            catch (Exception ex) { Log.Error("Bridge_ApplyRoomChanges.Prefix", ex); }
        }
        static void Postfix(Room roomBeingEdited, FloorPlan newFloorPlan, object __state)
        {
            try
            {
                var st = __state as St; if (st == null) return;
                var b = GameBridge.Instance;
                if (st.OldItems != null) foreach (RoomItem it in st.OldItems) b.Ids.Remove(it);
                var args = Intercepts.Args("room", Intercepts.S(b.Ids.Assign(roomBeingEdited)));
                // ids per blob entry (the captured item objects), kept items keep their NetId; never by floor-plan position
                var ids = new List<string>();
                for (int i = 0; i < st.Plan.Items.Count; i++) ids.Add(Intercepts.S(b.AssignEntry(st.Plan.Items[i], st.Plan.Captured[i], true)));
                args["items"] = string.Join(",", ids.ToArray());
                if (!string.IsNullOrEmpty(st.Sell)) { args["sell"] = st.Sell; foreach (string sid in st.Sell.Split(',')) b.Ids.Remove(Inv.I(sid)); }
                b.Raise(st.Edit ? ActionKind.EditRoom : ActionKind.BuildRoom, args, st.Blob, true);
            }
            catch (Exception ex) { Log.Error("Bridge_ApplyRoomChanges.Postfix", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_DeleteRoomInternal
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildEvents), "DeleteRoomInternal"); }   // runs after the sell confirmation popup
        static bool Prefix(Room room)
        {
            try
            {
                if (!GameBridge.Active || room == null || room.Definition.IsHospitalOrBay || room.Definition.IsHospitalUnbuilt) return true;
                var b = GameBridge.Instance;
                int id = b.Nid(room);
                if (id == 0) { Log.Write("BRIDGE delete-room: room has no NetId"); return !GameBridge.IsClient; }
                bool block = GameBridge.Gate(ActionKind.DeleteRoom, Intercepts.Args("room", Intercepts.S(id), "nm", Intercepts.RoomLabel(room)));
                if (!block) b.Forget(room);
                return !block;
            }
            catch (Exception ex) { Log.Error("Bridge_DeleteRoomInternal", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_OpenCloseRoom
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SelectMenuRoom), "OpenCloseButton"); }
        static bool Prefix(object __instance)
        {
            try
            {
                if (!GameBridge.Active) return true;
                var room = Refl.Get(__instance, "_room") as Room; if (room == null) return true;
                int id = GameBridge.Instance.Nid(room); if (id == 0) return !GameBridge.IsClient;
                bool block = GameBridge.Gate(ActionKind.OpenCloseRoom, Intercepts.Args("room", Intercepts.S(id), "open", room.IsOpen ? "0" : "1"));
                if (block) ((SelectMenuBase)__instance).CloseMenu();
                return !block;
            }
            catch (Exception ex) { Log.Error("Bridge_OpenCloseRoom", ex); return true; }
        }
    }

    // ---- items ----------------------------------------------------------------------------------------------------------

    /// <summary>Placing or moving an item in a built room or the hospital (a blueprint floor plan is not networked: the whole
    /// blueprint goes with BuildRoom/EditRoom). Client: skip PlaceItem and answer as the game would (more placements or done).</summary>
    [HarmonyPatch] static class Bridge_PlaceItem
    {
        sealed class St { public ActionKind Kind; public Dictionary<string, string> Args; public RoomItem Cursor; public FloorPlan Plan; public int Before; }
        static MethodBase TargetMethod() { return P.Find(typeof(CursorRoomItem), "PlaceItem"); }
        static bool Prefix(object __instance, ref bool __result, out object __state)
        {
            __state = null;
            try
            {
                if (!GameBridge.Active) return true;
                var fp = Refl.Get(__instance, "_floorPlan") as FloorPlan;
                var item = Refl.Get(__instance, "_roomItem") as RoomItem;
                if (fp == null || item == null || fp is BlueprintFloorPlan || item is LandscapeRoomItem) return true;
                // a workshop item (RoomItemDefinitionUGC) has no definition name: no other copy could build it (sweep 18, S18-1)
                if (LoadGuard.BlocksWorkshopItem(true, item.Definition is RoomItemDefinitionUGC))
                {
                    Log.Write("BRIDGE place refused: workshop item");
                    try { CoopUi.Toast(LoadGuard.NoWorkshopItems, ToastKind.Warn); } catch (Exception) { }
                    __result = false; return false;
                }
                var def = item.Definition as RoomItemDefinition; if (def == null || def.ItemType == RoomItemDefinition.Type.Landscape) return true;
                var b = GameBridge.Instance;
                int rid = b.Nid(fp.OwningRoom);
                // a client without a NetId for the room still sends the request (room 0, with wpos/rdef below): the host finds its room by position
                bool canLocate = false; try { canLocate = fp.OwningRoom != null && Defs.Name(fp.OwningRoom.Definition).Length > 0; } catch (Exception) { }
                if (rid == 0 && !canLocate) { Log.Write("BRIDGE place blocked: floor plan owner has no NetId"); if (!GameBridge.IsClient) return true; __result = false; return false; }
                bool existing = Refl.Get(__instance, "_editMode").ToString() == "Existing";
                var args = Intercepts.Args("room", Intercepts.S(rid), "def", Defs.Name(def), "pos", Inv.V(item.LocalPosition), "rot", Inv.S(item.Rotation));
                // where it goes in the world and in which kind of room: a copy that has no NetId for the room (a hospital area the plots
                // rebuilt on each copy: PC run, "unknown room 583") finds the same room by position (GameBridge.RoomForItem)
                try { args["wpos"] = Inv.V(item.WorldPosition); args["rdef"] = Defs.Name(fp.OwningRoom.Definition); } catch (Exception) { }
                ActionKind kind = existing ? ActionKind.MoveItem : ActionKind.PlaceItem;
                args["nm"] = Intercepts.ItemLabel(item);
                if (existing) args["item"] = Intercepts.S(b.Nid(item));
                if (GameBridge.IsClient && existing && args["item"] == "0")
                {
                    // an item the host never numbered for us (failed bind): a request for "item 0" is refused and the item would stay off
                    // its floor plan here for good. Let the move happen locally (the digest/resync brings the copies together).
                    Log.Write("BRIDGE move not sent: the item has no NetId here; moved locally only");
                    return true;
                }
                if (GameBridge.IsClient)
                {
                    GameBridge.Gate(kind, args);
                    bool single = (bool)Refl.Get(__instance, "_endOnPlace") || ((IRoomItemDefinition)Refl.Get(__instance, "_definition")).SinglePlace;
                    if (existing)
                    {
                        // Do what the skipped PlaceItem does for EditMode.Existing before it returns: stop editing and let go of the item.
                        // Otherwise _roomItem stays set, and the cursor's Destroy (popped by the cancel that follows) runs DestroyRoomItem,
                        // which SELLS and destroys the item locally (OnRoomItemSold + Destroy) while the move request is in flight.
                        // The item stays off the floor plan until the host's MoveItem replay puts the same object back.
                        Game.Level.BuildingLogic.StopEditingRoomObject(item);
                        if (item.Visual != null) item.Visual.DisableAndDestroyEditingVisuals();
                        Refl.Set(__instance, "_roomItem", null);
                        b.MoveSent(item);   // counted where it was lifted from until the replay or refusal (digests)
                    }
                    __result = existing || single;
                    return false;
                }
                // Host: a client is editing that room. The postfix raises directly (no Gate), so the lock was never asked and the host's
                // item landed inside the client's edit. Refuse the placement (the item stays on the cursor, as for an invalid spot).
                if (b.HostBlockedByLock(kind, args)) { __result = false; return false; }
                __state = new St { Kind = kind, Args = args, Cursor = item, Plan = fp, Before = fp.Items.Count };
            }
            catch (Exception ex) { Log.Error("Bridge_PlaceItem.Prefix", ex); }
            return true;
        }
        static void Postfix(object __state)
        {
            try
            {
                var st = __state as St; if (st == null) return;
                var b = GameBridge.Instance;
                RoomItem placed = st.Kind == ActionKind.MoveItem ? st.Cursor : (st.Plan.Items.Count > st.Before ? st.Plan.Items[st.Plan.Items.Count - 1] : null);
                if (placed == null) return;
                st.Args["item"] = Intercepts.S(b.Nid(placed));
                b.Raise(st.Kind, st.Args, null, true);
            }
            catch (Exception ex) { Log.Error("Bridge_PlaceItem.Postfix", ex); }
        }
    }

    /// <summary>Right-click (or leaving the tool) while moving a placed item: CursorRoomItem.DestroyRoomItem sells it (OnRoomItemSold +
    /// destroy). This path bypassed BuildEvents.CursorDeleteObject, so the host sold silently (clients kept the item: world.items
    /// digest diff, resync) and a client sold only its own copy. Host: raise SellItem done=1. Client: ask the host to sell; the local
    /// copy is already off the floor plan and is destroyed here as in vanilla (ApplySellItem tolerates the missing id on the replay).</summary>
    [HarmonyPatch] static class Bridge_CancelMoveSell
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CursorRoomItem), "DestroyRoomItem"); }
        static void Prefix(object __instance)
        {
            try
            {
                if (!GameBridge.Active) return;
                var item = Refl.Get(__instance, "_roomItem") as RoomItem;
                if (item == null || item is LandscapeRoomItem || Refl.Get(__instance, "_editMode").ToString() != "Existing") return;
                var fp = Refl.Get(__instance, "_floorPlan") as FloorPlan;
                if (fp == null || fp is BlueprintFloorPlan) return;
                var b = GameBridge.Instance;
                int id = b.Ids.IdOf(item); if (id == 0) return;
                if (GameBridge.IsClient && b.PutBackForSell(item, __instance))
                {
                    // Client: the item goes back where it was picked up and the host is asked to sell it; the replay sells it here
                    // too. A refused sell (another player holds or changed the item) leaves it in place instead of sold on this copy only.
                    GameBridge.Gate(ActionKind.SellItem, Intercepts.Args("item", Intercepts.S(id)));
                    return;
                }
                GameBridge.Gate(ActionKind.SellItem, Intercepts.Args("item", Intercepts.S(id)));
                b.Ids.Remove(item);
            }
            catch (Exception ex) { Log.Error("Bridge_CancelMoveSell", ex); }
        }
    }

    /// <summary>The cancel-edit popup of a room blueprint edit (HospitalHUDManager.TryQuitEditRoomPrompt, the lambda answering the
    /// "sell invalid items" variant): on "yes" it sells the hospital-floor items standing on the room's footprint through
    /// OnRoomItemSold/OnRoomItemDestroy, a path that bypasses CursorDeleteObject. The host sold silently (clients kept the items: digest
    /// diff, resync); a client sold only its copy. As for a cancelled move (Bridge_CancelMoveSell): the host raises SellItem done=1, a
    /// client asks the host to sell (its copy goes as in vanilla; the replay tolerates the missing id). Void prefix: nothing else
    /// patches the lambda.</summary>
    [HarmonyPatch] static class Bridge_CancelEditSell
    {
        static MethodBase TargetMethod() { return Intercepts.ClosureReading(typeof(HospitalHUDManager), typeof(BuildEvents).GetField("OnRoomItemSold")); }
        static void Prefix(object __instance, object[] __args)
        {
            try
            {
                if (!GameBridge.Active || __args == null || __args.Length == 0 || !(__args[0] is int) || (int)__args[0] != 0) return;
                List<RoomItem> items = ItemsOf(__instance, 2);
                if (items == null) { Log.Write("BRIDGE cancel-edit sell: the item list was not found in the popup's closure"); return; }
                var b = GameBridge.Instance;
                foreach (RoomItem it in items.ToArray())
                {
                    if (it == null || it.Cost == 0) continue;   // the game sells only items with a cost
                    int id = b.Ids.IdOf(it); if (id == 0) continue;
                    // the game sells it right after this prefix whatever we answer: the host raises it as done (no lock check, which
                    // could only keep the sell from the clients), a client asks
                    if (GameBridge.IsHost) b.Raise(ActionKind.SellItem, Intercepts.Args("item", Intercepts.S(id)), null, true);
                    else GameBridge.Gate(ActionKind.SellItem, Intercepts.Args("item", Intercepts.S(id)));
                    b.Ids.Remove(it);
                }
            }
            catch (Exception ex) { Log.Error("Bridge_CancelEditSell", ex); }
        }

        /// <summary>The List&lt;RoomItem&gt; captured by the lambda's closure (or by the closure it captured, depth levels down).</summary>
        static List<RoomItem> ItemsOf(object closure, int depth)
        {
            if (closure == null) return null;
            foreach (FieldInfo f in closure.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (f.FieldType == typeof(List<RoomItem>)) return f.GetValue(closure) as List<RoomItem>;
            }
            if (depth <= 0) return null;
            foreach (FieldInfo f in closure.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (!f.FieldType.Name.Contains("DisplayClass")) continue;
                var l = ItemsOf(f.GetValue(closure), depth - 1);
                if (l != null) return l;
            }
            return null;
        }
    }

    /// <summary>Client: remember where a placed item was picked up from, so a refused MoveItem can put it back (GameBridge.OnActionRefused).</summary>
    [HarmonyPatch] static class Bridge_StartItemEdit
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildEvents), "StartItemEdit"); }
        static bool Prefix(RoomItem roomItem, Room room)
        {
            try
            {
                // Host: picking up an item of a room a client is editing. For a blueprint-mode item StartItemEdit calls
                // TransitionToEditRoomBlueprintState (refused by Bridge_EditBlueprintStartGuard) and then still takes the item out of
                // the world (RemoveFromWorld): the item stayed invisible and unusable in a live room. For other items the host would
                // move an item inside the client's edit. Refuse the pickup itself.
                if (GameBridge.IsHost && !EditGuardPrefix.Allowed(room)) return false;
                // Both roles record where the item was lifted from: a client to put it back when the host refuses the move, the host
                // to save it there when a player joins or resyncs while it is on the cursor (SaveSnapshot, Snapshot.cs).
                if (GameBridge.Instance == null || roomItem == null || room == null || room.FloorPlan == null) return true;
                if (room.Definition.UseBlueprintEditMode(roomItem.Definition)) return true;
                if (GameBridge.IsHost && GameBridge.Active)
                {
                    // a client is moving this item (or the host's own pickup would take it from under that client's cursor)
                    string why = GameBridge.Instance.HostPickupConflict(roomItem);
                    if (why != null) { Log.Write("BRIDGE host pickup refused: " + why); CoopUi.Toast(why, ToastKind.Warn); return false; }
                }
                GameBridge.Instance.RecordMoveOrigin(roomItem, room.FloorPlan);
                if (GameBridge.IsClient && GameBridge.Active) GameBridge.Instance.SendItemHold(roomItem, true);   // two clients must not move one item
            }
            catch (Exception ex) { Log.Error("Bridge_StartItemEdit", ex); }
            return true;
        }
    }

    [HarmonyPatch] static class Bridge_CursorDeleteObject
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildEvents), "CursorDeleteObject"); }
        static bool Prefix(ICursorSelectable cursorSelectable)
        {
            try
            {
                var item = cursorSelectable as RoomItem;
                if (item == null || item.OwningRoom == null) return true;
                if (item.OwningRoom.Definition.UseBlueprintEditMode(item.Definition) || !item.Definition.CanBeSold()) return true;
                return !Intercepts.SellItem(item);
            }
            catch (Exception ex) { Log.Error("Bridge_CursorDeleteObject", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_ResearchSell
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SelectMenuResearch), "SellButton"); }
        static bool Prefix(object __instance)
        {
            try
            {
                var item = Refl.Get(__instance, "_roomItem") as RoomItem;
                bool block = Intercepts.SellItem(item);
                if (block) ((SelectMenuBase)__instance).CloseMenu();
                return !block;
            }
            catch (Exception ex) { Log.Error("Bridge_ResearchSell", ex); return true; }
        }
    }

    // ---- plots, staff, finance, research --------------------------------------------------------------------------------

    [HarmonyPatch] static class Bridge_PlotBuy
    {
        static MethodBase TargetMethod() { return P.Find(typeof(HospitalPlot), "Buy", Type.EmptyTypes); }
        static bool Prefix(HospitalPlot __instance)
        {
            try
            {
                if (!GameBridge.Active) return true;
                int idx = Game.WorldState.HospitalPlots.IndexOf(__instance); if (idx < 0) return true;
                return !GameBridge.Gate(ActionKind.BuyPlot, Intercepts.Args("plot", Intercepts.S(idx)));
            }
            catch (Exception ex) { Log.Error("Bridge_PlotBuy", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_PlotSell
    {
        static MethodBase TargetMethod() { return P.Find(typeof(HospitalPlot), "Sell", Type.EmptyTypes); }
        static bool Prefix(HospitalPlot __instance)
        {
            try
            {
                if (!GameBridge.Active) return true;
                int idx = Game.WorldState.HospitalPlots.IndexOf(__instance); if (idx < 0) return true;
                return !GameBridge.Gate(ActionKind.SellPlot, Intercepts.Args("plot", Intercepts.S(idx)));
            }
            catch (Exception ex) { Log.Error("Bridge_PlotSell", ex); return true; }
        }
    }

    /// <summary>The UI starts a hire here (applicant picked); the staff body is created later at the click. Client: ask the host
    /// to hire (staff appears at the hospital entrance, no drop-in-room step). Host: native; see Bridge_StaffHired.</summary>
    [HarmonyPatch] static class Bridge_HireStart
    {
        /// <summary>"Doctor", "Nurse", "Assistant", "Janitor": the "role" arg the activity feed names ("B hired a Doctor").</summary>
        internal static string RoleOf(JobApplicant applicant)
        {
            try { return applicant != null && applicant.Definition != null ? applicant.Definition._type.ToString() : ""; } catch (Exception) { return ""; }
        }

        static MethodBase TargetMethod() { return P.Find(typeof(CharacterEvents), "OnStaffHireEvent"); }
        static bool Prefix(JobApplicant applicant)
        {
            try
            {
                if (!GameBridge.IsClient || !GameBridge.Active) return true;
                string key = GameBridge.Instance.ApplicantKey(applicant);
                if (key == null) { Log.Write("BRIDGE hire blocked: applicant has no key"); return false; }
                if (GameBridge.HireIsPending(key)) { Log.Write("BRIDGE hire: applicant " + key + " already asked for"); return false; }   // HireRow.cs
                if (GameBridge.Gate(ActionKind.HireStaff, Intercepts.Args("applicant", key, "role", RoleOf(applicant)))) GameBridge.HireSent(key);
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_HireStart", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_StaffHired
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterEvents), "OnStaffHiredEvent"); }
        static void Prefix(out bool __state) { GameBridge.Nested++; __state = true; }
        // Scopes (Nested, CosmeticGate.Scope, LocalPauseScope, LetterTimeout, OutfitGate) close in a Finalizer, which Harmony runs also
        // when the original throws: a postfix does not, and one leaked Nested switched every Gate off for the rest of the session.
        static void Finalizer(bool __state) { if (__state && GameBridge.Nested > 0) GameBridge.Nested--; }
        static void Postfix(Staff staff, JobApplicant applicant)
        {
            try
            {
                if (!GameBridge.IsHost || !GameBridge.Active) return;
                var b = GameBridge.Instance;
                string key = b.ApplicantKey(applicant); if (key == null) return;
                byte[] data = null;
                try { data = GameBridge.CaptureApplicant(applicant).Encode(); } catch (Exception ex) { Log.Error("Bridge_StaffHired: applicant data", ex); }
                b.Raise(ActionKind.HireStaff, Intercepts.Args("applicant", key, "staff", Intercepts.S(b.Nid(staff)), "pos", Inv.V(staff.Position), "role", Bridge_HireStart.RoleOf(applicant),
                    "salary", Intercepts.S(staff.GetSalary())), data, true);   // Sweep 62: clients take the exact salary
            }
            catch (Exception ex) { Log.Error("Bridge_StaffHired", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_StaffFired
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterEvents), "StaffFired"); }
        static bool Prefix(Staff staff)
        {
            try
            {
                if (!GameBridge.Active) return true;
                int id = GameBridge.Instance.Nid(staff); if (id == 0) return !GameBridge.IsClient;
                if (GameBridge.IsClient && GameBridge.IsLeaving(staff)) return false;   // a second fire of a leaving staff member: the host would refuse it
                return !GameBridge.Gate(ActionKind.FireStaff, Intercepts.Args("staff", Intercepts.S(id)));
            }
            catch (Exception ex) { Log.Error("Bridge_StaffFired", ex); return true; }
        }
    }

    /// <summary>Client: the "fire" confirmation lambdas of SelectMenuStaff and InspectorDataStaff invoke CharacterEvents.OnStaffFired,
    /// a multicast delegate with ~15 subscribers (StaffWorkScheduler, WorkLifeBalanceManager, RoomLogicTrainingRoom, FinanceManager,
    /// LevelStatsDatabase, objectives...). Blocking only the CharacterEvents.StaffFired subscriber (Bridge_StaffFired) let all the
    /// others run on the client for a fire that never happened, and then run a second time when the host's FireStaff replay arrived.
    /// So the client blocks the whole invoke here. Host: untouched (Bridge_StaffFired raises the done action).</summary>
    static class FireUi
    {
        public static bool Prefix(object inst, object[] args, bool closeMenu)
        {
            try
            {
                if (!GameBridge.IsClient || !GameBridge.Active || args == null || args.Length == 0 || !(args[0] is int) || (int)args[0] != 0) return true;
                object owner = Intercepts.LambdaOwner(inst);
                var staff = owner == null ? null : Refl.Get(owner, "_staff") as Staff;
                if (staff == null) return true;
                if (GameBridge.IsLeaving(staff)) { if (closeMenu) { var lm = owner as SelectMenuBase; if (lm != null) lm.CloseMenu(); } return false; }   // already walking out: nothing to ask the host
                int id = GameBridge.Instance.Nid(staff);
                if (id == 0) { Log.Write("BRIDGE fire blocked: staff has no NetId"); return false; }
                GameBridge.Gate(ActionKind.FireStaff, Intercepts.Args("staff", Intercepts.S(id)));
                if (closeMenu) { var m = owner as SelectMenuBase; if (m != null) m.CloseMenu(); }
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_FireStaffUi", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_FireStaffSelectMenu
    {
        static MethodBase TargetMethod() { return Intercepts.ClosureReading(typeof(SelectMenuStaff), typeof(CharacterEvents).GetField("OnStaffFired")); }
        static bool Prefix(object __instance, object[] __args) { return FireUi.Prefix(__instance, __args, true); }
    }

    [HarmonyPatch] static class Bridge_FireStaffInspector
    {
        static MethodBase TargetMethod() { return Intercepts.ClosureReading(typeof(InspectorDataStaff), typeof(CharacterEvents).GetField("OnStaffFired")); }
        static bool Prefix(object __instance, object[] __args) { return FireUi.Prefix(__instance, __args, false); }
    }

    [HarmonyPatch] static class Bridge_SetSalary
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Staff), "SetSalary"); }
        // silent:true is gated too: its only caller, StaffMenuPayReviewRow.Revert, really changes the salary (undo of a pay rise).
        // Sim-driven salary changes (Staff.Promote from AutoPromote) run under Nested (Bridge_PromoteScope), so Gate ignores them.
        static bool Prefix(Staff __instance, int salary, bool silent)
        {
            try
            {
                if (!GameBridge.Active) return true;
                int id = GameBridge.Instance.Nid(__instance); if (id == 0) return !GameBridge.IsClient;
                return !GameBridge.Gate(ActionKind.SetSalary, Intercepts.Args("staff", Intercepts.S(id), "salary", Intercepts.S(salary), "silent", silent ? "1" : "0"));
            }
            catch (Exception ex) { Log.Error("Bridge_SetSalary", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_StaffPromote
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterEvents), "StaffPromote"); }
        static bool Prefix(Staff staff, int newSalary)
        {
            try
            {
                if (!GameBridge.Active) return true;
                int id = GameBridge.Instance.Nid(staff); if (id == 0) return !GameBridge.IsClient;
                return !GameBridge.Gate(ActionKind.PromoteStaff, Intercepts.Args("staff", Intercepts.S(id), "salary", Intercepts.S(newSalary)));
            }
            catch (Exception ex) { Log.Error("Bridge_StaffPromote", ex); return true; }
        }
    }

    /// <summary>Staff.Promote calls SetSalary(silent:false) itself, and is also reached from the sim (Staff.AutoPromote, policy
    /// "auto promote"), not only from the OnStaffPromote event. Without this scope a client's own AutoPromote sent a SetSalary
    /// request to the host (and lost its local salary change). Nested is raised only when Promote really runs (prefix/postfix pair
    /// with __state, so a skipped original never unbalances it).</summary>
    [HarmonyPatch] static class Bridge_PromoteScope
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Staff), "Promote"); }
        static void Prefix(out bool __state) { GameBridge.Nested++; __state = true; }
        static void Finalizer(bool __state) { if (__state && GameBridge.Nested > 0) GameBridge.Nested--; }
    }

    [HarmonyPatch] static class Bridge_SetPrice
    {
        static MethodBase TargetMethod() { return P.Find(typeof(PriceModifiers), "SetModifier"); }
        static bool Prefix(PriceModifiers __instance, IPriceModifier type, int value)
        {
            try
            {
                if (!GameBridge.Active || type == null) return true;
                var fm = Game.FinanceManager; if (fm == null || !ReferenceEquals(fm.PriceModifiers, __instance)) return true;
                string name = Defs.Name(type); if (name == "") return true;
                return !GameBridge.Gate(ActionKind.SetPrice, Intercepts.Args("type", type.GetType().FullName, "def", name, "value", Intercepts.S(value)));
            }
            catch (Exception ex) { Log.Error("Bridge_SetPrice", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_TakeLoan
    {
        static MethodBase TargetMethod() { return P.Find(typeof(LoanManager), "TakeOutLoan"); }
        static bool Prefix(LoanManager __instance, LoanOffer offer)
        {
            // "amount": the player picks it on the offer (LoanOffer.Amount, min..max); without it the host used its own copy's amount.
            try { if (!GameBridge.Active) return true; int i = __instance.Offers.IndexOf(offer); return i < 0 || !GameBridge.Gate(ActionKind.TakeLoan, Intercepts.Args("offer", Intercepts.S(i), "amount", Intercepts.S(offer.Amount))); }
            catch (Exception ex) { Log.Error("Bridge_TakeLoan", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_RepayLoan
    {
        static MethodBase TargetMethod() { return P.Find(typeof(LoanManager), "RepayLoan"); }
        static bool Prefix(LoanManager __instance, LoanOffer offer)
        {
            // LoanOffer.MakeMonthlyPayment (monthly sim, both copies) calls RepayLoan itself when RemainingMonths reaches 0. That is not
            // a player action: gating it made each client send a RepayLoan request (host repaid twice) and kept the loan open locally.
            try
            {
                if (!GameBridge.Active || offer == null || offer.RemainingMonths <= 0) return true;
                int i = __instance.Offers.IndexOf(offer); return i < 0 || !GameBridge.Gate(ActionKind.RepayLoan, Intercepts.Args("offer", Intercepts.S(i)));
            }
            catch (Exception ex) { Log.Error("Bridge_RepayLoan", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_StartCampaign
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MarketingCampaignComponent), "StartCampaign"); }
        static bool Prefix(MarketingCampaignComponent __instance, MarketingCampaignDefinition campaign, int duration)
        {
            try
            {
                if (!GameBridge.Active) return true;
                int id = GameBridge.Instance.Nid(__instance.Item); if (id == 0) return !GameBridge.IsClient;
                return !GameBridge.Gate(ActionKind.StartCampaign, Intercepts.Args("item", Intercepts.S(id), "def", Defs.Name(campaign), "dtype", campaign.GetType().Name, "duration", Intercepts.S(duration)));
            }
            catch (Exception ex) { Log.Error("Bridge_StartCampaign", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_AssignResearch
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ResearchManager), "AssignProject"); }
        static bool Prefix(ResearchProject project, RoomItem roomItem)
        {
            try
            {
                if (!GameBridge.Active) return true;
                int id = GameBridge.Instance.Nid(roomItem); if (id == 0) return !GameBridge.IsClient;
                return !GameBridge.Gate(ActionKind.AssignResearch, Intercepts.Args("item", Intercepts.S(id), "project", Defs.Name(project.Definition)));
            }
            catch (Exception ex) { Log.Error("Bridge_AssignResearch", ex); return true; }
        }
    }

    // ---- research shelve, marketing cancel (reuse AssignResearch / StartCampaign with a flag) -----------------------------------

    /// <summary>The sim removes projects too: CompleteResearchProject (every copy's own points) and OnRoomItemDestroyed (a sold item).
    /// Those run under Nested so Gate ignores them; only the shelve buttons reach Gate.</summary>
    [HarmonyPatch] static class Bridge_ResearchCompleteScope
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ResearchManager), "CompleteResearchProject"); }
        static void Prefix(out bool __state) { GameBridge.Nested++; __state = true; }
        static void Finalizer(bool __state) { if (__state && GameBridge.Nested > 0) GameBridge.Nested--; }
    }

    [HarmonyPatch] static class Bridge_ResearchItemDestroyedScope
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ResearchManager), "OnRoomItemDestroyed"); }
        static void Prefix(out bool __state) { GameBridge.Nested++; __state = true; }
        static void Finalizer(bool __state) { if (__state && GameBridge.Nested > 0) GameBridge.Nested--; }
    }

    [HarmonyPatch] static class Bridge_RemoveResearch
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ResearchManager), "RemoveResearchProject"); }
        static bool Prefix(ResearchProject project, RoomItem roomItem)
        {
            try
            {
                if (!GameBridge.Active || project == null || roomItem == null) return true;
                int id = GameBridge.Instance.Nid(roomItem); if (id == 0) return !GameBridge.IsClient;
                return !GameBridge.Gate(ActionKind.AssignResearch, Intercepts.Args("item", Intercepts.S(id), "project", Defs.Name(project.Definition), "remove", "1"));
            }
            catch (Exception ex) { Log.Error("Bridge_RemoveResearch", ex); return true; }
        }
    }

    /// <summary>MarketingCampaignComponent.Destroy ends the campaign (cancelled:true) when its item goes: sim. EndCampaign(false) is the timer:
    /// a host decision ("cend", SimResearchMirror.cs; a client's own is blocked). Only the two cancel buttons (SelectMenuMarketing, InspectorSubDataRoomMarketing) reach Gate.</summary>
    [HarmonyPatch] static class Bridge_CampaignDestroyScope
    {
        static MethodBase TargetMethod() { return AccessTools.Method(typeof(MarketingCampaignComponent), "Destroy"); }
        static void Prefix(out bool __state) { GameBridge.Nested++; __state = true; }
        static void Finalizer(bool __state) { if (__state && GameBridge.Nested > 0) GameBridge.Nested--; }
    }

    [HarmonyPatch] static class Bridge_EndCampaign
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MarketingCampaignComponent), "EndCampaign"); }
        static bool Prefix(MarketingCampaignComponent __instance, bool cancelled, out bool __state)
        {
            __state = false;
            try
            {
                if (!cancelled)
                {
                    // the natural end (S29-R2): the host's "cend" decision; a client's own day count only runs out locally
                    if (__instance.ActiveCampaign == null) return true;
                    if (ResearchGate.ClientInLevel && !GameBridge.CampaignEnding) { SimGate.Blocked(SimMirrorDomains.CampaignEnd, Defs.Name(__instance.ActiveCampaign)); return false; }
                    __state = SimGate.HostReports;
                    return true;
                }
                if (!GameBridge.Active || __instance.ActiveCampaign == null) return true;
                int id = GameBridge.Instance.Nid(__instance.Item); if (id == 0) return !GameBridge.IsClient;
                return !GameBridge.Gate(ActionKind.StartCampaign, Intercepts.Args("item", Intercepts.S(id), "cancel", "1"));
            }
            catch (Exception ex) { Log.Error("Bridge_EndCampaign", ex); return true; }
        }
        static void Postfix(MarketingCampaignComponent __instance, bool __state)
        {
            try { if (__state && __instance.ActiveCampaign == null) GameBridge.Instance.EmitCampaignEnd(__instance.Item); }
            catch (Exception ex) { Log.Error("Bridge_EndCampaign postfix", ex); }
        }
    }

    // ---- staff: training course, drop into a room (job assignment) -----------------------------------------------------------

    /// <summary>The Start button of the training menu (the one player chokepoint; RoomLogicTrainingRoom.StartTraining is also called by
    /// the sim when a closed room reopens with a saved session). Guest trainers are per-copy random pool objects without a NetId: a
    /// course with one is not networked (client: refused with a log line, host: runs natively and is not broadcast).</summary>
    [HarmonyPatch] static class Bridge_TrainingStart
    {
        static MethodBase TargetMethod() { return P.Find(typeof(TrainingMenu), "OnStart"); }
        static bool Prefix(TrainingMenu __instance)
        {
            try
            {
                if (!GameBridge.Active) return true;
                var b = GameBridge.Instance;
                var room = Refl.Get(__instance, "_room") as Room; var course = Refl.Get(__instance, "_course") as QualificationDefinition;
                var trainer = Refl.Get(__instance, "_trainer") as Staff; var trainees = Refl.Get(__instance, "_trainees") as List<Staff>;
                if (room == null || course == null || trainer == null || trainees == null) return true;
                // A guest trainer is a per-copy pool object (GuestTrainers.GetTrainers builds a new random pool on every menu open): it travels
                // as its definition name ("guest"); the host picks from ITS pool and the NetId it gives the result is what clients bind.
                var guest = trainer as GuestTrainer;
                int rid = b.Nid(room), tid = guest != null ? -1 : b.Nid(trainer);
                var ids = new List<string>(); bool missing = rid == 0 || tid == 0;
                foreach (Staff t in trainees) { int i = b.Nid(t); if (i == 0) missing = true; ids.Add(Intercepts.S(i)); }
                if (missing) { Log.Write("BRIDGE training dropped: an object has no NetId"); return !GameBridge.IsClient ? true : Block(__instance); }
                var targs = Intercepts.Args("room", Intercepts.S(rid), "course", Defs.Name(course), "trainer", Intercepts.S(tid), "trainees", string.Join(",", ids.ToArray()));
                if (guest != null) { targs["guest"] = Defs.Name(guest.Definition); targs.Remove("trainer"); }
                bool block = GameBridge.Gate(ActionKind.TrainStaff, targs);
                if (block) __instance.CloseMenu();   // vanilla closes it after StartTraining
                return !block;
            }
            catch (Exception ex) { Log.Error("Bridge_TrainingStart", ex); return true; }
        }
        static bool Block(TrainingMenu m) { m.CloseMenu(); return false; }
    }

    /// <summary>The player let go of a held staff member in a room: CursorStaffHeld.DropComplete raises OnStaffDrop(jobSearch:false), which
    /// is what makes the schedulers and room logics give the staff a job there (the "job/room assignment"). A new hire is the hire flow
    /// (Bridge_HireStart), and the cancel path (StaffPickedUpState.AbortPickup) puts the staff back where it was: both stay native.
    /// Client: the staff is already at the spot locally; the request carries the spot, the host teleports its staff there and raises
    /// OnStaffDrop, and every copy replays that.</summary>
    [HarmonyPatch] static class Bridge_StaffDropComplete
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CursorStaffHeld), "DropComplete"); }
        static bool Prefix(object __instance)
        {
            try
            {
                if (!GameBridge.Active) return true;
                if ((bool)Refl.Get(__instance, "_newCharacter")) return true;
                var staff = Refl.Get(__instance, "_staff") as Staff; if (staff == null) return true;
                int id = GameBridge.Instance.Nid(staff); if (id == 0) return !GameBridge.IsClient;
                return !GameBridge.Gate(ActionKind.AssignStaffJob, Intercepts.Args("staff", Intercepts.S(id), "pos", Inv.V(staff.Position)));
            }
            catch (Exception ex) { Log.Error("Bridge_StaffDropComplete", ex); return true; }
        }
    }

    // ---- hospital policy ----------------------------------------------------------------------------------------------------

    /// <summary>The six HospitalPolicy settings are plain auto-properties the policy menu writes. The change is raised for the level's own
    /// policy and the local setter still runs (optimistic: sliders stay smooth; the host's replay writes the same value). Host: native +
    /// broadcast. A no-change write is ignored.</summary>
    static class PolicyGate
    {
        public static void Raise(HospitalPolicy p, string name, string value, string was)
        {
            try
            {
                if (!GameBridge.Active) return;
                if (!PolicyWrites.ShouldForward(true)) return;   // S44-1: the menu populating its sliders (min clamp, then the real value)
                var lvl = Game.Level; if (lvl == null || !ReferenceEquals(lvl.HospitalPolicy, p)) return;
                GameBridge.Gate(ActionKind.HospitalPolicy, Intercepts.Args("name", name, "value", value, "was", was));   // was: put back if refused
            }
            catch (Exception ex) { Log.Error("PolicyGate", ex); }
        }
    }

    /// <summary>S44-1: PolicyTabOverviewPanel.Setup() re-wires the sliders/toggles on open and after Reset; a fresh slider clamps to its
    /// minimum when minValue is set and fires the write handler, then the real value is written back. Writes inside it are not forwarded
    /// (on the host nor a client); the captured value is written back last, so the local policy ends unchanged. The Reset button's
    /// own HospitalPolicy.Reset() runs outside this scope and is still forwarded.</summary>
    [HarmonyPatch] static class Bridge_PolicyPanelSetup
    {
        static MethodBase TargetMethod() { return AccessTools.Method(typeof(TH20.UI.PolicyTabOverviewPanel), "Setup", Type.EmptyTypes); }
        static void Prefix() { PolicyWrites.BeginPopulate(); }
        static void Finalizer() { PolicyWrites.EndPopulate(); }
    }
    [HarmonyPatch] static class Bridge_PolicyDiagnosis
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(HospitalPolicy), "DiagnosisCertainty"); }
        static void Prefix(HospitalPolicy __instance, float value) { if (Math.Abs(value - __instance.DiagnosisCertainty) > 0.0001f) PolicyGate.Raise(__instance, "DiagnosisCertainty", Inv.S(value), Inv.S(__instance.DiagnosisCertainty)); }
    }
    [HarmonyPatch] static class Bridge_PolicyAutoSend
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(HospitalPolicy), "AutoSendForTreatment"); }
        static void Prefix(HospitalPolicy __instance, bool value) { if (value != __instance.AutoSendForTreatment) PolicyGate.Raise(__instance, "AutoSendForTreatment", value ? "1" : "0", value ? "0" : "1"); }
    }
    [HarmonyPatch] static class Bridge_PolicyQueue
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(HospitalPolicy), "QueueWarningLength"); }
        static void Prefix(HospitalPolicy __instance, int value) { if (value != __instance.QueueWarningLength) PolicyGate.Raise(__instance, "QueueWarningLength", Intercepts.S(value), Intercepts.S(__instance.QueueWarningLength)); }
    }
    [HarmonyPatch] static class Bridge_PolicyLeaveRooms
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(HospitalPolicy), "StaffLeaveRooms"); }
        static void Prefix(HospitalPolicy __instance, bool value) { if (value != __instance.StaffLeaveRooms) PolicyGate.Raise(__instance, "StaffLeaveRooms", value ? "1" : "0", value ? "0" : "1"); }
    }
    [HarmonyPatch] static class Bridge_PolicyTrainingRequests
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(HospitalPolicy), "StaffTrainingRequests"); }
        static void Prefix(HospitalPolicy __instance, bool value) { if (value != __instance.StaffTrainingRequests) PolicyGate.Raise(__instance, "StaffTrainingRequests", value ? "1" : "0", value ? "0" : "1"); }
    }
    [HarmonyPatch] static class Bridge_PolicyPromotion
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(HospitalPolicy), "StaffPromotion"); }
        static void Prefix(HospitalPolicy __instance, bool value) { if (value != __instance.StaffPromotion) PolicyGate.Raise(__instance, "StaffPromotion", value ? "1" : "0", value ? "0" : "1"); }
    }

    // ---- room cosmetics -----------------------------------------------------------------------------------------------------

    /// <summary>The wall/floor override of a room visual is also written when rooms are built, loaded and replayed. Only writes made
    /// from inside the customisation menu's own handlers (SelectRow, ApplyToAllRoomType) are player actions: those handlers run under
    /// CosmeticUi. Optimistic like policy: the local write stays, the host's replay repeats it.</summary>
    static class CosmeticGate
    {
        public static int Scope;
        /// <summary>>0 inside ApplyToAllRoomType, which also sets the room type's default style (RoomCustomisations.SetDefault*VisualOverride,
        /// RoomCustomisationMenu.cs:820/827; new rooms start with it, BuildingLogic.cs:200-204): its requests carry default=1.</summary>
        public static int AllScope, AllRaised;
        public static void Raise(RoomFloorPlanVisual v, string part, object def, object was)
        {
            try
            {
                if (Scope <= 0 || !GameBridge.Active || v == null || ReferenceEquals(def, was)) return;
                string name = def == null ? "" : Defs.AssetName(def);
                if (def != null && name == "") { Log.Write("BRIDGE cosmetic skipped: UGC/unnamed override"); return; }
                var ws = Game.WorldState; if (ws == null) return;
                foreach (Room r in GameBridge.SyncedRooms(ws, Game.Level))
                    if (ReferenceEquals(r.FloorPlanVisual, v))
                    {
                        int id = GameBridge.Instance.Nid(r); if (id == 0) return;
                        var args = Intercepts.Args("room", Intercepts.S(id), "part", part, "def", name);
                        string wasName = was == null ? "" : Defs.AssetName(was);
                        if (was == null || wasName != "") args["was"] = wasName;   // a client puts it back if refused
                        if (AllScope > 0) { args["default"] = "1"; AllRaised++; }
                        bool blocked = GameBridge.Gate(ActionKind.RoomCosmetic, args);
                        // The setter already ran (postfix). On the host a block means a client holds the room's edit lock: the style
                        // must not stay on the host's copy alone (it was never broadcast), so put the old one back.
                        if (blocked && GameBridge.IsHost)
                        {
                            GameBridge.ApplyDepth++;
                            try { if (part == "floor") v.FloorVisualOverride = (IFloorVisualOverrideDefinition)was; else v.WallVisualOverride = (IWallVisualOverrideDefinition)was; }
                            finally { GameBridge.ApplyDepth--; }
                        }
                        return;
                    }
            }
            catch (Exception ex) { Log.Error("CosmeticGate", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_CosmeticSelectRow
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomCustomisationMenu), "SelectRow"); }
        static void Prefix(out bool __state) { CosmeticGate.Scope++; __state = true; }
        static void Finalizer(bool __state) { if (__state && CosmeticGate.Scope > 0) CosmeticGate.Scope--; }
    }

    [HarmonyPatch] static class Bridge_CosmeticApplyAll
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomCustomisationMenu), "ApplyToAllRoomType"); }
        static void Prefix(out bool __state) { CosmeticGate.Scope++; CosmeticGate.AllScope++; CosmeticGate.AllRaised = 0; __state = true; }
        /// <summary>Every room of the type already had the style, so no room request carried the new default: send one for the inspected
        /// room (its style unchanged) so the default still reaches every copy.</summary>
        static void Postfix(RoomCustomisationMenu __instance)
        {
            try
            {
                if (CosmeticGate.AllRaised > 0 || !GameBridge.Active) return;
                Room room = __instance.InspectedRoom; var vis = room == null ? null : room.FloorPlanVisual;
                if (vis == null) return;
                string mode = Convert.ToString(Refl.Get(__instance, "_currentMode"));
                string part = mode == "InternalWall" ? "wall" : mode == "InternalFloor" ? "floor" : null;
                if (part == null) return;
                object cur = part == "wall" ? (object)vis.WallVisualOverride : vis.FloorVisualOverride;
                string name = cur == null ? "" : Defs.AssetName(cur);
                int id = GameBridge.Instance.Nid(room);
                if (id == 0 || (cur != null && name == "")) return;
                GameBridge.Gate(ActionKind.RoomCosmetic, Intercepts.Args("room", Intercepts.S(id), "part", part, "def", name, "was", name, "default", "1"));
            }
            catch (Exception ex) { Log.Error("Bridge_CosmeticApplyAll", ex); }
        }
        static void Finalizer(bool __state)
        {
            if (!__state) return;
            if (CosmeticGate.Scope > 0) CosmeticGate.Scope--;
            if (CosmeticGate.AllScope > 0) CosmeticGate.AllScope--;
        }
    }

    [HarmonyPatch] static class Bridge_CosmeticFloor
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(RoomFloorPlanVisual), "FloorVisualOverride"); }
        static void Prefix(RoomFloorPlanVisual __instance, out object __state) { __state = null; if (CosmeticGate.Scope > 0) { try { __state = __instance.FloorVisualOverride; } catch (Exception) { } } }
        static void Postfix(RoomFloorPlanVisual __instance, IFloorVisualOverrideDefinition value, object __state) { CosmeticGate.Raise(__instance, "floor", value, __state); }
    }

    [HarmonyPatch] static class Bridge_CosmeticWall
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(RoomFloorPlanVisual), "WallVisualOverride"); }
        static void Prefix(RoomFloorPlanVisual __instance, out object __state) { __state = null; if (CosmeticGate.Scope > 0) { try { __state = __instance.WallVisualOverride; } catch (Exception) { } } }
        static void Postfix(RoomFloorPlanVisual __instance, IWallVisualOverrideDefinition value, object __state) { CosmeticGate.Raise(__instance, "wall", value, __state); }
    }

    // ---- challenges: the player's answers to notices; plot challenge start ----------------------------------------------------

    /// <summary>Challenge notices (accept/decline) and debriefs, staff challenge intro/outro. Each copy's sim creates the same challenge
    /// and shows its own notification, and timed-out notices answer with their default choice on each copy, so the answer is taken
    /// from the host: a client turns its click (or time-out) into a request and the handler is skipped; the host answers natively
    /// (raised) or when asked; every copy then runs the handler and drops the notice (Apply). Which challenge: config name
    /// (Challenge) or the NetId of its staff member (StaffChallenge).</summary>
    static class ChallengeGate
    {
        public static bool Prefix(object inst, string stage, int response)
        {
            try
            {
                if (!GameBridge.Active) return true;
                string key = ChallengeKey(inst); if (key == null) return true;
                // A notice that timed out here (Notifications.Update answers it with its default choice) is not a player's answer: the
                // host's own notice times out by itself and its answer is broadcast. Sending it made every client ask for the same
                // default (refused as "not waiting" once the host's arrived: an error toast per client per challenge), or answer for
                // the host while it was still deciding.
                if (GameBridge.IsClient && GameBridge.LetterTimeout > 0)
                {
                    Log.Write("BRIDGE challenge " + stage + " " + key + " timed out here; the host's notice decides");
                    return false;
                }
                return !GameBridge.Gate(ActionKind.ChallengeResponse, Intercepts.Args("stage", stage, "key", key, "resp", Intercepts.S(response)));
            }
            catch (Exception ex) { Log.Error("ChallengeGate", ex); return true; }
        }

        public static string ChallengeKey(object inst)
        {
            var sc = inst as StaffChallenge;
            if (sc != null) { int id = sc.Staff == null ? 0 : GameBridge.Instance.Nid(sc.Staff); return id == 0 ? null : "s" + Intercepts.S(id); }
            var c = inst as Challenge;
            if (c != null) return GameBridge.Instance.ObjKey(c);   // "c<config>", "#<suffix>" for an emergency (two may be live at once)
            var cfg = Refl.Get(inst, "_definition") as ChallengeConfig;
            string n = cfg == null ? "" : Defs.Name(cfg);
            return n == "" ? null : "c" + n;
        }
    }

    [HarmonyPatch] static class Bridge_ChallengeNotice
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Challenge), "HandleChallengeNoticeResponse"); }
        static bool Prefix(Challenge __instance, int response) { return ChallengeGate.Prefix(__instance, "notice", response); }
    }
    [HarmonyPatch] static class Bridge_ChallengeDebrief
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Challenge), "HandleChallengeDebriefResponse"); }
        static bool Prefix(Challenge __instance, int response) { return ChallengeGate.Prefix(__instance, "debrief", response); }
    }
    [HarmonyPatch] static class Bridge_StaffChallengeIntro
    {
        static MethodBase TargetMethod() { return P.Find(typeof(StaffChallenge), "IntroMessageResponse"); }
        static bool Prefix(StaffChallenge __instance, int response) { return ChallengeGate.Prefix(__instance, "intro", response); }
    }
    [HarmonyPatch] static class Bridge_StaffChallengeOutro
    {
        static MethodBase TargetMethod() { return P.Find(typeof(StaffChallenge), "OutroMessageResponse"); }
        static bool Prefix(StaffChallenge __instance, int response) { return ChallengeGate.Prefix(__instance, "outro", response); }
    }

    /// <summary>The "start challenge" button of a plot menu (HospitalPlot.StartChallenge is also called by the sim on level start).</summary>
    [HarmonyPatch] internal static class Bridge_PlotChallenge
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SelectMenuHospitalPlot), "StartChallengePressed"); }
        static bool Prefix(object __instance)
        {
            try
            {
                var plot = Refl.Get(__instance, "_plot") as HospitalPlot; if (plot == null) return true;
                bool block = Gate(plot);
                if (block) ((SelectMenuBase)__instance).CloseMenu();
                return !block;
            }
            catch (Exception ex) { Log.Error("Bridge_PlotChallenge", ex); return true; }
        }
        static void Finalizer() { GameBridge.ObjectiveNameOverride = null; }

        /// <summary>The menu button's gate, also used by the test bot (plot-challenge): true = a client's request was sent and the native
        /// StartChallenge must not run; false = run it (the host then names the objective with ObjectiveNameOverride; clear it after).</summary>
        internal static bool Gate(HospitalPlot plot)
        {
            if (!GameBridge.Active) return false;
            int i = Game.WorldState.HospitalPlots.IndexOf(plot); if (i < 0) return false;
            // the objective StartChallenge creates is named "Plot_<new Guid>" by the game: one name for every copy (src/Mod/Bridge/Objectives.cs)
            string name = GameBridge.NewObjectiveName("Plot");
            bool block = GameBridge.Gate(ActionKind.PlotChallenge, Intercepts.Args("plot", Intercepts.S(i), "objname", name));
            if (!block) GameBridge.ObjectiveNameOverride = name;   // host: the native StartChallenge uses it
            return block;
        }
    }

    // ---- time: only the user pause and the speed index are shared (menus, popups and the map pause locally and stay local) -------

    static class TimeGate
    {
        /// <summary>Client only; Host and Solo run natively (the host's state reaches clients through HostState).</summary>
        public static bool Block(ActionKind kind, params string[] kv)
        {
            if (!GameBridge.IsClient || !GameBridge.Active) return false;
            return GameBridge.Gate(kind, Intercepts.Args(kv));
        }

        /// <summary>The speed index the next +/- step starts from: on a client the target already asked for while it travels.</summary>
        public static int SpeedBase(GameTime gt) { return GameBridge.StepBase("speed", gt.TimeScaleIndex); }

        /// <summary>S63-2: the client's pause as it will be once the SetPause already sent arrives (the local flag only moves with the
        /// host's replay), so a second pause-button press before that asks for the opposite instead of the same value again.</summary>
        public static bool PausedBase(GameTime gt) { return GameBridge.StepBase("pause", gt.IsPausedByUser ? 1 : 0) == 1; }

        /// <summary>O64: set by Bridge_PauseKey when it has sent the pause key's press; the key's own setter call right after is skipped.</summary>
        public static bool SkipKeySetter;

        public static bool Pause(bool paused)
        {
            bool b = Block(ActionKind.SetPause, "paused", paused ? "1" : "0");
            if (b) GameBridge.StepSent("pause", paused ? 1 : 0);
            return b;
        }

        public static bool Speed(int target, string unpause)
        {
            bool b = Block(ActionKind.SetSpeed, "index", Intercepts.S(target), "unpause", unpause);
            if (b) GameBridge.StepSent("speed", target);
            return b;
        }
    }

    [HarmonyPatch] static class Bridge_TogglePause
    {
        static MethodBase TargetMethod() { return P.Find(typeof(GameTime), "TogglePause"); }
        static bool Prefix(GameTime __instance) { return !TimeGate.Pause(!TimeGate.PausedBase(__instance)); }
    }

    [HarmonyPatch] static class Bridge_PausedByUserSetter
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(GameTime), "IsPausedByUser"); }
        static bool Prefix(GameTime __instance, bool value)
        {
            if (TimeGate.SkipKeySetter) { TimeGate.SkipKeySetter = false; return false; }   // O64: the pause key's own write, already sent
            if (value == __instance.IsPausedByUser) return true;
            // MetagameMap.Open sets IsPausedByUser=true for its fade (then restores it in a callback). On a client that became a
            // SetPause(1) request the restore never undid (the restore was a no-op locally), so opening the map paused the host for
            // good. The map's own pause is local: skip it (the map sets IsSuperPaused, and Level.Update does not tick under the map).
            if (GameBridge.IsClient && GameBridge.LocalPauseScope > 0) return false;
            return !TimeGate.Pause(value);
        }
    }

    /// <summary>O64 (S63-2 follow-up): the pause key. GameTime.Update's first statement is <c>if (GetButtonDown(51)) IsPausedByUser =
    /// !IsPausedByUser;</c>. On a client the local flag only moves with the host's replay, so two presses within a round trip sent
    /// "pause" twice (the second lost), as the pause button did before S63-2. Client: when the key is down this frame, the prefix asks
    /// for the opposite of the pause already asked for (TimeGate.PausedBase, the "pause" step target) and the key's own setter call,
    /// which comes next, is skipped. Host and solo: nothing changes.</summary>
    [HarmonyPatch] static class Bridge_PauseKey
    {
        static MethodBase TargetMethod() { return P.Find(typeof(GameTime), "Update"); }
        static void Prefix(GameTime __instance)
        {
            TimeGate.SkipKeySetter = false;
            try
            {
                if (!GameBridge.IsClient || !GameBridge.Active || GameBridge.LocalPauseScope > 0) return;
                var lv = Game.Level;
                if (lv == null || !ReferenceEquals(lv.GameTime, __instance) || lv.InputManager == null || !lv.InputManager.GetButtonDown(51)) return;
                if (TimeGate.Pause(!TimeGate.PausedBase(__instance))) TimeGate.SkipKeySetter = true;
            }
            catch (Exception ex) { Log.Error("Bridge_PauseKey", ex); }
        }
        static void Finalizer() { TimeGate.SkipKeySetter = false; }
    }

    [HarmonyPatch] static class Bridge_MapOpenPause
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MetagameMap), "Open"); }
        static void Prefix(out bool __state) { GameBridge.LocalPauseScope++; __state = true; }
        static void Finalizer(bool __state) { if (__state && GameBridge.LocalPauseScope > 0) GameBridge.LocalPauseScope--; }
    }

    /// <summary>Client: while the host's simulation is frozen by something other than the shared user pause (host's pause-time
    /// menu, map, popups: IsPausedByMenu / IsSuperPaused / HUD.IsPauseTimeMenuOpen; HostState Extra "frozen"), freeze too.
    /// Otherwise the client kept simulating and was yanked back by ApplyHostState every 2 s (date rewinds, entity snaps).</summary>
    [HarmonyPatch] static class Bridge_UpdateTimeScale
    {
        static MethodBase TargetMethod() { return P.Find(typeof(GameTime), "UpdateTimeScale"); }
        static void Postfix() { if (GameBridge.IsClient && GameBridge.HostFrozen) Time.timeScale = 0f; }
    }

    [HarmonyPatch] static class Bridge_IncreaseSpeed
    {
        static MethodBase TargetMethod() { return P.Find(typeof(GameTime), "IncreaseTimeScale"); }
        static bool Prefix(GameTime __instance, bool useDevSpeeds)
        {
            if (TimeGate.PausedBase(__instance)) return !TimeGate.Pause(false);
            int max = useDevSpeeds ? 6 : __instance.ReleaseMaxTimeScaleIndex;
            int from = TimeGate.SpeedBase(__instance);   // quick presses: one step each, not the same target again
            if (from >= max) return __instance.TimeScaleIndex >= max;   // nothing more to ask (never step locally while a target travels)
            return !TimeGate.Speed(from + 1, "1");
        }
    }

    [HarmonyPatch] static class Bridge_DecreaseSpeed
    {
        static MethodBase TargetMethod() { return P.Find(typeof(GameTime), "DecreaseTimeScale"); }
        static bool Prefix(GameTime __instance)
        {
            int from = TimeGate.SpeedBase(__instance);
            if (from > 0) return !TimeGate.Speed(from - 1, "1");
            return !TimeGate.Pause(true);
        }
    }

    [HarmonyPatch] static class Bridge_SpeedIndexSetter
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(GameTime), "TimeScaleIndex"); }
        static bool Prefix(GameTime __instance, int value)
        {
            if (value == __instance.TimeScaleIndex) return true;
            return !TimeGate.Speed(value, "0");
        }
    }

    // ---- host-only randomness ---------------------------------------------------------------------------------------------

    [HarmonyPatch] static class Bridge_SpawnNewPatients
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "SpawnNewPatients"); }
        static bool Prefix() { return !GameBridge.ClientNoPatients; }
    }

    [HarmonyPatch] static class Bridge_SpawnPatient
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "SpawnPatient"); }
        static bool Prefix() { return !GameBridge.ClientNoPatients; }
    }

    [HarmonyPatch] static class Bridge_SpawnRandomPatient
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "SpawnRandomPatient"); }
        static bool Prefix() { return !GameBridge.ClientNoPatients; }
    }

    [HarmonyPatch] static class Bridge_AmbulancePatients
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "CreateAmbulancePatients"); }
        static bool Prefix(ref List<Patient> __result, int ambulanceID)
        {
            if (!GameBridge.ClientNoPatients) return true;
            __result = GameBridge.Instance.ClientAmbulancePatients(ambulanceID);   // the host's patients for this ambulance (Sim/SimEmergency.cs)
            return false;
        }
    }

    /// <summary>The patient factory. Client: only our own spawn decision / entity frame may create patients (GameBridge.PatientFactory; any
    /// other path, also inside a replay of a client action, returns null: the host's patients arrive as decisions). Host: report each new patient.</summary>
    [HarmonyPatch] static class Bridge_CreatePatient
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "CreatePatient", new[] { typeof(IllnessDefinition), typeof(Vector3), typeof(PatientDefinition), typeof(bool), typeof(bool), typeof(int), typeof(string) }); }
        static bool Prefix(ref Patient __result)
        {
            if (SimGate.HostReports) GameBridge.PendingSeed = RandSeed.Capture();   // the rolls inside are replayed on the client
            if (!GameBridge.ClientNoPatients) return true;
            __result = null;
            return false;
        }
        static void Postfix(Patient __result, bool navDisabled, bool delayedVisualCreation, int ambulanceID, string emergencyID)
        {
            try { if (__result != null && SimGate.HostReports) GameBridge.Instance.EmitPatient(__result, ambulanceID, emergencyID, navDisabled, delayedVisualCreation); }
            catch (Exception ex) { Log.Error("Bridge_CreatePatient", ex); }
        }
    }

    /// <summary>Client: a vehicle (VIP car, time portal) bringing an anachronistic patient. The factory returns null here (the host's
    /// patient arrives as a decision), and the game's callback then passed that null to AnachronisticManager.Add, which threw a
    /// NullReferenceException on every such arrival. Skip the callback: the vehicle handles a null character.</summary>
    [HarmonyPatch] static class Bridge_AnachronisticArrival
    {
        static MethodBase TargetMethod() { return P.Find(AccessTools.Inner(typeof(AnachronisticManager), "SpawnPatientOnArrival"), "OnArrived"); }
        static bool Prefix(ref Character __result)
        {
            if (!GameBridge.ClientNoPatients) return true;
            __result = null;
            return false;
        }
    }

    /// <summary>Client: hold the calendar while it is ahead of the host's across a midnight (GameBridge.ClockLead, ClockSync.Hold).
    /// Only TimelineManager's own time waits; everything else in the client's sim keeps running.</summary>
    [HarmonyPatch] static class Bridge_ClockHold
    {
        static MethodBase TargetMethod() { return P.Find(typeof(TimelineManager), "Update"); }
        static void Prefix(ref float deltaTime)
        {
            if (GameBridge.ClockLead <= 0f || deltaTime <= 0f || !GameBridge.IsClient) return;
            float hold = Math.Min(deltaTime, GameBridge.ClockLead);
            GameBridge.ClockLead -= hold; deltaTime -= hold;
        }
    }

    [HarmonyPatch] static class Bridge_DestroyCharacter
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "DestroyCharacter"); }
        static void Postfix(Character character)
        {
            try { if (character is Patient && SimGate.HostReports) GameBridge.Instance.EmitDespawn(character); }   // also while the host applies a client's action
            catch (Exception ex) { Log.Error("Bridge_DestroyCharacter", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_AddApplicant
    {
        static MethodBase TargetMethod() { return P.Find(typeof(JobApplicantPool), "AddApplicant"); }
        static bool Prefix()
        {
            if (GameBridge.IsHost && GameBridge.Active) GameBridge.PendingSeed = RandSeed.Capture();
            return !(GameBridge.IsClient && !GameBridge.Applying);
        }
        static void Postfix(JobApplicantPool __instance)
        {
            try
            {
                if (!GameBridge.IsHost || GameBridge.Instance == null || __instance.Applicants.Count == 0) return;
                GameBridge.Instance.EmitApplicant(__instance, __instance.Applicants[__instance.Applicants.Count - 1]);
            }
            catch (Exception ex) { Log.Error("Bridge_AddApplicant", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_RemoveApplicant
    {
        static MethodBase TargetMethod() { return P.Find(typeof(JobApplicantPool), "RemoveApplicant"); }
        static bool Prefix(JobApplicant applicant) { RejectGate.Client(applicant); return !(GameBridge.IsClient && !GameBridge.Applying); }   // a client's hire-menu reject becomes RejectApplicant (StaffManagement.cs)
        static void Postfix(JobApplicant applicant)
        {
            try
            {
                if (GameBridge.IsHost && GameBridge.Active && GameBridge.Nested == 0)
                {
                    GameBridge.Instance.EmitApplicantRemoved(applicant);
                    // S61-1: dropped by the game's expiry timer (not a hire, not the host's own hire-menu reject): a client's hire or
                    // reject of it may already be on the way, and is still honoured for a few seconds (ApplyHire / ApplyReject)
                    if (!RejectGate.FromHireMenu()) GameBridge.Instance.NoteApplicantDropped(applicant);
                }
            }
            catch (Exception ex) { Log.Error("Bridge_RemoveApplicant", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_ChallengePlay
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeSchedule), "Play"); }
        static bool Prefix(ChallengeSchedule __instance, out Challenge __state)
        {
            __state = null;
            if (GameBridge.IsHost && GameBridge.Active)
            {
                try { __state = __instance.ActiveChallenge; GameBridge.PendingChallengeSeed = RandSeed.Capture(); }
                catch (Exception ex) { Log.Error("Bridge_ChallengePlay", ex); }
            }
            return !(GameBridge.IsClient && !GameBridge.Applying);
        }
        static void Postfix(ChallengeSchedule __instance, Challenge __state)
        {
            try
            {
                if (!GameBridge.IsHost || !GameBridge.Active) return;
                Challenge c = __instance.ActiveChallenge;
                if (c != null && !ReferenceEquals(c, __state)) GameBridge.Instance.EmitSchedulePlay(__instance, c);   // Sim/SimChallenges.cs: clients create the same one
                GameBridge.PendingChallengeSeed = null;
            }
            catch (Exception ex) { Log.Error("Bridge_ChallengePlay", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_CreateNewChallenge
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeManager), "CreateNewChallenge"); }
        static bool Prefix()
        {
            if (GameBridge.IsHost && GameBridge.Active) GameBridge.PendingChallengeSeed = RandSeed.Capture();   // the constructor's rolls are replayed on clients
            return !(GameBridge.IsClient && !GameBridge.Applying);
        }
        static void Postfix(ChallengeConfig config)
        {
            try { if (GameBridge.IsHost && GameBridge.Active) GameBridge.Instance.EmitChallenge("config", Defs.Name(config), GameBridge.NewestManagedChallenge()); }
            catch (Exception ex) { Log.Error("Bridge_CreateNewChallenge", ex); }
        }
    }

    // ---- saving ------------------------------------------------------------------------------------------------------

    /// <summary>A client must never save the host's hospital (or a career metagame that played it) over its own slots: autosave
    /// on day change, quicksave key, save-as, metagame saves. Blocked while the client role is live, while a join is in
    /// progress, and for as long as the host's level or metagame stays loaded after the session ended (GameBridge.SavesBlocked).</summary>
    [HarmonyPatch] static class Bridge_AutoSave
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "AutoSaveDeferred"); }
        static bool Prefix() { return !GameBridge.SavesBlocked; }
    }

    [HarmonyPatch] static class Bridge_QuickSaveDeferred
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "QuickSaveDeferred"); }
        static bool Prefix() { if (!GameBridge.SavesBlocked) return true; GameBridge.NoteSaveRefused("quicksave"); return false; }
    }

    [HarmonyPatch] static class Bridge_QuickSaveInstantly
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "QuickSaveInstantly"); }
        static bool Prefix() { return !GameBridge.SavesBlocked; }
    }

    [HarmonyPatch] static class Bridge_SaveAs
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "Save", new[] { typeof(string) }); }
        static bool Prefix() { if (!GameBridge.SavesBlocked) return true; GameBridge.NoteSaveRefused("save as"); return false; }
    }

    [HarmonyPatch] static class Bridge_SaveMetagame
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "SaveMetagameInstantly"); }
        static bool Prefix() { return !GameBridge.SavesBlocked; }
    }

    /// <summary>While SaveSnapshot runs, SaveSystem writes to our scratch file instead of a Slot folder.</summary>
    [HarmonyPatch] static class Bridge_SnapshotPath
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SaveSystem), "GetFullPathFromSaveName"); }
        static bool Prefix(string saveName, int backupNumber, ref string __result)
        {
            string p = GameBridge.SnapshotRedirect;
            if (p == null || saveName != GameBridge.SnapshotName) return true;
            __result = backupNumber > 0 ? p + "." + (backupNumber + 1) + ".bak" : p;
            return false;
        }
    }

    /// <summary>Sweep 24 (S24-S1): a restore of the host's snapshot that throws makes App.LoadLevelCoroutine show the corrupt-level
    /// box for the host's level, which deletes (no backup, at once) or replaces this player's own save of that level in their
    /// slot. While our load is in progress the box is skipped and the join fails cleanly.</summary>
    [HarmonyPatch] static class Bridge_BackupLevelBox
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BackupSaveBox), "ShowLevelBackup"); }
        static bool Prefix(LevelConfig config)
        {
            try
            {
                var b = GameBridge.Instance;
                if (b == null || !GameBridge.JoinLoadInProgress) return true;
                b.RefuseLevelBackupBox(config != null ? config.UniqueId : "?");
                return false;
            }
            catch (Exception) { return false; }   // during our load the player's save is never offered up
        }
    }

    /// <summary>Defence in depth for S24-S1: no level save of this player is deleted or replaced by a backup while the host's
    /// snapshot loads (only BackupSaveBox calls these).</summary>
    [HarmonyPatch] static class Bridge_DeleteLevelSave
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SaveSystem), "DeleteLevelSave"); }
        static bool Prefix(string levelID)
        {
            if (!GameBridge.JoinLoadInProgress) return true;
            Log.Write("BRIDGE join: refused SaveSystem.DeleteLevelSave(" + levelID + ") while the host's save loads");
            return false;
        }
    }

    [HarmonyPatch] static class Bridge_ApplyBackupLevelSave
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SaveSystem), "ApplyBackupLevelSave"); }
        static bool Prefix(string levelID)
        {
            if (!GameBridge.JoinLoadInProgress) return true;
            Log.Write("BRIDGE join: refused SaveSystem.ApplyBackupLevelSave(" + levelID + ") while the host's save loads");
            return false;
        }
    }

    [HarmonyPatch] static class Bridge_Pump
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MainScript), "Update"); }
        static void Postfix() { int fb = FrameBudget.Enter(FrameBudget.S.Pump); try { var b = GameBridge.Instance; if (b != null) { b.Pump(); b.HostFrozenWatchdog(); b.PruneIdsTick(); } } catch (Exception) { } finally { FrameBudget.Exit(fb); } }
    }
}
