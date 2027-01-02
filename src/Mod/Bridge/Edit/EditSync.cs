using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;

namespace TwoPointCoop.Mod.Bridge
{
    // Room edit fidelity: which existing item each blueprint item continues (so an edit keeps item state and NetIds), the
    // sells the editor does on accept, and the per-room edit lock. See docs/BRIDGE.md "Room edit".

    internal static class EditSync
    {
        // copy -> source, filled by the RoomItem copy constructor (BlueprintFloorPlan(FloorPlan) and FloorPlan(FloorPlan, Room) both copy items)
        static readonly ConditionalWeakTable<RoomItem, RoomItem> Origin = new ConditionalWeakTable<RoomItem, RoomItem>();
        public static void NoteCopy(RoomItem copy, RoomItem src) { if (copy == null || src == null) return; Origin.Remove(copy); Origin.Add(copy, src); }

        /// <summary>NetId of the existing item of <paramref name="edited"/> that this (blueprint or new) item descends from; 0 = none.</summary>
        public static int SourceId(RoomItem it, Room edited)
        {
            var b = GameBridge.Instance; if (b == null || edited == null) return 0;
            RoomItem cur = it;
            for (int guard = 0; cur != null && guard < 8; guard++)
            {
                int id = b.Ids.IdOf(cur);
                if (id != 0) { try { return ReferenceEquals(cur.OwningRoom, edited) ? id : 0; } catch (Exception) { return 0; } }
                RoomItem next; if (!Origin.TryGetValue(cur, out next)) return 0; cur = next;
            }
            return 0;
        }

        // SellInvalidItems (the accept popup's "sell N items"): items of other floor plans to sell (NetIds) and blueprint items the
        // editor throws away. Consumed by the next EditRoom/BuildRoom capture.
        public static readonly List<int> PendingSell = new List<int>();
        public static readonly List<RoomItem> PendingSkip = new List<RoomItem>();
        public static string TakeSell() { string s = string.Join(",", PendingSell.Select(i => Inv.S(i)).ToArray()); PendingSell.Clear(); return s; }
        public static List<RoomItem> TakeSkip() { var l = new List<RoomItem>(PendingSkip); PendingSkip.Clear(); return l; }

        public static Room EditedRoom(BuildingLogic bl)
        {
            switch (bl.CurrentState)
            {
                case BuildingLogic.State.EditRoomBlueprint: return Refl.Get(Refl.Get(bl, "_editRoomBlueprintState"), "RoomBeingEdited") as Room;
                case BuildingLogic.State.EditRoomObjects:
                    var fp = Refl.Get(Refl.Get(bl, "_editRoomObjectsState"), "FloorPlan") as FloorPlan;
                    return fp == null ? null : fp.OwningRoom;
                default: return null;
            }
        }
    }

