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
            ok += SaveGuards(h);
            CampusLog.Say("[coop] " + ok + " patches applied");
            return ok;
        }

        /// <summary>Every void save method by name on the app and level manager types gets a prefix that skips it while
        /// SaveGuard says so. Methods returning something are listed, not patched.</summary>
        static int SaveGuards(Harmony h)
        {
            int ok = 0;
            var prefix = new HarmonyMethod(typeof(Patches).GetMethod("SkipSave", BindingFlags.Static | BindingFlags.NonPublic));
            foreach (var t in Names.All(Names.SaveTypes))
            {
                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (Array.IndexOf(Names.SaveMethods, m.Name) < 0 || m.IsGenericMethodDefinition || m.IsAbstract) continue;
                    if (m.ReturnType != typeof(void)) { CampusLog.Say("[coop] save guard: not patching " + t.Name + "." + m.Name + " (returns " + m.ReturnType.Name + ")"); continue; }
                    try { h.Patch(m, prefix, null); ok++; CampusLog.Say("[coop] save guard on " + t.FullName + "." + m.Name); }
                    catch (Exception ex) { CampusLog.Error("save guard on " + t.FullName + "." + m.Name, ex); }
                }
            }
            if (ok == 0) CampusLog.Say("[coop] save guard: no save method found by name; a client could save the host's campus (see campus-recon.txt)");
            return ok;
        }

        static bool SkipSave(MethodBase __originalMethod)
        {
            try
            {
                var g = CampusPlugin.Saves;
                return g == null || !g.Skip(__originalMethod == null ? "save" : __originalMethod.DeclaringType.Name + "." + __originalMethod.Name);
            }
            catch (Exception) { return true; }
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
            var gt = G == null ? null : G.GameTimeType;
            if (__instance == null || gt == null || !gt.IsInstanceOfType(__instance)) return;   // a base-class method shared by other types
            if (ReflectGame.GameTimeObj == null) CampusLog.Say("[coop] GameTime seen: a level is running");
            ReflectGame.GameTimeObj = __instance;
        }

        static void GameTimeGone(object __instance)
        {
            if (__instance == null || !ReferenceEquals(__instance, ReflectGame.GameTimeObj) && !SamePointer(__instance, ReflectGame.GameTimeObj)) return;
            if (ReflectGame.GameTimeObj != null) CampusLog.Say("[coop] GameTime gone");
            ReflectGame.GameTimeObj = null;
        }

        /// <summary>Il2CppInterop hands out new proxy objects for the same native object: compare their Pointer.</summary>
        static bool SamePointer(object a, object b)
        {
            if (a == null || b == null) return false;
            try
            {
                var p = a.GetType().GetProperty("Pointer");
                return p != null && Equals(p.GetValue(a, null), p.GetValue(b, null));
            }
            catch (Exception) { return false; }
        }

        // ---- client gates: pause and speed become requests to the host

        static string S(int v) { return v.ToString(System.Globalization.CultureInfo.InvariantCulture); }

        // Only a client asks: solo and host run the game's own code (the host's real pause and speed reach clients through
        // the host-state mirror, so the host never broadcasts a predicted value the game might clamp). Nothing here may
        // throw into the game: any error lets the game's code run.

        static bool ClientAsks { get { var b = B; return b != null && b.Role == CampusRole.Client; } }

        static bool TogglePause()
        {
            if (!ClientAsks) return true;
            try { return !B.Gate(ActionKind.SetPause, "paused", G.PausedByUser ? "0" : "1"); }
            catch (Exception ex) { CampusLog.Error("pause gate", ex); return true; }
        }

        static bool SpeedUp()
        {
            if (!ClientAsks) return true;
            try
            {
                if (G.PausedByUser) return !B.Gate(ActionKind.SetPause, "paused", "0");
                return !B.Gate(ActionKind.SetSpeed, "index", S(G.SpeedIndex + 1));
            }
            catch (Exception ex) { CampusLog.Error("speed gate", ex); return true; }
        }

        static bool SpeedDown()
        {
            if (!ClientAsks) return true;
            try { return !B.Gate(ActionKind.SetSpeed, "index", S(Math.Max(0, G.SpeedIndex - 1))); }
            catch (Exception ex) { CampusLog.Error("speed gate", ex); return true; }
        }
    }
}
