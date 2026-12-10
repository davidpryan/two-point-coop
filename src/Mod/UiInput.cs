using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Mod.Probes;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TwoPointCoop.Mod
{
    /// <summary>Keeps the co-op IMGUI from leaking into the game. The game reads keys and buttons through ONE class, TH20.InputManager
    /// (GetKey*, GetButton* (Rewired), GetAxis, GetMouse*), and decides "pointer over UI" from its own IsMouseOverGui, computed from
    /// uGUI raycasts (which know nothing about IMGUI). So: while a co-op text field has focus every key/button/axis read returns
    /// "nothing pressed"; while the pointer is over a co-op window IsMouseOverGui reads true (the game's own "UI is under the pointer"
    /// path: no scene clicks, no wheel zoom), mouse button reads return false, and uGUI's raycaster returns no hits (so game buttons
    /// below the window are not clicked). Every patch is tolerant: a throw lets the game carry on as vanilla.</summary>
    public static class UiInput
    {
        /// <summary>A co-op text field (chat, name, address...) has keyboard focus.</summary>
        public static bool Typing;
        static readonly List<Rect> Rects = new List<Rect>();   // interactive co-op UI, in screen pixels, top-left origin

        /// <summary>Called from CoopUi.OnGUI on Repaint: forget last frame's rectangles and start again.</summary>
        public static void BeginFrame() { Rects.Clear(); }
        /// <summary>A rectangle (GUI units scaled by <paramref name="scale"/>) the co-op UI draws and wants the clicks of.</summary>
        public static void AddRect(Rect guiRect, float scale)
        {
            Rects.Add(new Rect(guiRect.x * scale, guiRect.y * scale, guiRect.width * scale, guiRect.height * scale));
        }

        /// <summary>True when the pointer (screen pixels, bottom-left origin, as Input.mousePosition) is over an interactive co-op rectangle.</summary>
        public static bool OverWindow(Vector2 screenPos)
        {
            if (Rects.Count == 0) return false;
            var p = new Vector2(screenPos.x, Screen.height - screenPos.y);
            for (int i = 0; i < Rects.Count; i++) if (Rects[i].Contains(p)) return true;
            return false;
        }
        public static bool OverWindow() { return OverWindow(Input.mousePosition); }

        public static int Install(Harmony h)
        {
            int ok = 0;
            foreach (Type t in typeof(UiInput).Assembly.GetTypes().Where(t => t.Namespace == "TwoPointCoop.Mod.UiPatches" && t.GetCustomAttributes(typeof(HarmonyPatch), true).Length > 0))
            {
                try { h.CreateClassProcessor(t).Patch(); ok++; }
                catch (Exception ex) { Log.Error("ui input patch " + t.Name + " failed (that gate is inactive)", ex); }
            }
            Log.Write("[coop] ui input gates installed: " + ok);
            return ok;
        }

        // ---- the bodies the patches call (never throw)

        internal static bool KeyGate(ref bool result)
        {
            try { if (Typing) { result = false; return false; } } catch (Exception) { }
            return true;
        }

        internal static bool AxisGate(ref float result)
        {
            try { if (Typing) { result = 0f; return false; } } catch (Exception) { }
            return true;
        }

        internal static bool MouseGate(ref bool result)
        {
            try { if (OverWindow()) { result = false; return false; } } catch (Exception) { }
            return true;
        }

        internal static void OverGuiPost(ref bool result)
        {
            try { if (!result && OverWindow()) result = true; } catch (Exception) { }
        }

        internal static bool RaycastGate(PointerEventData eventData)
        {
            try { if (eventData != null && OverWindow(eventData.position)) return false; } catch (Exception) { }
            return true;
        }
    }
}

namespace TwoPointCoop.Mod.UiPatches
{
    // keys and Rewired buttons: nothing pressed while a co-op text field has focus
    [HarmonyPatch] static class GateGetKey { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetKey"); } static bool Prefix(ref bool __result) { return UiInput.KeyGate(ref __result); } }
    [HarmonyPatch] static class GateGetKeyDown { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetKeyDown"); } static bool Prefix(ref bool __result) { return UiInput.KeyGate(ref __result); } }
    [HarmonyPatch] static class GateGetKeyUp { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetKeyUp"); } static bool Prefix(ref bool __result) { return UiInput.KeyGate(ref __result); } }
    [HarmonyPatch] static class GateGetButton { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetButton"); } static bool Prefix(ref bool __result) { return UiInput.KeyGate(ref __result); } }
    [HarmonyPatch] static class GateGetButtonDown { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetButtonDown"); } static bool Prefix(ref bool __result) { return UiInput.KeyGate(ref __result); } }
    [HarmonyPatch] static class GateGetButtonUp { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetButtonUp"); } static bool Prefix(ref bool __result) { return UiInput.KeyGate(ref __result); } }
    [HarmonyPatch] static class GateGetAxis { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetAxis"); } static bool Prefix(ref float __result) { return UiInput.AxisGate(ref __result); } }

    // pointer: over a co-op window the game sees "mouse over UI" and no mouse buttons
    [HarmonyPatch] static class GateMouseDown { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetMouseDown"); } static bool Prefix(ref bool __result) { return UiInput.MouseGate(ref __result); } }
    [HarmonyPatch] static class GateMouseUp { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetMouseUp"); } static bool Prefix(ref bool __result) { return UiInput.MouseGate(ref __result); } }
    [HarmonyPatch] static class GateMouseHeld { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetMouse"); } static bool Prefix(ref bool __result) { return UiInput.MouseGate(ref __result); } }
    [HarmonyPatch] static class GateMouseQuick { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetMouseQuick"); } static bool Prefix(ref bool __result) { return UiInput.MouseGate(ref __result); } }
    [HarmonyPatch] static class GateOverGui { static MethodBase TargetMethod() { return AccessTools.PropertyGetter(typeof(InputManager), "IsMouseOverGui"); } static void Postfix(ref bool __result) { UiInput.OverGuiPost(ref __result); } }
    [HarmonyPatch] static class GateRaycast
    {
        static MethodBase TargetMethod() { return P.Find(typeof(GraphicRaycaster), "Raycast", new[] { typeof(PointerEventData), typeof(List<RaycastResult>) }); }
        static bool Prefix(PointerEventData eventData) { return UiInput.RaycastGate(eventData); }
    }
}
