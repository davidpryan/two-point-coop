using System;
using System.Globalization;
using System.Linq;
using TH20;
using TwoPointCoop.Mod.Bridge;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Bot steps that drive the economy and land intercepts: set-price, set-salary, delete-room, buy-plot, sell-plot. Each calls
    /// the same game method a human's UI ends in (PriceModifiers.SetModifier, Staff.SetSalary, BuildEvents.DeleteRoomInternal,
    /// HospitalPlot.Buy/Sell), so on a client the Harmony prefix (src/Mod/Bridge/Intercepts.cs) turns it into a request; Steps.Requested
    /// waits for the host's verdict. Everything is [IL]: never run in the game. See docs/AUTOTEST.md.</summary>
    public static class EconomyOps
    {
        static Level Lv { get { return Game.Level; } }

        static bool Delta(string t, out int v)
        {
            v = 0; return t.Length > 0 && (t[0] == '+' || t[0] == '-') && int.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v);
        }

        // ---------------------------------------------------------------- set-price <first|TreatmentName> <value|+delta|-delta>
        public static StepResult SetPrice(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            string who = s.Arg(0, "first"), val = s.Arg(1);
            if (val.Length == 0) return StepResult.Fail("usage: set-price <first|TreatmentName> <value|+delta>");
            IllnessDefinition ill = null;
            foreach (IllnessDefinition d in l.GameplayStatsTracker.DiscoveredIllnesses)
            {
                if (d == null || Defs.Name(d).Length == 0) continue;
                if (who.Equals("first", StringComparison.OrdinalIgnoreCase)
                    || Defs.Name(d).IndexOf(who, StringComparison.OrdinalIgnoreCase) >= 0
                    || d.GetType().Name.IndexOf(who, StringComparison.OrdinalIgnoreCase) >= 0) { ill = d; break; }
            }
            // nothing diagnosed yet (a fresh sandbox): any illness the game defines; its price modifier is set and synced the same way
            if (ill == null)
                foreach (object o in Bridge.Defs.All(typeof(IllnessDefinition)))
                {
                    var d = o as IllnessDefinition; if (d == null) continue;
                    if (who.Equals("first", StringComparison.OrdinalIgnoreCase) || Bridge.Defs.Name(d).IndexOf(who, StringComparison.OrdinalIgnoreCase) >= 0) { ill = d; break; }
                }
            if (ill == null) return StepResult.Fail("no illness matches '" + who + "'");
            PriceModifiers pm = Game.FinanceManager.PriceModifiers;
            int cur = pm.GetModifier(ill), v;
            if (!Delta(val, out v)) { if (!int.TryParse(val, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v)) return StepResult.Fail("bad price value '" + val + "'"); }
            else v += cur;
            pm.SetModifier(ill, v);   // Bridge_SetPrice
            return StepResult.Pass(ActionOps.Sent("price " + Defs.Name(ill) + " " + cur + " -> " + v));
        }

        // ---------------------------------------------------------------- set-salary <StaffType> <+delta>
        public static StepResult SetSalary(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            Staff st = ActionOps.FindStaff(l, s.Arg(0), 0);
            if (st == null) return StepResult.Fail("no staff of type '" + s.Arg(0) + "'");
            int d; if (!Delta(s.Arg(1, "+100"), out d)) return StepResult.Fail("usage: set-salary <StaffType> <+delta>");
            int salary = Math.Max(0, st.GetSalary() + d);
            st.SetSalary(salary, false);   // Bridge_SetSalary
            return StepResult.Pass(ActionOps.Sent(st.Definition._type + " salary " + salary));
        }

        // ---------------------------------------------------------------- delete-room <RoomType>: what the sell popup's Yes does
        public static StepResult DeleteRoom(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            Room r = ActionOps.FindBuiltRoom(l, s.Arg(0), 0, s.Opt("pick") == "lowest");
            if (r == null) return StepResult.Fail("no built room of type '" + s.Arg(0) + "'");
            Refl.Call(l.BuildEvents, "DeleteRoomInternal", r);   // private, runs after the confirmation popup; Bridge_DeleteRoomInternal
            return StepResult.Pass(ActionOps.Sent("delete " + r.Definition._type));
        }

        static bool PlotHasRoom(Level l, HospitalPlot p)
        {
            HospitalMap hm = l.WorldState.HospitalMaps.FirstOrDefault(m => ReferenceEquals(m.Plot, p));
            if (hm == null || hm.WorldRooms == null) return true;
            foreach (Room r in hm.WorldRooms)
                if (r != null && r.Definition != null && !r.Definition.IsHospitalOrBay && !r.Definition.IsHospitalUnbuilt) return true;
            return false;
        }

        /// <summary>The area of the plot this copy's bot bought last, or null (build-room plot=last).</summary>
        internal static GridBounds? LastBoughtArea;

        // ---------------------------------------------------------------- buy-plot [index|next]
        public static StepResult BuyPlot(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            var plots = l.WorldState.HospitalPlots;
            string a = s.Arg(0, "next"); int idx;
            if (a == "next") idx = plots.ToList().FindIndex(p => !p.Bought && !p.IsHidden() && Game.FinanceManager.CanAfford(p.Definition.Cost));
            else if (!int.TryParse(a, out idx)) return StepResult.Fail("usage: buy-plot [index|next]");
            if (idx < 0 || idx >= plots.Count) return StepResult.Skip("no purchasable plot (all bought, or '" + a + "' out of range)");
            if (plots[idx].Bought) return StepResult.Fail("plot " + idx + " is already bought");
            // the plot's own area while it is unbought (its own unbuilt map): "build-room ... plot=last" builds inside it
            try { var fp = plots[idx].HospitalMap == null ? null : plots[idx].HospitalMap.FloorPlan; LastBoughtArea = fp == null ? (GridBounds?)null : fp.WorldBounds; } catch (Exception) { LastBoughtArea = null; }
            plots[idx].Buy();   // Bridge_PlotBuy
            return StepResult.Pass(ActionOps.Sent("buy plot " + idx));
        }

        // ---------------------------------------------------------------- sell-plot <index|empty>: empty = the last bought plot that holds no room
        public static StepResult SellPlot(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            var plots = l.WorldState.HospitalPlots;
            string a = s.Arg(0); int idx;
            if (a == "empty") { idx = -1; for (int i = plots.Count - 1; i > 0; i--) if (plots[i].Bought && !PlotHasRoom(l, plots[i])) { idx = i; break; } }
            else if (!int.TryParse(a, out idx)) return StepResult.Fail("usage: sell-plot <index|empty>");
            if (idx < 0 || idx >= plots.Count) return StepResult.Skip("no sellable plot '" + a + "'");
            if (!plots[idx].Bought) return StepResult.Fail("plot " + idx + " is not bought");
            plots[idx].Sell();   // Bridge_PlotSell
            return StepResult.Pass(ActionOps.Sent("sell plot " + idx));
        }
    }
}
