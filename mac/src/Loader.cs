// TwoPointCoopLoader.dll: the BepInEx 5 plugin that starts the Hospital mod on a Mac, where there is no Unity Mod Manager.
// It starts the mod at the same moment UMM does on Windows (just before TH20.Bootstrapper.Awake; see install-player.ps1).
using System;
using System.IO;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace TwoPointCoop.Mac
{
    [BepInPlugin("com.davidpryan.twopointcoop.macloader", "Two Point Co-op (Mac loader)", "1.0.0")]
    public class Loader : BaseUnityPlugin
    {
        /// <summary>First line "ok" or "failed", then the mod's status. The launcher app reads it to tell whether the mod loaded.</summary>
        const string StatusFile = "mac-status.txt";
        static Loader _self;
        static bool _started;
        static string _dir;

        void Awake()
        {
            _self = this;
            _dir = Path.GetDirectoryName(Info.Location) + Path.DirectorySeparatorChar;
            // The mod keeps coop.cfg in the working folder. Started from Finder or Steam that can be "/", so set it.
            try { Directory.SetCurrentDirectory(Paths.GameRootPath); }
            catch (Exception ex) { Logger.LogWarning("could not set the working folder: " + ex.Message); }
            Host.Create();
            try
            {
                MethodInfo m = AccessTools.Method(AccessTools.TypeByName("TH20.Bootstrapper"), "Awake");
                new Harmony("com.davidpryan.twopointcoop.macloader").Patch(m, new HarmonyMethod(typeof(Loader), "StartMod"));
            }
            catch (Exception ex) { Logger.LogWarning("no hook on Bootstrapper.Awake, starting the mod a little later: " + ex.Message); }
        }

        static void StartMod()
        {
            if (_started) return;
            _started = true;
            try
            {
                string json = File.ReadAllText(_dir + "Info.json");
                var info = new UnityModManager.ModInfo { Id = "TwoPointCoop", AssemblyName = "TwoPointCoop.dll", Version = JsonUtility.FromJson<InfoJson>(json).Version };
                var entry = new UnityModManager.ModEntry(_dir, info, s => _self.Logger.LogInfo(s));
                UnityModManager.modEntries.Add(entry);
                entry.Active = Mod.Main.Load(entry) && entry.OnToggle(entry, true);
            }
            catch (Exception ex) { Mod.Main.Status = "FAILED: " + ex.Message; _self.Logger.LogError(ex); }
            try { File.WriteAllText(_dir + StatusFile, (Mod.Main.Active ? "ok" : "failed") + "\n" + Mod.Main.Status + "\n"); }
            catch (Exception ex) { _self.Logger.LogWarning("status file: " + ex.Message); }
        }

        [Serializable] class InfoJson { public string Version = ""; }

        /// <summary>On its own object, because some games destroy BepInEx's. Starts the mod if the hook never fired, and shows why
        /// the mod is off: on Windows the UMM window says so, here nothing else would.</summary>
        class Host : MonoBehaviour
        {
            int _frames;
            bool _hidden;

            public static void Create()
            {
                var go = new GameObject("TwoPointCoopMacLoader");
                go.hideFlags = HideFlags.HideAndDontSave;
                DontDestroyOnLoad(go);
                go.AddComponent<Host>();
            }

            void Update() { if (!_started && ++_frames > 60) StartMod(); }

            void OnGUI()
            {
                if (!_started || Mod.Main.Active || _hidden) return;
                GUILayout.BeginArea(new Rect(20, 20, 560, 120), GUI.skin.box);
                GUILayout.Label("Two Point Co-op is off. " + Mod.Main.Status);
                if (GUILayout.Button("OK", GUILayout.Width(80))) _hidden = true;
                GUILayout.EndArea();
            }
        }
    }
}
