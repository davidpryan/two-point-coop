using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;

namespace TpcCoop.Game
{
    /// <summary>Recon aid, off unless coop.cfg has probe=1: log-only postfixes on the player-action-looking methods of every
    /// candidate manager in <see cref="Names.ReconOnly"/> (Add*, Remove*, Hire*, Place*, Build*, Set*, ...), so one session of
    /// playing (add a course, change tuition, hire, build) shows which methods fire for which action. Writes
    /// BepInEx\campus-probe.txt every few seconds: method, call count, first and last call time. Changes nothing in the game.
    /// Patching hundreds of methods costs some frame time: use it in a test copy only.</summary>
    public static class Probe
    {
        static readonly string[] Verbs =
        {
            "Add", "Remove", "Hire", "Fire", "Place", "Sell", "Build", "Start", "Set", "Buy", "Expel", "Enrol", "Enroll", "Create",
            "Upgrade", "Complete", "Take", "Repay", "Cancel", "Accept", "Reject", "Toggle", "Increase", "Decrease", "Apply", "Spawn",
            "Quick", "Save", "Load", "Request", "OnClick", "Confirm",
        };

        sealed class Hit { public int Count; public double First, Last; }
        static readonly Dictionary<string, Hit> Hits = new Dictionary<string, Hit>(StringComparer.Ordinal);
        static readonly Dictionary<MethodBase, string> Keys = new Dictionary<MethodBase, string>();
        static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        static double _nextWrite;
        static string _path;
        public static int Patched { get; private set; }

        public static void Install(Harmony h, string path, int max = 600)
        {
            _path = path;
            var post = new HarmonyMethod(typeof(Probe).GetMethod("Seen", BindingFlags.Static | BindingFlags.NonPublic));
            int failed = 0;
            foreach (var n in Names.ReconOnly)
            {
                foreach (var t in Names.All(new[] { n }))
                {
                    foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                    {
                        if (Patched >= max) break;
                        if (m.IsGenericMethodDefinition || m.IsAbstract || m.Name.StartsWith("get_") || m.Name.StartsWith("set_")) continue;
                        if (!Verbs.Any(v => m.Name.StartsWith(v, StringComparison.Ordinal))) continue;
                        string key = t.Name + "." + m.Name + "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name).ToArray()) + ")";
                        try { h.Patch(m, null, post); Keys[m] = key; Patched++; }
                        catch (Exception) { failed++; }
                    }
                }
            }
            CampusLog.Say("[coop] probe: " + Patched + " methods watched (" + failed + " could not be patched), log in " + path);
        }

        static void Seen(MethodBase __originalMethod)
        {
            try
            {
                string key;
                if (__originalMethod == null || !Keys.TryGetValue(__originalMethod, out key)) return;
                double now = Clock.Elapsed.TotalSeconds;
                Hit hit;
                if (!Hits.TryGetValue(key, out hit)) { hit = new Hit { First = now }; Hits[key] = hit; CampusLog.Say("[coop] probe first call: " + key); }
                hit.Count++; hit.Last = now;
            }
            catch (Exception) { }
        }

        /// <summary>From the pump, once per frame: rewrites the probe file every 5 s.</summary>
        public static void Tick()
        {
            if (_path == null) return;
            double now = Clock.Elapsed.TotalSeconds;
            if (now < _nextWrite) return;
            _nextWrite = now + 5;
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# Two Point Campus co-op probe: calls seen since the game started (seconds). " + Patched + " methods watched.");
                foreach (var kv in Hits.OrderBy(k => k.Value.First))
                    sb.AppendLine(kv.Value.Count.ToString().PadLeft(7) + "  first " + kv.Value.First.ToString("0.0").PadLeft(8) + "  last " + kv.Value.Last.ToString("0.0").PadLeft(8) + "  " + kv.Key);
                File.WriteAllText(_path, sb.ToString());
            }
            catch (Exception) { }
        }
    }
}
