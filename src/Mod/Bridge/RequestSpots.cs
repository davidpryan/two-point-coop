using TH20;
using TwoPointCoop.Core.Coop;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    /// <summary>Where things are, for what Overlay draws (waiting requests, rooms being edited). Reads only; never used by the simulation.</summary>
    public sealed partial class GameBridge
    {
        /// <summary>The spot an action of this player is about: where it puts something, else the item or room it names. False: it has none.</summary>
        internal bool RequestSpot(PlayerAction a, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            if (!InLevel) return false;
            string v;
            if ((a.Kind == ActionKind.BuildRoom || a.Kind == ActionKind.EditRoom) && a.Blob != null)
            {
                var plan = RoomPlan.FromBytes(a.Blob);
                return Put(GridCoord.GridCoordToWorldPosition(plan.AnchorX + plan.Width / 2, plan.AnchorY + plan.Height / 2), out x, out y, out z);
            }
            if (a.Args.TryGetValue("wpos", out v)) return Put(Inv.V(v), out x, out y, out z);
            if (a.Kind == ActionKind.AssignStaffJob && a.Args.TryGetValue("pos", out v)) return Put(Inv.V(v), out x, out y, out z);
            if (a.Args.TryGetValue("item", out v))
            {
                var item = Find<RoomItem>(v);
                if (item != null && item.FloorPlan != null) return Put(item.WorldPosition, out x, out y, out z);
            }
            return a.Args.TryGetValue("room", out v) && RoomSpot(Inv.I(v), out x, out y, out z);
        }

        /// <summary>The middle of a room by its NetId. False: this copy does not have it.</summary>
        internal bool RoomSpot(long id, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            if (!InLevel || id <= 0 || id > int.MaxValue) return false;
            var room = Find<Room>((int)id);
            if (room == null || room.FloorPlan == null) return false;
            return Put(room.FloorPlan.WorldBounds.Center.ToWorldPosition(), out x, out y, out z);
        }

        static bool Put(Vector3 w, out float x, out float y, out float z) { x = w.x; y = w.y; z = w.z; return true; }
    }
}
