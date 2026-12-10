using BepInEx.Preloader.Core.Patching;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace TpmCoop;

// Workaround: on Unity 6000.0.63 (Two Point Museum) Il2CppInterop cannot find
// GenericMethod::GetMethod, so ClassInjector setup throws. BepInEx's
// IL2CPPChainloader.SetupUnityLogging converts a delegate (needs ClassInjector)
// and the exception aborts the whole chainloader. Skip that one step.
[PatcherPluginInfo("tpm.coop.preloadfix", "TPM coop preload fix", "0.1.0")]
public class PreloadFix : BasePatcher
{
    public override void Initialize()
    {
        var h = new Harmony("tpm.coop.preloadfix");
        var target = AccessTools.Method(typeof(IL2CPPChainloader), "SetupUnityLogging");
        h.Patch(target, prefix: new HarmonyMethod(typeof(PreloadFix), nameof(SkipPrefix)));
        Log.LogMessage("TPM-coop preload fix: SetupUnityLogging will be skipped");
    }

    public static bool SkipPrefix()
    {
        BepInEx.Logging.Logger.CreateLogSource("TPM-coop").LogWarning("Skipped IL2CPPChainloader.SetupUnityLogging (ClassInjector unavailable)");
        return false;
    }
}
