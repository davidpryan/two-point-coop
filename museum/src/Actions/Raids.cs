extern alias unitycore;
using System;
using System.Collections.Generic;
using HarmonyLib;
using TPS.Game;

namespace TpmCoop
{
    /// <summary>Crime raids are host-only generation.
    ///
    /// <c>CrimeManager.StartActiveRaid(CrimeRaidDefinition, Nullable&lt;CrimeRaid.SaveData&gt;)</c> is where every raid starts
    /// [riprefs: OnUpdate's raid timer, StartRandomRaid (ArrayUtils.RandomItem), StartRaid, CustomLoad, TwitchEvent_CrimeEpidemic,
    /// RewardCrime_StartRaid]: it makes the CrimeRaid and raises CrimeEvent/RaidStarted. Each copy ran its own timer and random
    /// pick, so a client could be in a different raid, or in one when the host was not. <c>EndCurrentRaid</c> ends it.
    /// Now both are HostOnly: a client's own calls are skipped, the host's are replayed under its seed (crime.raid: raid
    /// definition ID, looked up in CrimeManager.Config.Levels[*].Raids; crime.raidend). The load path (poolSave set) runs as is
    /// on every copy and is not emitted. Criminals themselves are guests, which come from the host already. Not live-tested.</summary>
    public static class Raids
    {
        public static void Register()
        {
            HostOnly.On("crime.raid", (sub, r) =>
            {
                int id = r.I();
                var m = CrimeManager.Instance;
                var def = m == null ? null : Find(m, id);
                if (def == null) { CoopPlugin.Say("[coop] crime raid " + id + " not found here, skipped"); return; }
                m.StartActiveRaid(def, new Il2CppSystem.Nullable<CrimeRaid.SaveData>());
            });
            HostOnly.On("crime.raidend", (sub, r) => { var m = CrimeManager.Instance; if (m != null) m.EndCurrentRaid(); });
        }

        /// <summary>Batch 29b: also each level's <c>Default</c> raid (CrimeLevelDefinition.Default), which the OnUpdate timer's
        /// StartDefaultRaid fallback starts and the host announces; before, only <c>Raids</c> lists were searched.</summary>
        internal static CrimeRaidDefinition Find(CrimeManager m, int id)
        {
            try
            {
                var cfg = m.Config;
                if (cfg == null || cfg.Levels == null) return null;
                foreach (var lv in cfg.Levels)
                {
                    if (lv == null) continue;
                    if (lv.Raids != null) foreach (var rd in lv.Raids) if (rd != null && rd.ID == id) return rd;
                    var d = lv.Default;
                    if (d != null && d.ID == id) return d;
                }
            }
            catch (Exception ex) { CoopPlugin.Error("crime raid lookup", ex); }
            return null;
        }
    }

    /// <summary>Raid starts without hooking StartActiveRaid: its Nullable&lt;CrimeRaid.SaveData&gt; parameter breaks the native
    /// trampoline (live PC test: access violation). Its callers are hooked instead:
    ///  * CrimeManager.OnUpdate (the raid timer calls StartActiveRaid directly): on a client the timer is held off for the call
    ///    (_nextActiveRaidTime = MaxValue, restored after), so only the host's timer starts raids; on the host (only when the timer is due, to keep the per-frame cost down) the call is counted in the
    ///    HostOnly depth and a raid that began during it is announced as crime.raid with the random state as it was when
    ///    StartActiveRaid began (the seed from before the call, advanced past the caller's own Random.Range: RaidScope.AfterDraw).
    ///  * StartRandomRaid, StartRaid, RewardCrime_StartRaid.Apply, TwitchEvent_CrimeEpidemic.OnApply: HostOnly (a client's own
    ///    call is skipped; the host announces the raid it started).
    /// The load paths (CustomLoad, StartDefaultRaid) are not hooked and run as is on every copy.</summary>
    static class RaidScope
    {
        public sealed class St { public HostOnly.St H; public bool Host; public IntPtr Before; public byte[] Seed; public double HeldTimer; public bool Held; public int DrawMin, DrawMax; public bool Draw; }

        /// <summary>How many UnityEngine.Random draws the caller makes before it reaches StartActiveRaid [asm, GameAssembly of 2026-12]:
        /// OnUpdate's timer: idx = Raids.FindIndex(_OnUpdate_b__78_0), then Random.Range(0, idx &gt;= 0 ? n - 1 : n), then a prerequisite walk
        /// (no draws) and StartActiveRaid (or StartDefaultRaid). StartRandomRaid and TwitchEvent_CrimeEpidemic.OnApply: CanStartRaid, then
        /// ArrayUtils.RandomItem(Config.Levels[_level].Raids) = one Random.Range(0, n) (skipped when n == 0), then StartActiveRaid.
        /// StartRaid and RewardCrime_StartRaid.Apply call StartActiveRaid directly (no draws). All draws are the RandomRangeInt icall
        /// (the pointer at RVA 0x6763df8 is what UnityEngine.Random::RandomRangeInt jumps through).
        /// The client replays StartActiveRaid alone, so the host's seed must be the state after that draw: see <see cref="AfterDraw"/>.</summary>
        internal enum Caller { None, Timer, RandomItem }

