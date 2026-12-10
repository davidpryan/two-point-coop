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
            Runner.Create(cfg);
            cfg.ApplyStartupRole(s => L.LogMessage("[coop] " + s));
            _harmony = new Harmony("tpm.coop");
            // Only the frame pump is patched during Load. Patching a type makes Il2CppInterop run that type's native static
            // constructor right away; during BepInEx's Load the game is not set up yet, and some of those (TPS.Game.Save.SaveSystem
            // first) crash the process with an access violation no try/catch can stop [run: live test 1]. Everything else is
            // patched from the pump once the game has been running for a while (LatePatchTick).
            PatchClass(typeof(Pump_GameAppUpdate));
        }

        static Harmony _harmony;
        static bool _latePatched;
        static int _frames;
        const int LatePatchFrames = 90;

        /// <summary>Called by the GameApp.Update postfix every frame: applies the remaining patch classes once, after the game
        /// has run LatePatchFrames frames (main menu or splash; GameApp.Awake/Initialise have run).</summary>
        public static void LatePatchTick()
        {
            if (_latePatched) return;
            if (++_frames < LatePatchFrames) return;
            _latePatched = true;
            ActionRegistry.RegisterAll();   // also late: feature classes' static state may touch game types
            int ok = 0, failed = 0;
            foreach (var t in AccessTools.GetTypesFromAssembly(typeof(CoopPlugin).Assembly))
            {
                if (t == typeof(Pump_GameAppUpdate)) continue;
                if (t.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                if (PatchClass(t)) ok++; else failed++;
            }
            L.LogMessage("[coop] " + (ok + 1) + " patch classes applied, " + failed + " failed");
            Runner.OnPatchesReady();
        }

        static bool PatchClass(Type t)
        {
            // Logged before patching, so a crash that kills the process still names the class (enable InstantFlushing).
            L.LogMessage("[coop] patching " + t.Name);
            try
            {
                foreach (var m in _harmony.CreateClassProcessor(t).Patch()) { }
                return true;
            }
            catch (Exception ex) { L.LogError("[coop] patch " + t.Name + " failed: " + (ex.InnerException ?? ex).Message); return false; }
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
