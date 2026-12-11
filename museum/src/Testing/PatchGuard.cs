using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;

namespace TpmCoop
{
    /// <summary>Refuses a patch class whose target's native code is already hooked by another of our classes.
    ///
    /// IL2CPP folds methods with identical machine code into one function (StaffZone.SetDisplayName is the same code as 136
    /// trivial setters). Il2CppInterop hooks the native function, so a patch on one of them runs for all of them, and two patch
    /// classes on two methods that share code detour the same address twice. The offline check (museum/tools/patchcheck) finds
    /// sharing with every method in the game; this runtime check only sees our own targets, but it needs no game files and also
    /// catches a future game build that folds two of them together. [IL: Il2CppInteropUtils, Il2CppMethodInfo.methodPointer is the
    /// first field]</summary>
    static class PatchGuard
    {
        static readonly Dictionary<IntPtr, string> _hooked = new Dictionary<IntPtr, string>();
        static readonly Dictionary<IntPtr, MethodBase> _method = new Dictionary<IntPtr, MethodBase>();
        static MethodInfo _fieldFor;
        static bool _broken;

        public static bool Check(Type patchClass)
        {
            if (_broken) return true;
            try
            {
                var target = Target(patchClass);
                if (target == null) return true;   // TargetMethod() classes and unresolved targets: Harmony reports those itself
                string np = NullableParam(target) ?? RefStructParam(target);
                if (np != null)
                {
                    // Live bisect (2026-12-11): Sys_AddObjective (ref Nullable<ObjectiveSaveData>) alone killed every level load
                    // natively; hooks with Il2CppSystem.Nullable parameters are refused until they hook a method without one.
                    CoopPlugin.L.LogError("[coop] patch " + patchClass.Name + " refused: " + target.DeclaringType.Name + "." + target.Name
                                          + " takes " + np + " (crashes the Il2CppInterop trampoline); hook a caller instead");
                    return false;
                }
                IntPtr code = NativeCode(target);
                if (code == IntPtr.Zero) return true;
                string other;
                MethodBase seen;
                // Several patch classes on the SAME method are normal Harmony (they chain); only two different methods on one
                // native function are folding. (Live run 3 wrongly refused 7 classes on GameApp.Update etc.)
                if (_method.TryGetValue(code, out seen) && SameMethod(seen, target)) return true;
                if (_hooked.TryGetValue(code, out other))
                {
                    CoopPlugin.L.LogError("[coop] patch " + patchClass.Name + " refused: " + target.DeclaringType.Name + "." + target.Name
                                          + " has the same native code as the target of " + other + " (folded methods); one hook would run for both");
                    return false;
                }
                _hooked[code] = patchClass.Name;
                _method[code] = target;
                return true;
            }
            catch (Exception ex)
            {
                _broken = true;
                CoopPlugin.L.LogWarning("[coop] patch guard off: " + (ex.InnerException ?? ex).Message);
                return true;
            }
        }

        /// <summary>A ref parameter whose type is an IL2CPP struct holding object references (Il2CppInterop makes it a class derived
        /// from Il2CppSystem.ValueType), or null. Live 2026-12-11: the host died inside the trampoline of
        /// SaveSystem.SaveRepairedLevel(ref LevelSaveData, ref SaveFileHeader) before any prefix ran.</summary>
        internal static string RefStructParam(MethodBase m)
        {
            foreach (var p in m.GetParameters())
            {
                var t = p.ParameterType;
                if (!t.IsByRef) continue;
                t = t.GetElementType();
                for (var b = t != null ? t.BaseType : null; b != null; b = b.BaseType)
                    if (b.FullName == "Il2CppSystem.ValueType") return "ref IL2CPP struct parameter '" + p.Name + "' (" + t.Name + ")";
            }
            return null;
        }

        /// <summary>Name of the first parameter (by value or ref) whose type is Il2CppSystem.Nullable&lt;T&gt;, or null.</summary>
        internal static string NullableParam(MethodBase m)
        {
            foreach (var p in m.GetParameters())
            {
                var t = p.ParameterType;
                if (t.IsByRef) t = t.GetElementType();
                if (t != null && t.IsGenericType && t.GetGenericTypeDefinition().FullName == "Il2CppSystem.Nullable`1") return "Il2CppSystem.Nullable parameter '" + p.Name + "'";
            }
            return null;
        }

        static bool SameMethod(MethodBase a, MethodBase b)
        {
            if (a == b) return true;
            try { return a.DeclaringType == b.DeclaringType && a.MetadataToken == b.MetadataToken && a.Module == b.Module; } catch (Exception) { return false; }
        }

