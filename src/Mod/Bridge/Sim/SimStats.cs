using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;
using TwoPointCoop.Core;

namespace TwoPointCoop.Mod.Bridge
{
    // Month-end statistics and finance reports (docs/BRIDGE.md, "Sim outcomes"). The finance, hospital and staff report screens read
    // LevelStatsDatabase: the completed MonthStats/YearStats lists, the pending month and year, and the level's cumulative totals. Each copy
    // fills them from its own sim's events (money, cures, deaths...), so a client's reports showed its own numbers. The host now sends:
    //   * "mstats" m: a completed month (its StartGameDate and every public number/array field, FieldBlob), right after its month end;
    //   * "mstats" y: a completed year, the same way;
    //   * "mstats" cur / year / cum: the pending month, the pending year and the cumulative totals, every 15 s when they changed.
    // A client writes them onto its own objects of the same period (by StartGameDate); a period it has not reached yet waits
    // (PendingStats) until its own month or year end. Dates, the year's month list and object references are not copied. [IL] only.

    public sealed partial class GameBridge
    {
        static LevelStatsDatabase Stats() { return Game.Level == null ? null : Game.Level.LevelStatsDatabase; }

        static string DateKey(string kind, object stats)
        {
            if (stats == null || kind == "c") return null;   // cumulative stats have no StartGameDate (MissingFieldException on 1.30.0)
            var d = Refl.Get(stats, "StartGameDate") as GameDate;
            return ReferenceEquals(d, null) ? null : PendingStats.Key(kind, d.Year, d.Month, d.Day);
        }

        void EmitStats(string subject, string kind, object stats)
        {
            string key = DateKey(kind, stats);
            if (key == null && kind != "c") return;
            SimGate.HostEmit(SimMoreDomains.MonthStats, subject, new W().S(key ?? "c").S(FieldBlob.Encode(stats)).ToArray());
        }

        /// <summary>Host, every 15 s: the pending month and year and the cumulative totals, when they changed.</summary>
        void SimStatsTick()
        {
            var db = Stats(); if (db == null) return;
            object cur = Refl.Get(db, "_currentMonthStats"), year = Refl.Get(db, "_currentYearStats"), cum = Refl.Get(db, "_cumulativeLevelStats");
            if (cur != null && Sim.Sent.Changed("stats:cur", DateKey("m", cur) + FieldBlob.Encode(cur))) EmitStats("cur", "m", cur);
            if (year != null && Sim.Sent.Changed("stats:year", DateKey("y", year) + FieldBlob.Encode(year))) EmitStats("year", "y", year);
            if (cum != null && Sim.Sent.Changed("stats:cum", FieldBlob.Encode(cum))) EmitStats("cum", "c", cum);
        }

        /// <summary>Host: a month (and maybe a year) just ended in LevelStatsDatabase.OnTimelineUpdated.</summary>
        internal void EmitPeriodEnd(int monthsBefore, int yearsBefore)
        {
            var db = Stats(); if (db == null) return;
            var months = Refl.Get(db, "_monthlyStats") as System.Collections.IList;
            var years = Refl.Get(db, "_yearStats") as System.Collections.IList;
            if (months != null && months.Count > monthsBefore) EmitStats("m", "m", months[months.Count - 1]);
            if (years != null && years.Count > yearsBefore) EmitStats("y", "y", years[years.Count - 1]);
        }

        // mstats: key ("m|y|m|d", "y|y|m|d" or "c"), FieldBlob
        void ApplyStatsDecision(string subject, byte[] payload)
        {
            var r = new R(payload);
            string key = r.S(), blob = r.S();
            // a completed month or year never lands on this copy's still-open period: the game's own month/year end then adds its staff
            // counts, salaries and month sums on top of the host's final numbers (S27-M1). It waits for this copy's period end instead.
            bool done = subject == "m" || subject == "y";
            if (TryApplyStats(key, blob, !done)) { Sim.Counters.Applied(SimMoreDomains.MonthStats); return; }
            if (subject == "m" || subject == "y") { Sim.PendingStats.Put(key, blob); Log.Write("BRIDGE sim: the host's statistics for " + key + " wait for this copy's period end"); }
            else Sim.Counters.Skipped(SimMoreDomains.MonthStats);   // a pending period this copy is not in (yet): the next one comes in 15 s
        }

        /// <summary>Client: write the host's numbers onto this copy's statistics of the same period. False when this copy has none yet, or
        /// (allowCurrent false: a completed month/year) when that period is still open here.</summary>
        bool TryApplyStats(string key, string blob, bool allowCurrent)
        {
            var db = Stats(); if (db == null) return false;
            if (key == "c") { object cum = Refl.Get(db, "_cumulativeLevelStats"); if (cum == null) return false; FieldBlob.Apply(cum, blob); return true; }
            bool month = key.StartsWith("m|");
            object target = null;
            object cur = Refl.Get(db, month ? "_currentMonthStats" : "_currentYearStats");
            if (DateKey(month ? "m" : "y", cur) == key) { if (!allowCurrent) return false; target = cur; }
            else
            {
                var list = Refl.Get(db, month ? "_monthlyStats" : "_yearStats") as System.Collections.IList;
                if (list != null) for (int i = list.Count - 1; i >= 0 && target == null; i--) if (DateKey(month ? "m" : "y", list[i]) == key) target = list[i];
            }
            if (target == null) return false;
            FieldBlob.Apply(target, blob);
            return true;
        }

        /// <summary>Client: this copy's month or year ended: the host's numbers that waited for it.</summary>
        internal void ClientPeriodEnd()
        {
            if (Sim.PendingStats.Count == 0) return;
            int n = Sim.PendingStats.Drain((k, b) => TryApplyStats(k, b, false));   // completed periods only (S27-M1)
            if (n > 0) Log.Write("BRIDGE sim: " + n + " of the host's month/year statistics applied at this copy's period end");
        }
    }

    /// <summary>LevelStatsDatabase.OnTimelineUpdated (the day/month/year roll). Host: report a completed month/year. Client: apply the host's
    /// numbers that were waiting for this period end.</summary>
    [HarmonyPatch] static class Bridge_SimStatsPeriod
    {
        struct St { public int Months, Years; }
        static MethodBase TargetMethod() { return P.Find(typeof(LevelStatsDatabase), "OnTimelineUpdated"); }
        static void Prefix(LevelStatsDatabase __instance, out St __state)
        {
            __state = new St { Months = -1, Years = -1 };
            try
            {
                if (!SimGate.HostReports) return;
                var m = Refl.Get(__instance, "_monthlyStats") as System.Collections.IList;
                var y = Refl.Get(__instance, "_yearStats") as System.Collections.IList;
                __state.Months = m == null ? -1 : m.Count; __state.Years = y == null ? -1 : y.Count;
            }
            catch (Exception ex) { Log.Error("Bridge_SimStatsPeriod", ex); }
        }
        static void Postfix(LevelStatsDatabase __instance, St __state)
        {
            try
            {
                var b = GameBridge.Instance; if (b == null || !ReferenceEquals(__instance, b.LevelStatsOf())) return;
                if (SimGate.HostReports && __state.Months >= 0) b.EmitPeriodEnd(__state.Months, __state.Years);
                else if (b.Role == CoopRole.Client && b.InLevel) b.ClientPeriodEnd();
            }
            catch (Exception ex) { Log.Error("Bridge_SimStatsPeriod post", ex); }
        }
    }

    public sealed partial class GameBridge
    {
        internal LevelStatsDatabase LevelStatsOf() { return Stats(); }
    }
}
