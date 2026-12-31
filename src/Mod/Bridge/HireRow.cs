using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    // R7: a client's hire click (Bridge_HireStart) only sends the request; the applicant stays in this copy's pool until the host's hire
    // (or its applicant.remove) arrives, so the row stayed in the hire menu and a second click sent a second request the host refused.
    // Now the row is hidden from the moment the request leaves (RibbonMenuHireState.SetHireList postfix), a second click on the same
    // applicant sends nothing, and a refusal (or no answer in 15 s, HireExpiryTick) brings the row back. [IL] only.

    public sealed partial class GameBridge
    {
        /// <summary>Client: applicant keys with a hire request on its way (value 1 while pending). Game-free core: PendingTargets.</summary>
        internal static readonly PendingTargets HirePending = new PendingTargets(15.0);

        internal static bool HireIsPending(string key) { return key != null && HirePending.Base(key, 0, Time.realtimeSinceStartup) == 1; }

        internal static void HireSent(string key)
        {
            if (key == null) return;
            HirePending.Note(key, 1, Time.realtimeSinceStartup);
            HireMenu.Refresh();
        }

        static float _nextHireExpiry;

        /// <summary>Client, every frame (checked once a second): a hire mark that went stale (no answer in 15 s) brings its row back in the
        /// open hire menu; nothing else would list the rows again until the menu refreshed itself.</summary>
        internal static void HireExpiryTick()
        {
            if (HirePending.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            if (now < _nextHireExpiry) return;
            _nextHireExpiry = now + 1f;
            int n = HirePending.Expire(now);
            if (n == 0) return;
            Log.Write("BRIDGE hire: " + n + " hire request(s) got no answer in time; the applicant row(s) are listed again");
            HireMenu.Refresh();
        }

        /// <summary>Client: the host refused this player's hire: the applicant's row comes back.</summary>
        void HireRefused(PlayerAction a)
        {
            if (a == null || a.Kind != ActionKind.HireStaff || Role != Core.Coop.Role.Client) return;
            string key = a.Get("applicant");
            if (!HireIsPending(key)) return;
            HirePending.Forget(key);
            HireMenu.Refresh();
        }
    }

    static class HireMenu
    {
        static WeakReference _menu;

        /// <summary>The open hire menu lists its rows again (SetHireList), so pending applicants are hidden or shown.</summary>
        public static void Refresh()
        {
            try
            {
                var m = _menu == null ? null : _menu.Target as RibbonMenuHireState;
                if (m == null || !m.Enabled) return;
                var types = Refl.Get(m, "_currentStaffTypes") as List<StaffDefinition.Type>;
                if (types != null) Refl.Call(m, "SetHireList", types);
            }
            catch (Exception ex) { Log.Error("HireMenu.Refresh", ex); }
        }

        public static void Listed(RibbonMenuHireState m)
        {
            _menu = new WeakReference(m);
            if (!GameBridge.IsClient || GameBridge.HirePending.Count == 0) return;
            var rows = Refl.Get(m, "_rows") as List<RibbonHireRow>;
            if (rows == null) return;
            var selected = Refl.Get(m, "_currentSelectedRow") as RibbonHireRow;
            foreach (RibbonHireRow row in rows)
            {
                if (row == null || row.JobApplicant == null || !GameBridge.HireIsPending(GameBridge.Instance.ApplicantKey(row.JobApplicant))) continue;
                row.gameObject.SetActive(false);
                if (ReferenceEquals(row, selected)) Refl.Method(typeof(RibbonMenuHireState), "SetSelectedRow", typeof(RibbonHireRow)).Invoke(m, new object[] { null });
            }
        }
    }

    /// <summary>The hire marks' expiry check (a MainScript.Update postfix, next to Bridge_Pump).</summary>
    [HarmonyPatch] static class Bridge_HireExpiryTick
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MainScript), "Update"); }
        static void Postfix() { int fb = FrameBudget.Enter(FrameBudget.S.Sim); try { GameBridge.HireExpiryTick(); } catch (Exception ex) { Log.Error("Bridge_HireExpiryTick", ex); } finally { FrameBudget.Exit(fb); } }
    }

    [HarmonyPatch] static class Bridge_HireListRows
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RibbonMenuHireState), "SetHireList", new[] { typeof(List<StaffDefinition.Type>) }); }
        static void Postfix(RibbonMenuHireState __instance) { try { HireMenu.Listed(__instance); } catch (Exception ex) { Log.Error("Bridge_HireListRows", ex); } }
    }
}
