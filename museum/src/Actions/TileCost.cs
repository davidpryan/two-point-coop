extern alias unitycore;
using System;
using System.Collections.Generic;
using TPS.Core.Grid;
using TPS.Game;
using V3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop
{
    /// <summary>Batch 37b: what a client's room edit owes (or gets back) for the tiles it adds or removes.
    ///
    /// The client's cursor keeps what it deducted for tiles in <c>CursorModeRoomBuild._buildBaseAndTileCostsApplied</c> [IL name;
    /// sign guess: positive = charged, negative = refunded]; the request carries it as <c>tilecost</c> (a renovation already did).
    /// The host never trusts that number alone: it is clamped to what the game's own pricing allows for the tiles the plan adds
    /// (<c>RoomAlgorithms.GetCostOfTiles(def, cfg, added, existing)</c>) and removes (<c>GetValueOfTiles(def, cfg, removed)</c>,
    /// refund multiplier applied) [IL names; argument meaning guessed from the names]. Without a room definition (a plain floor
    /// area) the bound uses the config's default room cost per cell. A client that reports 0 (the game charged nothing) is charged
    /// nothing, as the host's own edit would be.</summary>
    public static class TileCost
    {
        /// <summary>Cells the plan adds / removes relative to the area as it stands (tile (x,y) taken to sit at anchor + (x,y)
        /// [guess]; a wrong guess only loosens the bound).</summary>
        internal static void Delta(FloorAreaInstance fa, RoomPlan p, out int added, out int removed, out int existing)
        {
            added = removed = existing = 0;
            var now = Cells(fa.TilesSelf, fa.LocalAnchorGrid);
            var next = Cells(BuildNet.Tiles(p.Tiles), p.Anchor);
            existing = now.Count;
            if (next == null) return;   // no shape in the plan: nothing changes
            foreach (var c in next) if (!now.Contains(c)) added++;
            foreach (var c in now) if (!next.Contains(c)) removed++;
        }

        static HashSet<long> Cells(GridArray<bool> g, GridCoord a)
        {
            if (g == null) return null;
            var s = new HashSet<long>();
            int w = g.Width, h = g.Height;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (g[x, y]) s.Add(((long)(a.X + x) << 32) ^ (uint)(a.Y + y));
            return s;
        }

        /// <summary>The client's tile charge (positive) or refund (negative), clamped to the game's prices for the plan's tile
        /// change. Logs a clamp.</summary>
        internal static long Bounded(FloorAreaInstance fa, RoomPlan p, long claimed)
        {
            if (claimed == 0 || fa == null) return 0;
            int added, removed, existing;
            try { Delta(fa, p, out added, out removed, out existing); }
            catch (Exception ex) { CoopPlugin.Error("tile cost: delta", ex); return 0; }
            long maxCharge = 0, maxRefund = 0;
            try
            {
                var cfg = BuildLogicConfig.GetConfig();
                RoomDefinition def = null;
                try { def = fa.OwnerRoomDefinition; } catch (Exception) { }
                if (def == null && p.RoomDef != 0) def = BuildNet.Def<RoomDefinition>(p.RoomDef);
                if (cfg != null && def != null)
                {
                    if (added > 0) maxCharge = RoomAlgorithms.GetCostOfTiles(def, cfg, added, existing);
                    if (removed > 0) maxRefund = RoomAlgorithms.ApplyRoomRefundMultiplier(def, cfg, RoomAlgorithms.GetValueOfTiles(def, cfg, removed));
                }
                else if (cfg != null)
                {
                    maxCharge = (long)added * (cfg.DefaultRoomCostPerCell + Math.Max(0, cfg.DefaultRoomAdditionalCostPerCell));
                    maxRefund = (long)removed * cfg.DefaultRoomCostPerCell;
                }
            }
            catch (Exception ex) { CoopPlugin.Error("tile cost: prices", ex); }
            long v = claimed > 0 ? Math.Min(claimed, Math.Max(0, maxCharge)) : -Math.Min(-claimed, Math.Max(0, maxRefund));
            if (v != claimed)
                CoopPlugin.Say("[coop] tile cost of area " + fa.ID + ": client said " + claimed + ", allowed " + v
                               + " (+" + added + "/-" + removed + " tiles, max charge " + maxCharge + ", max refund " + maxRefund + ")");
            return v;
        }

        /// <summary>Host: charge a positive amount (Building), credit a negative one (refund).</summary>
        internal static void Apply(long v)
        {
            if (v > 0) { BuildNet.Charge(v, FinanceManager.BudgetType.Building); return; }
            if (v == 0 || !Runner.IsHost) return;
            try
            {
                var fm = FinanceManager.Instance;
                if (fm != null) fm.ModifyBalance(-v, FinanceManager.BudgetType.Building, new Il2CppSystem.Nullable<V3>(), null, null);
            }
            catch (Exception ex) { CoopPlugin.Error("tile refund " + (-v), ex); }
        }
    }
}
