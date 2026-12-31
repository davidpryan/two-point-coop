using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;

/// <summary>Applies every Harmony patch class of the mod, one by one as the mod does, to the real game code under Mono (run.sh).
/// Finds what a build cannot: a target that is gone or ambiguous, a patch parameter whose name or type does not fit, a TargetMethod that
/// throws or finds nothing, a transpiler that breaks the method. Nothing of the game is played.
/// Usage: patch-check.exe [mod dll] [folders to find assemblies in...]</summary>
static class PatchCheck
{
    static int Main(string[] a)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string n = new AssemblyName(e.Name).Name + ".dll";
            foreach (var d in a.Skip(1)) { string f = Path.Combine(d, n); if (File.Exists(f)) return Assembly.LoadFrom(f); }
            return null;
        };
        return Go(a[0]);
    }

    static int Go(string dll)   // apart from Main: names Harmony types, which the resolver above finds
    {
        var types = Assembly.LoadFrom(dll).GetTypes();
        var h = new Harmony("patch-check"); int ok = 0; var bad = new List<string>();
        foreach (var t in types)
        {
            if (t.GetCustomAttributes(typeof(HarmonyPatch), true).Length == 0) continue;
            try { h.CreateClassProcessor(t).Patch(); ok++; }
            catch (Exception ex)
            {
                var e = ex; while (e.InnerException != null) e = e.InnerException;
                bad.Add(t.FullName + ": " + ex.Message.Split('\n')[0] + " -> " + e.GetType().Name + ": " + e.Message.Split('\n')[0]);
            }
        }
        foreach (var b in bad) Console.WriteLine("FAIL " + b);
        Console.WriteLine("patch-check: " + ok + " patch classes applied to " + h.GetPatchedMethods().Count() + " game methods, " + bad.Count + " failed");
        return bad.Count == 0 && ok > 0 ? 0 : 1;
    }
}
