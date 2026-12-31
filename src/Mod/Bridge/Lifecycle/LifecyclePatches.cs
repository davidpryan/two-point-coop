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

    // Bankruptcy follows the host (docs/LIFECYCLE.md): the foreclosure letter opens the map or reloads the level, which a client must never do on
    // its own from the mirrored balance. The host's letter ends its level; the clients follow through the level-change flow.
    [HarmonyPatch] static class Life_ForeclosureLetter
    {
        static MethodBase TargetMethod() { return P.Find(typeof(HospitalFailState), "IssueForeclosureLetter"); }
        static bool Prefix() { return !GameBridge.IsClient; }
    }

    // Sandbox settings the host applied to its running level (SandboxMenu: Continue/Start while playing): every client is resynced once
    // the host is back in its level; the snapshot header carries the settings.
    [HarmonyPatch] static class Life_SandboxApplied
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SandboxMenu), "ApplyAndSaveSettings"); }
        static void Postfix(bool __result) { var b = GameBridge.Instance; if (__result && b != null) b.NoteSandboxApplied(); }
    }

    // The settings a level runs with, kept for snapshots (S34-B1): SandboxMenu edits the current settings in place before they are applied.
    [HarmonyPatch] static class Life_SandboxSettingsApply
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SandboxSettings), "Apply", new[] { typeof(Level), typeof(bool) }); }
        static void Postfix(SandboxSettings __instance) { try { GameBridge.NoteSandboxSettingsApplied(__instance); } catch (Exception ex) { Log.Error("Life_SandboxSettingsApply", ex); } }
    }

    [HarmonyPatch] static class Life_SaveAs
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "Save", new[] { typeof(string) }); }
        static void Prefix() { var b = GameBridge.Instance; if (b != null) b.NoteHostSave("save"); }
    }
}
