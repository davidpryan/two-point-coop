using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TwoPointCoop.Mod.Probes;
using UnityEngine;
using UnityModManagerNet;

namespace TwoPointCoop.Mod
{
    [EnableReloading]
    public static class Main
    {
        public const string HarmonyId = "com.davidpryan.twopointcoop";
        public const string ModVersion = "0.14.103";
        public static UnityModManager.ModEntry Entry;
        public static Harmony Harmony;
        public static bool Active;
        public static int PatchedCount;
        public static string Status = "not loaded";
        static GameObject _overlayGo;
        static GameObject _botGo;   // AUTOTEST
        static string _portText = "7777";
        static string _saveError = "";

        public static bool Load(UnityModManager.ModEntry entry)
        {
            Entry = entry;
            entry.OnToggle = OnToggle;
            entry.OnUnload = OnUnload;
            entry.OnGUI = OnSettingsGUI;
            entry.OnSaveGUI = e => { var err = Settings.Save(); if (err != null) _saveError = err; };
            Log.Init(entry.Path);
            Log.Write("TwoPointCoop " + entry.Info.Version + " loading");
            Settings.LoadCfg();
            _portText = Settings.Port.ToString();
            return true;   // OnToggle(true) installs the patches
        }

        static bool OnToggle(UnityModManager.ModEntry entry, bool value)
        {
            if (value) Start(); else Stop();
            return true;
        }

        static void Start()
        {
            if (Active) return;
            try
            {
                string ver = Game.VersionString;
                Log.Write("Game version " + ver + " (tested: " + string.Join(", ", Game.TestedVersions) + ")");
                if (!Game.VersionTested && !Settings.AllowUntestedVersion)
                {
                    Status = "REFUSED: game " + ver + " is not a tested version; set allow_untested=1 in coop.cfg to override";
                    Log.Error(Status);
                    return;
                }
                if (!Game.VersionTested) Log.Write("WARNING untested game version " + ver + " allowed by override");

                Harmony = new Harmony(HarmonyId);
                // Test copies only: does nothing unless coop-test.flag is in the game folder (see docs/TESTING.md).
                Testing.SecondInstance.Apply(Harmony, Log.Write);
                Testing.LowMemory.Apply(Harmony, Log.Write);   // only with "lowmem=1" in coop-test.flag (run-autotest.ps1 -LowMemory)
                PatchedCount = PatchProbes(Harmony);
                // Co-op bridge: game intercepts (pass-through in Role.Solo) and the IGameBridge instance the session uses.
                Bridge.GameBridge.Create();
                Net.CoopRunner.Create();   // co-op session; does nothing in Role.Solo
                PatchedCount += Bridge.Intercepts.Install(Harmony);
                PatchedCount += UiInput.Install(Harmony);   // keeps typing and clicks in the co-op UI away from the game
                Active = true;
                Status = "probe mode active, " + PatchedCount + " patches";

                _overlayGo = new GameObject("TwoPointCoopOverlay");
                UnityEngine.Object.DontDestroyOnLoad(_overlayGo);
                _overlayGo.AddComponent<Overlay>();
                _overlayGo.AddComponent<CoopUi>();
                // coop.cfg role=host|client (scripted copies, the test bot) starts a session at once; otherwise the player uses the co-op window
                string cerr;
                if (Settings.Role == Role.Host) Settings.Ctl.TryHost(Core.Coop.LinkKind.Tcp, Settings.Port, out cerr);
                else if (Settings.Role == Role.Client) Settings.Ctl.TryJoin(Core.Coop.LinkKind.Tcp, Settings.HostIp, Settings.Port, out cerr);
                Log.Write(Status + "; role=" + Settings.Role);
                // AUTOTEST: scripted run from code when coop.cfg has autotest=<name> (docs/AUTOTEST.md)
                if (!string.IsNullOrEmpty(Settings.AutoTest))
                {
                    _botGo = new GameObject("TwoPointCoopTestBot");
                    UnityEngine.Object.DontDestroyOnLoad(_botGo);
                    Bot.TestBot.Begin(Settings.AutoTest, Entry.Path, _botGo);
                }
            }
            catch (Exception ex)
            {
                Status = "FAILED: " + ex.Message;
                Log.Error("start failed", ex);
            }
        }

