using System;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Preloader.Core.Patching;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace TpmCoop;

// Workaround: on Unity 6000.0.63 (Two Point Museum) Il2CppInterop 1.5.3 cannot find GenericMethod::GetMethod (its xref
// scan from il2cpp_object_get_virtual_method returns nothing), so InjectorHelpers.Setup throws from
// Hook<T>.TargetMethodNotFound() and ClassInjector never finishes setting up. BepInEx's IL2CPPChainloader.SetupUnityLogging
// converts a delegate (needs ClassInjector) and the exception aborts the whole chainloader.
//
// Default (flag off): skip SetupUnityLogging. Plugins load; ClassInjector stays broken (no custom MonoBehaviours, no
// managed -> Il2Cpp delegate conversion).
//
// Experimental (flag on): make the GenericMethod::GetMethod hook's "not found" a logged no-op, so InjectorHelpers.Setup
// carries on with the other hooks and ClassInjector may work. Only generic methods declared on INJECTED classes depend on
// that hook (they would fail to inflate). SetupUnityLogging is then left alone. Turn it on with either
//   * environment variable TPM_COOP_CLASSINJECTOR=1, or
//   * BepInEx\config\tpm.coop.preloadfix.cfg: [ClassInjector] TryFix = true
// If any OTHER hook is also missing, Setup still throws (the log names it); set the flag back off.
[PatcherPluginInfo("tpm.coop.preloadfix", "TPM coop preload fix", "0.2.0")]
public class PreloadFix : BasePatcher
{
    static BepInEx.Logging.ManualLogSource _log;
    static int _skipped;

    public override void Initialize()
    {
        _log = Log;
        var h = new Harmony("tpm.coop.preloadfix");
        bool tryFix = false;
        try
        {
            ConfigEntry<bool> e = Config.Bind("ClassInjector", "TryFix", false,
                "Experimental: let Il2CppInterop's ClassInjector set up without the GenericMethod::GetMethod hook (Unity 6). Off = skip BepInEx's Unity log hook instead.");
            tryFix = e.Value;
        }
        catch (Exception ex) { Log.LogWarning("config: " + ex.Message); }
        string env = Environment.GetEnvironmentVariable("TPM_COOP_CLASSINJECTOR");
        if (!string.IsNullOrEmpty(env)) tryFix = env == "1" || env.Equals("true", StringComparison.OrdinalIgnoreCase);

        if (tryFix && PatchHookNotFound(h))
        {
            Log.LogMessage("TPM-coop preload fix: ClassInjector experiment ON (GenericMethod::GetMethod hook may be missing; SetupUnityLogging runs)");
            return;
        }
        var target = AccessTools.Method(typeof(IL2CPPChainloader), "SetupUnityLogging");
        h.Patch(target, prefix: new HarmonyMethod(typeof(PreloadFix), nameof(SkipPrefix)));
        Log.LogMessage("TPM-coop preload fix: SetupUnityLogging will be skipped" + (tryFix ? " (ClassInjector experiment could not be set up)" : ""));
    }

    /// <summary>Patches Il2CppInterop.Runtime.Injection.Hook`1.TargetMethodNotFound (internal; found by name). Hook`1 is
    /// generic over delegate types, so its code is shared by every hook: the prefix only swallows the GenericMethod ones.</summary>
    static bool PatchHookNotFound(Harmony h)
    {
        try
        {
            Assembly rt = typeof(Il2CppInterop.Runtime.IL2CPP).Assembly;
            Type hook = rt.GetType("Il2CppInterop.Runtime.Injection.Hooks.GenericMethod_GetMethod_Unity6_Hook")
                        ?? rt.GetType("Il2CppInterop.Runtime.Injection.Hooks.GenericMethod_GetMethod_Hook");
            if (hook == null) { _log.LogWarning("ClassInjector experiment: GenericMethod_GetMethod hook type not found in " + rt.FullName); return false; }
            // the closed base type Hook<MethodDelegate>; its TargetMethodNotFound is virtual and not overridden
            MethodInfo m = null;
            for (Type t = hook; t != null && m == null; t = t.BaseType)
                m = t.GetMethod("TargetMethodNotFound", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (m == null) { _log.LogWarning("ClassInjector experiment: TargetMethodNotFound not found"); return false; }
            h.Patch(m, prefix: new HarmonyMethod(typeof(PreloadFix), nameof(NotFoundPrefix)));
            _log.LogMessage("ClassInjector experiment: patched " + m.DeclaringType + "." + m.Name + " (" + rt.GetName().Version + ")");
            return true;
        }
        catch (Exception ex) { _log.LogWarning("ClassInjector experiment: " + ex); return false; }
    }

    public static bool NotFoundPrefix(object __instance)
    {
        string n = __instance == null ? "" : __instance.GetType().Name;
        if (n.StartsWith("GenericMethod_GetMethod", StringComparison.Ordinal))
        {
            if (_skipped++ < 3) BepInEx.Logging.Logger.CreateLogSource("TPM-coop").LogWarning("ClassInjector: " + n + " target not found; carrying on without it (generic methods of injected classes will not inflate)");
            return false;   // skip the throw
        }
        return true;        // any other missing hook still throws, as before
    }

    public static bool SkipPrefix()
    {
        BepInEx.Logging.Logger.CreateLogSource("TPM-coop").LogWarning("Skipped IL2CPPChainloader.SetupUnityLogging (ClassInjector unavailable)");
        return false;
    }
}
