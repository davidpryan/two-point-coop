// Cloud-side check of the mod's string-named reflection lookups against the real game assemblies.
// Scans src/Mod/**/*.cs for Refl.*/P.Find/P.Member/AccessTools.*/GetField/GetMethod/GetProperty/SetPublic lookups, resolves the receiver
// type (declared type in the same file, enclosing patch class's target, or tools/reflect-check/hints.txt), then checks the member exists,
// is the kind the code assumes (field vs property, static vs instance), that casts/assigned values fit the member's type and that
// call argument counts fit. AccessTools lookups are run through the REAL 0Harmony.dll. Nothing of the game runs; nothing is copied.
// Not part of the mod. See run.sh and docs/MOD.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

static class ReflectCheck
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    static Assembly harmonyAsm; static Type accessTools;
    static readonly List<Assembly> gameAsms = new List<Assembly>();
    static Dictionary<string, List<Type>> byName = new Dictionary<string, List<Type>>(), byFull = new Dictionary<string, List<Type>>();
    static int ok, fail, warn, unres;
    static readonly List<string> unresolved = new List<string>();
    static readonly List<string[]> hints = new List<string[]>();
    static readonly SortedDictionary<string, string> used = new SortedDictionary<string, string>(StringComparer.Ordinal);   // members that resolved, for tools/fingerprint

    // Remembers a resolved game member (kind M/F/P, tokens) so tools/fingerprint can hash it. Ignores members of other assemblies.
    static void Rec(MemberInfo mi) { try { Rec2(mi); } catch (Exception) { /* type of a field cannot load without its Steam/EOS dependency: skipped */ } }
    static void Rec2(MemberInfo mi)
    {
        if (mi == null || mi.DeclaringType == null) return;
        string asm = mi.DeclaringType.Assembly.GetName().Name; if (!gameAsms.Any(g => g.GetName().Name == asm)) return;
        string kind = mi is FieldInfo ? "F" : mi is PropertyInfo ? "P" : "M";
        string id = "R:" + mi.DeclaringType.FullName + "::" + mi.Name;
        if (kind == "M") id += "(" + string.Join(",", ((MethodBase)mi).GetParameters().Select(x => x.ParameterType.FullName ?? x.ParameterType.Name).ToArray()) + ")";
        used[id] = kind + "\t" + id + "\t" + asm + "\t" + (kind == "P" ? mi.DeclaringType.MetadataToken : 0).ToString("x8") + "\t" + mi.MetadataToken.ToString("x8") + "\t" + mi.Name;
    }

    static int Main(string[] args)
    {
        if (args.Length < 4) { Console.WriteLine("usage: reflect-check.exe <Managed folder> <src/Mod> <hints.txt> <0Harmony.dll>"); return 2; }
        string managed = args[0], srcDir = args[1], hintFile = args[2], harmony = Path.GetFullPath(args[3]);
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string n = new AssemblyName(e.Name).Name;
            if (n == "0Harmony") return File.Exists(harmony) ? Assembly.LoadFrom(harmony) : null;
            string p = Path.Combine(managed, n + ".dll");
            return File.Exists(p) ? Assembly.LoadFrom(p) : null;
        };
        harmonyAsm = Assembly.LoadFrom(harmony); accessTools = harmonyAsm.GetType("HarmonyLib.AccessTools");
        foreach (string dll in new[] { "Assembly-CSharp", "Assembly-CSharp-firstpass", "UnityEngine.CoreModule", "com.rlabrecque.steamworks.net", "Unity.TextMeshPro", "UnityEngine.UI" })
        {
            string p = Path.Combine(managed, dll + ".dll"); if (!File.Exists(p)) continue;
            Assembly a = Assembly.LoadFrom(p); gameAsms.Add(a);
            Type[] ts; try { ts = a.GetTypes(); } catch (ReflectionTypeLoadException ex) { ts = ex.Types.Where(t => t != null).ToArray(); }
            foreach (Type t in ts)
            {
                if (t.IsNested) continue;
                Add(byName, t.Name, t); Add(byFull, t.FullName, t);
            }
        }
        foreach (string l in File.ReadAllLines(hintFile))
        {
            if (l.Trim().Length == 0 || l.StartsWith("#")) continue;
            string[] p = l.Split('|').Select(x => x.Trim()).ToArray(); if (p.Length == 3) hints.Add(p);
        }
        Console.WriteLine("reflect-check: game assemblies " + string.Join(", ", gameAsms.Select(a => a.GetName().Name).ToArray()));
        foreach (string f in Directory.GetFiles(srcDir, "*.cs", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal)) ScanFile(f, srcDir);

        Console.WriteLine();
        if (unresolved.Count > 0)
        {
            Console.WriteLine("NOT VERIFIED STATICALLY (" + unresolved.Count + "): add a hints.txt entry if the type is knowable");
            foreach (string u in unresolved) Console.WriteLine("  ?? " + u);
        }
        if (args.Length > 4) File.WriteAllLines(args[4], used.Values.ToArray());
        Console.WriteLine("reflect-check: " + ok + " ok, " + warn + " warn, " + fail + " FAIL, " + unres + " not verified");
        return fail > 0 ? 1 : 0;
    }

    static void Add(Dictionary<string, List<Type>> d, string k, Type t) { List<Type> l; if (!d.TryGetValue(k, out l)) d[k] = l = new List<Type>(); l.Add(t); }

    // ------------------------------------------------------------------ reporting
    static void Ok(string site, string msg) { ok++; Console.WriteLine("ok    " + site + " " + msg); }
    static void Fail(string site, string msg) { fail++; Console.WriteLine("FAIL  " + site + " " + msg); }
    static void Warn(string site, string msg) { warn++; Console.WriteLine("warn  " + site + " " + msg); }
    static void Unres(string site, string msg) { unres++; unresolved.Add(site + " " + msg); }

    // ------------------------------------------------------------------ type resolution
    static string Strip(string t) { t = t.Trim(); int i = t.IndexOf('<'); return t; }
    static readonly Dictionary<string, Type> Prims = new Dictionary<string, Type> {
        {"int",typeof(int)},{"float",typeof(float)},{"bool",typeof(bool)},{"string",typeof(string)},{"long",typeof(long)},{"double",typeof(double)},
        {"byte",typeof(byte)},{"short",typeof(short)},{"uint",typeof(uint)},{"object",typeof(object)},{"char",typeof(char)}};

    /// <summary>Resolves a C#-source type name ("Room", "TH20.Room", "Character.Sex", "float[]", "List&lt;X&gt;") to a Type, or null.</summary>
    static Type ResolveName(string n)
    {
        n = n.Trim(); Type p;
        if (Prims.TryGetValue(n, out p)) return p;
        if (n.EndsWith("[]")) { Type e = ResolveName(n.Substring(0, n.Length - 2)); return e == null ? null : e.MakeArrayType(); }
        int lt = n.IndexOf('<');
        if (lt > 0 && n.EndsWith(">"))
        {
            string head = n.Substring(0, lt), inner = n.Substring(lt + 1, n.Length - lt - 2);
            var argTs = SplitTop(inner).Select(ResolveName).ToList(); if (argTs.Any(a => a == null)) return null;
            Type g = head == "List" ? typeof(List<>) : head == "Dictionary" ? typeof(Dictionary<,>) : ResolveName(head + "`" + argTs.Count);
            return g == null ? null : g.MakeGenericType(argTs.ToArray());
        }
        List<Type> l;
        if (byFull.TryGetValue(n, out l)) return l[0];
        if (n.StartsWith("System.")) { Type st = typeof(object).Assembly.GetType(n) ?? typeof(List<>).Assembly.GetType(n); if (st != null) return st; }
        string[] parts = n.Split('.');
        if (parts.Length > 1)   // Outer.Nested or Namespace.Type
        {
            Type outer = ResolveName(parts[0]);
            if (outer == null && byFull.TryGetValue(string.Join(".", parts.Take(parts.Length - 1).ToArray()), out l)) outer = l[0];
            if (outer != null) { Type nested = outer.GetNestedType(parts[parts.Length - 1], BindingFlags.Public | BindingFlags.NonPublic); if (nested != null) return nested; }
            return ResolveName(parts[parts.Length - 1]);
        }
        if (byName.TryGetValue(n, out l)) return l.FirstOrDefault(t => t.Namespace == "TH20") ?? l[0];
        var sys = new[] { typeof(List<>).Assembly, typeof(Uri).Assembly };
        foreach (Assembly a in sys) { Type t = a.GetType(n) ?? a.GetType("System.Collections.Generic." + n) ?? a.GetType("System." + n); if (t != null) return t; }
        return null;
    }

    static List<string> SplitTop(string s)
    {
        var r = new List<string>(); int depth = 0, last = 0; bool str = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"' && (i == 0 || s[i - 1] != '\\')) str = !str;
            if (str) continue;
            if (c == '(' || c == '<' || c == '[' || c == '{') depth++; else if (c == ')' || c == '>' || c == ']' || c == '}') depth--;
            else if (c == ',' && depth == 0) { r.Add(s.Substring(last, i - last).Trim()); last = i + 1; }
        }
        if (s.Substring(last).Trim().Length > 0) r.Add(s.Substring(last).Trim());
        return r;
    }

    static Type ResolveHintType(string spec)
    {
        int c = spec.IndexOf(':');
        if (c < 0) return ResolveName(spec);
        string kind = spec.Substring(0, c), rest = spec.Substring(c + 1);
        if (kind == "field" || kind == "prop")
        {
            int dot = rest.LastIndexOf('.'); Type t = ResolveName(rest.Substring(0, dot)); if (t == null) return null;
            string mn = rest.Substring(dot + 1);
            for (Type b = t; b != null; b = b.BaseType)
            {
                if (kind == "field") { var f = b.GetField(mn, All); if (f != null) return f.FieldType; }
                else { var p = b.GetProperty(mn, All); if (p != null) return p.PropertyType; }
            }
            return null;
        }
        if (kind == "param")
        {
            int hash = rest.LastIndexOf('#'); int idx = int.Parse(rest.Substring(hash + 1)); string tm = rest.Substring(0, hash);
            int dot = tm.LastIndexOf('.'); Type t = ResolveName(tm.Substring(0, dot)); if (t == null) return null;
            MethodInfo m = t.GetMethods(All).FirstOrDefault(x => x.Name == tm.Substring(dot + 1)); return m == null ? null : m.GetParameters()[idx].ParameterType;
        }
        return null;
    }

    static string CsName(Type t)
    {
        foreach (var kv in Prims) if (kv.Value == t) return kv.Key;
        if (t.IsArray) return CsName(t.GetElementType()) + "[]";
        if (t.IsGenericType) { string n = t.Name.Substring(0, t.Name.IndexOf('`')); return n + "<" + string.Join(", ", t.GetGenericArguments().Select(CsName).ToArray()) + ">"; }
        return t.IsNested ? CsName(t.DeclaringType) + "." + t.Name : t.Name;
    }

    // ------------------------------------------------------------------ scanning
    sealed class Ctx { public string File, Text; public string[] Lines; public List<int> Starts = new List<int>(); }
    static string Rel(string f, string root) { return "src/Mod/" + f.Substring(root.TrimEnd('/').Length + 1); }

    static int LineOf(Ctx c, int pos) { int i = c.Starts.BinarySearch(pos); return (i >= 0 ? i : ~i - 1) + 1; }

    static void ScanFile(string path, string root)
    {
        string raw = File.ReadAllText(path);
        // blank out comments (same length so positions and line numbers stay valid), keep strings
        string text = Regex.Replace(raw, @"//[^\n]*|/\*.*?\*/", m => Regex.Replace(m.Value, @"[^\n]", " "), RegexOptions.Singleline);
        var c = new Ctx { File = Rel(path, root), Text = text };
        c.Starts.Add(0); for (int i = 0; i < text.Length; i++) if (text[i] == '\n') c.Starts.Add(i + 1);
        c.Lines = text.Split('\n');

        // 1. P.Find(typeof(X), "name"[, types]) and AccessTools.Method/Field/Property*(typeof(X), "name"[, types])
        foreach (Match m in Regex.Matches(text, @"\b(P|ProbeUtil|AccessTools)\.(Find|Method|Field|Property|PropertyGetter|PropertySetter)\(\s*typeof\((\w+)\)\s*,\s*""(\w+)""\s*(?:,\s*(Type\.EmptyTypes|new\s*(?:Type)?\s*\[\s*(?:0)?\s*\]\s*(?:\{([^}]*)\})?))?"))
            AccessToolsSite(c, m);
        // 2. AccessTools.TypeByName("X")
        foreach (Match m in Regex.Matches(text, @"AccessTools\.TypeByName\(\s*""([\w.]+)""\s*\)"))
        {
            string site = c.File + ":" + LineOf(c, m.Index);
            Type t = CallAT("TypeByName", m.Groups[1].Value) as Type;
            if (t == null) Fail(site, "AccessTools.TypeByName(\"" + m.Groups[1].Value + "\") returns null"); else Ok(site, "type " + t.FullName);
        }
        // 3. SecondInstance.Patch(harmony, log, "Type", "method", ...)
        foreach (Match m in Regex.Matches(text, @"\bPatch\(\s*harmony\s*,\s*log\s*,\s*""([\w.]+)""\s*,\s*""(\w+)"""))
        {
            string site = c.File + ":" + LineOf(c, m.Index);
            Type t = CallAT("TypeByName", m.Groups[1].Value) as Type;
            if (t == null) { Fail(site, "type " + m.Groups[1].Value + " not found"); continue; }
            MethodBase mb = null; try { mb = CallAT("Method", t, m.Groups[2].Value) as MethodBase; } catch (Exception ex) { Fail(site, ex.Message); continue; }
            if (mb == null) Fail(site, t.FullName + "." + m.Groups[2].Value + " not found"); else { Rec(mb); Ok(site, "method " + Sig(mb)); }
        }
        // 4. Refl.Get/Set/TryGet/SetProp(recv, "name"...), P.Member(recv, "name"), SetPublic(recv, "name", value), Refl.Call(recv, "name", args...)
        foreach (Match m in Regex.Matches(text, @"\b(Refl\.(?:Get|Set|TryGet<\w+>|SetProp|Call)|P\.Member|SetPublic)\(\s*([\w.\[\]]+(?:\(\))?)\s*,\s*""(\w+)""")) MemberSite(c, m);
        // 5. recv.GetType().GetProperty/GetField("name")  and typeof(X).GetMethod/GetField/GetProperty("name", flags)
        foreach (Match m in Regex.Matches(text, @"\b(\w+)\.GetType\(\)\s*\.(GetProperty|GetField)\(\s*""(\w+)""\s*\)")) ReflectSite(c, m, m.Groups[1].Value, null, m.Groups[2].Value, m.Groups[3].Value, "Instance|Public|NonPublic|Static");
        foreach (Match m in Regex.Matches(text, @"typeof\((\w+)\)\.(GetMethod|GetField|GetProperty)\(\s*""(\w+)""\s*,\s*([^;]*?)\)\s*;"))
            ReflectSite(c, m, null, m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value);
        // 6. Refl.Prop(o.GetType(), "GetInstance"/"GetID") on SharedInstance<>, and dynamic lookups we cannot resolve
        foreach (Match m in Regex.Matches(text, @"Refl\.Prop\(\s*o\.GetType\(\)\s*,\s*""(\w+)""\s*\)"))
        {
            string site = c.File + ":" + LineOf(c, m.Index);
            Type si = ResolveName("SharedInstance`1");
            if (si == null) { Unres(site, "SharedInstance<> not found"); continue; }
            PropertyInfo p = FindProp(si, m.Groups[1].Value);
            if (p == null) Fail(site, "SharedInstance<>." + m.Groups[1].Value + " property not found"); else { Rec(p); Ok(site, "SharedInstance<>." + p.Name + " : " + CsName(p.PropertyType)); }
        }
        foreach (Match m in Regex.Matches(text, @"Assembly\.GetType\(\s*[^""\n)][^)\n]*\)"))
            Unres(c.File + ":" + LineOf(c, m.Index), "runtime-string type lookup " + m.Value.Trim() + " (value comes from a network action)");
        foreach (Match m in Regex.Matches(text, @"AccessTools\.(Method|Field|Property\w*)\(\s*(?!typeof)[^)\n]*\)"))
            if (!m.Value.Contains("name") || c.File.EndsWith("ProbeUtil.cs") == false) { }
        foreach (Match m in Regex.Matches(text, @"\b(?:t|\w+Type)\.GetField\(\s*name\b|\bGetField\(\s*(?:name|n|field)\b|GetProperty\(\s*(?:name|n)\b"))
            Unres(c.File + ":" + LineOf(c, m.Index), "generic helper looks up a member by a variable name (callers are checked individually)");
    }

    // ------------------------------------------------------------------ site checks
    static object CallAT(string name, params object[] a)
    {
        foreach (MethodInfo m in accessTools.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(x => x.Name == name))
        {
            ParameterInfo[] ps = m.GetParameters();
            if (ps.Length < a.Length) continue;
            var full = new object[ps.Length]; bool good = true;
            for (int i = 0; i < ps.Length; i++)
            {
                if (i < a.Length) { if (a[i] != null && !ps[i].ParameterType.IsInstanceOfType(a[i])) { good = false; break; } full[i] = a[i]; }
                else if (ps[i].IsOptional) full[i] = ps[i].DefaultValue; else { good = false; break; }
            }
            if (!good) continue;
            try { return m.Invoke(null, full); } catch (TargetInvocationException ex) { throw ex.InnerException; }
        }
        throw new MissingMethodException("AccessTools." + name + " overload not found in 0Harmony.dll");
    }

    static string Sig(MethodBase m) { return CsName(m.DeclaringType) + "." + m.Name + "(" + string.Join(", ", m.GetParameters().Select(p => CsName(p.ParameterType)).ToArray()) + ")" + (m.IsStatic ? " static" : "") + (m.IsPublic ? "" : " nonpublic"); }

    static void AccessToolsSite(Ctx c, Match m)
    {
        string site = c.File + ":" + LineOf(c, m.Index), kind = m.Groups[2].Value, tn = m.Groups[3].Value, name = m.Groups[4].Value;
        Type t = ResolveName(tn); if (t == null) { Fail(site, "type " + tn + " not found"); return; }
        string tl = m.Groups[5].Success ? m.Groups[5].Value : null;
        Type[] ptypes = null;
        if (tl != null)
        {
            if (tl == "Type.EmptyTypes") ptypes = Type.EmptyTypes;
            else
            {
                var l = new List<Type>(); string inner = m.Groups[6].Success ? m.Groups[6].Value : "";
                foreach (string part in SplitTop(inner)) { Match tm = Regex.Match(part, @"^typeof\((.+)\)$"); Type pt = tm.Success ? ResolveName(tm.Groups[1].Value) : null; if (pt == null) { Fail(site, "parameter type '" + part + "' unresolved"); return; } l.Add(pt); }
                ptypes = l.ToArray();
            }
        }
        try
        {
            object r;
            switch (kind)
            {
                case "Find": case "Method": r = ptypes == null ? CallAT("Method", t, name) : CallAT("Method", t, name, ptypes); break;
                case "Field": r = CallAT("Field", t, name); break;
                case "Property": r = CallAT("Property", t, name); break;
                case "PropertyGetter": r = CallAT("PropertyGetter", t, name); break;
                default: r = CallAT("PropertySetter", t, name); break;
            }
            if (r == null) { Fail(site, CsName(t) + "." + name + (ptypes == null ? "" : "(" + string.Join(", ", ptypes.Select(CsName).ToArray()) + ")") + " not found (AccessTools." + (kind == "Find" ? "Method" : kind) + " returned null)"); return; }
            string desc = r is MethodBase ? Sig((MethodBase)r) : r is FieldInfo ? "field " + CsName(((FieldInfo)r).FieldType) : "property " + CsName(((PropertyInfo)r).PropertyType);
            if (r is MethodBase && ptypes == null)
            {
                int n = t.GetMethods(All).Count(x => x.Name == name);
                if (n > 1) { Warn(site, CsName(t) + "." + name + " has " + n + " overloads; AccessTools picked " + Sig((MethodBase)r) + " (fine only if intended)"); return; }
            }
            Rec((MemberInfo)r); Ok(site, desc);
        }
        catch (Exception ex) { Fail(site, CsName(t) + "." + name + ": " + ex.GetType().Name + ": " + ex.Message.Split('\n')[0]); }
    }

    static FieldInfo FindField(Type t, string n) { for (Type b = t; b != null; b = b.BaseType) { var f = b.GetField(n, All); if (f != null) return f; } return null; }
    static PropertyInfo FindProp(Type t, string n) { for (Type b = t; b != null; b = b.BaseType) { var p = b.GetProperty(n, All); if (p != null) return p; } return null; }
    static List<MethodInfo> FindMethods(Type t, string n) { var l = new List<MethodInfo>(); for (Type b = t; b != null; b = b.BaseType) l.AddRange(b.GetMethods(All).Where(x => x.Name == n)); return l; }

    // enclosing patch class's target type, from the nearest preceding "TargetMethod() { return ...typeof(X)"
    static string EnclosingTarget(Ctx c, int pos)
    {
        string best = null;
        foreach (Match m in Regex.Matches(c.Text, @"TargetMethod\(\)\s*\{?\s*return\s+[\w.]+\(\s*typeof\((\w+)\)")) { if (m.Index < pos) best = m.Groups[1].Value; else break; }
        return best;
    }

    static string DeclaredType(Ctx c, int pos, string ident)
    {
        // nearest preceding declaration "Type ident =" / "Type ident;" / ", ident =" (inherits the statement's type) / "(Type ident"
        string best = null; int bestPos = -1;
        foreach (Match m in Regex.Matches(c.Text, @"(?<![\w.])(?:const\s+|readonly\s+)?([A-Za-z_][\w<>\[\],.]*)\s+" + Regex.Escape(ident) + @"\s*(?==|;|,|\)|in\b)"))
        {
            if (m.Index > pos) break; string ty = m.Groups[1].Value;
            if (ty == "return" || ty == "else" || ty == "new" || ty == "out" && false) continue;
            string resolved = ty;
            if (ty == "var")
            {
                Match init = Regex.Match(c.Text.Substring(m.Index + m.Length), @"^\s*=\s*(?:\((\w[\w<>\[\],.]*)\)\s*[\w.]|new\s+([\w<>\[\],.]+)\s*[({\[])");
                resolved = init.Success ? (init.Groups[1].Success ? init.Groups[1].Value : init.Groups[2].Value) : null;
            }
            if (resolved != null) { best = resolved; bestPos = m.Index; }
        }
        // later names in "float a = x, b = y;"
        foreach (Match m in Regex.Matches(c.Text, @"\b(int|float|bool|string|long|double)\s+\w+\s*=[^;]*?,\s*" + Regex.Escape(ident) + @"\s*=[^;]*;"))
            if (m.Index < pos && m.Index > bestPos) { best = m.Groups[1].Value; bestPos = m.Index; }
        return best;
    }

    static List<Type> ReceiverTypes(Ctx c, int pos, string expr, out string how)
    {
        how = null;
        string file = Path.GetFileName(c.File);
        foreach (string[] h in hints) if (h[0] == file && h[1] == expr)
        {
            var ts = new List<Type>();
            foreach (string spec in h[2].Split(',')) { Type t = ResolveHintType(spec.Trim()); if (t == null) { how = "hint '" + spec + "' does not resolve (hints.txt out of date?)"; return null; } ts.Add(t); }
            how = "hint"; return ts;
        }
        if (expr == "__instance") { string tn = EnclosingTarget(c, pos); Type t = tn == null ? null : ResolveName(tn); if (t != null) { how = "patch target"; return new List<Type> { t }; } }
        if (Regex.IsMatch(expr, @"^\w+$")) { string d = DeclaredType(c, pos, expr); if (d != null) { Type t = ResolveName(d); if (t != null) { how = "declared"; return new List<Type> { t }; } } }
        return null;
    }

    static Type ValueType(Ctx c, int pos, string argExpr)
    {
        argExpr = argExpr.Trim(); Match m;
        if ((m = Regex.Match(argExpr, @"^\(([\w<>\[\],.]+)\)\s*\S")).Success) return ResolveName(m.Groups[1].Value);
        if (Regex.IsMatch(argExpr, @"^Inv\.I\(")) return typeof(int);
        if (Regex.IsMatch(argExpr, @"^Inv\.F\(")) return typeof(float);
        if ((m = Regex.Match(argExpr, @"^new\s+([\w<>\[\],.]+)\s*[({\[]")).Success) return ResolveName(m.Groups[1].Value);
        if (Regex.IsMatch(argExpr, @"^-?\d+$")) return typeof(int);
        if (Regex.IsMatch(argExpr, @"^-?\d+\.\d+f$")) return typeof(float);
        if (Regex.IsMatch(argExpr, @"^(true|false)$")) return typeof(bool);
        string file = Path.GetFileName(c.File);
        foreach (string[] h in hints) if (h[0] == file && h[1] == argExpr) return ResolveHintType(h[2]);
        if (Regex.IsMatch(argExpr, @"^\w+$")) { string d = DeclaredType(c, pos, argExpr); Type dt = d == null ? null : ResolveName(d); return dt == typeof(object) ? null : dt; }
        return null;
    }

    static int MatchParen(string s, int open) { int d = 0; bool str = false; for (int i = open; i < s.Length; i++) { char ch = s[i]; if (ch == '"' && s[i - 1] != '\\') str = !str; if (str) continue; if (ch == '(') d++; else if (ch == ')' && --d == 0) return i; } return -1; }

    static bool CastOk(Type member, Type cast)
    {
        if (member == cast) return true;
        if (member.IsValueType || cast.IsValueType) return member.IsEnum && Enum.GetUnderlyingType(member) == cast && false;
        return cast.IsAssignableFrom(member) || member.IsAssignableFrom(cast);
    }

    static void MemberSite(Ctx c, Match m)
    {
        string fn = m.Groups[1].Value, recv = m.Groups[2].Value, name = m.Groups[3].Value;
        int line = LineOf(c, m.Index); string site = c.File + ":" + line;
        if (c.File.EndsWith("Bridge/BridgeUtil.cs") && recv != "tm") { }
        string how; List<Type> types = ReceiverTypes(c, m.Index, recv, out how);
        if (types == null) { Unres(site, fn + "(" + recv + ", \"" + name + "\")" + (how != null ? " " + how : " receiver type unknown")); return; }
        int open = m.Index + m.Value.IndexOf('(') ; int close = MatchParen(c.Text, open);
        string argText = close > 0 ? c.Text.Substring(m.Index + m.Length, close - (m.Index + m.Length)) : "";
        List<string> rest = SplitTop(argText.TrimStart(',', ' '));
        bool isCall = fn == "Refl.Call", isProp = fn == "Refl.SetProp", isMember = fn == "P.Member", isSet = fn == "Refl.Set" || fn == "Refl.SetProp" || fn == "SetPublic";
        if (types.Count > 1)
        {
            // the runtime object is one of several types (hint): fail only when none has the member, note the ones that lack it
            var lacking = types.Where(t => FindField(t, name) == null && FindProp(t, name) == null && FindMethods(t, name).Count == 0).ToList();
            if (lacking.Count == types.Count) { Fail(site, name + " found on none of " + string.Join(", ", types.Select(CsName).ToArray())); return; }
            if (lacking.Count > 0) { Console.WriteLine("note  " + site + " " + name + " is not on " + string.Join(", ", lacking.Select(CsName).ToArray()) + " (fine if the code only reaches it for the other type)"); types = types.Except(lacking).ToList(); }
        }
        foreach (Type t in types)
        {
            string who = CsName(t) + "." + name + " [" + how + "]";
            if (isCall)
            {
                List<MethodInfo> ms = FindMethods(t, name);
                if (ms.Count == 0) { Fail(site, who + ": no such method"); continue; }
                int argc = rest.Count;
                var fits = ms.Where(x => x.GetParameters().Length == argc).ToList();
                if (fits.Count == 0) { Fail(site, who + ": no overload takes " + argc + " argument(s); has " + string.Join(" | ", ms.Select(Sig).ToArray())); continue; }
                var typed = fits.Where(x => { var ps = x.GetParameters(); for (int i = 0; i < ps.Length; i++) { Type vt = ValueType(c, m.Index, rest[i]); if (vt != null && !ps[i].ParameterType.IsAssignableFrom(vt)) return false; } return true; }).ToList();
                if (typed.Count == 0) Fail(site, who + ": argument types do not fit " + string.Join(" | ", fits.Select(Sig).ToArray()));
                else { Rec(typed[0]); Ok(site, "Refl.Call -> " + Sig(typed[0])); }
                continue;
            }
            FieldInfo f = isProp ? null : FindField(t, name); PropertyInfo p = null;
            if (f == null && (isProp || isMember)) p = FindProp(t, name);
            if (f == null && p == null)
            {
                bool otherKind = isProp ? FindField(t, name) != null : FindProp(t, name) != null;
                Fail(site, who + ": no such " + (isProp ? "property" : isMember ? "field/property" : "field") + (otherKind ? " (exists as the other kind: Refl." + (isProp ? "Set" : "SetProp") + " needed)" : ""));
                continue;
            }
            Rec(f != null ? (MemberInfo)f : p);
            Type mt = f != null ? f.FieldType : p.PropertyType;
            string kind = f != null ? "field" : "property"; string detail = kind + " " + CsName(mt) + ((f != null ? f.IsStatic : p.GetGetMethod(true) != null && p.GetGetMethod(true).IsStatic) ? " static" : "");
            if (p != null && isSet && p.GetSetMethod(true) == null) { Fail(site, who + ": property has no setter"); continue; }
            if (p != null && !isSet && p.GetGetMethod(true) == null) { Fail(site, who + ": property has no getter"); continue; }
            // read: look for a cast in front of or an "as" behind
            if (!isSet)
            {
                string before = c.Text.Substring(Math.Max(0, m.Index - 80), Math.Min(80, m.Index)); int nl = before.LastIndexOf('\n'); if (nl >= 0) before = before.Substring(nl + 1);
                Match cm = Regex.Match(before, @"\(\s*([\w<>\[\],.]+)\s*\)\s*(?:\(\s*)?$"); string castTxt = cm.Success ? cm.Groups[1].Value : null;
                if (castTxt == null && close > 0) { Match am = Regex.Match(c.Text.Substring(close + 1, Math.Min(60, c.Text.Length - close - 1)), @"^\s*as\s+([\w<>\[\],.]+)"); if (am.Success) castTxt = am.Groups[1].Value; }
                if (castTxt != null)
                {
                    Type ct = ResolveName(castTxt);
                    if (ct == null) { Warn(site, who + ": " + detail + "; cast to '" + castTxt + "' not resolvable, unchecked"); continue; }
                    if (!CastOk(mt, ct)) { Fail(site, who + ": is a " + CsName(mt) + " but the code casts it to " + CsName(ct)); continue; }
                }
                Ok(site, who + " " + detail + (castTxt != null ? " cast " + castTxt + " ok" : ""));
            }
            else
            {
                int vi = fn == "SetPublic" ? 0 : 0; string val = rest.Count > 0 ? rest[0] : null;
                Type vt = val == null ? null : ValueType(c, m.Index, val);
                if (vt == null) { Ok(site, who + " " + detail + " (assigned value type not inferable: " + (val ?? "?") + ")"); continue; }
                bool fits = vt == mt || (!mt.IsValueType && (vt == null || mt.IsAssignableFrom(vt)));
                if (!fits) Fail(site, who + ": " + detail + " but the value '" + val + "' is " + CsName(vt) + " (SetValue throws ArgumentException on a value-type mismatch)");
                else Ok(site, who + " " + detail + " <- " + CsName(vt));
            }
        }
    }

    static BindingFlags ParseFlags(string s)
    {
        BindingFlags f = 0;
        foreach (string w in new[] { "Instance", "Static", "Public", "NonPublic", "DeclaredOnly" }) if (Regex.IsMatch(s, @"\b" + w + @"\b")) f |= (BindingFlags)Enum.Parse(typeof(BindingFlags), w);
        return f;
    }

    static void ReflectSite(Ctx c, Match m, string recvIdent, string typeName, string fn, string name, string flagsText)
    {
        string site = c.File + ":" + LineOf(c, m.Index);
        List<Type> types; string how = "typeof";
        if (typeName != null) { Type t = ResolveName(typeName); types = t == null ? null : new List<Type> { t }; if (t == null) { Fail(site, "type " + typeName + " not found"); return; } }
        else { types = ReceiverTypes(c, m.Index, recvIdent, out how); if (types == null) { Unres(site, recvIdent + ".GetType()." + fn + "(\"" + name + "\") receiver type unknown"); return; } }
        BindingFlags fl = ParseFlags(flagsText) & ~BindingFlags.DeclaredOnly; if ((fl & (BindingFlags.Instance | BindingFlags.Static)) == 0) fl |= BindingFlags.Instance | BindingFlags.Static;
        if ((fl & (BindingFlags.Public | BindingFlags.NonPublic)) == 0) fl |= BindingFlags.Public;   // Type.GetX default
        foreach (Type t in types)
        {
            string who = CsName(t) + "." + name;
            object r = null;
            try { r = fn == "GetMethod" ? (object)t.GetMethod(name, fl) : fn == "GetField" ? (object)t.GetField(name, fl) : t.GetProperty(name, fl); }
            catch (AmbiguousMatchException) { Warn(site, who + ": ambiguous overloads (needs parameter types)"); continue; }
            if (r == null) { Fail(site, who + ": " + fn + " finds nothing with flags " + fl + (t.GetMember(name, All).Length > 0 ? " (member exists; check the flags)" : "")); continue; }
            Rec((MemberInfo)r);
            if (r is MethodInfo)
            {
                var mi = (MethodInfo)r; Match inv = Regex.Match(c.Text.Substring(m.Index + m.Length, Math.Min(500, c.Text.Length - m.Index - m.Length)), @"\.Invoke\(\s*[^,;]+,\s*new object\[\]\s*\{([^}]*)\}");
                if (inv.Success && SplitTop(inv.Groups[1].Value).Count != mi.GetParameters().Length) { Fail(site, who + ": takes " + mi.GetParameters().Length + " parameter(s) but Invoke passes " + SplitTop(inv.Groups[1].Value).Count + " (" + Sig(mi) + ")"); continue; }
                Ok(site, Sig(mi) + (inv.Success ? " invoke args ok" : ""));
            }
            else Ok(site, who + " [" + how + "] " + (r is FieldInfo ? "field " + CsName(((FieldInfo)r).FieldType) : "property " + CsName(((PropertyInfo)r).PropertyType)));
        }
    }
}
