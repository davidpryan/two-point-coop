using System;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Sweep 5 (docs/GAPS-REVIEW.md): the level script's random named timers. [IL] only: built from the decompile, never run in the game.
    //
    // TH20.BTA.WaitNamed with IsRandom (WaitNamed.cs:40-43) makes TimerManager.CreateTimerRandom (TimerManager.cs:36) -> the Timer ctor
    // (Timer.cs:33-43) rolls its length with RandomUtils.GlobalRandomInstance, and Timer.Reset (:45-55) rolls again on every loop when
    // RerandomiseOnReset is set. A looping random timer is how a level script repeats something every "between A and B" days; each copy
    // rolled its own lengths, so the script step behind it ran at different times on the host and a client and drifted further on every
    // loop (a fixed-length random timer by |host length - client length| per loop). Timers (with their current length) are in the save, so
    // a join or resync started from the host's state and then drifted again.
    //
    // While a session runs (host and clients alike), a random timer's length is SharedRoll.Next(name, previous length, min, max): uniform in
    // [min, max) like the game's roll, but the same on every copy. The first roll uses previous length 0; a loaded timer keeps its saved
    // length (the serialiser does not run the ctor), so a copy that joined mid-chain continues the host's chain. Solo play is untouched.
    // What the step after the wait does is the level script's: spawns and objective ends already follow the host (SimGate decisions).

    static class SimTimers
    {
        internal static readonly FieldInfo LengthField = AccessTools.Field(typeof(Timer), "_timerLength");
        internal static readonly FieldInfo MinField = AccessTools.Field(typeof(Timer), "_minTimerLength");
        internal static readonly FieldInfo MaxField = AccessTools.Field(typeof(Timer), "_maxTimerLength");
        internal static readonly FieldInfo RandomField = AccessTools.Field(typeof(Timer), "_isRandomTimer");
        internal static readonly FieldInfo RerollField = AccessTools.Field(typeof(Timer), "_rerandomiseEveryReset");

        internal static bool InSession { get { var b = GameBridge.Instance; return b != null && b.Role != CoopRole.Solo; } }

        /// <summary>Replace the game's roll with the shared one. Returns the new length.</summary>
        internal static float Roll(Timer t, float prev)
        {
            float min = (float)MinField.GetValue(t), max = (float)MaxField.GetValue(t);
            float len = SharedRoll.Next(t.Name, prev, min, max);
            LengthField.SetValue(t, len);
            return len;
        }
    }

    /// <summary>Timer(name, useScaledTime, min, max, isLooping, rerandomise): the first length is the shared roll.</summary>
    [HarmonyPatch] static class Bridge_SimTimerRandomCtor
    {
        static MethodBase TargetMethod()
        {
            return AccessTools.Constructor(typeof(Timer), new[] { typeof(string), typeof(bool), typeof(float), typeof(float), typeof(bool), typeof(bool) });
        }

        static void Postfix(Timer __instance)
        {
            try
            {
                if (!SimTimers.InSession) return;
                float len = SimTimers.Roll(__instance, 0f);
                Log.Write("BRIDGE sim: random timer " + __instance.Name + " length " + Inv.S(len) + " (shared roll)");
            }
            catch (Exception ex) { Log.Error("Bridge_SimTimerRandomCtor", ex); }
        }
    }

    /// <summary>Timer.Reset of a looping timer with RerandomiseOnReset: the next length follows from the previous one.</summary>
    [HarmonyPatch] static class Bridge_SimTimerReset
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Timer), "Reset"); }

        static void Prefix(Timer __instance, out float __state)
        {
            __state = -1f;
            try { if (SimTimers.InSession) __state = (float)SimTimers.LengthField.GetValue(__instance); }
            catch (Exception ex) { Log.Error("Bridge_SimTimerReset pre", ex); }
        }

        static void Postfix(Timer __instance, float __state)
        {
            try
            {
                if (__state < 0f || __instance.ExpireOnFinish) return;
                if (!(bool)SimTimers.RandomField.GetValue(__instance) || !(bool)SimTimers.RerollField.GetValue(__instance)) return;
                __instance.TimeRemaining = SimTimers.Roll(__instance, __state);   // Reset set TimeRemaining to the game's roll
            }
            catch (Exception ex) { Log.Error("Bridge_SimTimerReset post", ex); }
        }
    }
}