        static MethodBase Target(Type patchClass)
        {
            var hm = HarmonyMethod.Merge(HarmonyMethodExtensions.GetFromType(patchClass));
            if (hm == null || hm.declaringType == null) return null;
            switch (hm.methodType ?? MethodType.Normal)
            {
                case MethodType.Getter: return AccessTools.PropertyGetter(hm.declaringType, hm.methodName);
                case MethodType.Setter: return AccessTools.PropertySetter(hm.declaringType, hm.methodName);
                case MethodType.Constructor: return AccessTools.Constructor(hm.declaringType, hm.argumentTypes);
                case MethodType.Normal: return hm.methodName == null ? null : AccessTools.Method(hm.declaringType, hm.methodName, hm.argumentTypes);
                default: return null;
            }
        }

        static IntPtr NativeCode(MethodBase m)
        {
            if (_fieldFor == null)
            {
                var t = Type.GetType("Il2CppInterop.Common.Il2CppInteropUtils, Il2CppInterop.Common", false)
                        ?? Type.GetType("Il2CppInterop.Runtime.Il2CppInteropUtils, Il2CppInterop.Runtime", true);
                _fieldFor = t.GetMethod("GetIl2CppMethodInfoPointerFieldForGeneratedMethod", BindingFlags.Public | BindingFlags.Static);
                if (_fieldFor == null) throw new MissingMethodException("Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod");
            }
            var f = _fieldFor.Invoke(null, new object[] { m }) as FieldInfo;
            if (f == null) return IntPtr.Zero;
            var info = (IntPtr)f.GetValue(null);
            return info == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(info);
        }
    }

    /// <summary>coop.cfg trace_hits=1: logs the first call of every patched game method ("[coop] hit Class -> Type.Method"), so a
    /// process that dies without an exception (live test 2: a silent exit while a level loaded) shows the last hook that ran.
    /// One extra Harmony prefix per patched method, first in order. Off by default.</summary>
    static class PatchTrace
    {
        static readonly Dictionary<MethodBase, string> _owner = new Dictionary<MethodBase, string>();
        static readonly ConcurrentDictionary<MethodBase, bool> _seen = new ConcurrentDictionary<MethodBase, bool>();
        static readonly HashSet<MethodBase> _before = new HashSet<MethodBase>();

        /// <summary>Called after each patch class: remembers which class put which methods under a patch.</summary>
        public static void Owner(Harmony h, string cls)
        {
            try
            {
                foreach (var m in h.GetPatchedMethods())
                    if (_before.Add(m)) _owner[m] = cls;
            }
            catch (Exception) { }
        }

        static readonly HashSet<MethodBase> _traced = new HashSet<MethodBase>();

        public static void Install(Harmony h)
        {
            var prefix = new HarmonyMethod(typeof(PatchTrace).GetMethod(nameof(Hit), BindingFlags.NonPublic | BindingFlags.Static)) { priority = Priority.First };
            int n = 0;
            foreach (var kv in _owner)
            {
                if (kv.Value == nameof(Pump_GameAppUpdate)) continue;   // every frame
                if (!_traced.Add(kv.Key)) continue;                       // already traced (Install runs again after on-demand patches)
                try { h.Patch(kv.Key, prefix: prefix); n++; }
                catch (Exception ex) { CoopPlugin.L.LogWarning("[coop] trace " + kv.Value + ": " + (ex.InnerException ?? ex).Message); }
            }
            Enabled = true;
            CoopPlugin.Say("[coop] trace_hits: first call of " + n + " patched methods will be logged");
        }

        public static bool Enabled;
        static readonly ConcurrentDictionary<string, bool> _notes = new ConcurrentDictionary<string, bool>();

        /// <summary>Logs every patched method's first call again from now on. Live coop-two: the host died soon after it started
        /// hosting, but every hook had already logged its first (solo) call while the museum loaded, so the trace showed nothing.</summary>
        public static void Rearm(string why)
        {
            if (!Enabled) return;
            _seen.Clear(); _notes.Clear();
            Testing.Bot.Trace("trace re-armed (" + why + ")");
            CoopPlugin.Say("[coop] trace re-armed (" + why + "): first calls are logged again");
        }

        /// <summary>First occurrence of a mod-side step (decision domain, host tick part...) while tracing.</summary>
        public static void Note(string what)
        {
            if (!Enabled || what == null || !_notes.TryAdd(what, true)) return;
            Testing.Bot.Trace("step " + what);
            CoopPlugin.Say("[coop] step " + what);
        }

        static void Hit(MethodBase __originalMethod)
        {
            try
            {
                if (__originalMethod == null || !_seen.TryAdd(__originalMethod, true)) return;
                string cls; _owner.TryGetValue(__originalMethod, out cls);
                string line = "hit " + (cls ?? "?") + " -> " + __originalMethod.DeclaringType.Name + "." + __originalMethod.Name;
                Testing.Bot.Trace(line);
                CoopPlugin.Say("[coop] " + line);
            }
            catch (Exception) { }
        }
    }
}
