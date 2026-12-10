extern alias unitycore;
using System;
using HarmonyLib;
using Il2CppInterop.Runtime;
using TPS.Core.Rendering;
using GameObject = unitycore::UnityEngine.GameObject;
using UObject = unitycore::UnityEngine.Object;

namespace TpmCoop.Ui
{
    /// <summary>
    /// Where the co-op window draws, without ClassInjector (no custom MonoBehaviour on this Unity build).
    ///
    /// Plan (a): add an EXISTING game MonoBehaviour that has an OnGUI method to a DontDestroyOnLoad GameObject of ours, and
    /// Harmony-prefix that OnGUI to draw our IMGUI and skip the original. The component is
    /// TPS.Core.Rendering.SRPBatcherProfiler (TPS.Core; methods Awake, Update, OnGUI, ToggleStats [IL]), a debug overlay the
    /// game does not use in a normal run [guess]. Its own Awake (recorders) and Update (stats keys, batcher toggling) are
    /// prefixed to no-ops for OUR instance only: the prefixes compare the instance pointer (and a creating flag for the
    /// Awake inside AddComponent), so any other copy of the component, or any method IL2CPP folded with these, runs as before.
    ///
    /// Plan (b), when (a) cannot be set up or OnGUI never arrives: hotkeys (Hotkeys.cs) and toasts as the game's in-world
    /// messages (GameToast.cs). <see cref="Drawing"/> says which one is live.
    /// </summary>
    public static class UiHost
    {
        static GameObject _go;
        static IntPtr _comp;
        static bool _failed;
        internal static bool Creating;
        static double _createdAt;
        static int _draws;
        static bool _reportedDead;

        /// <summary>OnGUI has fired at least once on our component (plan a is live).</summary>
        public static bool Drawing { get { return _draws > 0; } }
        /// <summary>The window cannot draw (set up failed or no OnGUI after a while): use the fallback.</summary>
        public static bool Dead { get { return _failed || (!Drawing && _comp != IntPtr.Zero && Runner.Now - _createdAt > 10); } }

        public static bool IsOurs(IntPtr p) { return Creating || (p != IntPtr.Zero && p == _comp); }

        public static void Ensure()
        {
            if (_failed || _comp != IntPtr.Zero) { CheckDead(); return; }
            try
            {
                _go = new GameObject("TpmCoopUi");
                UObject.DontDestroyOnLoad(_go);
                Creating = true;
                try
                {
                    var c = _go.AddComponent(Il2CppType.Of<SRPBatcherProfiler>());
                    _comp = c == null ? IntPtr.Zero : c.Pointer;
                }
                finally { Creating = false; }
                if (_comp == IntPtr.Zero) { _failed = true; CoopPlugin.Say("[coop] ui: AddComponent(SRPBatcherProfiler) returned nothing; window off, hotkeys only"); return; }
                _createdAt = Runner.Now;
                CoopPlugin.Say("[coop] ui: co-op window host ready (SRPBatcherProfiler on TpmCoopUi)");
            }
            catch (Exception ex) { _failed = true; Creating = false; CoopPlugin.Error("ui host", ex); }
        }

        static void CheckDead()
        {
            if (_reportedDead || !Dead) return;
            _reportedDead = true;
            CoopPlugin.Say("[coop] ui: OnGUI never arrived; the co-op window is off. Hotkeys: " + Hotkeys.Help);
        }

        internal static void OnDraw() { _draws++; }
    }

    [HarmonyPatch(typeof(SRPBatcherProfiler), nameof(SRPBatcherProfiler.OnGUI))]
    static class UiHost_OnGUI
    {
        static bool Prefix(SRPBatcherProfiler __instance)
        {
            if (!UiHost.IsOurs(__instance.Pointer)) return true;
            UiHost.OnDraw();
            CoopUi.Draw();
            return false;
        }
    }

    [HarmonyPatch(typeof(SRPBatcherProfiler), nameof(SRPBatcherProfiler.Awake))]
    static class UiHost_Awake
    {
        static bool Prefix(SRPBatcherProfiler __instance) { return !UiHost.IsOurs(__instance.Pointer); }
    }

    [HarmonyPatch(typeof(SRPBatcherProfiler), nameof(SRPBatcherProfiler.Update))]
    static class UiHost_Update
    {
        static bool Prefix(SRPBatcherProfiler __instance) { return !UiHost.IsOurs(__instance.Pointer); }
    }
}
