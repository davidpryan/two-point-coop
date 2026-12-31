using System;
using TH20;
using TwoPointCoop.Core.Coop;

namespace TwoPointCoop.Mod.Bridge
{
    /// <summary>A short label for what the local cursor holds (shown next to this player's cursor on the other copies; display only).
    /// Staff and patient names are the game's own; a room item is its definition name; a room being built or moved is "room".</summary>
    internal static class HeldLabel
    {
        /// <summary>The name of the item on the cursor, null when unknown.</summary>
        public static string ItemName(CursorRoomItem item)
        {
            try { var def = Refl.Get(item, "_definition") as RoomItemDefinition; return def == null ? null : def.GetName(); }
            catch (Exception) { return null; }
        }

        public static string Current()
        {
            try
            {
                var cm = Game.CursorManager;
                if (cm == null) return "";
                CursorStaffHeld staff;
                if (cm.TryGetActiveMode<CursorStaffHeld>(out staff) && staff != null)
                {
                    var s = Refl.Get(staff, "_staff") as Staff;
                    return HeldText.Clean(s == null ? "staff" : s.Name);
                }
                CursorMovePatientToQueue q;
                if (cm.TryGetActiveMode<CursorMovePatientToQueue>(out q) && q != null)
                {
                    var p = Refl.Get(q, "_patient") as Patient;
                    return HeldText.Clean(p == null ? "patient" : p.Name);
                }
                CursorRoomItem item;
                if (cm.TryGetActiveMode<CursorRoomItem>(out item) && item != null)
                {
                    string n = ItemName(item);
                    return HeldText.Clean(string.IsNullOrEmpty(n) ? "item" : n);
                }
                CursorRoomBuild build; CursorRoomMove move;
                if ((cm.TryGetActiveMode<CursorRoomBuild>(out build) && build != null) || (cm.TryGetActiveMode<CursorRoomMove>(out move) && move != null)) return "room";
            }
            catch (Exception) { }
            return "";
        }
    }
}