        static Il2CppSystem.Collections.Generic.List<CrimeRaidDefinition> LevelRaids(CrimeManager m)
        {
            var cfg = m.Config;
            if (cfg == null || cfg.Levels == null) return null;
            int lv = m._level;
            if (lv < 0 || lv >= cfg.Levels.Count) return null;
            var l = cfg.Levels[lv];
            return l != null ? l.Raids : null;
        }

        /// <summary>Host, before the caller runs: the Random.Range arguments the caller is about to use.</summary>
        internal static void PlanDraw(St st, CrimeManager m, Caller c)
        {
            st.Draw = false;
            if (c == Caller.None || m == null) return;
            try
            {
                var raids = LevelRaids(m);
                int n = raids != null ? raids.Count : 0;
                if (n <= 0) return;   // no raid can start (RandomItem skips its draw; OnUpdate skips the timer branch)
                int max = n;
                if (c == Caller.Timer)
                {
                    int idx = -1;
                    for (int i = 0; i < n; i++) if (m._OnUpdate_b__78_0(raids[i])) { idx = i; break; }
                    if (idx >= 0) max = n - 1;
                }
                st.DrawMin = 0; st.DrawMax = max; st.Draw = true;
            }
            catch (Exception ex) { CoopPlugin.Error("raid draw plan", ex); }
        }

        /// <summary>A SeedWithCounter record advanced by one Random.Range(min, max) call: the same icall the game made, so a draw that
        /// Unity skips (min == max) is skipped here too. The host's live state is put back afterwards.</summary>
        internal static byte[] AfterDraw(byte[] seed, int min, int max)
        {
            var r = new Sys.R(seed);
            byte[] state = HostOnly.ReadSeed(r);
            long nid = r.L();
            byte[] live = HostOnly.Seed();
            try
            {
                HostOnly.SetSeed(state);
                unitycore::UnityEngine.Random.Range(min, max);
                var w = new Sys.W();
                HostOnly.WriteSeed(w, HostOnly.Seed());
                return w.L(nid).ToArray();
            }
            finally { HostOnly.SetSeed(live); }
        }

        static IntPtr _lastAnnounced;

        /// <summary>Level load: the new level's raid object can be allocated where the old one was, which would skip its announce.</summary>
        internal static void Reset() { _lastAnnounced = IntPtr.Zero; }

        internal static IntPtr Current()
        {
            try { var m = CrimeManager.Instance; var r = m != null ? m.CurrentRaid : null; return r != null ? r.Pointer : IntPtr.Zero; }
            catch (Exception) { return IntPtr.Zero; }
        }

        /// <summary>Host: announce the current raid if it is new since <paramref name="before"/>.</summary>
        internal static void Announce(IntPtr before, byte[] seed)
        {
            try
            {
                var m = CrimeManager.Instance;
                var r = m != null ? m.CurrentRaid : null;
                if (r == null || r.Pointer == before || r.Pointer == _lastAnnounced || seed == null) return;
                _lastAnnounced = r.Pointer;
                var def = r.Definition;
                if (def == null) return;
                // a client looks the definition up with Raids.Find: one it cannot find would only log "not found" there
                if (Raids.Find(m, def.ID) == null) { CoopPlugin.Say("[coop] crime raid " + def.ID + " is in no level's Raids or Default; not announced"); return; }
                var w = new Sys.W();
                var all = new List<byte>(seed);
                all.AddRange(w.I(def.ID).ToArray());
                DecisionHub.Emit("crime.raid", "", all.ToArray());
            }
            catch (Exception ex) { CoopPlugin.Error("crime raid announce", ex); }
        }

        /// <summary>Batch 30d: whether OnUpdate's due timer reaches a raid start (crime on, the level has raids) [asm].</summary>
        internal static bool TimerCanStart(CrimeManager m)
        {
            try
            {
                if (!m.Enabled) return false;
                var raids = LevelRaids(m);
                return raids != null && raids.Count > 0;
            }
            catch (Exception) { return true; }
        }

        static int _noRaid;

                internal static bool Pre(out St st, Caller c = Caller.None)
        {
            st = new St();
            bool run = HostOnly.Pre(out st.H);
            if (run && st.H.Emit) { st.Host = true; st.Before = Current(); st.Seed = st.H.Seed; PlanDraw(st, CrimeManager.Instance, c); }
            return run;
        }
        internal static void Post(St st)
        {
            if (st == null || !st.Host) return;
            byte[] seed = st.Seed;
            if (seed != null && st.Draw)
            {
                try { seed = AfterDraw(seed, st.DrawMin, st.DrawMax); }
                catch (Exception ex) { CoopPlugin.Error("raid seed advance", ex); }
            }
            Announce(st.Before, seed);
            // batch 30d: a due timer that started no raid (StartDefaultRaid with nothing to start [guess]) kept its nested generators
            // in the depth: say so for the PC run
            if (st.Draw && Current() == st.Before && _noRaid++ < 5) CoopPlugin.Say("[coop] raid starter (timer or random) ran but no raid started");
        }
        internal static void End(St st) { if (st != null) HostOnly.End(st.H); }
    }

