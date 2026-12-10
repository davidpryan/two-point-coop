using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HarmonyLib;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Construction over time (rooms and renovation areas built by builders).
    ///
    /// Decision: progress is the host's. Builders are staff AI (ECS, not synced), so each copy's builders would finish at
    /// different times and a client's room could open (or a renovation merge) while the host's is still a building site. So:
    ///  * Clients never advance construction themselves: FloorAreaInstance.SetConstructionProgress,
    ///    SetConstructionProgressAndExit and the ConstructionProgress setter are skipped on a client outside our own apply, and
    ///    so is ApplyCompletedRenovationArea (Renovations.cs) [IL names; guess: these are the managed paths builders' work
    ///    reaches].
    ///  * The host sends op=cons list="areaId:progress[:x];..." every 2 s while anything is under construction (and once more
    ///    when an area finishes, flagged x); clients set the same progress (SetConstructionProgress(p, true)) and finish an area
    ///    with SetConstructionProgressAndExit(1) when the host's has.
    /// Only areas that changed by 1% or more since the last send are listed.</summary>
    public static class Construction
    {
        public static void Register()
        {
            ActionRegistry.OnOp("cons", Apply);
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const int PeriodMs = 2000;

        /// <summary>True on a client in a live session outside our own apply: local construction must not move.</summary>
        public static bool ClientBlocks()
        {
            try
            {
                if (MuseumBridge.Applying || !Runner.IsClient || Runner.Session == null) return false;
                var b = MuseumBridge.Instance;
                return b != null && b.InLevel;
            }
            catch (Exception) { return false; }
        }

        // ---- host pump

        static int _next;
        static readonly Dictionary<long, float> _sent = new Dictionary<long, float>();

        internal static void Pump()
        {
            if (!BuildNet.HostCapture) { if (_sent.Count > 0 && !Runner.IsHost) _sent.Clear(); return; }
            int now = Environment.TickCount;
            if (unchecked(now - _next) < 0) return;
            _next = now + PeriodMs;
            try
            {
                var sb = new StringBuilder();
                var seen = new HashSet<long>();
                foreach (var fa in BuildNet.All<FloorAreaInstance>())
                {
                    bool under;
                    try { under = fa.IsUnderConstruction; } catch (Exception) { continue; }
                    if (!under) continue;
                    seen.Add(fa.ID);
                    float p = fa.ConstructionProgress;
                    float last;
                    if (_sent.TryGetValue(fa.ID, out last) && Math.Abs(last - p) < 0.01f) continue;
                    _sent[fa.ID] = p;
                    if (sb.Length > 0) sb.Append(';');
                    sb.Append(fa.ID.ToString(Inv)).Append(':').Append(p.ToString("R", Inv));
                }
                var finished = new List<long>();
                foreach (var id in _sent.Keys) if (!seen.Contains(id)) finished.Add(id);
                foreach (var id in finished)
                {
                    _sent.Remove(id);
                    if (BuildNet.Area(id) == null) continue;   // gone (merged renovation area, sold): its own action says so
                    if (sb.Length > 0) sb.Append(';');
                    sb.Append(id.ToString(Inv)).Append(":1:x");
                }
                if (sb.Length == 0) return;
                var a = BuildNet.Op("cons");
                a.Args["list"] = sb.ToString();
                BuildNet.Report(a);
            }
            catch (Exception ex) { CoopPlugin.Error("construction pump", ex); }
        }

        internal static void Reset() { _sent.Clear(); }

        // ---- client apply

        static bool Apply(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            if (!replay) { refuse = "construction progress comes from the host"; return false; }
            foreach (var e in (a.Get("list") ?? "").Split(';'))
            {
                var p = e.Split(':');
                if (p.Length < 2) continue;
                var fa = BuildNet.Area(BuildNet.L(p[0]));
                if (fa == null) continue;
                float prog = BuildNet.Fl(p[1]);
                try
                {
                    if (p.Length > 2 && p[2] == "x") { if (fa.IsUnderConstruction) fa.SetConstructionProgressAndExit(1f); }
                    else
                    {
                        if (!fa.IsUnderConstruction) fa.SetUnderConstruction(true);
                        fa.SetConstructionProgress(prog, true);
                    }
                }
                catch (Exception ex) { CoopPlugin.Error("construction apply " + p[0], ex); }
            }
            return true;
        }
    }

    // ---- intercepts

    [HarmonyPatch(typeof(FloorAreaInstance), nameof(FloorAreaInstance.SetConstructionProgress))]
    static class Cons_SetProgress { static bool Prefix() { return !Construction.ClientBlocks(); } }

    [HarmonyPatch(typeof(FloorAreaInstance), nameof(FloorAreaInstance.SetConstructionProgressAndExit))]
    static class Cons_SetProgressExit { static bool Prefix() { return !Construction.ClientBlocks(); } }

    [HarmonyPatch(typeof(FloorAreaInstance), nameof(FloorAreaInstance.ConstructionProgress), MethodType.Setter)]
    static class Cons_ProgressSetter { static bool Prefix() { return !Construction.ClientBlocks(); } }

    [HarmonyPatch(typeof(GameApp), nameof(GameApp.Update))]
    static class Cons_Pump { static void Postfix() { Construction.Pump(); } }

    [HarmonyPatch(typeof(BuildLogic), nameof(BuildLogic.OnLevelLoad))]
    static class Cons_LevelLoad { static void Postfix() { Construction.Reset(); } }
}
