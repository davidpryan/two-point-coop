// Verifies every Harmony target in our built mod assembly exists in the game's Assembly-CSharp, and writes hooks/hooks-<version>.txt.
// Reflection only: nothing of the game runs and nothing is copied. Not part of the mod. See run.sh.
// A "target" is what a [HarmonyPatch] class's TargetMethod() returns (the same call Harmony makes at load).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

static class HookInventory
{
    static int Main(string[] args)
    {
        if (args.Length < 4) { Console.WriteLine("usage: hook-inventory.exe <mod dll> <Managed folder> <0Harmony.dll> <out file> [game version]"); return 2; }
        string modDll = Path.GetFullPath(args[0]), managed = args[1], harmony = Path.GetFullPath(args[2]), outFile = args[3];
        string version = args.Length > 4 ? args[4] : "?";
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string n = new AssemblyName(e.Name).Name;
            if (n == "0Harmony" || n == "UnityModManager") { string h = n == "0Harmony" ? harmony : Path.Combine(Path.GetDirectoryName(modDll), "ref", "UnityModManager.dll"); return File.Exists(h) ? Assembly.LoadFrom(h) : null; }
            string p = Path.Combine(managed, n + ".dll");
            if (File.Exists(p)) return Assembly.LoadFrom(p);
            // the cloud reference copy holds only what the mod's build needs; a Unity module it lacks (Behavior Designer's Task names
            // UnityEngine.Physics2DModule, so TH20.BTA.DoctorSeePatient failed "VTable setup") comes from the libraries
            // tools/patch-check made up, when that ran. Assembly-CSharp itself is always the real one.
            string made = Path.Combine(Path.Combine(Path.GetDirectoryName(modDll), "patch-check"), Path.Combine("game", n + ".dll"));
            return n.StartsWith("UnityEngine", StringComparison.Ordinal) && File.Exists(made) ? Assembly.LoadFrom(made) : null;
        };
        Assembly harmonyAsm = Assembly.LoadFrom(harmony);
        Assembly game = Assembly.LoadFrom(Path.Combine(managed, "Assembly-CSharp.dll"));
        Assembly mod = Assembly.LoadFrom(modDll);
        Type attr = harmonyAsm.GetType("HarmonyLib.HarmonyPatch");

        var lines = new List<string>(); var targets = new List<string>(); int bad = 0;
        Type[] types; try { types = mod.GetTypes(); } catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
        foreach (Type t in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            if (t.GetCustomAttributes(attr, true).Length == 0) continue;
            MethodInfo tm = t.GetMethod("TargetMethod", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (tm == null) { Console.WriteLine("SKIP " + t.Name + ": no TargetMethod (attribute-declared target not checked)"); continue; }
            try
            {
                MethodBase m = (MethodBase)tm.Invoke(null, null);
                if (m == null) throw new Exception("TargetMethod returned null");
                string sig = m.DeclaringType.FullName + "." + m.Name + "(" + string.Join(";", m.GetParameters().Select(p => p.ParameterType.FullName ?? p.ParameterType.Name).ToArray()) + ")";
                bool inGame = m.DeclaringType.Assembly == game || m.DeclaringType.Assembly.GetName().Name.StartsWith("UnityEngine", StringComparison.Ordinal);   // Unity UI types (GraphicRaycaster) are valid targets too
                lines.Add("H\t" + t.Name + "\t" + sig + "\t" + (m.IsPublic ? "public" : "nonpublic") + "\t" + (m.IsStatic ? "static" : "instance") + (inGame ? "" : "\tNOT-IN-ASSEMBLY-CSHARP"));
                if (!inGame) bad++;
                else targets.Add("M\tH:" + t.Name + "\t" + m.DeclaringType.Assembly.GetName().Name + "\t" + m.DeclaringType.MetadataToken.ToString("x8") + "\t" + m.MetadataToken.ToString("x8") + "\t" + m.Name);   // for tools/fingerprint
                // Harmony binds Prefix/Postfix parameters by name: every non-"__" parameter must exist on the target.
                foreach (string fix in new[] { "Prefix", "Postfix" })
                {
                    MethodInfo fm = t.GetMethod(fix, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (fm == null) continue;
                    foreach (ParameterInfo fp in fm.GetParameters())
                        if (!fp.Name.StartsWith("__") && !m.GetParameters().Any(tp => tp.Name == fp.Name))
                        { bad++; lines.Add("H\t" + t.Name + "\tBAD-PARAM\t" + fix + " parameter '" + fp.Name + "' not on target"); Console.WriteLine("FAIL " + t.Name + ": " + fix + " parameter '" + fp.Name + "' not on target"); }
                }
                Console.WriteLine("ok   " + t.Name + " -> " + sig);
            }
            catch (Exception ex) { Exception e = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex; bad++; lines.Add("H\t" + t.Name + "\tMISSING\t" + e.Message); Console.WriteLine("FAIL " + t.Name + ": " + e.Message); }
        }
        var sb = new StringBuilder();
        sb.AppendLine("# Harmony targets of TwoPointCoop checked against Assembly-CSharp (made by tools/hook-inventory)");
        sb.AppendLine("game\t" + version);
        sb.AppendLine("assembly-mvid\t" + game.ManifestModule.ModuleVersionId);
        foreach (string l in lines) sb.AppendLine(l);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile)));
        File.WriteAllLines(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(modDll)), "hook-inventory", "targets.txt"), targets.ToArray());
        File.WriteAllText(outFile, sb.ToString());
        Console.WriteLine(lines.Count + " targets, " + bad + " problem(s); wrote " + outFile);
        return bad == 0 && lines.Count > 0 ? 0 : 1;
    }
}
