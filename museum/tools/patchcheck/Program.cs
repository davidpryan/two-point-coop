// patchcheck <TpmCoop.dll> <dummyDir> [refDir...]: for every [HarmonyPatch(typeof(T), "M", ...)] class, the target's native
// address (Cpp2IL dummy assemblies carry it as [Address(RVA=...)]) and how many methods share that machine code. IL2CPP folds
// identical method bodies into one function, and Il2CppInterop hooks the function, so a patch on a shared target runs for every
// method that shares it (live test 2: StaffZone.SetDisplayName = 136 trivial setters; a non-string argument crashed the game).
// Exit 1 if a shared target is not listed in allow.txt (class name + reason). See museum/tools/README-cloud-build.md.
using System; using System.Collections.Generic; using System.IO; using System.Linq; using Mono.Cecil;
class P {
  static int Main(string[] a) {
    var byRva = new Dictionary<string, List<string>>();
    var byName = new Dictionary<string, List<(string rva, MethodDefinition m)>>();
    foreach (var path in Directory.GetFiles(a[1], "*.dll")) {
      ModuleDefinition mod; try { mod = ModuleDefinition.ReadModule(path); } catch { continue; }
      foreach (var t in mod.GetTypes()) foreach (var md in t.Methods) {
        var at = md.CustomAttributes.FirstOrDefault(c => c.AttributeType.Name == "AddressAttribute");
        if (at == null) continue;
        var rva = at.Fields.FirstOrDefault(f => f.Name == "RVA").Argument.Value?.ToString();
        if (rva == null) continue;
        string full = t.FullName.Replace('/', '.') + "::" + md.Name;
        if (!byRva.TryGetValue(rva, out var l)) byRva[rva] = l = new List<string>();
        l.Add(full);
        if (!byName.TryGetValue(full, out var n)) byName[full] = n = new List<(string, MethodDefinition)>();
        n.Add((rva, md));
      }
    }
    // Listed as TINY so each can be checked, not a failure: six other <=16-byte stubs (SponsorshipManager.OnRejectOffer has the
    // same mov/xor/jmp shape) load and run. Prefer hooking the callee or the callers for new patches.
    // Function size bound: the gap to the next known method address. IL2CPP pads functions to 16 bytes, so a gap of 16 or
    // less means a stub of at most 16 bytes, usually a tail-call (jmp) wrapper. Live bisect 2026-12-11: a detour on
    // MarketingCampaignManager.OnRoomDestroyed (14 bytes: mov, xor, mov, jmp RemoveCampaign) crashed level load.
    var starts = byRva.Keys.Select(ParseRva).Where(x => x > 0).Distinct().OrderBy(x => x).ToArray();
    var res = new DefaultAssemblyResolver(); res.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(a[0]))); foreach (var d in a.Skip(2)) res.AddSearchDirectory(d);
    var allow = new Dictionary<string, string>();
    var allowFile = Path.Combine(AppContext.BaseDirectory, "allow.txt");
    if (!File.Exists(allowFile)) allowFile = Path.Combine(Path.GetDirectoryName(typeof(P).Assembly.Location) ?? ".", "allow.txt");
    if (File.Exists(allowFile))
      foreach (var raw in File.ReadAllLines(allowFile)) {
        var l = raw.Trim(); if (l.Length == 0 || l[0] == '#') continue;
        int sp = l.IndexOfAny(new[] { ' ', '\t' }); allow[sp < 0 ? l : l.Substring(0, sp)] = sp < 0 ? "" : l.Substring(sp).Trim();
      }
    var plug = ModuleDefinition.ReadModule(a[0], new ReaderParameters { AssemblyResolver = res });
    int bad = 0, total = 0, unresolved = 0, structArgs = 0, tiny = 0;
    foreach (var t in plug.GetTypes()) {
      var atts = t.CustomAttributes.Where(c => c.AttributeType.Name == "HarmonyPatch").ToList();
      TypeReference tgt = null; string meth = null; TypeReference[] args = null;
      foreach (var c in atts) foreach (var arg in c.ConstructorArguments) {
        if (arg.Value is TypeReference tr) tgt = tr;
        else if (arg.Value is string s) meth = s;
        else if (arg.Value is CustomAttributeArgument[] arr) args = arr.Select(x => x.Value as TypeReference).ToArray();
      }
      bool hasTargetMethod = t.Methods.Any(m => m.Name == "TargetMethod" || m.Name == "TargetMethods");
      if (tgt == null && !hasTargetMethod) continue;
      total++;
      if (tgt == null || meth == null) { Console.WriteLine("MANUAL\t" + t.Name + "\t(TargetMethod: check by hand)"); unresolved++; continue; }
      string tn = tgt.FullName.Replace('/', '.');
      if (tn.StartsWith("Il2Cpp")) tn = tn.Substring(6);
      string key = tn + "::" + meth;
      if (!byName.ContainsKey(key) && byName.ContainsKey(tn + "::set_" + meth)) key = tn + "::set_" + meth;   // MethodType.Setter [guess: our setter patches]
      if (!byName.TryGetValue(key, out var cands)) { Console.WriteLine("NOTFOUND\t" + t.Name + "\t" + key + "\t(Il2CppInterop-renamed or compiler-generated: look up its address in the dummy assembly by hand)"); unresolved++; continue; }
      var pick = cands;
      if (args != null && cands.Count > 1) {
        var f = cands.Where(c => c.m.Parameters.Count == args.Length && c.m.Parameters.Select(p => p.ParameterType.Name.TrimEnd('&')).SequenceEqual(args.Select(x => x?.Name.TrimEnd('&')))).ToList();
        if (f.Count > 0) pick = f;
      }
      foreach (var c in pick) {
        // Value-type parameters passed by value (not ref/out, not primitives or enums) and struct returns: Il2CppInterop's detour
        // marshals these differently from the native ABI for small structs [guess from live test 2's silent crash right after
        // Join_GetSaveForLevel(LevelID, bool) ran]. Listed as STRUCTARG so each can be checked; not a failure by itself.
        var sv = new List<string>();
        foreach (var p in c.m.Parameters) {
          var pt = p.ParameterType;
          if (pt.IsByReference || pt.IsPrimitive || pt.IsArray || pt.IsPointer) continue;
          TypeDefinition td = null; try { td = pt.Resolve(); } catch { }
          if (td != null && td.IsValueType && !td.IsEnum) sv.Add(pt.Name + " " + p.Name);
        }
        { var rt = c.m.ReturnType; TypeDefinition td = null; try { td = rt.Resolve(); } catch { }
          if (!rt.IsPrimitive && td != null && td.IsValueType && !td.IsEnum && rt.FullName != "System.Void") sv.Add("returns " + rt.Name); }
        // Nullable`1 parameters (by value or ref): live bisect 2026-12-11, Sys_AddObjective(ref Nullable<ObjectiveSaveData>) alone
        // killed every level load. The plugin's PatchGuard refuses these at run time; here they count as unsafe.
        // Il2CppSystem.ValueType wrappers (non-blittable IL2CPP structs, generated as classes) passed by ref: live 2026-12-11,
        // a hook on SaveSystem.SaveRepairedLevel(ref LevelSaveData, ref SaveFileHeader) died in the trampoline before its prefix.
        var wrap = new List<string>();
        foreach (var p in c.m.Parameters) {
          if (!p.ParameterType.IsByReference) continue;
          TypeDefinition td = null; try { td = ((ByReferenceType)p.ParameterType).ElementType.Resolve(); } catch { }
          if (td != null && td.IsValueType && !td.IsEnum && HasRefField(td, 0)) wrap.Add(td.Name + " " + p.Name);
        }
        if (wrap.Count > 0) { bad++; Console.WriteLine("REFSTRUCT\t" + t.Name + "\t" + key + "\t" + string.Join(", ", wrap) + "\t(refused at run time: hook a caller instead)"); }
        var nul = c.m.Parameters.Where(p => p.ParameterType.Name.TrimEnd('&') == "Nullable`1").Select(p => p.Name).ToList();
        if (nul.Count > 0) { bad++; Console.WriteLine("NULLABLE\t" + t.Name + "\t" + key + "\t" + string.Join(", ", nul) + "\t(refused at run time: hook a caller instead)"); }
        if (sv.Count > 0) { structArgs++; Console.WriteLine("STRUCTARG\t" + t.Name + "\t" + key + "\t" + string.Join(", ", sv)); }
        long at = ParseRva(c.rva); int ix = Array.BinarySearch(starts, at);
        if (ix >= 0 && ix + 1 < starts.Length && starts[ix + 1] - at <= 16) {
          tiny++; Console.WriteLine("TINY\t" + t.Name + "\t" + key + "\t" + c.rva + "\tsize<=" + (starts[ix + 1] - at) + "\t(stub: hook the method it calls, or its callers)"); }
        int shared = byRva[c.rva].Count;
        bool allowed = allow.ContainsKey(t.Name);
        string tag = shared <= 1 ? "ok" : allowed ? "ALLOWED" : "SHARED";
        if (shared > 1 && !allowed) bad++;
        Console.WriteLine(tag + "\t" + t.Name + "\t" + key + "(" + string.Join(",", c.m.Parameters.Select(p => p.ParameterType.Name)) + ")\t" + c.rva + "\tshared=" + shared
          + (shared > 1 ? "\twith " + string.Join(" | ", byRva[c.rva].Where(x => x != key).Take(3)) + (allowed ? "\tallowed: " + allow[t.Name] : "") : ""));
      }
    }
    Console.WriteLine($"# patch classes {total}, unsafe (shared native code, Nullable parameter) {bad}, unresolved {unresolved}, struct-by-value targets {structArgs}, tiny stubs {tiny}");
    return bad > 0 ? 1 : 0;
  }
  static long ParseRva(string s) {
    s = s.Trim(); if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
    return long.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : -1;
  }

  // A struct holding an object reference (string, class, array) somewhere: Il2CppInterop wraps it as a class, not a C# struct.
  static bool HasRefField(TypeDefinition td, int depth) {
    if (depth > 6) return false;
    foreach (var f in td.Fields) {
      if (f.IsStatic) continue;
      var ft = f.FieldType;
      if (ft.IsArray || ft.IsPointer && false) return true;
      if (ft.IsGenericParameter) continue;
      TypeDefinition fd = null; try { fd = ft.Resolve(); } catch { }
      if (fd == null) continue;
      if (!fd.IsValueType) return true;
      if (!fd.IsEnum && !fd.IsPrimitive && fd != td && HasRefField(fd, depth + 1)) return true;
    }
    return false;
  }

}
