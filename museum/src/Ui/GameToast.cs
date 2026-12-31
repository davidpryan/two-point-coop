extern alias unitycore;
using System;
using HarmonyLib;
using TPS.Game;
using Vector3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop.Ui
{
    /// <summary>Fallback (b) for toasts when the IMGUI window cannot draw: the game's own floating in-world messages
    /// (InWorldMessages.ShowMessage, the "+$50" style popups) in front of the camera. The InWorldMessages instance is taken
    /// from its per-frame OnUpdate. Only inside a museum. [guess: the default prefab shows plain text]</summary>
    public static class GameToast
    {
        internal static InWorldMessages Messages;
        static int _errors;

        public static void Show(string text)
        {
            var m = Messages;
            if (m == null) return;
            if (!Sys.LevelUp) { Messages = null; return; }   // Batch 26b: the instance is the level's; it may be gone after a leave or reload
            try
            {
                var app = GameApp.Instance;
                var cam = app == null ? null : app.MainCamera;
                if (cam == null) return;
                var t = cam.transform;
                Vector3 at = t.position + t.forward * 25f;
                m.ShowMessage(text, at, 5f, 0f, m._prefabDefaultMesasge);
            }
            catch (Exception ex) { if (_errors++ < 3) CoopPlugin.Error("in-world toast", ex); }
        }
    }

    [HarmonyPatch(typeof(InWorldMessages), nameof(InWorldMessages.OnUpdate))]
    static class GameToast_Capture
    {
        static void Postfix(InWorldMessages __instance) { GameToast.Messages = __instance; }
    }

    [HarmonyPatch(typeof(InWorldMessages), nameof(InWorldMessages.Destroy))]
    static class GameToast_Release
    {
        static void Prefix(InWorldMessages __instance)
        {
            var m = GameToast.Messages;
            if (m != null && m.Pointer == __instance.Pointer) GameToast.Messages = null;
        }
    }
}
