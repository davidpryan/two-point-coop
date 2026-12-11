// usage: xrefdump <interopDir> <out.tsv> <assembly names...>. Writes "Caller\tCallee" for every direct call the
// generator's xref scan found (unresolved targets as ?0x<rva>), <out.tsv>.callers with each method's CallerCount, and
// <out.tsv>.addr: native address -> every method compiled to it (" | " separated = identical-code folding: patching one hooks all).
using System; using System.IO; using System.Linq; using System.Collections.Generic; using Mono.Cecil;
// usage: xref <interopDir> <out>   writes "Caller\tCallee" lines for every method with CachedScanResults
class P {
  static string Name(MethodDefinition m) => m.DeclaringType.FullName + "::" + m.Name + "(" + string.Join(",", m.Parameters.Select(p => p.ParameterType.Name)) + ")";
  static void Main(string[] a) {
    string dir = a[0];
    var res = new DefaultAssemblyResolver(); res.AddSearchDirectory(dir);
    var rp = new ReaderParameters { AssemblyResolver = res };
    // address -> token map
    var mapBytes = File.ReadAllBytes(Path.Combine(dir, "MethodAddressToToken.db"));
    int numAsm = BitConverter.ToInt32(mapBytes, 8), numM = BitConverter.ToInt32(mapBytes, 12), dataOff = BitConverter.ToInt32(mapBytes, 16);
    var br = new BinaryReader(new MemoryStream(mapBytes, 20, mapBytes.Length - 20));
    var asmNames = new List<string>(); for (int i = 0; i < numAsm; i++) asmNames.Add(br.ReadString());
    var asms = new Dictionary<string, ModuleDefinition>();
    ModuleDefinition Mod(string n) { n = n.Split(',')[0]; if (!asms.TryGetValue(n, out var m)) { var p = Path.Combine(dir, n + ".dll"); m = File.Exists(p) ? ModuleDefinition.ReadModule(p, rp) : null; asms[n] = m; } return m; }
    var addr = new Dictionary<long, string>();
    for (int i = 0; i < numM; i++) {
      long ptr = BitConverter.ToInt64(mapBytes, dataOff + i * 8);
      int tok = BitConverter.ToInt32(mapBytes, dataOff + numM * 8 + i * 8), idx = BitConverter.ToInt32(mapBytes, dataOff + numM * 8 + i * 8 + 4);
      var mod = Mod(asmNames[idx]); if (mod == null) continue;
      try { var md = mod.LookupToken(tok) as MethodDefinition; if (md != null) { if (addr.TryGetValue(ptr, out var prev)) addr[ptr] = prev + " | " + Name(md); else addr[ptr] = Name(md); } } catch { }
    }
    Console.Error.WriteLine($"map: {numM} methods, {addr.Count} addresses");
    using (var aw = new StreamWriter(a[1] + ".addr")) foreach (var kv in addr) aw.WriteLine(kv.Key.ToString("x") + "\t" + kv.Value);
    var cache = File.ReadAllBytes(Path.Combine(dir, "MethodXrefScanCache.db"));
    using var w = new StreamWriter(a[1]);
    using var cc = new StreamWriter(a[1] + ".callers");
    foreach (var an in a.Skip(2)) {
      var mod = Mod(an);
      foreach (var t in mod.GetTypes()) foreach (var m in t.Methods) {
        var cnt = m.CustomAttributes.FirstOrDefault(c => c.AttributeType.Name == "CallerCountAttribute");
        cc.WriteLine(Name(m) + "\t" + (cnt != null ? cnt.ConstructorArguments[0].Value.ToString() : "-") + "\t" + (m.IsVirtual ? "virtual" : ""));
        var ca = m.CustomAttributes.FirstOrDefault(c => c.AttributeType.Name == "CachedScanResultsAttribute"); if (ca == null) continue;
        int xs = 0, xe = 0; foreach (var f in ca.Fields) { if (f.Name == "XrefRangeStart") xs = (int)f.Argument.Value; if (f.Name == "XrefRangeEnd") xe = (int)f.Argument.Value; }
        var seen = new HashSet<string>();
        for (int i = xs; i < xe; i++) {
          int o = 16 + i * 24; long ad = BitConverter.ToInt64(cache, o); int ty = BitConverter.ToInt32(cache, o + 16);
          if (ty != 1) continue;
          string callee = addr.TryGetValue(ad, out var s) ? s : "?0x" + ad.ToString("x");
          if (seen.Add(callee)) w.WriteLine(Name(m) + "\t" + callee);
        }
      }
    }
  }
}
