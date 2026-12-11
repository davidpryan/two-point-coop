using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TH20;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // R4 (docs/GAPS-REVIEW.md): "ready for promotion" follows the host. [IL] only.
    // Staff XP was already mirrored in the entity frames ("xp", SimCore.SimProps), but each copy decided readiness itself: a client's XP
    // reached the rank maximum a moment before the host's (its own sim adds XP between frames, the mirror only corrects 1 XP or more), it
    // ran Staff.XPMaxReached -> ReadyForPromotion (Staff.cs:1022-1081) and showed a promotion letter and button the host refused ("not
    // ready"). Under the auto-promote policy the mirror's own XP write (inside the apply flag) even ran AutoPromote locally.
    //   * The host's frame carries "rdy" = the rank the staff member is ready to leave, "-" when not ready.
    //   * A client never runs Staff.ReadyForPromotion by itself (also not inside a replay: the XP mirror and a "squal" completion reach it
    //     under the apply flag). When the host's frame says ready at this rank, the client runs the game's own ReadyForPromotion (letter,
    //     IsReadyForPromotion, OnStaffReadyForPromotion). With the auto-promote policy on it does nothing: the host's "autopromote"
    //     decision (StaffManagement.cs) promotes.
    //   * Staff.XPMaxReached runs at most once per staff member and rank on a client: the XP mirror can pull a client's XP back under the
    //     maximum and its own sim then reaches it again, which double-counted OnStaffReachedMaxXP (LevelStatsDatabase) and could raise a
    //     second "training required" letter.

    public sealed partial class GameBridge
    {
        /// <summary>>0 while the client runs ReadyForPromotion because the host's frame says so.</summary>
        internal static int HostReadyScope;

        /// <summary>Client (under the apply flag): the host's readiness for this staff member.</summary>
        internal void ApplyPromotionReady(Staff st, Dictionary<string, string> props)
        {
            string v;
            if (st == null || !props.TryGetValue("rdy", out v) || v == "-" || st.IsReadyForPromotion || st.Rank >= 4) return;
            if (Inv.I(v, -1) != st.Rank) return;   // the host's rank differs (a promotion on its way): its replay sets readiness
            var policy = Game.Level == null ? null : Game.Level.HospitalPolicy;
            if (policy == null || policy.StaffPromotion) return;   // auto-promote: the host's "autopromote" decision
            HostReadyScope++;
            try { st.ReadyForPromotion(); }
            finally { HostReadyScope--; }
            Log.Write("BRIDGE sim: staff net=" + Ids.IdOf(st) + " ready for promotion (host)");
        }
    }

    [HarmonyPatch] static class Bridge_SimReadyForPromotion
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Staff), "ReadyForPromotion"); }
        static bool Prefix(Staff __instance)
        {
            try
            {
                var b = GameBridge.Instance;
                if (b == null || b.Role != CoopRole.Client || !b.InLevel || GameBridge.HostReadyScope > 0 || b.Ids.IdOf(__instance) == 0) return true;
                if (__instance.IsReadyForPromotion) return true;   // vanilla does nothing then
                SimGate.Blocked("promoready", "staff net=" + b.Ids.IdOf(__instance));
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimReadyForPromotion", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_SimXPMaxReached
    {
        static readonly ConditionalWeakTable<Staff, StrongBox<int>> Fired = new ConditionalWeakTable<Staff, StrongBox<int>>();

        static MethodBase TargetMethod() { return P.Find(typeof(Staff), "XPMaxReached"); }
        static bool Prefix(Staff __instance)
        {
            try
            {
                var b = GameBridge.Instance;
                if (b == null || b.Role != CoopRole.Client || !b.InLevel || b.Ids.IdOf(__instance) == 0) return true;
                var box = Fired.GetOrCreateValue(__instance);
                int key = __instance.Rank + 1;   // 0 = never fired
                if (box.Value == key) return false;   // already reached at this rank on this copy
                box.Value = key;
                return true;
            }
            catch (Exception ex) { Log.Error("Bridge_SimXPMaxReached", ex); return true; }
        }
    }
}
