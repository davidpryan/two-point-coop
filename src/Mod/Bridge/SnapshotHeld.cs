using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Sweep 5 (docs/GAPS-REVIEW.md): what the host has in hand when it makes a snapshot, besides a held item (O1, Snapshot.cs). [IL] only.
    //
    // * A room in blueprint edit. BuildingLogic.TransitionToEditRoomBlueprintState (BuildingLogic.cs:219) takes the room out of
    //   WorldState.AllRooms on the editor's copy; the room and its floor plan are still saved through _editRoomBlueprintState.RoomBeingEdited,
    //   and the loading copy puts it back as it was (RestoreFromSave's PostConstruct -> TransitionToNullState(applyChanges:false) ->
    //   LeaveCurrentState :366-375: AddRoom, items back in the world, Open). HostNumber walked AllRooms only, so HostSync pruned that room's
    //   NetId and its items' NetIds: the joiner could not bind them (a second resync), and the host's EditRoom for it then named a fresh
    //   NetId that every client already in the session lacked (failed replay, resync for all). The host now numbers the edited room too
    //   (as DigestRooms walks it). The loading copy also credits the blueprint's refund (FinanceManager.OnRoomCancelled); the balance mirror
    //   (HostState) takes it back.
    // * A staff member on the host's cursor. The StaffPickedUpState component is saved with the staff member (Entity._components) and no
    //   cursor holds it on the loading copy: it hung in the air there (the entity frames and the drop replay leave a carried staff member
    //   alone). A new hire still on the cursor is in StaffMembers from the pickup (CharacterEvents.OnStaffHireEvent) but not hired: the
    //   client kept it as an extra staff member and then made a second one when the host's HireStaff came. After the host's level loads, a
    //   client now ends each pickup that is not already being let go (StaffPickedUpState._exiting) the game's own way, AbortPickup
    //   (StaffPickedUpState.cs:246): a new hire is destroyed, a staff member is put back where it was picked up (what the host's copy also
    //   does on a cancel; a drop elsewhere comes as the host's AssignStaffJob). Unhired pickups are not numbered on any copy.

    public sealed partial class GameBridge
    {
        static readonly FieldInfo PickupNewField = AccessTools.Field(typeof(StaffPickedUpState), "_newCharacter");

        /// <summary>A new hire picked up from the hire menu and not yet let go (it becomes a staff member at the drop click).</summary>
        static bool IsUnhiredPickup(Staff s)
        {
            try
            {
                var c = s.GetComponent<StaffPickedUpState>();
                return c != null && !c.Exiting && PickupNewField != null && (bool)PickupNewField.GetValue(c);
            }
            catch (Exception) { return false; }
        }

        /// <summary>The rooms that get NetIds: AllRooms plus a room this copy has in blueprint edit (out of AllRooms here, back in it on a copy
        /// that loads this save).</summary>
        internal static List<Room> SyncedRooms(WorldState ws, Level lv)
        {
            var rooms = new List<Room>(ws.AllRooms);
            try
            {
                if (lv != null && lv.BuildingLogic != null && lv.BuildingLogic.CurrentState == BuildingLogic.State.EditRoomBlueprint)
                {
                    Room edited = EditSync.EditedRoom(lv.BuildingLogic);
                    if (edited != null && !rooms.Contains(edited)) rooms.Add(edited);
                }
            }
            catch (Exception ex) { Log.Error("SyncedRooms", ex); }
            return rooms;
        }

        /// <summary>Client, right after the host's level loaded (before the bind): end the pickups that came with the save.</summary>
        void EndLoadedPickups()
        {
            var lv = Game.Level;
            if (Role != CoopRole.Client || lv == null || lv.CharacterManager == null) return;
            foreach (Staff s in lv.CharacterManager.StaffMembers.ToArray())
            {
                StaffPickedUpState c;
                try { c = s.GetComponent<StaffPickedUpState>(); } catch (Exception) { continue; }
                if (c == null || c.Exiting) continue;   // being let go: its exit finishes here, the host's drop or hire replay follows
                bool hire = IsUnhiredPickup(s);
                ApplyDepth++;
                try
                {
                    c.AbortPickup();
                    Log.Write("BRIDGE join: " + (hire ? "the host's new hire on its cursor (" + Defs.Name(s.Definition) + ") removed; it comes with the host's hire"
                        : "staff " + Defs.Name(s.Definition) + " (game id " + s.ID + ") on the host's cursor put back where it was picked up"));
                }
                catch (Exception ex) { Log.Error("EndLoadedPickups", ex); }
                finally { ApplyDepth--; }
            }
        }
    }
}
