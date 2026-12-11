// Fingerprints the game members the mod depends on (Harmony targets and reflected members), and compares them to a new game build.
// Uses Mono.Cecil only (nothing of the game runs). Output holds signatures and hashes, never game code. See run.sh and docs/RELEASING.md.
//   make    <Managed> <out fingerprints> <version> <targets.txt>...   targets come from hook-inventory / reflect-check
//   check   <fingerprints> <Managed> [report.md]                      missing / signature changed / body changed / unchanged; exit 1 on missing or signature change
//   suggest <fingerprints> <Managed> <report.md>                      likely new targets for entries that are missing or changed (suggests only)
// Targets line: kind(M|F|P) <TAB> id <TAB> assembly <TAB> declaring-type token (hex) <TAB> member token (hex) <TAB> member name
// Fingerprint line: kind <TAB> id <TAB> signature <TAB> ilhash <TAB> instruction count <TAB> sketch (min-hash of the instructions)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

static class Fingerprint
{
    class Fp { public string Kind, Id, Sig, Hash, Sketch; public int N; }
    const int SK = 16;

    static int Main(string[] a)
    {
        try
        {
            if (a.Length >= 5 && a[0] == "make-type") return MakeType(a[1], a[2], a[3], a[4]);   // fixtures: every method of one type in Assembly-CSharp
            if (a.Length >= 5 && a[0] == "make") return Make(a[1], a[2], a[3], a.Skip(4).ToArray());
            if (a.Length >= 3 && a[0] == "check") return Check(a[1], a[2], a.Length > 3 ? a[3] : null);
            if (a.Length >= 4 && a[0] == "suggest") return Suggest(a[1], a[2], a[3]);
        }
        catch (Exception e) { Console.WriteLine("fingerprint: " + e.Message); return 2; }
        Console.WriteLine("usage: fingerprint.exe make|check|suggest ... (see the header of Fingerprint.cs)"); return 2;
    }

    // ---------------------------------------------------------------- assemblies
    static Dictionary<string, ModuleDefinition> mods = new Dictionary<string, ModuleDefinition>();
    static ModuleDefinition Mod(string managed, string asm)
    {
        ModuleDefinition m; if (mods.TryGetValue(managed + "|" + asm, out m)) return m;
        string p = Path.Combine(managed, asm + ".dll");
        m = File.Exists(p) ? ModuleDefinition.ReadModule(p) : null; mods[managed + "|" + asm] = m; return m;
    }

    // ---------------------------------------------------------------- signatures and IL
    static string TypeName(TypeReference t) { return t.FullName; }
    static string MSig(MethodDefinition m) { return m.DeclaringType.FullName + "::" + m.Name + "(" + string.Join(",", m.Parameters.Select(p => TypeName(p.ParameterType)).ToArray()) + ")" + TypeName(m.ReturnType) + (m.IsStatic ? " static" : ""); }
    static string FSig(FieldDefinition f) { return f.DeclaringType.FullName + "::" + f.Name + ":" + TypeName(f.FieldType) + (f.IsStatic ? " static" : ""); }
    static string PSig(PropertyDefinition p) { return p.DeclaringType.FullName + "::" + p.Name + ":" + TypeName(p.PropertyType); }

