using System;
using System.Reflection;
using HarmonyLib;
using TwoPointCoop.Core.Coop;

namespace TpcCoop.Game
{
    /// <summary>Harmony patches applied by name (see <see cref="Names"/>), one at a time so a missing target costs only that
    /// patch. Il2CppInterop rules (from the Museum work): prefix/postfix only, concrete non-generic methods, prefer the
    /// outer UI-facing method over a setter the game itself also calls.</summary>
    public static class Patches
    {
        static CampusBridge B { get { return CampusPlugin.Bridge; } }
        static ReflectGame G { get { return CampusPlugin.GameImpl; } }

        public static int Apply(Harmony h)
        {
            int ok = 0;
            var gt = G.GameTimeType;
            ok += One(h, Names.Method(gt, Names.GameTimeAlive), null, "GameTimeAlive");
            ok += One(h, Names.Method(gt, new[] { "Destroy", "OnDestroy" }), "GameTimeGone", null);
            ok += One(h, Names.Method(gt, Names.TogglePause), "TogglePause", null);
            ok += One(h, Names.Method(gt, Names.SpeedUp), "SpeedUp", null);
            ok += One(h, Names.Method(gt, Names.SpeedDown), "SpeedDown", null);
            CampusLog.Say("[coop] " + ok + " patches applied");
            return ok;
        }

        static int One(Harmony h, MethodInfo target, string prefix, string postfix)
        {
            string what = prefix ?? postfix;
            if (target == null) { CampusLog.Say("[coop] patch " + what + ": target not found (see campus-recon.txt)"); return 0; }
            try
            {
                h.Patch(target,
                    prefix == null ? null : new HarmonyMethod(typeof(Patches).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic)),
                    postfix == null ? null : new HarmonyMethod(typeof(Patches).GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic)));
                CampusLog.Say("[coop] patched " + target.DeclaringType.FullName + "." + target.Name + " (" + what + ")");
                return 1;
            }
            catch (Exception ex) { CampusLog.Error("patch " + what + " on " + target.DeclaringType.FullName + "." + target.Name, ex); return 0; }
        }

        // ---- GameTime instance tracking

        static void GameTimeAlive(object __instance)
        {
            if (ReflectGame.GameTimeObj == null) CampusLog.Say("[coop] GameTime seen: a level is running");
            ReflectGame.GameTimeObj = __instance;
        }

        static void GameTimeGone(object __instance)
        {
            if (ReflectGame.GameTimeObj != null) CampusLog.Say("[coop] GameTime gone");
            ReflectGame.GameTimeObj = null;
        }

        // ---- client gates: pause and speed become requests to the host

        static string S(int v) { return v.ToString(System.Globalization.CultureInfo.InvariantCulture); }

        static bool TogglePause()
        {
            var b = B; if (b == null) return true;
            return !b.Gate(ActionKind.SetPause, "paused", G.PausedByUser ? "0" : "1");
        }

        static bool SpeedUp()
        {
            var b = B; if (b == null) return true;
            if (G.PausedByUser) return !b.Gate(ActionKind.SetPause, "paused", "0");
            return !b.Gate(ActionKind.SetSpeed, "index", S(G.SpeedIndex + 1));
        }

        static bool SpeedDown()
        {
            var b = B; if (b == null) return true;
            return !b.Gate(ActionKind.SetSpeed, "index", S(Math.Max(0, G.SpeedIndex - 1)));
        }
    }
}
