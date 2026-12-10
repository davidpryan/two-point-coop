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
        public static bool SellItem(RoomItem item)
        {
            if (!GameBridge.Active || item == null) return false;
            Room room = item.OwningRoom;
            if (room == null || item is LandscapeRoomItem || !(item.Definition is RoomItemDefinition)) return false;
            var b = GameBridge.Instance;
            int id = b.Nid(item);
            if (id == 0) { Log.Write("BRIDGE sell blocked: item has no NetId (not synced yet)"); return GameBridge.IsClient; }
            bool block = GameBridge.Gate(ActionKind.SellItem, Args("item", S(id)));
            if (!block && GameBridge.IsHost) b.Ids.Remove(item);
            return block;
        }
    }

    [HarmonyPatch] static class Bridge_ModifyBalance
    {
        static MethodBase TargetMethod() { return P.Find(typeof(FinanceManager), "ModifyBalance"); }
        // Clients never change the balance themselves: every income/expense is the host's; the host sends the absolute balance.
        static bool Prefix() { return !GameBridge.IsClient; }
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
                var plan = RoomPlan.Capture(bp, Refl.Get(st, "WallVisualOverride"), Refl.Get(st, "FloorVisualOverride"));
                var args = new Dictionary<string, string>();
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
        sealed class St { public byte[] Blob; public bool Edit; public List<RoomItem> OldItems; }
        static MethodBase TargetMethod() { return P.Find(typeof(BuildingLogic), "ApplyRoomChanges"); }
        static void Prefix(Room roomBeingEdited, FloorPlan newFloorPlan, object wallVisualOverride, object floorVisualOverride, out object __state)
        {
            __state = null;
            try
            {
                if (!GameBridge.IsHost || !GameBridge.Active) return;
                var st = new St { Edit = roomBeingEdited.FloorPlan != null };
                if (st.Edit) st.OldItems = new List<RoomItem>(roomBeingEdited.FloorPlan.Items);
                st.Blob = RoomPlan.Capture(newFloorPlan, wallVisualOverride, floorVisualOverride).ToBytes();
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
                var args = Intercepts.Args("room", Intercepts.S(b.Ids.Assign(roomBeingEdited)),
                    "items", string.Join(",", newFloorPlan.Items.Select(i => Intercepts.S(b.Ids.Assign(i))).ToArray()));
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
                bool block = GameBridge.Gate(ActionKind.DeleteRoom, Intercepts.Args("room", Intercepts.S(id)));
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
                var def = item.Definition as RoomItemDefinition; if (def == null || def.ItemType == RoomItemDefinition.Type.Landscape) return true;
                var b = GameBridge.Instance;
                int rid = b.Nid(fp.OwningRoom);
                if (rid == 0) { Log.Write("BRIDGE place blocked: floor plan owner has no NetId"); if (!GameBridge.IsClient) return true; __result = false; return false; }
                bool existing = Refl.Get(__instance, "_editMode").ToString() == "Existing";
                var args = Intercepts.Args("room", Intercepts.S(rid), "def", Defs.Name(def), "pos", Inv.V(item.LocalPosition), "rot", Inv.S(item.Rotation));
                ActionKind kind = existing ? ActionKind.MoveItem : ActionKind.PlaceItem;
                if (existing) args["item"] = Intercepts.S(b.Nid(item));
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
                    }
                    __result = existing || single;
                    return false;
                }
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
                GameBridge.Gate(ActionKind.SellItem, Intercepts.Args("item", Intercepts.S(id)));
                b.Ids.Remove(item);
            }
            catch (Exception ex) { Log.Error("Bridge_CancelMoveSell", ex); }
        }
    }

    /// <summary>Client: remember where a placed item was picked up from, so a refused MoveItem can put it back (GameBridge.OnActionRefused).</summary>
    [HarmonyPatch] static class Bridge_StartItemEdit
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildEvents), "StartItemEdit"); }
        static void Prefix(RoomItem roomItem, Room room)
        {
            try
            {
                if (!GameBridge.IsClient || !GameBridge.Active || roomItem == null || room == null || room.FloorPlan == null) return;
                if (room.Definition.UseBlueprintEditMode(roomItem.Definition)) return;
                GameBridge.Instance.RecordMoveOrigin(roomItem, room.FloorPlan);
            }
            catch (Exception ex) { Log.Error("Bridge_StartItemEdit", ex); }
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
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterEvents), "OnStaffHireEvent"); }
        static bool Prefix(JobApplicant applicant)
        {
            try
            {
                if (!GameBridge.IsClient || !GameBridge.Active) return true;
                string key = GameBridge.Instance.ApplicantKey(applicant);
                if (key == null) { Log.Write("BRIDGE hire blocked: applicant has no key"); return false; }
                GameBridge.Gate(ActionKind.HireStaff, Intercepts.Args("applicant", key));
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_HireStart", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_StaffHired
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterEvents), "OnStaffHiredEvent"); }
        static void Prefix() { GameBridge.Nested++; }
        static void Postfix(Staff staff, JobApplicant applicant)
        {
            GameBridge.Nested--;
            try
            {
                if (!GameBridge.IsHost || !GameBridge.Active) return;
                var b = GameBridge.Instance;
                string key = b.ApplicantKey(applicant); if (key == null) return;
                b.Raise(ActionKind.HireStaff, Intercepts.Args("applicant", key, "staff", Intercepts.S(b.Nid(staff)), "pos", Inv.V(staff.Position)), null, true);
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
        static void Postfix(bool __state) { if (__state && GameBridge.Nested > 0) GameBridge.Nested--; }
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
                return !GameBridge.Gate(ActionKind.StartCampaign, Intercepts.Args("item", Intercepts.S(id), "def", Defs.Name(campaign), "duration", Intercepts.S(duration)));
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

    // ---- time: only the user pause and the speed index are shared (menus, popups and the map pause locally and stay local) -------

    static class TimeGate
    {
        /// <summary>Client only; Host and Solo run natively (the host's state reaches clients through HostState).</summary>
        public static bool Block(ActionKind kind, params string[] kv)
        {
            if (!GameBridge.IsClient || !GameBridge.Active) return false;
            return GameBridge.Gate(kind, Intercepts.Args(kv));
        }
    }

    [HarmonyPatch] static class Bridge_TogglePause
    {
        static MethodBase TargetMethod() { return P.Find(typeof(GameTime), "TogglePause"); }
        static bool Prefix(GameTime __instance) { return !TimeGate.Block(ActionKind.SetPause, "paused", __instance.IsPausedByUser ? "0" : "1"); }
    }

    [HarmonyPatch] static class Bridge_PausedByUserSetter
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(GameTime), "IsPausedByUser"); }
        static bool Prefix(GameTime __instance, bool value)
        {
            if (value == __instance.IsPausedByUser) return true;
            // MetagameMap.Open sets IsPausedByUser=true for its fade (then restores it in a callback). On a client that became a
            // SetPause(1) request the restore never undid (the restore was a no-op locally), so opening the map paused the host for
            // good. The map's own pause is local: skip it (the map sets IsSuperPaused, and Level.Update does not tick under the map).
            if (GameBridge.IsClient && GameBridge.LocalPauseScope > 0) return false;
            return !TimeGate.Block(ActionKind.SetPause, "paused", value ? "1" : "0");
        }
    }

    [HarmonyPatch] static class Bridge_MapOpenPause
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MetagameMap), "Open"); }
        static void Prefix(out bool __state) { GameBridge.LocalPauseScope++; __state = true; }
        static void Postfix(bool __state) { if (__state && GameBridge.LocalPauseScope > 0) GameBridge.LocalPauseScope--; }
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
            if (__instance.IsPausedByUser) return !TimeGate.Block(ActionKind.SetPause, "paused", "0");
            int max = useDevSpeeds ? 6 : __instance.ReleaseMaxTimeScaleIndex;
            if (__instance.TimeScaleIndex >= max) return true;
            return !TimeGate.Block(ActionKind.SetSpeed, "index", Intercepts.S(__instance.TimeScaleIndex + 1), "unpause", "1");
        }
    }

    [HarmonyPatch] static class Bridge_DecreaseSpeed
    {
        static MethodBase TargetMethod() { return P.Find(typeof(GameTime), "DecreaseTimeScale"); }
        static bool Prefix(GameTime __instance)
        {
            if (__instance.CanDecreaseTimeScale()) return !TimeGate.Block(ActionKind.SetSpeed, "index", Intercepts.S(__instance.TimeScaleIndex - 1), "unpause", "1");
            return !TimeGate.Block(ActionKind.SetPause, "paused", "1");
        }
    }

    [HarmonyPatch] static class Bridge_SpeedIndexSetter
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(GameTime), "TimeScaleIndex"); }
        static bool Prefix(GameTime __instance, int value)
        {
            if (value == __instance.TimeScaleIndex) return true;
            return !TimeGate.Block(ActionKind.SetSpeed, "index", Intercepts.S(value), "unpause", "0");
        }
    }

    // ---- host-only randomness ---------------------------------------------------------------------------------------------

    [HarmonyPatch] static class Bridge_SpawnNewPatients
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "SpawnNewPatients"); }
        static bool Prefix() { return !(GameBridge.IsClient && !GameBridge.Applying); }
    }

    [HarmonyPatch] static class Bridge_SpawnPatient
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "SpawnPatient"); }
        static bool Prefix() { return !(GameBridge.IsClient && !GameBridge.Applying); }
    }

    [HarmonyPatch] static class Bridge_SpawnRandomPatient
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "SpawnRandomPatient"); }
        static bool Prefix() { return !(GameBridge.IsClient && !GameBridge.Applying); }
    }

    [HarmonyPatch] static class Bridge_AmbulancePatients
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "CreateAmbulancePatients"); }
        static bool Prefix(ref List<Patient> __result)
        {
            if (!(GameBridge.IsClient && !GameBridge.Applying)) return true;
            __result = new List<Patient>();
            return false;
        }
    }

    /// <summary>The patient factory. Client: only our own decision replay may create patients (backstop; returns null). Host: report each new patient.</summary>
    [HarmonyPatch] static class Bridge_CreatePatient
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "CreatePatient", new[] { typeof(IllnessDefinition), typeof(Vector3), typeof(PatientDefinition), typeof(bool), typeof(bool), typeof(int), typeof(string) }); }
        static bool Prefix(ref Patient __result)
        {
            if (!(GameBridge.IsClient && !GameBridge.Applying)) return true;
            __result = null;
            return false;
        }
        static void Postfix(Patient __result, bool navDisabled, bool delayedVisualCreation, int ambulanceID, string emergencyID)
        {
            try { if (__result != null && GameBridge.IsHost && GameBridge.Active) GameBridge.Instance.EmitPatient(__result, ambulanceID, emergencyID, navDisabled, delayedVisualCreation); }
            catch (Exception ex) { Log.Error("Bridge_CreatePatient", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_DestroyCharacter
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "DestroyCharacter"); }
        static void Postfix(Character character)
        {
            try { if (character is Patient && GameBridge.IsHost && GameBridge.Active) GameBridge.Instance.EmitDespawn(character); }
            catch (Exception ex) { Log.Error("Bridge_DestroyCharacter", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_AddApplicant
    {
        static MethodBase TargetMethod() { return P.Find(typeof(JobApplicantPool), "AddApplicant"); }
        static bool Prefix() { return !(GameBridge.IsClient && !GameBridge.Applying); }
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
        static bool Prefix() { return !(GameBridge.IsClient && !GameBridge.Applying); }
        static void Postfix(JobApplicant applicant)
        {
            try { if (GameBridge.IsHost && GameBridge.Active && GameBridge.Nested == 0) GameBridge.Instance.EmitApplicantRemoved(applicant); }
            catch (Exception ex) { Log.Error("Bridge_RemoveApplicant", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_ChallengePlay
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeSchedule), "Play"); }
        static bool Prefix() { return !(GameBridge.IsClient && !GameBridge.Applying); }
        static void Postfix(object __instance)
        {
            try
            {
                if (!GameBridge.IsHost || !GameBridge.Active) return;
                object c = Refl.Get(__instance, "_activeChallenge");
                GameBridge.Instance.EmitChallenge("play", c == null ? "" : c.GetType().Name);
            }
            catch (Exception ex) { Log.Error("Bridge_ChallengePlay", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_CreateNewChallenge
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeManager), "CreateNewChallenge"); }
        static bool Prefix() { return !(GameBridge.IsClient && !GameBridge.Applying); }
        static void Postfix(ChallengeConfig config)
        {
            try { if (GameBridge.IsHost && GameBridge.Active) GameBridge.Instance.EmitChallenge("config", Defs.Name(config)); }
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
        static bool Prefix() { return !GameBridge.SavesBlocked; }
    }

    [HarmonyPatch] static class Bridge_QuickSaveInstantly
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "QuickSaveInstantly"); }
        static bool Prefix() { return !GameBridge.SavesBlocked; }
    }

    [HarmonyPatch] static class Bridge_SaveAs
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "Save", new[] { typeof(string) }); }
        static bool Prefix() { return !GameBridge.SavesBlocked; }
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

    [HarmonyPatch] static class Bridge_Pump
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MainScript), "Update"); }
        static void Postfix() { try { var b = GameBridge.Instance; if (b != null) { b.Pump(); b.HostFrozenWatchdog(); } } catch (Exception) { } }
    }
}
