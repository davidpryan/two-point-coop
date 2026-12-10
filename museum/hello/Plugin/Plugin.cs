using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace TpmCoop;

[BepInPlugin("tpm.coop.hello", "TPM coop hello", "0.1.0")]
public class HelloPlugin : BasePlugin
{
    internal static ManualLogSource L;

    public override void Load()
    {
        L = Log;
        L.LogMessage("TPM-coop hello");
        try
        {
            new Harmony("tpm.coop.hello").PatchAll(typeof(TogglePausePatch));
            L.LogMessage("TPM-coop: patched TPS.Game.GameTime.TogglePause");
        }
        catch (System.Exception e)
        {
            L.LogError("TPM-coop: Harmony patch failed: " + e);
        }
    }
}

[HarmonyPatch(typeof(TPS.Game.GameTime), nameof(TPS.Game.GameTime.TogglePause))]
public static class TogglePausePatch
{
    public static void Postfix(TPS.Game.GameTime __instance)
    {
        bool paused = false;
        try { paused = __instance.IsPausedByUser; } catch { }
        HelloPlugin.L.LogMessage($"TPM-coop: TogglePause called, IsPausedByUser={paused}");
    }
}
