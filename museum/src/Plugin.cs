using System;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace TpmCoop
{
    /// <summary>Two Point Museum co-op plugin (skeleton). Needs the TpmCoopPreloadFix patcher (museum/hello/Patcher):
    /// without it BepInEx's chainloader aborts on this Unity 6 build before any plugin loads.
    ///
    /// ClassInjector is broken on Unity 6000.0.63, so this plugin cannot add its own MonoBehaviour: the session is pumped
    /// from a Harmony postfix on GameApp.Update (see Patches.cs).</summary>
    [BepInPlugin("tpm.coop", "Two Point Museum co-op", Version)]
    public class CoopPlugin : BasePlugin
    {
        public const string Version = "0.1.0";
        internal static ManualLogSource L;

        public static void Say(string s) { if (L != null) L.LogMessage(s); }
        public static void Error(string what, Exception ex) { if (L != null) L.LogError("[coop] " + what + ": " + ex); }

        public override void Load()
        {
            L = Log;
            L.LogMessage("[coop] TpmCoop " + Version + " loading");
            string root = Paths.GameRootPath;
            var cfg = CoopCfg.Load(Path.Combine(root, "coop.cfg"), s => L.LogMessage("[coop] " + s));
            MuseumBridge.Create(ReadGameVersion(root));
            ActionRegistry.RegisterAll();
            Runner.Create(cfg);
            try
            {
                var h = new Harmony("tpm.coop");
                // One patch class at a time: a target that fails under Il2CppInterop (byref generic struct, stripped method...)
                // only disables that intercept instead of aborting PatchAll for the rest.
                int ok = 0, bad = 0;
                foreach (var t in AccessTools.GetTypesFromAssembly(typeof(CoopPlugin).Assembly))
                {
                    if (t.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                    try { h.CreateClassProcessor(t).Patch(); ok++; }
                    catch (Exception ex) { bad++; Error("patch " + t.Name + " (that intercept is inactive)", ex); }
                }
                L.LogMessage("[coop] patch classes: " + ok + " ok, " + bad + " failed");
                foreach (var m in h.GetPatchedMethods()) L.LogMessage("[coop] patched " + m.DeclaringType + "." + m.Name);
            }
            catch (Exception ex) { Error("Harmony PatchAll", ex); }
        }

        static string ReadGameVersion(string root)
        {
            try
            {
                var p = Path.Combine(root, "version.txt");
                if (File.Exists(p)) return File.ReadAllText(p).Trim();
            }
            catch (Exception) { }
            return "unknown";
        }
    }
}
