// Compile-only stand-ins for the BepInEx 6 IL2CPP, HarmonyX and Unity API surface that campus/src/Game uses, so the cloud
// can type-check the plugin without game files or nuget (campus/tools/test.sh). Signatures follow BepInEx 6.0.0-be.793 and
// HarmonyX 2.10 as used by museum/src; they are NOT the real assemblies and never ship. The real build is campus/src/TpcCoop.csproj.
extern alias unitycore;
using System;
using System.Reflection;

namespace BepInEx
{
    [AttributeUsage(AttributeTargets.Class)]
    public class BepInPlugin : Attribute { public BepInPlugin(string guid, string name, string version) { } }
    public static class Paths { public static string GameRootPath = "."; public static string BepInExRootPath = "."; }
}
namespace BepInEx.Logging
{
    public class ManualLogSource { public void LogMessage(object o) { } public void LogError(object o) { } }
}
namespace BepInEx.Unity.IL2CPP
{
    public abstract class BasePlugin
    {
        public BepInEx.Logging.ManualLogSource Log = new BepInEx.Logging.ManualLogSource();
        public abstract void Load();
        public virtual bool Unload() { return false; }
        public T AddComponent<T>() where T : unitycore::UnityEngine.MonoBehaviour { return null; }
    }
}
namespace HarmonyLib
{
    public class HarmonyMethod { public HarmonyMethod(MethodInfo m) { } }
    public class Harmony
    {
        public Harmony(string id) { }
        public MethodInfo Patch(MethodBase original, HarmonyMethod prefix = null, HarmonyMethod postfix = null, HarmonyMethod transpiler = null, HarmonyMethod finalizer = null) { return null; }
    }
}