        /// <summary>PatchAll over our assembly, one patch class at a time so one bad target is reported by name.
        /// Fails loudly (exception) on zero patches or any expected class missing.</summary>
        static int PatchProbes(Harmony h)
        {
            var failed = new List<string>();
            var wanted = new HashSet<Type>(ProbeSet.Expected);
            foreach (Type t in typeof(Main).Assembly.GetTypes().Where(t => t.Namespace != "TwoPointCoop.Mod.Bridge" && t.Namespace != "TwoPointCoop.Mod.UiPatches" && t.GetCustomAttributes(typeof(HarmonyPatch), true).Length > 0))
            {
                try
                {
                    h.CreateClassProcessor(t).Patch();
                    wanted.Remove(t);
                }
                catch (Exception ex) { failed.Add(t.Name + ": " + ex.Message); Log.Error("patch class " + t.Name + " failed", ex); }
            }
            int n = 0;
            foreach (MethodBase m in h.GetPatchedMethods())
            {
                n++;
                Log.Write("patched " + m.DeclaringType.FullName + "." + m.Name + "(" + string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name).ToArray()) + ")");
            }
            if (n == 0) throw new InvalidOperationException("Harmony patched 0 methods");
            foreach (Type t in wanted) failed.Add(t.Name + ": never applied");
            if (failed.Count > 0)
            {
                string msg = failed.Count + " expected patch(es) missing: " + string.Join("; ", failed.ToArray());
                h.UnpatchAll(HarmonyId);
                throw new InvalidOperationException(msg);
            }
            return n;
        }

        static void Stop()
        {
            try { if (Harmony != null) Harmony.UnpatchAll(HarmonyId); } catch (Exception ex) { Log.Error("unpatch", ex); }
            Harmony = null;
            Net.CoopRunner.Shutdown();
            Bridge.GameBridge.Dispose();
            if (_overlayGo != null) { UnityEngine.Object.Destroy(_overlayGo); _overlayGo = null; }
            if (_botGo != null) { UnityEngine.Object.Destroy(_botGo); _botGo = null; }   // AUTOTEST
            Active = false;
            Status = "stopped";
            Log.Write("stopped (patches removed)");
            Log.FlushFile();
        }

        static bool OnUnload(UnityModManager.ModEntry entry)
        {
            Stop();
            Game.App = null;
            return true;
        }

        static void OnSettingsGUI(UnityModManager.ModEntry entry)
        {
            GUILayout.Label("Status: " + Status);
            GUILayout.Label("Game version " + Game.VersionString + (Game.VersionTested ? " (tested)" : " (UNTESTED)"));
            GUILayout.Label("Co-op: " + Net.CoopRunner.Phase);
            GUILayout.Label("Host, join and leave from the in-game co-op window: press " + Settings.Hotkey + ", or use the Co-op button on the main menu.");
            GUILayout.BeginHorizontal();
            GUILayout.Label("Player name", GUILayout.Width(100));
            Settings.PlayerName = GUILayout.TextField(Settings.PlayerName ?? "", 24, GUILayout.Width(200));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Default host IP", GUILayout.Width(100));
            Settings.HostIp = GUILayout.TextField(Settings.HostIp ?? "", GUILayout.Width(200));
            GUILayout.Label("Port", GUILayout.Width(40));
            _portText = GUILayout.TextField(_portText ?? "", 5, GUILayout.Width(60));
            int p; if (int.TryParse(_portText, out p) && Core.Coop.CoopController.ValidPort(p)) Settings.Port = p;
            GUILayout.EndHorizontal();
            if (GUILayout.Button("Save to coop.cfg", GUILayout.Width(160))) _saveError = Settings.Save() ?? "";
            GUILayout.Label(string.IsNullOrEmpty(_saveError) ? "coop.cfg: " + Settings.CfgSource : "Could not save: " + _saveError);
            GUILayout.Label("Name, IP and port are saved here when you close this window or press Save, and when you host or join.");
        }
    }
}
