// annot <GameAssembly.dll> <global-metadata.dat> <unity version>: reads lines on stdin and prints, for "Namespace.Type::Method" or "0xRVA",
// the method's x86-64 code with every call, generic instance, metadata use and string named; for "type:Namespace.Type", its field
// offsets (own and inherited) and vtable slots (slot N is at class+0x138+16*N on this Unity build); for "usages:<text>", every metadata
// usage (method refs, type infos, strings) whose text contains <text>. Output is game-derived: never commit it.
using System; using System.Linq; using System.Collections.Generic;
using AssetRipper.Primitives; using Cpp2IL.Core; using Cpp2IL.Core.InstructionSets; using Cpp2IL.Core.Api;
using LibCpp2IL; using Iced.Intel;

static class P {
  static Dictionary<ulong,string> names = new(); static List<(ulong, string)> allUses;
  static void Main(string[] a) {
    InstructionSetRegistry.RegisterInstructionSet<X86InstructionSet>(DefaultInstructionSets.X86_64);
    LibCpp2IlBinaryRegistry.RegisterBuiltInBinarySupport();
    Cpp2IlApi.InitializeLibCpp2Il(a[0], a[1], UnityVersion.Parse(a[2]), false);
    var md = LibCpp2IlMain.TheMetadata; var bin = LibCpp2IlMain.Binary;
    var byName = new Dictionary<string,List<ulong>>();
    foreach (var t in md.typeDefs) foreach (var m in t.Methods ?? Array.Empty<LibCpp2IL.Metadata.Il2CppMethodDefinition>()) {
      ulong p = m.MethodPointer; if (p == 0) continue;
      string n = t.FullName + "::" + m.Name;
      if (!byName.TryGetValue(n, out var l)) byName[n] = l = new(); l.Add(p);
      names[p] = names.TryGetValue(p, out var s) ? (s.Length < 300 ? s + " | " + n : s) : n;
    }
    try { foreach (var kv in bin.ConcreteGenericImplementationsByAddress) if (!names.ContainsKey(kv.Key)) names[kv.Key] = "G:" + string.Join(" | ", kv.Value.Take(3).Select(r => r.ToString())); } catch (Exception e) { Console.Error.WriteLine("generic map: " + e.Message); }
    string line;
    while ((line = Console.ReadLine()) != null) {
      line = line.Trim(); if (line == "") continue;
      if (line.StartsWith("type:")) { DumpType(line.Substring(5)); continue; }
      if (line.StartsWith("usages:")) { var q = line.Substring(7); if (allUses == null) { allUses = new(); for (ulong g = 0x186330000UL; g < 0x186800000UL; g += 8) { try { var u = LibCpp2IlMain.GetAnyGlobalByAddress(g); if (u != null) allUses.Add((g, u.Type + " " + u.ToString())); } catch { } } Console.Error.WriteLine("uses: " + allUses.Count); } foreach (var (g, str) in allUses) if (str.Contains(q)) Console.WriteLine($"  use {g - 0x180000000UL:x} {str}"); continue; }
      List<ulong> addrs = line.StartsWith("0x") ? new() { Convert.ToUInt64(line, 16) + 0x180000000UL } : (byName.TryGetValue(line, out var x) ? x : new());
      if (addrs.Count == 0) { Console.WriteLine("## not found: " + line); continue; }
      foreach (var ad in addrs) Dump(line, ad, bin);
    }
  }
  static void DumpType(string full) {
    var t = LibCpp2IlMain.TheMetadata.typeDefs.FirstOrDefault(x => x.FullName == full);
    if (t == null) { Console.WriteLine("## no type " + full); return; }
    Console.WriteLine("## type " + full + " parent " + (t.BaseType?.ToString() ?? "-"));
    var cur = t;
    while (cur != null) {
      try { foreach (var f in cur.FieldInfos ?? Array.Empty<LibCpp2IL.Reflection.Il2CppFieldReflectionData>()) Console.WriteLine($"  field {f.FieldOffset:x} {cur.Name}.{f.Field.Name}"); } catch (Exception e) { Console.WriteLine("  fields: " + e.Message); }
      var bt = cur.BaseType; cur = bt?.baseType;
    }
    try { var vt = t.VTable; for (int i = 0; i < vt.Length; i++) if (vt[i] != null) Console.WriteLine($"  slot {i} (+{0x138 + i * 16:x}?) {vt[i]}"); } catch (Exception e) { Console.WriteLine("  vtable: " + e.Message); }
  }
  static void Dump(string title, ulong va, LibCpp2IL.Il2CppBinary bin) {
    Console.WriteLine($"## {title} @ {va - 0x180000000UL:x}");
    var bytes = bin.GetRawBinaryContent(); long off = (long)bin.MapVirtualAddressToRaw(va);
    var dec = Decoder.Create(64, new ByteArrayCodeReader(bytes, (int)off, Math.Min(0x1500, bytes.Length - (int)off))); dec.IP = va;
    var fmt = new IntelFormatter(); var o = new StringOutput(); int n = 0;
    while (n++ < 900) {
      var ins = dec.Decode(); fmt.Format(ins, o); var txt = o.ToStringAndReset(); string note = "";
      if (ins.IsCallNear || ins.IsJmpNear) { var t = ins.NearBranchTarget; if (names.TryGetValue(t, out var nm)) note = nm; }
      if (ins.IsIPRelativeMemoryOperand) { var g = ins.IPRelativeMemoryAddress; try { var u = LibCpp2IlMain.GetAnyGlobalByAddress(g); if (u != null) note = u.Type + " " + u.ToString(); } catch { } }
      Console.WriteLine($"  {ins.IP - 0x180000000UL:x}  {txt}" + (note != "" ? "   ; " + note : ""));
      if (ins.Mnemonic == Mnemonic.Ret || ins.Mnemonic == Mnemonic.Int3) { if (ins.Mnemonic == Mnemonic.Int3) break; var nx = bytes[(int)(off + (long)(dec.IP - va))]; if (nx == 0xCC) break; }
    }
  }
}
