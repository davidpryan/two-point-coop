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
    /// <summary>A patch class applied only when its group is needed (CoopPlugin.ApplyOnDemand), not in the late patch pass. Used for
    /// hooks that are risky on every load and only matter in one situation.</summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class OnDemandPatchAttribute : Attribute
    {
        public readonly string Group;
        public OnDemandPatchAttribute(string group) { Group = group; }
    }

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
            // An autotest client joins from its scenario (after ensure-career: a fresh test copy has no career to join inside).
            if (cfg.Autotest.Length > 0 && cfg.Role == CfgRole.Client) L.LogMessage("[coop] autotest: role=client waits for the scenario's join step");
            else cfg.ApplyStartupRole(s => L.LogMessage("[coop] " + s));
            if (cfg.Autotest.Length > 0) Testing.Bot.Begin(cfg);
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
            DigestCounts.Hook();   // item lists on an n.items mismatch
            ItemRepair.Register();   // items.list: targeted item repair
            int ok = 0, failed = 0, skipped = 0, onDemand = 0;
            var cfg = CoopCfg.Current;
            foreach (var t in AccessTools.GetTypesFromAssembly(typeof(CoopPlugin).Assembly))
            {
                if (t == typeof(Pump_GameAppUpdate)) continue;
                if (t.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                if (t.GetCustomAttributes(typeof(OnDemandPatchAttribute), false).Length > 0) { onDemand++; continue; }
                if (cfg != null && !cfg.WantsPatch(t.Name)) { L.LogMessage("[coop] skipping " + t.Name + " (coop.cfg skip_patches / only_patches)"); skipped++; continue; }
                if (!PatchGuard.Check(t)) { failed++; continue; }
                if (PatchClass(t)) ok++; else failed++;
            }
            L.LogMessage("[coop] " + (ok + 1) + " patch classes applied, " + failed + " failed" + (skipped > 0 ? ", " + skipped + " skipped by coop.cfg" : "") + (onDemand > 0 ? ", " + onDemand + " left for later (on demand)" : ""));
            if (cfg != null && cfg.TraceHits) PatchTrace.Install(_harmony);
            Runner.OnPatchesReady();
        }

        static readonly System.Collections.Generic.HashSet<string> _onDemandDone = new System.Collections.Generic.HashSet<string>();

        /// <summary>Applies the [OnDemandPatch(group)] classes of that group once (e.g. "join" when a client starts loading the host's
        /// save). Main thread only.</summary>
        public static void ApplyOnDemand(string group)
        {
            if (_harmony == null || !_latePatched || !_onDemandDone.Add(group)) return;
            var cfg = CoopCfg.Current;
            int ok = 0, failed = 0;
            foreach (var t in AccessTools.GetTypesFromAssembly(typeof(CoopPlugin).Assembly))
            {
                var a = t.GetCustomAttributes(typeof(OnDemandPatchAttribute), false);
                if (a.Length == 0 || ((OnDemandPatchAttribute)a[0]).Group != group) continue;
                if (cfg != null && !cfg.WantsPatch(t.Name)) { L.LogMessage("[coop] skipping " + t.Name + " (coop.cfg)"); continue; }
                if (!PatchGuard.Check(t)) { failed++; continue; }
                if (PatchClass(t)) ok++; else failed++;
            }
            L.LogMessage("[coop] on-demand patches '" + group + "': " + ok + " applied, " + failed + " failed");
            if (cfg != null && cfg.TraceHits) PatchTrace.Install(_harmony);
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
            finally { PatchTrace.Owner(_harmony, t.Name); }
        }

        static string ReadGameVersion(string root)
        {
            try
            {
                var p = Path.Combine(root, "version.txt");
                if (File.Exists(p)) return File.ReadAllText(p).Trim();
                // Mac: the game's files are inside TPM.app [guess: version.txt is in one of these; the app's own version otherwise].
                string data = Paths.GameDataPath;   // TPM.app/Contents/Resources/Data
                if (data != null && data.Replace('\\', '/').EndsWith(".app/Contents/Resources/Data", StringComparison.Ordinal))
                {
                    string contents = Path.GetDirectoryName(Path.GetDirectoryName(data));
                    foreach (string d in new[] { data, Path.GetDirectoryName(data), contents, Path.Combine(contents, "MacOS") })
                        if (File.Exists(Path.Combine(d, "version.txt"))) return File.ReadAllText(Path.Combine(d, "version.txt")).Trim();
                    var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(contents, "Info.plist")),
                        "<key>CFBundleShortVersionString</key>\\s*<string>([^<]+)</string>");
                    if (m.Success) return m.Groups[1].Value.Trim();
                }
            }
            catch (Exception) { }
            return "unknown";
        }
    }
}