    [HarmonyPatch(typeof(CrimeManager), nameof(CrimeManager.OnUpdate))]
    static class Raid_Timer
    {
        static readonly RaidScope.St _held = new RaidScope.St { Held = true };

        static void Prefix(CrimeManager __instance, out RaidScope.St __state)
        {
            __state = null;
            try
            {
                if (DecisionHub.BlockLocal)
                {
                    // batch 28b: one reused state for the client's per-frame hold (OnUpdate does not nest; only Held and HeldTimer
                    // are read on this path) instead of a new object every frame
                    __state = _held;
                    _held.HeldTimer = __instance._nextActiveRaidTime;
                    __instance._nextActiveRaidTime = double.MaxValue;
                    return;
                }
                // Only when the timer is due (OnUpdate's own test: !IsInActiveRaid && GameTime.time > _nextActiveRaidTime), so the
                // host does not snapshot the random state every frame.
                // The call is counted in the HostOnly depth (RaidScope.Pre), like the other raid starters, so a generator nested in the
                // raid start is not emitted on its own as well (the client's crime.raid replay runs it).
                // Batch 30d: OnUpdate returns at once when !Enabled and skips the timer branch when the level's Raids list is empty
                // [asm: Enabled at +0x20, ArrayUtils.IsNotEmpty(Config.Levels[_level].Raids) before the draw], and neither resets the
                // timer, so it stayed due every frame: the host took a seed every frame and kept the whole OnUpdate (StartRevealCriminal
                // included) in the HostOnly depth, where a nested generator was neither sent nor replayed. Now only a timer that
                // reaches StartActiveRaid or StartDefaultRaid is counted.
                if (DecisionHub.HostLive && !__instance.IsInActiveRaid && GameTime.time > __instance._nextActiveRaidTime && RaidScope.TimerCanStart(__instance))
                    RaidScope.Pre(out __state, RaidScope.Caller.Timer);
            }
            catch (Exception ex) { CoopPlugin.Error("raid timer", ex); }
        }
        static void Finalizer(CrimeManager __instance, RaidScope.St __state)
        {
            if (__state == null) return;
            try
            {
                if (__state.Held) __instance._nextActiveRaidTime = __state.HeldTimer;
                else RaidScope.Post(__state);
            }
            catch (Exception ex) { CoopPlugin.Error("raid timer end", ex); }
            finally { if (!__state.Held) RaidScope.End(__state); }
        }
    }

    [HarmonyPatch(typeof(CrimeManager), nameof(CrimeManager.StartRandomRaid))]
    static class Raid_StartRandom
    {
        static bool Prefix(out RaidScope.St __state) { return RaidScope.Pre(out __state, RaidScope.Caller.RandomItem); }
        static void Postfix(RaidScope.St __state) { RaidScope.Post(__state); }
        static void Finalizer(RaidScope.St __state) { RaidScope.End(__state); }
    }

    [HarmonyPatch(typeof(CrimeManager), nameof(CrimeManager.StartRaid))]
    static class Raid_StartNamed
    {
        static bool Prefix(out RaidScope.St __state) { return RaidScope.Pre(out __state); }
        static void Postfix(RaidScope.St __state) { RaidScope.Post(__state); }
        static void Finalizer(RaidScope.St __state) { RaidScope.End(__state); }
    }

    [HarmonyPatch(typeof(RewardCrime_StartRaid), nameof(RewardCrime_StartRaid.Apply))]
    static class Raid_Reward
    {
        static bool Prefix(out RaidScope.St __state) { return RaidScope.Pre(out __state); }
        static void Postfix(RaidScope.St __state) { RaidScope.Post(__state); }
        static void Finalizer(RaidScope.St __state) { RaidScope.End(__state); }
    }

    [HarmonyPatch(typeof(TwitchEvent_CrimeEpidemic), nameof(TwitchEvent_CrimeEpidemic.OnApply))]
    static class Raid_Twitch
    {
        static bool Prefix(out RaidScope.St __state) { return RaidScope.Pre(out __state, RaidScope.Caller.RandomItem); }
        static void Postfix(RaidScope.St __state) { RaidScope.Post(__state); }
        static void Finalizer(RaidScope.St __state) { RaidScope.End(__state); }
    }

    [HarmonyPatch(typeof(CrimeManager), nameof(CrimeManager.EndCurrentRaid))]
    static class Raid_End
    {
        static bool Prefix(out HostOnly.St __state) { return HostOnly.Pre(out __state); }
        static void Postfix(HostOnly.St __state) { HostOnly.Post(__state, "crime.raidend", ""); }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }
}
