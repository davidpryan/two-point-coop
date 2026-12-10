using System;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Mod.Probes;

namespace TwoPointCoop.Mod.Bridge
{
    // Harmony notices for the host's saves (docs/LIFECYCLE.md). Prefix only, and they change nothing: they let the session tell clients
    // "the host is about to save" so they hold their clock for the stall (autosave runs Resources.UnloadUnusedAssets and
    // serialises the whole level on the main thread). Saves on a client are blocked elsewhere (Bridge_AutoSave etc.).
    [HarmonyPatch] static class Life_AutoSave
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "AutoSaveDeferred"); }
        static void Prefix() { var b = GameBridge.Instance; if (b != null) b.NoteHostSave("autosave"); }
    }

    [HarmonyPatch] static class Life_QuickSaveDeferred
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "QuickSaveDeferred"); }
        static void Prefix() { var b = GameBridge.Instance; if (b != null) b.NoteHostSave("quicksave"); }
    }

    [HarmonyPatch] static class Life_QuickSaveInstantly
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "QuickSaveInstantly"); }
        static void Prefix() { var b = GameBridge.Instance; if (b != null) b.NoteHostSave("quicksave"); }
    }

    [HarmonyPatch] static class Life_SaveAs
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "Save", new[] { typeof(string) }); }
        static void Prefix() { var b = GameBridge.Instance; if (b != null) b.NoteHostSave("save"); }
    }
}
