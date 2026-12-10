// sigdump <assembly.dll> [searchDir...] : lists every type and member with full signatures (sorted, diff-friendly).
using System;
using System.IO;
using System.Linq;
using System.Text;
using Mono.Cecil;

static class Program
{
    static int Main(string[] args)
    {
        if (args.Length < 1) { Console.Error.WriteLine("usage: sigdump <assembly.dll> [searchDir...]"); return 2; }
        var res = new DefaultAssemblyResolver();
        res.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(args[0])));
        foreach (var d in args.Skip(1)) res.AddSearchDirectory(d);
        var asm = AssemblyDefinition.ReadAssembly(args[0], new ReaderParameters { AssemblyResolver = res });
        var o = Console.Out;
        o.WriteLine($"# {asm.FullName}");
        foreach (var t in asm.MainModule.GetTypes().OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            var sb = new StringBuilder();
            sb.Append(Vis(t)).Append(' ');
            if (t.IsInterface) sb.Append("interface ");
            else if (t.IsEnum) sb.Append("enum ");
            else if (t.IsValueType) sb.Append("struct ");
            else { if (t.IsAbstract && t.IsSealed) sb.Append("static "); else if (t.IsAbstract) sb.Append("abstract "); else if (t.IsSealed) sb.Append("sealed "); sb.Append("class "); }
            sb.Append(t.FullName);
            var bases = new System.Collections.Generic.List<string>();
            if (t.BaseType != null && !t.IsEnum && !t.IsValueType) bases.Add(t.BaseType.FullName);
            bases.AddRange(t.Interfaces.Select(i => i.InterfaceType.FullName));
            if (bases.Count > 0) sb.Append(" : ").Append(string.Join(", ", bases));
            o.WriteLine();
            o.WriteLine(sb);
            foreach (var f in t.Fields.OrderBy(f => f.Name, StringComparer.Ordinal))
                o.WriteLine($"  field {FVis(f)}{(f.IsStatic ? " static" : "")}{(f.IsLiteral ? " const" : "")} {f.FieldType.FullName} {f.Name}{(f.HasConstant ? " = " + f.Constant : "")}");
            foreach (var p in t.Properties.OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                var acc = (p.GetMethod ?? p.SetMethod);
                o.WriteLine($"  prop {(acc != null ? MVis(acc) : "")}{(acc != null && acc.IsStatic ? " static" : "")} {p.PropertyType.FullName} {p.Name}{(p.HasParameters ? "[" + string.Join(", ", p.Parameters.Select(x => x.ParameterType.FullName)) + "]" : "")} {{{(p.GetMethod != null ? " get;" : "")}{(p.SetMethod != null ? " set;" : "")} }}");
            }
            foreach (var e in t.Events.OrderBy(e => e.Name, StringComparer.Ordinal))
                o.WriteLine($"  event {e.EventType.FullName} {e.Name}");
            foreach (var m in t.Methods.OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => m.Parameters.Count).ThenBy(m => m.FullName, StringComparer.Ordinal))
            {
                var mods = MVis(m) + (m.IsStatic ? " static" : "") + (m.IsAbstract ? " abstract" : m.IsVirtual ? " virtual" : "");
                var gen = m.HasGenericParameters ? "<" + string.Join(", ", m.GenericParameters.Select(g => g.Name)) + ">" : "";
                var ps = string.Join(", ", m.Parameters.Select(p => (p.ParameterType.IsByReference ? (p.IsOut ? "out " : "ref ") : "") + p.ParameterType.FullName + " " + p.Name));
                o.WriteLine($"  method {mods} {m.ReturnType.FullName} {m.Name}{gen}({ps})");
            }
        }
        return 0;
    }
    static string Vis(TypeDefinition t) => t.IsPublic || t.IsNestedPublic ? "public" : t.IsNestedFamily ? "protected" : "internal";
    static string FVis(FieldDefinition f) => f.IsPublic ? "public" : f.IsFamily ? "protected" : f.IsPrivate ? "private" : "internal";
    static string MVis(MethodDefinition m) => m.IsPublic ? "public" : m.IsFamily ? "protected" : m.IsPrivate ? "private" : "internal";
}
