// Reference-only stand-in for UnityModManager.dll (signatures only, after newman55/unity-mod-manager).
// Built by tools/build-mod.sh as a separate assembly named UnityModManager; never compile it into the mod.
using System; using System.Collections.Generic;
namespace UnityModManagerNet {
    [AttributeUsage(AttributeTargets.Class)] public class EnableReloadingAttribute : Attribute { }
    public class UnityModManager {
        public static readonly List<ModEntry> modEntries = new List<ModEntry>();
        public static Version version { get; private set; }
        public class ModInfo { public string Id; public string Version; public string AssemblyName; }
        public class ModEntry {
            public readonly string Path; public readonly ModInfo Info; public readonly ModLogger Logger;
            public Func<ModEntry, bool, bool> OnToggle; public Action<ModEntry> OnGUI; public Action<ModEntry> OnSaveGUI;
            public Action<ModEntry, float> OnUpdate; public Func<ModEntry, bool> OnUnload; public bool Active { get; set; }
            public class ModLogger { public void Log(string s) { } public void Error(string s) { } public void Warning(string s) { } }
        }
    }
}
