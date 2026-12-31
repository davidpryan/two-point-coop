using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

/// <summary>Starts the built mod the way Unity Mod Manager does, on the stubbed game (run.sh): Load, on, a few frames with no game running,
/// off, and on again. Finds what applying the hooks one by one cannot: a start that throws, an expected probe that is not found, hooks that
/// stay on after the mod is off. No level is loaded, so no co-op session runs.
/// Usage: start-check.exe [mod dll] [empty folder for the mod's files]; MONO_PATH names the folders with the game</summary>
static class StartCheck
{
    static readonly List<MonoBehaviour> Alive = new List<MonoBehaviour>();
    static readonly FieldInfo Ptr = typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.Instance | BindingFlags.NonPublic);
    static int _next = 1, _bad;

    // The stand-in for Unity's player: components exist and get their messages
    static bool Add(GameObject __instance, Type componentType, ref Component __result)
    {
        __result = (Component)Activator.CreateInstance(componentType, true); Ptr.SetValue(__result, (IntPtr)_next++);
        var m = __result as MonoBehaviour; if (m != null) { Alive.Add(m); Send(m, "Awake"); }
        return false;
    }
    static void Made(GameObject __instance) { Ptr.SetValue(__instance, (IntPtr)_next++); }
    static void Send(MonoBehaviour m, string name)
    {
        var x = m.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        try { if (x != null) x.Invoke(m, null); }
        catch (TargetInvocationException ex) { Fail(m.GetType().Name + "." + name + " threw " + ex.InnerException); }
    }
    static void Fail(string s) { _bad++; Console.WriteLine("FAIL " + s); }

    static int Main(string[] a)
    {
        string dll = a[0], folder = a[1];
        var player = new Harmony("start-check.player"); var me = typeof(StartCheck); const BindingFlags St = BindingFlags.Static | BindingFlags.NonPublic;
        player.Patch(typeof(GameObject).GetMethod("AddComponent", new[] { typeof(Type) }), new HarmonyMethod(me.GetMethod("Add", St)));
        foreach (var c in typeof(GameObject).GetConstructors()) player.Patch(c, null, new HarmonyMethod(me.GetMethod("Made", St)));
        var main = Assembly.LoadFrom(dll).GetType("TwoPointCoop.Mod.Main", true);
        var log = new List<string>();
        var entry = new UnityModManager.ModEntry(folder + "/", new UnityModManager.ModInfo { Id = "TwoPointCoop", Version = "check", AssemblyName = "TwoPointCoop.dll" }, log.Add);
        string id = (string)main.GetField("HarmonyId").GetValue(null);
        Func<int> hooks = () => Harmony.GetAllPatchedMethods().Count(m => Harmony.GetPatchInfo(m).Owners.Contains(id));
        if (!(bool)main.GetMethod("Load").Invoke(null, new object[] { entry })) Fail("Load said no");
        int first = 0;
        for (int round = 1; round <= 2; round++)
        {
            Alive.Clear(); entry.OnToggle(entry, true); int n = hooks();
            if (!(bool)main.GetField("Active").GetValue(null)) Fail("start " + round + ": " + main.GetField("Status").GetValue(null));
            if (round == 1) first = n; else if (n != first) Fail("the second start put on " + n + " hooks, the first " + first);
            for (int f = 0; f < 3; f++) foreach (var m in Alive.ToList()) Send(m, "Update");
            entry.OnToggle(entry, false);
            if (hooks() != 0) Fail("still hooked after off: " + hooks());
        }
        foreach (var l in log.Where(l => l.Contains("ERROR")).Distinct()) Fail("log: " + l);
        Console.WriteLine("start-check: the mod started twice with " + first + " hooked methods and " + Alive.Count + " components, " + _bad + " failed");
        return _bad == 0 && first > 0 ? 0 : 1;
    }
}
