// Offline equivalent of BepInEx 6 (be.793) Il2CppInteropManager: Cpp2IL dummy assemblies -> Il2CppInterop interop assemblies.
// Usage: interopgen <GameAssembly.dll> <global-metadata.dat> <unityVersion e.g. 6000.0.63f1> <outDir> [--dummy <dir>] [--no-scan] [--unity-libs <dir>]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using AssetRipper.Primitives;
using Cpp2IL.Core;
using Cpp2IL.Core.Api;
using Cpp2IL.Core.InstructionSets;
using Cpp2IL.Core.OutputFormats;
using Cpp2IL.Core.ProcessingLayers;
using Il2CppInterop.Common;
using Il2CppInterop.Generator;
using Il2CppInterop.Generator.Runners;
using LibCpp2IL;
using Microsoft.Extensions.Logging;

static class Program
{
    static int Main(string[] args)
    {
        if (args.Length < 4)
        {
            Console.Error.WriteLine("usage: interopgen <GameAssembly.dll> <global-metadata.dat> <unityVersion> <outDir> [--dummy <dir>] [--no-scan] [--unity-libs <dir>]");
            return 2;
        }
        string gameAsm = args[0], meta = args[1], outDir = args[3];
        var unityVersion = UnityVersion.Parse(args[2]);
        string dummyDir = null, unityLibs = null; bool scan = true;
        for (int i = 4; i < args.Length; i++)
        {
            if (args[i] == "--dummy") dummyDir = args[++i];
            else if (args[i] == "--no-scan") scan = false;
            else if (args[i] == "--unity-libs") unityLibs = args[++i];
        }

        InstructionSetRegistry.RegisterInstructionSet<X86InstructionSet>(DefaultInstructionSets.X86_32);
        InstructionSetRegistry.RegisterInstructionSet<X86InstructionSet>(DefaultInstructionSets.X86_64);
        LibCpp2IlBinaryRegistry.RegisterBuiltInBinarySupport();

        Cpp2IL.Core.Logging.Logger.InfoLog += (m, s) => Console.WriteLine($"[Cpp2IL/{s}] {m.Trim()}");
        Cpp2IL.Core.Logging.Logger.WarningLog += (m, s) => Console.WriteLine($"[Cpp2IL/{s}] WARN {m.Trim()}");
        Cpp2IL.Core.Logging.Logger.ErrorLog += (m, s) => Console.WriteLine($"[Cpp2IL/{s}] ERROR {m.Trim()}");

        var sw = Stopwatch.StartNew();
        Cpp2IlApi.InitializeLibCpp2Il(gameAsm, meta, unityVersion, false);
        List<Cpp2IlProcessingLayer> layers = new() { new AttributeInjectorProcessingLayer() };
        foreach (var l in layers) l.PreProcess(Cpp2IlApi.CurrentAppContext, layers);
        foreach (var l in layers) l.Process(Cpp2IlApi.CurrentAppContext);
        var assemblies = new AsmResolverDllOutputFormatDefault().BuildAssemblies(Cpp2IlApi.CurrentAppContext);
        LibCpp2IlMain.Reset();
        Cpp2IlApi.CurrentAppContext = null;
        Console.WriteLine($"Cpp2IL finished in {sw.Elapsed}: {assemblies.Count} dummy assemblies");

        if (dummyDir != null)
        {
            Directory.CreateDirectory(dummyDir);
            foreach (var a in assemblies) a.Write(Path.Combine(dummyDir, $"{a.Name}.dll"));
        }

        Directory.CreateDirectory(outDir);
        foreach (var f in Directory.EnumerateFiles(outDir, "*.dll")) File.Delete(f);

        var opts = new GeneratorOptions
        {
            GameAssemblyPath = scan ? gameAsm : null,
            Source = assemblies,
            OutputDir = outDir,
            UnityBaseLibsDir = unityLibs,
        };
        using var lf = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information));
        sw.Restart();
        Il2CppInteropGenerator.Create(opts).AddLogger(lf.CreateLogger("Il2CppInteropGen")).AddInteropAssemblyGenerator().Run();
        Console.WriteLine($"Il2CppInterop finished in {sw.Elapsed}: {Directory.GetFiles(outDir, "*.dll").Length} interop assemblies in {outDir}");
        return 0;
    }
}
