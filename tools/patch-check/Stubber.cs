using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

/// <summary>Makes a copy of the game's managed folder that plain Mono can load (tools/patch-check/run.sh):
/// * the native calls of UnityEngine.* (they live in the player, not in the DLLs) get a body that returns the default value;
/// * libraries the folder lacks (the reference copy holds only what the mod's build needs) are made up from what the others name in
///   them: types and members without behaviour, so that game types with such a field can load.
/// The game's own assemblies are copied as they are: hooks are applied to the real code.
/// Usage: stubber.exe [managed] [out] [Mono's 4.5 folder]</summary>
static class Stubber
{
    static readonly string[] Framework = { "mscorlib", "System", "System.Core", "System.Xml", "System.Runtime.Serialization", "System.Drawing", "System.Windows.Forms", "netstandard" };

    static int Main(string[] a)
    {
        string src = a[0], dst = a[1];
        Directory.CreateDirectory(dst);
        var res = new DefaultAssemblyResolver();
        foreach (var d in res.GetSearchDirectories()) res.RemoveSearchDirectory(d);
        res.AddSearchDirectory(a[2]); res.AddSearchDirectory(src);
        var mods = Directory.GetFiles(src, "*.dll").Where(f => !Framework.Contains(Path.GetFileNameWithoutExtension(f))).OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => ModuleDefinition.ReadModule(f, new ReaderParameters { AssemblyResolver = res })).ToList();
        var have = new HashSet<string>(mods.Select(m => m.Assembly.Name.Name).Concat(Framework));
        var made = new SortedDictionary<string, AssemblyDefinition>(StringComparer.Ordinal);
        foreach (var m in mods)
        {
            foreach (var t in m.GetTypeReferences()) MakeType(t, have, made);
            foreach (var r in m.GetMemberReferences()) MakeMember(r, have, made);
        }
        foreach (var kv in made) kv.Value.Write(Path.Combine(dst, kv.Key + ".dll"));
        int natives = 0;
        foreach (var m in mods)
        {
            string to = Path.Combine(dst, Path.GetFileName(m.FileName));
            if (!m.Assembly.Name.Name.StartsWith("UnityEngine")) { File.Copy(m.FileName, to, true); continue; }
            foreach (var t in m.GetTypes()) foreach (var x in t.Methods) if (x.IsInternalCall) { Default(x); natives++; }
            m.Write(to);
        }
        Console.WriteLine("stubber: " + mods.Count + " assemblies, " + natives + " native calls answered with defaults, " + made.Count + " missing libraries made up");
        return 0;
    }

    static void Default(MethodDefinition x)
    {
        x.ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed;
        var b = x.Body = new MethodBody(x) { InitLocals = true }; var il = b.GetILProcessor();
        foreach (var p in x.Parameters.Where(p => p.IsOut && p.ParameterType is ByReferenceType)) { il.Append(il.Create(OpCodes.Ldarg, p)); il.Append(il.Create(OpCodes.Initobj, ((ByReferenceType)p.ParameterType).ElementType)); }
        if (x.ReturnType.MetadataType == MetadataType.String) il.Append(il.Create(OpCodes.Ldstr, "stub"));   // folder names and the like: static constructors combine them
        else if (x.ReturnType.MetadataType != MetadataType.Void) { var v = new VariableDefinition(x.ReturnType); b.Variables.Add(v); il.Append(il.Create(OpCodes.Ldloc, v)); }
        il.Append(il.Create(OpCodes.Ret));
    }

    static string Lib(TypeReference t) { while (t.DeclaringType != null) t = t.DeclaringType; var s = t.Scope as AssemblyNameReference; return s == null ? null : s.Name; }

    static TypeDefinition MakeType(TypeReference t, HashSet<string> have, SortedDictionary<string, AssemblyDefinition> made)
    {
        string lib = Lib(t);
        if (lib == null || have.Contains(lib) || t is TypeSpecification || t.IsGenericParameter) return null;
        AssemblyDefinition asm;
        if (!made.TryGetValue(lib, out asm)) made[lib] = asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(lib, new Version(0, 0, 0, 0)), lib + ".dll", ModuleKind.Dll);
        var mod = asm.MainModule; var outer = t.DeclaringType == null ? null : MakeType(t.DeclaringType, have, made);
        var d = outer == null ? mod.Types.FirstOrDefault(x => x.FullName == t.FullName) : outer.NestedTypes.FirstOrDefault(x => x.Name == t.Name);
        if (d != null) return d;
        var attr = TypeAttributes.Class | (outer == null ? TypeAttributes.Public : TypeAttributes.NestedPublic) | (t.IsValueType ? TypeAttributes.Sealed | TypeAttributes.SequentialLayout : 0);
        d = new TypeDefinition(t.Namespace, t.Name, attr, t.IsValueType ? new TypeReference("System", "ValueType", mod, mod.TypeSystem.CoreLibrary) : mod.TypeSystem.Object);
        if (t.IsValueType) d.Fields.Add(new FieldDefinition("value__stub", FieldAttributes.Private, mod.TypeSystem.Int32));
        foreach (var g in t.GenericParameters) d.GenericParameters.Add(new GenericParameter(g.Name, d));
        if (outer == null) mod.Types.Add(d); else outer.NestedTypes.Add(d);
        return d;
    }

    static void MakeMember(MemberReference r, HashSet<string> have, SortedDictionary<string, AssemblyDefinition> made)
    {
        if (r.DeclaringType == null || r.DeclaringType is TypeSpecification) return;
        var t = MakeType(r.DeclaringType, have, made); if (t == null) return;
        var mod = t.Module; var f = r as FieldReference; var m = r as MethodReference;
        try
        {
            if (f != null) { if (t.Fields.All(x => x.Name != f.Name)) t.Fields.Add(new FieldDefinition(f.Name, FieldAttributes.Public, mod.ImportReference(f.FieldType))); return; }
            if (m == null || m.HasGenericParameters || t.Methods.Any(x => x.FullName == m.FullName)) return;
            var at = MethodAttributes.Public | MethodAttributes.HideBySig | (m.HasThis ? 0 : MethodAttributes.Static);
            if (m.Name == ".ctor") at |= MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
            var d = new MethodDefinition(m.Name, at, mod.ImportReference(m.ReturnType)) { HasThis = m.HasThis };
            foreach (var p in m.Parameters) d.Parameters.Add(new ParameterDefinition(mod.ImportReference(p.ParameterType)));
            t.Methods.Add(d); Default(d);
        }
        catch (Exception ex) { Console.WriteLine("stubber: left out " + r.FullName + ": " + ex.Message); }
    }
}