    static List<string> Instr(MethodDefinition m)
    {
        var l = new List<string>(); if (!m.HasBody) return l;
        var ins = m.Body.Instructions; var idx = new Dictionary<Instruction, int>(); for (int i = 0; i < ins.Count; i++) idx[ins[i]] = i;
        foreach (Instruction i in ins)
        {
            object o = i.Operand; string s;
            if (o == null) s = "";
            else if (o is Instruction) s = "@" + idx[(Instruction)o];
            else if (o is Instruction[]) s = string.Join(",", ((Instruction[])o).Select(x => "@" + idx[x]).ToArray());
            else if (o is MemberReference) s = ((MemberReference)o).FullName;
            else if (o is VariableDefinition) s = "v" + ((VariableDefinition)o).Index;
            else if (o is ParameterDefinition) s = "p" + ((ParameterDefinition)o).Index;
            else s = Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture);
            l.Add(i.OpCode.Name + " " + s);
        }
        return l;
    }
    static string Hex(byte[] b, int n) { return string.Concat(b.Take(n).Select(x => x.ToString("x2")).ToArray()); }
    static string Hash(List<string> ins) { using (var h = SHA1.Create()) return Hex(h.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", ins.ToArray()))), 8); }
    static uint H32(string s, int seed) { uint h = 2166136261u ^ (uint)(seed * 16777619); foreach (char c in s) h = (h ^ c) * 16777619u; return h; }
    // min-hash sketch: SK 16-bit values; equal slots / SK estimates the Jaccard similarity of the instruction sets
    static string Sketch(List<string> ins)
    {
        if (ins.Count == 0) return "-";
        var sb = new StringBuilder();
        for (int k = 0; k < SK; k++) { uint mn = uint.MaxValue; foreach (string s in ins) { uint h = H32(s, k + 1); if (h < mn) mn = h; } sb.Append((mn & 0xffff).ToString("x4")); }
        return sb.ToString();
    }
    static double Sim(string a, string b) { if (a == "-" || b == "-" || a.Length != b.Length) return 0; int eq = 0; for (int i = 0; i < a.Length; i += 4) if (string.CompareOrdinal(a, i, b, i, 4) == 0) eq++; return eq / (double)(a.Length / 4); }

    static Fp FpOf(MethodDefinition m) { var ins = Instr(m); return new Fp { Kind = "M", Sig = MSig(m), Hash = m.HasBody ? Hash(ins) : "-", N = ins.Count, Sketch = Sketch(ins) }; }

    // ---------------------------------------------------------------- make
    static int Make(string managed, string outFile, string version, string[] targetFiles)
    {
        var res = new SortedDictionary<string, Fp>(StringComparer.Ordinal); int bad = 0;
        foreach (string tf in targetFiles)
            foreach (string line in File.ReadAllLines(tf))
            {
                string[] p = line.Split('\t'); if (p.Length < 6) continue;
                ModuleDefinition md = Mod(managed, p[2]); if (md == null) { Console.WriteLine("no assembly " + p[2] + " for " + p[1]); bad++; continue; }
                try
                {
                    Fp f; object tok = md.LookupToken(new MetadataToken(Convert.ToUInt32(p[4], 16)));
                    if (p[0] == "M") f = FpOf((MethodDefinition)tok);
                    else if (p[0] == "F") { var fd = (FieldDefinition)tok; f = new Fp { Kind = "F", Sig = FSig(fd), Hash = "-", N = 0, Sketch = "-" }; }
                    else { var td = (TypeDefinition)md.LookupToken(new MetadataToken(Convert.ToUInt32(p[3], 16))); var pd = td.Properties.First(x => x.Name == p[5]); f = new Fp { Kind = "P", Sig = PSig(pd), Hash = "-", N = 0, Sketch = "-" }; }
                    f.Id = p[1]; res[f.Kind + " " + f.Id] = f;
                }
                catch (Exception e) { Console.WriteLine("cannot fingerprint " + p[1] + ": " + e.Message); bad++; }
            }
        var sb = new StringBuilder();
        sb.AppendLine("# Fingerprints (signature + normalised-IL hash) of the game members the mod uses (made by tools/fingerprint; no game code)");
        sb.AppendLine("game\t" + version);
        foreach (Fp f in res.Values) sb.AppendLine(f.Kind + "\t" + f.Id + "\t" + f.Sig + "\t" + f.Hash + "\t" + f.N + "\t" + f.Sketch);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile)));
        File.WriteAllText(outFile, sb.ToString());
        Console.WriteLine(res.Count + " fingerprints, " + bad + " problem(s); wrote " + outFile);
        return bad == 0 && res.Count > 0 ? 0 : 1;
    }

    static int MakeType(string managed, string outFile, string version, string typeName)
    {
        var td = Mod(managed, "Assembly-CSharp").GetTypes().First(t => t.FullName == typeName);
        var sb = new StringBuilder(); sb.AppendLine("game\t" + version);
        foreach (var m in td.Methods.Where(x => !x.IsConstructor)) { Fp f = FpOf(m); sb.AppendLine("M\tT:" + m.Name + "\t" + f.Sig + "\t" + f.Hash + "\t" + f.N + "\t" + f.Sketch); }
        File.WriteAllText(outFile, sb.ToString()); return 0;
    }

    // ---------------------------------------------------------------- reading
    static List<Fp> Read(string file, out string version)
    {
        version = "?"; var l = new List<Fp>();
        foreach (string line in File.ReadAllLines(file))
        {
            if (line.StartsWith("#") || line.Trim().Length == 0) continue;
            string[] p = line.Split('\t');
            if (p[0] == "game") { version = p[1]; continue; }
            if (p.Length < 6) continue;
            l.Add(new Fp { Kind = p[0], Id = p[1], Sig = p[2], Hash = p[3], N = int.Parse(p[4]), Sketch = p[5] });
        }
        return l;
    }
    // "Decl.Type::Name(P1,P2)Ret static" -> parts
    static void Split(string sig, out string type, out string name, out string rest)
    {
        int i = sig.IndexOf("::"); type = sig.Substring(0, i); string r = sig.Substring(i + 2);
        int j = r.IndexOfAny(new[] { '(', ':' }); name = r.Substring(0, j); rest = r.Substring(j);
    }
    static string Params(string rest) { return rest.StartsWith("(") ? rest.Substring(0, rest.LastIndexOf(')') + 1) : ""; }

    static IEnumerable<TypeDefinition> AllTypes(ModuleDefinition m) { var st = new Stack<TypeDefinition>(m.Types); while (st.Count > 0) { var t = st.Pop(); yield return t; foreach (var n in t.NestedTypes) st.Push(n); } }

    class Result { public Fp Fp; public string Status; public string Note; public MethodDefinition Now; }

    static string AsmOfFp(Fp f) { return "Assembly-CSharp"; }

    static List<Result> Compare(List<Fp> fps, string managed)
    {
        var res = new List<Result>();
        var cache = new Dictionary<string, Dictionary<string, TypeDefinition>>();
        foreach (Fp f in fps)
        {
            string type, name, rest; Split(f.Sig, out type, out name, out rest);
            TypeDefinition td = FindType(managed, type, cache);
            var r = new Result { Fp = f };
            if (td == null) { r.Status = "missing"; r.Note = "type " + type + " not found"; res.Add(r); continue; }
            if (f.Kind == "M")
            {
                var same = td.Methods.Where(m => m.Name == name).ToList();
                var exact = same.FirstOrDefault(m => MSig(m) == f.Sig);
                if (exact != null) { r.Now = exact; r.Status = f.Hash == FpOf(exact).Hash ? "unchanged" : "body changed"; }
                else if (same.Count > 0) { r.Status = "signature changed"; r.Note = "now " + string.Join(" | ", same.Select(m => MSig(m).Substring(type.Length + 2)).ToArray()); }
                else { r.Status = "missing"; r.Note = "no method " + name + " on " + type; }
            }
            else if (f.Kind == "F")
            {
                var fd = td.Fields.FirstOrDefault(x => x.Name == name);
                r.Status = fd == null ? "missing" : FSig(fd) == f.Sig ? "unchanged" : "signature changed"; if (fd == null) r.Note = "no field " + name; else if (r.Status != "unchanged") r.Note = "now " + FSig(fd);
            }
            else
            {
                var pd = td.Properties.FirstOrDefault(x => x.Name == name);
                r.Status = pd == null ? "missing" : PSig(pd) == f.Sig ? "unchanged" : "signature changed"; if (pd == null) r.Note = "no property " + name; else if (r.Status != "unchanged") r.Note = "now " + PSig(pd);
            }
            res.Add(r);
        }
        return res;
    }
    static TypeDefinition FindType(string managed, string full, Dictionary<string, Dictionary<string, TypeDefinition>> cache)
    {
        foreach (string asm in new[] { "Assembly-CSharp", "Assembly-CSharp-firstpass" }.Concat(Directory.GetFiles(managed, "*.dll").Select(Path.GetFileNameWithoutExtension).Where(n => n != "Assembly-CSharp" && n != "Assembly-CSharp-firstpass").OrderBy(n => n)))
        {
            Dictionary<string, TypeDefinition> d;
            if (!cache.TryGetValue(asm, out d)) { ModuleDefinition m = Mod(managed, asm); d = new Dictionary<string, TypeDefinition>(); if (m != null) foreach (var t in AllTypes(m)) d[t.FullName] = t; cache[asm] = d; }
            TypeDefinition td; if (d.TryGetValue(full, out td)) return td;
        }
        return null;
    }

    // ---------------------------------------------------------------- check
    static int Check(string fpFile, string managed, string report)
    {
        string ver; var fps = Read(fpFile, out ver); var res = Compare(fps, managed);
        var by = res.GroupBy(r => r.Status).ToDictionary(g => g.Key, g => g.ToList());
        Func<string, int> n = s => by.ContainsKey(s) ? by[s].Count : 0;
        var sb = new StringBuilder();
        sb.AppendLine("# Game update check against fingerprints of " + ver + "\n");
        sb.AppendLine("missing " + n("missing") + ", signature changed " + n("signature changed") + ", body changed " + n("body changed") + ", unchanged " + n("unchanged") + "\n");
        foreach (string s in new[] { "missing", "signature changed", "body changed" })
            foreach (Result r in res.Where(x => x.Status == s)) sb.AppendLine("- " + s.ToUpper() + " " + r.Fp.Kind + " " + r.Fp.Id + ": " + r.Fp.Sig + (r.Note != null ? " (" + r.Note + ")" : ""));
        Console.Write(sb.ToString()); if (report != null) File.WriteAllText(report, sb.ToString());
        Console.WriteLine("exit " + (n("missing") + n("signature changed") > 0 ? 1 : 0));
        return n("missing") + n("signature changed") > 0 ? 1 : 0;
    }

    // ---------------------------------------------------------------- suggest
    class Cand { public MethodDefinition M; public double Score; public string Why; }

    static int Suggest(string fpFile, string managed, string report)
    {
        string ver; var fps = Read(fpFile, out ver); var res = Compare(fps, managed).Where(r => r.Status != "unchanged" && r.Fp.Kind == "M").ToList();
        var sb = new StringBuilder();
        sb.AppendLine("# Suggested new hook targets (fingerprints of " + ver + " vs " + managed + ")\n");
        sb.AppendLine("Suggestions only: nothing is edited. Check each one in a decompile before changing the patch.\n");
        if (res.Count == 0) sb.AppendLine("Nothing is missing or changed (members that are not methods are not searched).");
        // all methods of the main assembly, indexed lazily
        var known = new HashSet<string>(fps.Select(f => f.Sig));   // members that other hooks already use are not suggestions
        List<MethodDefinition> all = null; Dictionary<string, List<MethodDefinition>> byHash = null;
        foreach (Result r in res)
        {
            string type, name, rest; Split(r.Fp.Sig, out type, out name, out rest);
            string pars = Params(rest), ret = rest.Substring(pars.Length).Replace(" static", "");
            if (all == null)
            {
                all = new List<MethodDefinition>(); ModuleDefinition m = Mod(managed, "Assembly-CSharp");
                foreach (var t in AllTypes(m)) all.AddRange(t.Methods.Where(x => x.HasBody));
                byHash = new Dictionary<string, List<MethodDefinition>>();
                foreach (var x in all) { string h = Hash(Instr(x)); List<MethodDefinition> l; if (!byHash.TryGetValue(h, out l)) byHash[h] = l = new List<MethodDefinition>(); l.Add(x); }
            }
            if (r.Status == "body changed") { sb.AppendLine("## " + r.Fp.Id + " (body changed)\n\nStill resolves with the same signature; review what changed in the body before trusting the hook.\n"); continue; }
            var cands = new List<Cand>(); var seen = new HashSet<MethodDefinition>();
            Action<MethodDefinition, double, string> add = (x, s, why) => { if (!known.Contains(MSig(x)) && seen.Add(x)) cands.Add(new Cand { M = x, Score = s, Why = why }); };
            TypeDefinition td = FindType(managed, type, new Dictionary<string, Dictionary<string, TypeDefinition>>());
            if (td != null)
                foreach (var x in td.Methods.Where(x => x.Name != name))   // renamed: same type, same parameters and return type
                {
                    string xs = MSig(x); string xr; string xn, xt; Split(xs, out xt, out xn, out xr);
                    if (Params(xr) == pars && xr.Substring(Params(xr).Length).Replace(" static", "") == ret) add(x, 0.8 + 0.2 * Sim(r.Fp.Sketch, Sketch(Instr(x))), "same type, renamed (same signature)");
                }
            foreach (var x in all.Where(x => x.Name == name && x.DeclaringType.FullName != type && Params(Split2(MSig(x))) == pars))   // moved: other type, same name and parameters
                add(x, 0.7 + 0.3 * Sim(r.Fp.Sketch, Sketch(Instr(x))), "moved from " + type);
            List<MethodDefinition> eq; if (byHash.TryGetValue(r.Fp.Hash, out eq) && r.Fp.N > 8) foreach (var x in eq.Take(5)) add(x, 1.0, "identical IL");
            if (r.Fp.N > 8)
                foreach (var x in all)
                {
                    int c = x.Body.Instructions.Count; if (c < r.Fp.N * 0.5 || c > r.Fp.N * 2 || seen.Contains(x)) continue;
                    double s = Sim(r.Fp.Sketch, Sketch(Instr(x))); if (s >= 0.6) add(x, s * 0.9, "similar IL (" + (int)(s * 100) + "% of instructions)");
                }
            sb.AppendLine("## " + r.Fp.Id + " (" + r.Status + ")\n");
            sb.AppendLine("Was `" + r.Fp.Sig + "`" + (r.Note != null ? "; " + r.Note : "") + "\n");
            var top = cands.OrderByDescending(c => c.Score).Take(5).ToList();
            if (top.Count == 0) sb.AppendLine("No candidate found.\n");
            foreach (Cand c in top) sb.AppendLine("- `" + MSig(c.M) + "`: " + c.Why + ", score " + c.Score.ToString("0.00"));
            sb.AppendLine();
        }
        File.WriteAllText(report, sb.ToString());
        Console.WriteLine("wrote " + report + " (" + res.Count + " entries to look at)");
        return 0;
    }
    static string Split2(string sig) { string t, n, r; Split(sig, out t, out n, out r); return r; }
}
