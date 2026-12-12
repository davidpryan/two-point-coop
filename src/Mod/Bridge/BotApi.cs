using System;
using TH20;
using TwoPointCoop.Core.Coop;

namespace TwoPointCoop.Mod.Bridge
{
    /// <summary>Entry points for code that acts without the cursor and the menus (the test bot). Each builds the same arguments the
    /// human path's intercept builds and sends them through <see cref="GameBridge.Gate"/>, so on a client the action becomes a
    /// request to the host. Host and solo: the bot's own native path already raises the action (or nothing is needed).</summary>
    public sealed partial class GameBridge
    {
        /// <summary>True on a client in a live session (bot steps then ask the host and wait for the verdict).</summary>
        public static bool ClientLive { get { return Active && IsClient; } }

        /// <summary>Client: ask the host to place an item the way Bridge_PlaceItem does for CursorRoomItem.PlaceItem. False = nothing sent.</summary>
        /// <summary>Host bot placement: refused when a client holds the room's edit lock, as the host's cursor placement is
        /// (Bridge_PlaceItem prefix). The bot adds items directly, so it must ask the same question itself.</summary>
        public static bool HostPlacementBlocked(FloorPlan fp, RoomItem item)
        {
            try
            {
                if (!Active || IsClient || fp == null || item == null || Instance == null) return false;
                int rid = Instance.Nid(fp.OwningRoom);
                if (rid == 0) return false;
                var def = item.Definition as RoomItemDefinition; if (def == null) return false;
                return Instance.HostBlockedByLock(ActionKind.PlaceItem, Intercepts.Args("room", Intercepts.S(rid), "def", Defs.Name(def)));
            }
            catch (Exception ex) { Log.Error("HostPlacementBlocked", ex); return false; }
        }

        public static bool RequestPlaceItem(FloorPlan fp, RoomItem item)
        {
            try
            {
                if (!ClientLive || fp == null || item == null) return false;
                var def = item.Definition as RoomItemDefinition; if (def == null) return false;
                int rid = Instance.Nid(fp.OwningRoom);
                if (rid == 0) { Log.Write("BRIDGE bot place not sent: floor plan owner has no NetId"); return false; }
                return Gate(ActionKind.PlaceItem, Intercepts.Args("room", Intercepts.S(rid), "def", Defs.Name(def), "pos", Inv.V(item.LocalPosition), "rot", Inv.S(item.Rotation)));
            }
            catch (Exception ex) { Log.Error("RequestPlaceItem", ex); return false; }
        }

        /// <summary>The placed item this copy is moving (the cursor's), or null. For the bot's item steps (JoinEdgeOps).</summary>
        public static RoomItem HeldItemForBot(out CursorRoomItem cursor) { return HeldItem(out cursor); }

        /// <summary>Client: ask the host to fire a member of staff (what the fire confirmation does). False = nothing sent.</summary>
        public static bool RequestFire(Staff staff)
        {
            try
            {
                if (!ClientLive || staff == null) return false;
                int id = Instance.Nid(staff);
                if (id == 0) { Log.Write("BRIDGE bot fire not sent: staff has no NetId"); return false; }
                return Gate(ActionKind.FireStaff, Intercepts.Args("staff", Intercepts.S(id)));
            }
            catch (Exception ex) { Log.Error("RequestFire", ex); return false; }
        }
    }
}
