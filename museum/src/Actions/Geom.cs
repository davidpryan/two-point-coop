extern alias unitycore;
using System;
using TPS.Core.Grid;
using TPS.Game;
using V3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop
{
    /// <summary>Batch 40a: host-side geometry checks for client requests. Run BH: the host applied a client's room.move on top of
    /// another room and the client died natively 0.3 s later. Game code must not be handed geometry a player's own cursor never
    /// offers. Refusals are kept to clear cases (no tiles, far outside the target area); anything that rests on a guess about the
    /// game's frames or rules only logs "[coop] geometry warning" so a legitimate request is never refused.</summary>
    internal static class Geom
    {
        static int _warned;

        /// <summary>Log a doubtful request without refusing it (first 40, then every 100th).</summary>
        internal static void Warn(string what)
        {
            int n = ++_warned;
            if (n <= 40 || n % 100 == 0) CoopPlugin.Say("[coop] geometry warning: " + what + " [warn only, applied]");
        }

        /// <summary>World units per tile under <paramref name="fa"/>'s parent grid (2 in the sandbox; as the bot's TileSize).</summary>
        internal static float Tile(FloorAreaInstance fa)
        {
            try
            {
                var an = fa.LocalAnchorGrid; var lp = fa.LocalPosition;
                float t = an.X != 0 ? lp.x / an.X : an.Y != 0 ? lp.z / an.Y : 2f;
                if (t > 0.01f && t < 100f && Sys.Finite(t)) return t;
            }
            catch (Exception) { }
            return 2f;
        }

        /// <summary>A room plan's tile grid parses, has at least one tile and stays within <see cref="BuildNet.MaxGrid"/> from its
        /// anchor. The room cursor never completes an empty blueprint; game code divides and indexes by the tile set.</summary>
        internal static bool PlanOk(RoomPlan p, string what, out string refuse)
        {
            refuse = null;
            var t = BuildNet.Tiles(p.Tiles);
            if (t == null) { refuse = "bad room tiles"; Sys.Bad(what + ": room plan tiles"); return false; }
            long n = 0;
            for (int y = 0; y < t.Height && n == 0; y++)
                for (int x = 0; x < t.Width; x++) if (t[x, y]) { n++; break; }
            if (n == 0) { refuse = "the room has no tiles"; Sys.Bad(what + ": room plan with no tiles"); return false; }
            var far = new GridCoord(p.Anchor.X + t.Width, p.Anchor.Y + t.Height);
            if (!BuildNet.GridOk(far, what + " room plan far corner")) { refuse = "the room is outside the map"; return false; }
            return true;
        }

        /// <summary>Warn when the game's own room-type rule (FloorAreaUtils.CanPlaceRoomTypeWithin..., static, no cursor) says the
        /// room type does not belong on the parent. Warn only: which parent the cursor tests against is a guess.</summary>
        internal static void RoomTypeCheck(RoomPlan p, FloorAreaInstance parent, string what)
        {
            if (p.RoomDef == 0 || parent == null) return;
            try
            {
                var rdef = BuildNet.Def<RoomDefinition>(p.RoomDef);
                if (rdef == null) return;
                bool ok;
                var owner = parent.OwnerRoomDefinition;
                if (owner != null) ok = FloorAreaUtils.CanPlaceRoomTypeWithinRoomType(rdef, owner);
                else ok = parent.Definition == null || FloorAreaUtils.CanPlaceRoomTypeWithinFloorAreaType(rdef, parent.Definition.Type);
                if (!ok) Warn(what + ": room def " + p.RoomDef + " in parent area " + GameIds.HostId(parent) + " fails the game's room-type rule");
            }
            catch (Exception ex) { CoopPlugin.Error("room type check", ex); }
        }

        /// <summary>An item's local position in <paramref name="area"/>: refuse one far outside the area (more than four times its
        /// tile span plus 16 tiles away from its origin, either sign: no cursor offers that, whatever the frame), warn when it lies
        /// outside the area's tile rectangle with a two-tile margin [guess: local origin at the anchor corner].</summary>
        internal static bool ItemPosOk(FloorAreaInstance area, V3 lp, string what, out string refuse)
        {
            refuse = null;
            try
            {
                var t = area.TilesSelf;
                if (t == null) return true;
                float tile = Tile(area);
                float w = t.Width * tile, h = t.Height * tile, far = 4f * Math.Max(w, h) + 16f * tile;
                if (Math.Abs(lp.x) > far || Math.Abs(lp.z) > far)
                {
                    refuse = "that spot is outside the room";
                    CoopPlugin.Say("[coop] " + what + " refused: local position " + lp.x.ToString("0.0") + "," + lp.z.ToString("0.0")
                        + " is far outside area " + GameIds.HostId(area) + " (" + t.Width + "x" + t.Height + " tiles)");
                    return false;
                }
                float m = 2f * tile;
                if (lp.x < -m || lp.z < -m || lp.x > w + m || lp.z > h + m)
                    Warn(what + ": local position " + lp.x.ToString("0.0") + "," + lp.z.ToString("0.0") + " outside area " + GameIds.HostId(area)
                        + " (" + t.Width + "x" + t.Height + " tiles of " + tile.ToString("0.##") + ")");
            }
            catch (Exception ex) { CoopPlugin.Error("item position check", ex); }
            return true;
        }

        /// <summary>After a client's item landed: warn when the game itself (FloorAreaUtils.ContainsWorldPosition with a one-tile
        /// radius, wall items sit on edges) says the item is not in its area.</summary>
        internal static void ItemLanded(GameItemInstance it, string what)
        {
            try
            {
                var fa = it == null ? null : it.FloorArea;
                if (fa == null) return;
                if (!FloorAreaUtils.ContainsWorldPosition(fa, it.WorldPosition, Tile(fa)))
                    Warn(what + ": item " + GameIds.HostId(it) + " at " + it.WorldPosition.x.ToString("0.0") + "," + it.WorldPosition.z.ToString("0.0")
                        + " is outside its area " + GameIds.HostId(fa) + " by the game's check");
            }
            catch (Exception ex) { CoopPlugin.Error("item landed check", ex); }
        }
    }
}
