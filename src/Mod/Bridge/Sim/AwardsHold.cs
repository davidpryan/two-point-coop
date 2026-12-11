using System;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;
using UnityEngine;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Year-end awards race (REVIEW R6, docs/BRIDGE.md "Year-end awards"). The host sends its award results (`awards` decision) when its
    // year changes (SimHostYearWatch); a client uses them in DidWinAward (Bridge_SimDidWinAward). Every client-side use of the results
    // starts at the yearly review popup: LevelStatsDatabase.OnYearCompleted (LevelStatsDatabase.cs:1438, after the year counter moved,
    // TimelineManager.cs:87) -> HospitalHUDManager.OnYearCompleted -> ShowYearlyReviewMenu (HospitalHUDManager.cs:325, possibly later
    // through AdvisorMenu.OnAdvisorMessageFinished). From there "close" runs ProcessEndOfYearAwardsSilently (ViewYearlyReviewMenu.cs:66)
    // and "view" opens the overview's awards tab, whose TriggerAwards runs ProcessAwards for the ceremony (OverviewMenuAwardsTab.cs:213);
    // both call DidWinAward, then GiveReward / SetAwardWon / StaffRecord.RecordAward with the result. ProcessAwards itself cannot wait
    // (the ceremony coroutine reads the list it fills right away), so the hold point is the popup: on a client whose host results for
    // this year have not arrived, ShowYearlyReviewMenu is held and shown again from the frame tick once they arrive, or after
    // AwardsWait.WaitSeconds of a running host (then this copy's own results are used, logged as before). [IL]
    public sealed partial class GameBridge
    {
        readonly AwardsWait _awardsWait = new AwardsWait();
        HospitalHUDManager _awardsHud;
        Level _awardsLevel;
        static bool _awardsShowing;

        /// <summary>ShowYearlyReviewMenu prefix: true = hold it (the frame tick shows it later).</summary>
        internal bool HoldYearlyReview(HospitalHUDManager hud)
        {
            if (_awardsShowing) return false;
            var tm = Game.TimelineManager;
            int year = tm == null ? -1 : tm.TotalGameYearsPassed;
            if (_awardsWait.Holding)
            {
                if (year == _awardsWait.Year && Sim.AwardsYear != year) return true;   // the advisor's callback again: still waiting
                _awardsWait.Clear(); _awardsHud = null; _awardsLevel = null;      // arrived (or another year): show it now, the tick has nothing left
                return false;
            }
            if (!AwardsWait.ShouldHold(SimGate.ClientBlocks, year, Sim.AwardsYear)) return false;
            _awardsWait.Hold(year); _awardsHud = hud; _awardsLevel = Game.Level;
            Log.Write("BRIDGE awards: yearly review of year " + year + " held until the host's award results arrive");
            return true;
        }

        /// <summary>Once per frame (client): show a held review when the host's results are here, or on timeout.</summary>
        internal void AwardsHoldTick()
        {
            if (!_awardsWait.Holding) return;
            try
            {
                var tm = Game.TimelineManager;
                Level lvl = Game.Level;
                int year = tm == null || lvl == null || !ReferenceEquals(lvl, _awardsLevel) ? -1 : tm.TotalGameYearsPassed;
                AwardsWait.Outcome o;
                if (year >= 0 && !SimGate.ClientBlocks && Role != CoopRole.Client) { _awardsWait.Clear(); o = AwardsWait.Outcome.ShowLocal; }   // the session ended meanwhile
                else o = _awardsWait.Tick(Time.unscaledDeltaTime, year, Sim.AwardsYear, HostFrozen || LifecycleHold);
                if (o == AwardsWait.Outcome.Wait) return;
                HospitalHUDManager hud = _awardsHud;
                _awardsHud = null; _awardsLevel = null;
                if (o == AwardsWait.Outcome.Drop || hud == null) { Log.Write("BRIDGE awards: held yearly review dropped (the level or the year changed)"); return; }
                Log.Write(o == AwardsWait.Outcome.ShowHost ? "BRIDGE awards: the host's results arrived; showing the yearly review"
                                                          : "BRIDGE awards: no host results for year " + year + " in time; the yearly review uses this copy's own results");
                _awardsShowing = true;
                try { Refl.Call(hud, "ShowYearlyReviewMenu"); }
                finally { _awardsShowing = false; }
            }
            catch (Exception ex) { _awardsWait.Clear(); _awardsHud = null; _awardsLevel = null; Log.Error("AwardsHoldTick", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_SimYearlyReviewHold
    {
        static MethodBase TargetMethod() { return P.Find(typeof(HospitalHUDManager), "ShowYearlyReviewMenu"); }
        static bool Prefix(HospitalHUDManager __instance)
        {
            try { var b = GameBridge.Instance; return b == null || !b.HoldYearlyReview(__instance); }
            catch (Exception ex) { Log.Error("Bridge_SimYearlyReviewHold", ex); return true; }
        }
    }

    /// <summary>The frame tick of the hold (a second MainScript.Update postfix, next to Bridge_Pump).</summary>
    [HarmonyPatch] static class Bridge_SimAwardsHoldTick
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MainScript), "Update"); }
        static void Postfix() { try { var b = GameBridge.Instance; if (b != null) b.AwardsHoldTick(); } catch (Exception) { } }
    }
}