    /// <summary>Every RoomItem(RoomItem, FloorPlan) copy remembers its source, so the blueprint item the player edits can be traced back to the placed
    /// item (and its NetId) it started as.</summary>
    [HarmonyPatch] static class Bridge_RoomItemCopy
    {
        static MethodBase TargetMethod() { return typeof(RoomItem).GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(RoomItem), typeof(FloorPlan) }, null); }
        static void Postfix(RoomItem __instance, RoomItem item) { try { EditSync.NoteCopy(__instance, item); } catch (Exception) { } }
    }

    /// <summary>The accept popup's "sell invalid items". The client must not sell anything of its own before the host has accepted
    /// the edit (those were local-only sells); it records what would be sold and sends it with the EditRoom/BuildRoom request
    /// (Args "sell"), and the host sells it as part of applying the edit. The host runs the original and records the same list so
    /// its own accept carries it to the clients.</summary>
    [HarmonyPatch] static class Bridge_SellInvalidItems
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildingLogic), "SellInvalidItems"); }
        static bool Prefix(BlueprintFloorPlan floorPlan)
        {
            try
            {
                if (!GameBridge.Active || floorPlan == null) return true;
                EditSync.PendingSell.Clear(); EditSync.PendingSkip.Clear();
                var b = GameBridge.Instance;
                foreach (RoomItem it in floorPlan.ItemsToSell.ToArray())
                {
                    if (it.Cost == 0) continue;
                    if (it.FloorPlan == floorPlan) { EditSync.PendingSkip.Add(it); continue; }
                    int id = b.Nid(it);
                    if (id > 0) EditSync.PendingSell.Add(id);
                }
                return !GameBridge.IsClient;
            }
            catch (Exception ex) { Log.Error("Bridge_SellInvalidItems", ex); return true; }
        }
    }

    /// <summary>Host: a room another player is editing cannot be edited here (and the reverse is the lock request of a client).</summary>
    [HarmonyPatch] static class Bridge_EditBlueprintStartGuard
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildingLogic), "TransitionToEditRoomBlueprintState"); }
        static bool Prefix(Room room) { return EditGuardPrefix.Allowed(room, true); }
    }

    [HarmonyPatch] static class Bridge_EditObjectsStartGuard
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildingLogic), "TransitionToEditRoomObjectsState"); }
        static bool Prefix(Room room) { return EditGuardPrefix.Allowed(room, true); }
    }

    static class EditGuardPrefix
    {
        /// <summary><paramref name="edit"/>: the host starts editing the room, refused too while a client moves one of its items (S25-E2).</summary>
        public static bool Allowed(Room room, bool edit = false)
        {
            try
            {
                if (!GameBridge.IsHost || !GameBridge.Active || room == null) return true;
                var b = GameBridge.Instance;
                int rid = b.Nid(room); if (rid == 0) return true;
                string why = b.Locks.Check(rid, 0, GameBridge.NameOfPlayer);
                if (why == null && edit) why = b.EditHoldConflict(rid, 0);
                if (why == null) return true;
                Log.Write("BRIDGE edit-lock: host refused: " + why);
                CoopUi.Toast(why, ToastKind.Warn);
                return false;
            }
            catch (Exception ex) { Log.Error("EditGuardPrefix", ex); return true; }
        }
    }

    /// <summary>Sweep 36 (S36-S1): the open state of the room this copy put into blueprint edit, from just before the edit closed it
    /// (TransitionToEditRoomBlueprintState, BuildingLogic.cs:221). A cancelled edit (LeaveCurrentState(false) :370-379) calls Room.Open()
    /// unconditionally, on the editor's copy only: a room the players had closed came back open there and stayed closed on every other
    /// copy (no action, no digest key; patients and staff then used it on one copy only). Now the cancel closes it again. An accepted edit
    /// opens the room on every copy (ApplyRoomChanges' Close/Open runs in the host's apply and every replay), and a client's accept is
    /// turned into a cancel (Bridge_TransitionToNullState) whose room the host's replay then opens. Solo play keeps the game's behaviour.
    /// A copy that loads a save made during the host's blueprint edit opens the room in its load-time cancel (no record there): the host
    /// sends the rooms closed before its edit in the bind manifest (BindManifest.ClosedInEdit) and the client closes them after the bind
    /// (S38-J1, GameBridge.CloseRoomsClosedInEdit).</summary>
    internal static class EditOpenState
    {
        public static Room Room; public static bool WasOpen = true;
        /// <summary>The room is in blueprint edit on this copy: the state it had before (else its own state).</summary>
        public static bool Reported(Room r) { return DigestLines.ReportedOpen(r.IsOpen, ReferenceEquals(r, Room) && InBlueprintEdit(r), WasOpen); }
        /// <summary>Host, for the bind manifest: the room is in blueprint edit here and was closed before the edit.</summary>
        public static bool ClosedBeforeEdit(Room r) { return r != null && ReferenceEquals(r, Room) && !WasOpen && InBlueprintEdit(r); }
        static bool InBlueprintEdit(Room r)
        {
            var bl = Game.Level == null ? null : Game.Level.BuildingLogic;
            return bl != null && bl.CurrentState == BuildingLogic.State.EditRoomBlueprint && ReferenceEquals(EditSync.EditedRoom(bl), r);
        }
    }

    [HarmonyPatch] static class Bridge_EditBlueprintOpenRecord
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildingLogic), "TransitionToEditRoomBlueprintState"); }
        static void Prefix(Room room, out bool __state) { __state = room == null || room.IsOpen; }
        static void Postfix(BuildingLogic __instance, Room room, bool __state)
        {
            try
            {
                if (room == null || __instance.CurrentState != BuildingLogic.State.EditRoomBlueprint || !ReferenceEquals(EditSync.EditedRoom(__instance), room)) return;
                EditOpenState.Room = room; EditOpenState.WasOpen = __state;
            }
            catch (Exception ex) { Log.Error("Bridge_EditBlueprintOpenRecord", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_EditCancelReclose
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildingLogic), "LeaveCurrentState"); }
        static void Prefix(BuildingLogic __instance, bool applyChanges, out Room __state)
        {
            __state = null;
            try { if (!applyChanges && __instance.CurrentState == BuildingLogic.State.EditRoomBlueprint) __state = EditSync.EditedRoom(__instance); }
            catch (Exception) { }
        }
        static void Postfix(Room __state)
        {
            try
            {
                Room room = __state;
                if (room == null || !ReferenceEquals(room, EditOpenState.Room)) return;
                bool was = EditOpenState.WasOpen;
                EditOpenState.Room = null; EditOpenState.WasOpen = true;
                var b = GameBridge.Instance;   // not Active: a cancel inside an apply counts too
                if (b == null || b.Role == TwoPointCoop.Core.Coop.Role.Solo || !DigestLines.CloseAfterEditCancel(was, room.IsOpen)) return;
                room.Close();
                Log.Write("BRIDGE edit cancel: room " + b.Nid(room) + " closed again (it was closed before the edit)");
            }
            catch (Exception ex) { Log.Error("Bridge_EditCancelReclose", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_EditTick
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MainScript), "Update"); }
        static void Postfix() { try { var b = GameBridge.Instance; if (b != null) b.EditTick(); } catch (Exception) { } }
    }

    public sealed partial class GameBridge
    {
        /// <summary>Host: who is editing which room (NetIds, peer indexes, 0 = the host).</summary>
        internal readonly EditLocks Locks = new EditLocks();
        /// <summary>Set by CoopRunner: the display name of a peer index (for "X is editing this room").</summary>
        public static Func<int, string> PlayerNameOf;
        internal static string NameOfPlayer(int p)
        {
            try { var f = PlayerNameOf; string n = f == null ? null : f(p); if (!string.IsNullOrEmpty(n)) return n; } catch (Exception) { }
            return null;
        }

        int _lockedLocal;   // client: the room (NetId) the local player has asked the host to lock
        int _releaseRetry, _releaseTries; float _releaseAt;   // client: a release the host refused (it was changing level): sent again

        /// <summary>CoopRunner: a player left or was dropped; their edit lock goes with them.</summary>
        public void ReleaseEditLocks(int player)
        {
            var freed = Locks.ReleaseAll(player);
            if (freed.Count > 0) Log.Write("BRIDGE edit-lock: player " + player + " gone, released " + string.Join(",", freed.Select(i => Inv.S(i)).ToArray()));
            var items = Holds.ReleaseAll(player);
            if (items.Count > 0) Log.Write("BRIDGE item hold: player " + player + " gone, released item(s) " + string.Join(",", items.Select(i => Inv.S(i)).ToArray()));
        }

        /// <summary>Every frame: follow the local BuildingLogic state. Host: hold the lock for the room the host edits (release
        /// when it stops; a client got there first = cancel the host's edit). Client: ask the host for the room it starts to edit and
        /// release it when the edit ends (accept goes through EditRoom, which also releases it on the host).</summary>
        internal void EditTick()
        {
            if (Role == Core.Coop.Role.Solo || ApplyDepth > 0 || !InLevel) { if (Role == Core.Coop.Role.Solo) { if (Locks.Count > 0) Locks.Clear(); _lockedLocal = 0; } return; }
            var bl = Game.Level.BuildingLogic; if (bl == null) return;
            Room r = EditSync.EditedRoom(bl);
            int rid = r == null ? 0 : Nid(r);
            if (Role == Core.Coop.Role.Host)
            {
                if (rid > 0)
                {
                    int holder;
                    string held = Locks.HolderOf(rid) == 0 ? null : EditHoldConflict(rid, 0);   // S25-E2: a client moves an item of that room
                    if (held != null || !Locks.TryAcquire(rid, 0, out holder))
                    {
                        string why = held ?? Locks.Check(rid, 0, NameOfPlayer);
                        Log.Write("BRIDGE edit-lock: host edit cancelled: " + why);
                        CoopUi.Toast(why, ToastKind.Warn);
                        try { bl.TransitionToNullState(false); } catch (Exception ex) { Log.Error("EditTick cancel", ex); }
                    }
                }
                else if (Locks.RoomOf(0) != 0) Locks.ReleaseAll(0);
                return;
            }
            ItemReleaseTick();   // Actions.cs: an item hold lost with a reload
            if (_releaseRetry != 0 && rid != _releaseRetry && UnityEngine.Time.realtimeSinceStartup >= _releaseAt)
            {
                int again = _releaseRetry; _releaseRetry = 0;
                Log.Write("BRIDGE edit-lock: asking the host again to release room " + again);
                Raise(ActionKind.EditLock, new Dictionary<string, string> { { "room", Inv.S(again) }, { "on", "0" } }, null, false);
            }
            if (rid == _lockedLocal) return;
            if (rid > 0) { _lockedLocal = rid; _releaseTries = 0; Raise(ActionKind.EditLock, new Dictionary<string, string> { { "room", Inv.S(rid) }, { "on", "1" } }, null, false); }
            else { int old = _lockedLocal; _lockedLocal = 0; Raise(ActionKind.EditLock, new Dictionary<string, string> { { "room", Inv.S(old) }, { "on", "0" } }, null, false); }
        }

        /// <summary>Host: refuse an action that touches a room another player is editing.</summary>
        string EditGuard(PlayerAction a)
        {
            if (Locks.Count == 0 || a.Kind == ActionKind.EditLock) return null;
            return Locks.CheckAny(RoomIdsOfArgs(a.Kind, a.Args), a.Player, NameOfPlayer);
        }

        /// <summary>Every room (NetId) an action touches: "room" / the room of "item" (RoomIdOfArgs), a patient order's queue room "qroom",
        /// the rooms of the items an edit sells ("sell"), and for a staff drop the locked room whose footprint holds "pos" (while the host edits
        /// a blueprint the room is out of the host's world, so the drop spot would otherwise land in the corridor under it). G13.</summary>
        List<int> RoomIdsOfArgs(ActionKind kind, IDictionary<string, string> args)
        {
            var l = new List<int>();
            int r = RoomIdOfArgs(args);
            if (kind == ActionKind.MoveItem && r > 0 && IsPutBack(args, r)) r = 0;   // O64 (S50-2): the target room changes nothing
            if (r > 0) l.Add(r);
            int ir = ItemRoomOfArgs(args); if (ir > 0 && ir != r) l.Add(ir);   // S25-E2: a move out of a room checks the item's own room too
            string v;
            if (args.TryGetValue("qroom", out v)) { int q = Inv.I(v); if (q > 0) l.Add(q); }
            if (args.TryGetValue("sell", out v) && v.Length > 0)
                foreach (string s in v.Split(','))
                {
                    try { RoomItem it = Find<RoomItem>(s); if (it != null && it.FloorPlan != null && it.OwningRoom != null) l.Add(Ids.IdOf(it.OwningRoom)); } catch (Exception) { }
                }
            if (kind == ActionKind.AssignStaffJob && args.TryGetValue("pos", out v))
            {
                try
                {
                    GridCoord c = Inv.V(v).ToGridCoord();
                    foreach (int lr in Locks.Rooms)
                    {
                        Room room = Find<Room>(lr);
                        if (room != null && room.FloorPlan != null && room.FloorPlan.WorldBounds.IsInBounds(c)) l.Add(lr);
                    }
                }
                catch (Exception ex) { Log.Error("RoomIdsOfArgs pos", ex); }
            }
            return l;
        }

        /// <summary>A MoveItem whose "room"/"pos"/"rot" put the item down where it stands now (Actions.PutBackSpot): the host accepts it
        /// as is (MoveIsNoOp) and rewrites the room to the item's own, so a lock on the named room must not refuse it. The item's own
        /// room is still checked (ItemRoomOfArgs).</summary>
        bool IsPutBack(IDictionary<string, string> args, int roomId)
        {
            try
            {
                string it, pos, rot;
                if (!args.TryGetValue("item", out it) || !args.TryGetValue("pos", out pos)) return false;
                args.TryGetValue("rot", out rot);
                RoomItem item = Find<RoomItem>(it); Room room = Find<Room>(roomId);
                if (item == null || room == null) return false;
                return PutBackSpot(item, room.FloorPlan, Inv.V(pos), Inv.F(rot));
            }
            catch (Exception ex) { Log.Error("IsPutBack", ex); return false; }
        }

        /// <summary>The room (NetId) an action's Args name: "room", or the room of "item".</summary>
        int RoomIdOfArgs(IDictionary<string, string> args)
        {
            string v;
            if (args.TryGetValue("room", out v)) { int r = Inv.I(v); if (r > 0) return r; }
            if (args.TryGetValue("item", out v))
            {
                try { RoomItem it = Find<RoomItem>(v); if (it != null && it.FloorPlan != null && it.OwningRoom != null) return Ids.IdOf(it.OwningRoom); } catch (Exception) { }
            }
            return 0;
        }

        /// <summary>The room (NetId) the item named by "item" stands in now (0 = none).</summary>
        int ItemRoomOfArgs(IDictionary<string, string> args)
        {
            string v;
            if (!args.TryGetValue("item", out v)) return 0;
            try { RoomItem it = Find<RoomItem>(v); if (it != null && it.FloorPlan != null && it.OwningRoom != null) return Ids.IdOf(it.OwningRoom); } catch (Exception) { }
            return 0;
        }

        /// <summary>Host: a player other than <paramref name="player"/> is moving an item of this room (an edit would rebuild it under them).</summary>
        internal string EditHoldConflict(int rid, int player)
        {
            return HoldConflict(ActionKind.EditRoom, new Dictionary<string, string> { { "room", Inv.S(rid) } }, player);
        }

        /// <summary>Client (S25-E4): another player's replay changes the room this copy is editing (it reached the host before this copy's
        /// lock did). The blueprint was taken from the old room: cancel the local edit before the replay runs.</summary>
        void CancelStaleEdit(PlayerAction a)
        {
            switch (a.Kind)
            {
                case ActionKind.PlaceItem: case ActionKind.MoveItem: case ActionKind.SellItem: case ActionKind.DeleteRoom: case ActionKind.EditRoom: case ActionKind.BuildRoom: break;
                default: return;
            }
            try
            {
                var bl = Game.Level.BuildingLogic; if (bl == null) return;
                Room r = EditSync.EditedRoom(bl); int rid = r == null ? 0 : Ids.IdOf(r);
                if (rid == 0 || !RoomIdsOfArgs(a.Kind, a.Args).Contains(rid)) return;
                Log.Write("BRIDGE edit: player " + a.Player + "'s " + a.Kind + " changes room " + rid + " while this copy edits it: cancelling the local edit");
                CoopUi.Toast("Another player changed the room you were editing", ToastKind.Warn);
                bl.TransitionToNullState(false);
            }
            catch (Exception ex) { Log.Error("CancelStaleEdit", ex); }
        }

        /// <summary>Host-native actions (done=1 raises, Gate): true = block, a client holds the room.</summary>
        internal bool HostBlockedByLock(ActionKind kind, Dictionary<string, string> args)
        {
            try
            {
                if (args == null) return false;
                // a client is moving that item (or one in that room). Only for the host's sell and room delete, which are gated before
                // the game acts; an edit accept is raised after the room was rebuilt and must still go out
                string why = kind == ActionKind.SellItem || kind == ActionKind.DeleteRoom ? HoldConflict(kind, args, 0) : null;
                if (why == null && Locks.Count == 0) return false;
                if (why == null) why = Locks.CheckAny(RoomIdsOfArgs(kind, args), 0, NameOfPlayer);
                if (why == null) return false;
                Log.Write("BRIDGE edit-lock: host " + kind + " refused: " + why);
                CoopUi.Toast(why, ToastKind.Warn);
                return true;
            }
            catch (Exception ex) { Log.Error("HostBlockedByLock", ex); return false; }
        }

        /// <summary>After an action on the host: the editor's EditRoom (accepted or refused: its copy left the editor either way) ends its
        /// lock; a room really deleted forgets its lock. A REFUSED delete must not: it was refused because another player is editing that
        /// room, and forgetting the lock then let a third player (or the host) into the same room while the editor was still at it.</summary>
        void EditAfter(PlayerAction a, bool ok)
        {
            if (Role != Core.Coop.Role.Host) return;
            if (ok) NoteRoomChange(a);
            // a client's drop (MoveItem) or cancel (SellItem) of the item it holds ends its hold, accepted or not
            if ((a.Kind == ActionKind.MoveItem || a.Kind == ActionKind.SellItem) && Holds.Count > 0) Holds.Release(Inv.I(a.Get("item")), a.Player);
            int rid = Inv.I(a.Get("room"));
            if (a.Kind == ActionKind.EditRoom && rid > 0) Locks.Release(rid, a.Player);
            else if (a.Kind == ActionKind.DeleteRoom && rid > 0 && ok) Locks.Forget(rid);
        }

        /// <summary>Host (S41-L1): remember which rooms an applied item/room action changed, and by whom (EditLocks.RecentChange).</summary>
        void NoteRoomChange(PlayerAction a)
        {
            try
            {
                if (Role != Core.Coop.Role.Host || a == null) return;
                switch (a.Kind)
                {
                    case ActionKind.PlaceItem: case ActionKind.MoveItem: case ActionKind.SellItem: case ActionKind.EditRoom: case ActionKind.BuildRoom: break;
                    default: return;
                }
                double now = UnityEngine.Time.realtimeSinceStartup;
                foreach (int rid in RoomIdsOfArgs(a.Kind, a.Args)) Locks.NoteChange(rid, a.Player, now);
            }
            catch (Exception ex) { Log.Error("NoteRoomChange", ex); }
        }

        bool ApplyEditLock(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (Role != Core.Coop.Role.Host) return true;   // clients keep no table
            if (a.Args.ContainsKey("item")) return ApplyItemHold(a, out refuse);   // a client picked up / let go of a placed item (Actions.cs)
            int rid = Inv.I(a.Get("room"));
            if (a.Get("on") == "1")
            {
                Room room = Find<Room>(rid);
                if (room == null) { refuse = "unknown room " + rid; return false; }
                // The host is moving an item of that room (picked up before the lock existed): its drop or cancel (a cancel sells) would
                // then be blocked by the lock at the Gate after the game had already done it, on the host's copy only.
                CursorRoomItem cur; RoomItem held = HeldItem(out cur);
                if (held != null && held.FloorPlan != null && ReferenceEquals(held.FloorPlan.OwningRoom, room)) { refuse = "the host is moving an item in this room"; return false; }
                string moving = EditHoldConflict(rid, a.Player);   // S25-E2: another client is moving an item of that room
                if (moving != null) { refuse = moving; return false; }
                // S41-L1: another player changed the room just now; the request was sent before the requester saw it, and that change's
                // replay closes the requester's editor (CancelStaleEdit). Refuse, so its copy cancels with a clear reason.
                string changed = a.Player == 0 || Locks.HolderOf(rid) == a.Player ? null : Locks.RecentChange(rid, a.Player, UnityEngine.Time.realtimeSinceStartup, NameOfPlayer);
                if (changed != null) { refuse = changed; return false; }
                int holder;
                if (!Locks.TryAcquire(rid, a.Player, out holder)) { refuse = Locks.Check(rid, a.Player, NameOfPlayer); return false; }
                Log.Write("BRIDGE edit-lock: player " + a.Player + " edits room " + rid);
            }
            else Locks.Release(rid, a.Player);
            return true;
        }

        /// <summary>Client: the host refused the lock; cancel the edit this copy already started.</summary>
        bool EditRefused(PlayerAction a)
        {
            if (a != null && a.Kind == ActionKind.EditLock && a.Args.ContainsKey("item"))
            {
                if (Role == Core.Coop.Role.Client && InLevel) ItemHoldRefused(a);
                if (Role == Core.Coop.Role.Client) ItemReleaseRefused(a);   // a release refused while the host was away: sent again (Actions.cs)
                return true;
            }
            if (a != null && a.Kind == ActionKind.EditLock && a.Get("on") == "0" && Role == Core.Coop.Role.Client)
            {
                // a release refused while the host was away (level change, map flicker) would leave the room locked on the host for as
                // long as this player stays: ask again a little later (a few times; a new level clears every lock anyway)
                if (_releaseTries++ < 5) { _releaseRetry = Inv.I(a.Get("room")); _releaseAt = UnityEngine.Time.realtimeSinceStartup + 2f; }
                return true;
            }
            if (a == null || a.Kind != ActionKind.EditLock || a.Get("on") != "1" || Role != Core.Coop.Role.Client || !InLevel) return false;
            try
            {
                int rid = Inv.I(a.Get("room"));
                var bl = Game.Level.BuildingLogic; Room r = EditSync.EditedRoom(bl);
                _lockedLocal = 0;
                if (r != null && Ids.IdOf(r) == rid) { Log.Write("BRIDGE edit-lock: refused, cancelling the local edit of room " + rid); bl.TransitionToNullState(false); }
            }
            catch (Exception ex) { Log.Error("EditRefused", ex); }
            return true;
        }

        // ---- sell + id binding for the room edit replay ---------------------------------------------------------------------

        /// <summary>The items of other floor plans the editor sold on accept (Args "sell"), the same events SellInvalidItems raises.</summary>
        void SellForEdit(PlayerAction a)
        {
            string csv = a.Get("sell"); if (csv.Length == 0) return;
            var be = Game.Level.BuildEvents;
            foreach (string s in csv.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                RoomItem it = Find<RoomItem>(s);
                if (it == null || it.HasBeenDestroyed() || it.Cost == 0) continue;
                be.OnRoomItemSold.InvokeSafe(it); be.OnRoomItemDestroy.InvokeSafe(it);
                Ids.Remove(it);
            }
        }

        /// <summary>Host: number the result of an edit by blob entry (kept items keep their NetId); fills Args "items" aligned with the blob.
        /// Client: bind the host's ids by the same entry order. Never by position in the floor plan.</summary>
        void BindEditIds(Room built, PlayerAction a, RoomPlan plan)
        {
            if (Role == Core.Coop.Role.Host)
            {
                a.Args["room"] = Inv.S(Ids.Assign(built));
                var ids = new List<string>();
                for (int i = 0; i < plan.Items.Count; i++) ids.Add(Inv.S(AssignEntry(plan.Items[i], plan.Built[i], plan.FromSrc[i])));
                a.Args["items"] = string.Join(",", ids.ToArray());
            }
            else
            {
                int rid = Inv.I(a.Get("room")); if (rid > 0) Ids.Bind(rid, built);
                string[] ids = a.Get("items").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < ids.Length && i < plan.Built.Count; i++) { int id = Inv.I(ids[i]); if (id > 0 && plan.Built[i] != null) Ids.Bind(id, plan.Built[i]); }
            }
        }

        internal int AssignEntry(RoomPlan.ItemPlan ip, RoomItem item, bool fromSrc)
        {
            if (item == null || item.HasBeenDestroyed()) return 0;
            if (fromSrc && ip.SrcId > 0) { Ids.Bind(ip.SrcId, item); return ip.SrcId; }
            return Ids.Assign(item);
        }
    }
}
