using System;
using System.Reflection;
using HarmonyLib;
using TH20;

namespace TwoPointCoop.Mod.Probes
{
    /// <summary>Shared helpers for the log-only probes. Everything here swallows exceptions.</summary>
    internal static class P
    {
        public static void Hit(string probe, Func<string> detail)
        {
            try
            {
                string d; try { d = detail(); } catch (Exception ex) { d = "(detail failed: " + ex.GetType().Name + ")"; }
                Log.Write("PROBE " + probe + " " + d);
            }
            catch (Exception) { }
        }

        public static string Bal() { try { var f = Game.FinanceManager; return f == null ? "?" : f.Balance.ToString(); } catch (Exception) { return "?"; } }

        public static string Room(Room r) { try { return r == null ? "null" : "Room#" + r.ID + "(" + r.Definition.GetSanitizedName() + ")"; } catch (Exception) { return "Room(?)"; } }

        public static string Str(object o) { try { return o == null ? "null" : o.ToString(); } catch (Exception) { return "?"; } }

        /// <summary>Reads a public/private instance field or property by name, for private nested types we cannot name.</summary>
        public static object Member(object o, string name)
        {
            if (o == null) return null;
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type t = o.GetType();
            FieldInfo f = t.GetField(name, F); if (f != null) return f.GetValue(o);
            PropertyInfo p = t.GetProperty(name, F); return p == null ? null : p.GetValue(o, null);
        }

        /// <summary>The one method with this name on the type (any visibility), or the overload with these parameter types.</summary>
        public static MethodBase Find(Type t, string name, Type[] args = null)
        {
            MethodBase m = args == null ? AccessTools.Method(t, name) : AccessTools.Method(t, name, args);
            if (m == null) throw new MissingMethodException(t.FullName + "." + name);
            return m;
        }
    }
}
