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
    /// from a Harmony postfix on GameApp.Update (see Patches.cs), and the co-op window borrows an existing game component's
    /// OnGUI (Ui/UiHost.cs).
    ///
    /// Each Harmony patch class is applied on its own: a target that a game update renamed loses only that patch (logged),
    /// not every patch after it.</summary>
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
            cfg.ApplyStartupRole(s => L.LogMessage("[coop] " + s));
            PatchEach(new Harmony("tpm.coop"));
        }

        static void PatchEach(Harmony h)
        {
            int ok = 0, failed = 0;
            foreach (var t in AccessTools.GetTypesFromAssembly(typeof(CoopPlugin).Assembly))
            {
                if (t.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                try { h.CreateClassProcessor(t).Patch(); ok++; }
                catch (Exception ex) { failed++; L.LogError("[coop] patch " + t.Name + " failed: " + (ex.InnerException ?? ex).Message); }
            }
            foreach (var m in h.GetPatchedMethods()) L.LogMessage("[coop] patched " + m.DeclaringType + "." + m.Name);
            L.LogMessage("[coop] " + ok + " patch classes applied, " + failed + " failed");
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
