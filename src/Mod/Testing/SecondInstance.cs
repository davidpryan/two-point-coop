// Test-only: lets a second (or third) copy of Two Point Hospital run next to the first on one PC.
// Active ONLY when a file named coop-test.flag sits in the game folder (make-test-copies.ps1 writes it).
// Without the flag Apply() does nothing at all, so the shipped mod never changes the game's Steam checks.
//
// What it skips (decompiled TH20.SteamEOSOSManager, build 1.30.0):
//   QuitIfNotOnSteam()          public static bool: Packsize test, DllCheck test, DeleteSteamAppIDOrQuit(),
//                               SteamAPI.RestartAppIfNecessary(535930); each failure calls Application.Quit().
//   DeleteSteamAppIDOrQuit()    private static bool: deletes steam_appid.txt from the working folder, quits if it cannot.
//   SteamAPI.RestartAppIfNecessary(uint)  (Steamworks.NET wrapper): relaunches through Steam and quits.
// During an autotest it also skips the intro (TH20.SplashScreen: SEGA video, two splashes) as a key press would (test speed).
// It does NOT skip SteamAPI.Init(): the copy still needs a running, signed-in Steam client that owns the game.
// If Init fails the game logs "Failed to initialise Steam API" and calls Application.Quit(). With the opt-in line
// "allow-no-steam=1" in coop-test.flag, that one Quit is ignored (Steam-less run: OSManager.IsInitialised() is false,
// DLC reports "not installed", saves go to Cloud\0, no EOS/online). That mode is untested.
//
// Timing risk: Bootstrapper.Awake runs OSManager.Initialise() (and so QuitIfNotOnSteam) in the first frame. The mod
// must be applied before that. If Player.log shows the patches applied AFTER "Bootstrapper: Starting", the checks already ran.
using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TwoPointCoop.Mod.Testing
{
    public static class SecondInstance
    {
        public const string FlagFile = "coop-test.flag";
        static bool _allowNoSteam;

        /// <summary>The game folder: the parent of TPH_Data. On a Mac dataPath is TPH.app/Contents, so it is the folder holding TPH.app.</summary>
        public static string GameFolder()
        {
            try
            {
                string dir = Path.GetDirectoryName(Application.dataPath);
                return Application.platform == RuntimePlatform.OSXPlayer ? Path.GetDirectoryName(dir) : dir;
            }
            catch { return null; }
        }

        public static bool FlagPresent(string gameFolder)
        {
            return !string.IsNullOrEmpty(gameFolder) && File.Exists(Path.Combine(gameFolder, FlagFile));
        }

        /// <summary>Call once from the mod's Load, as early as possible. Returns true when the patches were applied.</summary>
        public static bool Apply(Harmony harmony, Action<string> log)
        {
            string dir = GameFolder();
            if (!FlagPresent(dir)) return false;
            string flag = File.ReadAllText(Path.Combine(dir, FlagFile));
            _allowNoSteam = flag.IndexOf("allow-no-steam=1", StringComparison.OrdinalIgnoreCase) >= 0;
            int n = 0;
            n += Patch(harmony, log, "TH20.SteamEOSOSManager", "QuitIfNotOnSteam", nameof(SkipReturnFalse));
            n += Patch(harmony, log, "TH20.SteamEOSOSManager", "DeleteSteamAppIDOrQuit", nameof(SkipReturnFalse));
            n += Patch(harmony, log, "Steamworks.SteamAPI", "RestartAppIfNecessary", nameof(SkipReturnFalse));
            n += Patch(harmony, log, "TH20.SteamEOSOSManager", "InitialiseAPI", null, nameof(AfterInit));
            // Test speed: an autotest skips the SEGA video and the two splash screens the way a key press does (SplashScreen.Update
            // sets _skipPressed from Esc/Space/Enter/mouse every frame; the postfix sets it after that, only while an autotest runs).
            n += Patch(harmony, log, "TH20.SplashScreen", "Update", null, nameof(SkipSplashInAutotest));
            if (_allowNoSteam)
            {
                // Application.Quit() has two overloads; patch both.
                var t = typeof(Application);
                foreach (var m in new[] { AccessTools.Method(t, "Quit", new Type[0]), AccessTools.Method(t, "Quit", new[] { typeof(int) }) })
                {
                    if (m == null) continue;
                    harmony.Patch(m, prefix: new HarmonyMethod(typeof(SecondInstance), nameof(BlockQuitWithoutSteam)));
                    n++;
                }
            }
            log?.Invoke("[SecondInstance] coop-test.flag found in " + dir + "; " + n + " patch(es) applied; allow-no-steam=" + _allowNoSteam);
            return n > 0;
        }

        static int Patch(Harmony h, Action<string> log, string type, string method, string prefix, string postfix = null)
        {
            var t = AccessTools.TypeByName(type);
            var m = t == null ? null : AccessTools.Method(t, method);
            if (m == null) { log?.Invoke("[SecondInstance] NOT FOUND: " + type + "." + method + " (game build changed?)"); return 0; }
            h.Patch(m,
                prefix: prefix == null ? null : new HarmonyMethod(typeof(SecondInstance), prefix),
                postfix: postfix == null ? null : new HarmonyMethod(typeof(SecondInstance), postfix));
            return 1;
        }

        // Prefix for bool-returning checks: report "fine, nothing to do" and skip the original.
        static bool SkipReturnFalse(ref bool __result)
        {
            __result = false;
            return false;
        }

        static FieldInfo _splashSkip;
        static bool _splashSkipLogged;
        static void SkipSplashInAutotest(object __instance)
        {
            try
            {
                if (__instance == null || !TwoPointCoop.Mod.Bot.TestBot.Running) return;
                if (_splashSkip == null) _splashSkip = AccessTools.Field(typeof(TH20.SplashScreen), "_skipPressed");
                if (_splashSkip == null) return;
                _splashSkip.SetValue(__instance, true);
                if (!_splashSkipLogged) { _splashSkipLogged = true; Debug.Log("[SecondInstance] autotest: skipping the intro video and splash screens"); }
            }
            catch (Exception) { }
        }

        static void AfterInit(object __instance)
        {
            // IsInitialised is a public property of SteamEOSOSManager.
            var p = __instance == null ? null : __instance.GetType().GetProperty("IsInitialised");
            bool ok = p != null && (bool)p.GetValue(__instance, null);
            Debug.Log("[SecondInstance] Steam API initialised: " + ok + (ok ? "" : " (Steam not running/signed in, or Steam refused this process; see docs/TESTING.md)"));
        }

        static bool BlockQuitWithoutSteam()
        {
            Type os = AccessTools.TypeByName("TH20.OSManager");
            var m = os == null ? null : AccessTools.Method(os, "IsInitialised");
            bool steamUp = m != null && (bool)m.Invoke(null, null);
            if (steamUp) return true; // Steam is fine: a real Quit proceeds
            Debug.LogWarning("[SecondInstance] ignored Application.Quit() because Steam is not initialised (allow-no-steam=1)");
            return false;
        }
    }
}
