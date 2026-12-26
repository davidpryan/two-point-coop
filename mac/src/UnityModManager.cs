// Built as UnityModManager.dll for the Mac package only. Unity Mod Manager is not used on a Mac; the mod is started by
// Loader.cs under BepInEx 5. This is the small part of UMM's API that the mod's Main uses, so TwoPointCoop.dll is the same
// file on Windows and Mac. Own code, not a copy of UMM. Keep the members in step with tools/UnityModManagerRef.cs.
using System;
using System.Collections.Generic;

namespace UnityModManagerNet
{
    [AttributeUsage(AttributeTargets.Class)]
    public class EnableReloadingAttribute : Attribute { }

    public class UnityModManager
    {
        public static readonly List<ModEntry> modEntries = new List<ModEntry>();
        public static Version version { get; private set; }

        public class ModInfo { public string Id; public string Version; public string AssemblyName; }

        public class ModEntry
        {
            public readonly string Path;
            public readonly ModInfo Info;
            public readonly ModLogger Logger;
            public Func<ModEntry, bool, bool> OnToggle;
            public Action<ModEntry> OnGUI;
            public Action<ModEntry> OnSaveGUI;
            public Action<ModEntry, float> OnUpdate;
            public Func<ModEntry, bool> OnUnload;
            public bool Active { get; set; }

            public ModEntry(string path, ModInfo info, Action<string> log)
            {
                Path = path; Info = info; Logger = new ModLogger(log);
            }

            public class ModLogger
            {
                readonly Action<string> _log;
                public ModLogger(Action<string> log) { _log = log; }
                public void Log(string s) { if (_log != null) _log(s); }
                public void Error(string s) { Log("ERROR " + s); }
                public void Warning(string s) { Log("WARNING " + s); }
            }
        }
    }
}
