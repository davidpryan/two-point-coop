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
        /// <summary>A co-op text field (chat, name, address...) has keyboard focus. Set by CoopUi.OnGUI every event; the gates only
        /// believe it while CoopUi is still drawing (<see cref="Fresh"/>), so a UI that stopped (exception, object gone) cannot keep the
        /// game's keyboard blocked.</summary>
        public static bool Typing;
        static readonly List<Rect> Rects = new List<Rect>();   // interactive co-op UI, in screen pixels, top-left origin
        static int _frame = -100;                               // Time.frameCount of the last BeginFrame (Repaint)
        static readonly bool[] PressOver = new bool[3];         // per mouse button: the press began over a co-op rectangle
        static bool _pressTracked;                              // the InputManager.Update postfix runs (PressOver is kept)

        /// <summary>Called from CoopUi.OnGUI on Repaint: forget last frame's rectangles and start again.</summary>
        public static void BeginFrame() { Rects.Clear(); _frame = Time.frameCount; }

        /// <summary>CoopUi drew within the last two frames: its rectangles and Typing are current. When the co-op UI stops drawing
        /// (its OnGUI throws before BeginFrame, the object is gone, the window was closed and nothing replaced the list) the gates open.</summary>
        static bool Fresh { get { return Time.frameCount - _frame <= 2; } }

        /// <summary>The co-op UI drew within the last frames.</summary>
        public static bool Drawing { get { return Fresh; } }

        /// <summary>Typing, as the gates see it.</summary>
        public static bool TypingNow { get { return Typing && Fresh; } }

        /// <summary>A rectangle (GUI units scaled by <paramref name="scale"/>) the co-op UI draws and wants the clicks of. Only the
        /// Repaint pass counts (the Layout and input passes of the same frame draw the same rectangles; adding them all grew the list
        /// with copies between two Repaints).</summary>
        public static void AddRect(Rect guiRect, float scale)
        {
            var e = Event.current;
            if (e != null && e.type != EventType.Repaint) return;
            Rects.Add(new Rect(guiRect.x * scale, guiRect.y * scale, guiRect.width * scale, guiRect.height * scale));
        }

        /// <summary>True when the pointer (screen pixels, bottom-left origin, as Input.mousePosition) is over an interactive co-op rectangle.</summary>
        public static bool OverWindow(Vector2 screenPos)
        {
            if (Rects.Count == 0 || !Fresh) return false;
            var p = new Vector2(screenPos.x, Screen.height - screenPos.y);
            for (int i = 0; i < Rects.Count; i++) if (Rects[i].Contains(p)) return true;
            return false;
        }
        public static bool OverWindow() { return OverWindow(Input.mousePosition); }

        /// <summary>The game's own "a text field is being edited" (InputManager.Update: the EventSystem's selected object has a
        /// TMP_InputField or InputField: hospital, staff and save names). The co-op chat keys stay off while it is true.</summary>
        public static bool GameEditingText()
        {
            try
            {
                var es = EventSystem.current;
                GameObject go = es == null ? null : es.currentSelectedGameObject;
                if (go == null || !go.activeInHierarchy) return false;
                return go.GetComponent<TMPro.TMP_InputField>() != null || go.GetComponent<InputField>() != null;
            }
            catch (Exception) { return false; }
        }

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
            try { if (TypingNow || Unattended) { result = false; return false; } } catch (Exception) { }
            return true;
        }

        /// <summary>An unattended test run ("noinput=1" in coop-test.flag, written by run-autotest.ps1 unless -AllowInput) while the bot
        /// runs: the game sees no keys, buttons or axes (mouse is left alone: the bot's cursor tools may read it). A stray key press or a gamepad (Rewired reads pads in the
        /// background) toggled pause and opened the pause menu in a marathon, freezing the clock for good.</summary>
        internal static bool Unattended { get { return Testing.LowMemory.NoInput && Bot.TestBot.Running; } }

        internal static bool AxisGate(ref float result)
        {
            try { if (TypingNow || Unattended) { result = 0f; return false; } } catch (Exception) { }
            return true;
        }

        /// <summary>GetMouseDown / GetMouseQuick: no press reaches the game over a co-op window.</summary>
        internal static bool MouseGate(ref bool result)
        {
            try { if (OverWindow()) { result = false; return false; } } catch (Exception) { }
            return true;
        }

        /// <summary>GetMouse / GetMouseUp: hidden only for a press that began over a co-op window. A press that began in the scene (a room
        /// or a camera drag) and is released over the window is released for the game too; hiding that release left the drag running.</summary>
        internal static bool HeldGate(int button, ref bool result)
        {
            try
            {
                bool hide = _pressTracked && button >= 0 && button < PressOver.Length ? PressOver[button] : OverWindow();
                if (hide) { result = false; return false; }
            }
            catch (Exception) { }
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

        // InputManager.Update postfix. IsMouseOverGui's getter (7 bytes of IL) and GetMouse/GetMouseUp/GetMouseDown (17 bytes) are under
        // Mono's inlining limit (20 bytes): a caller compiled with them inlined never runs the getter/gate patches (GetMouseWheel and the
        // *OnScene methods read the property inside InputManager itself). So the value the game stores is set here instead: over a co-op
        // window the property is true, and the quick-click and drag state Update just computed from the (gated, empty) raycasts is
        // corrected the way the game computes it for its own UI.
        static MethodInfo _setOverGui;
        static FieldInfo _quickScene, _quick, _drag, _dragStartOver;
        static bool _reflDone;

        internal static void AfterUpdate(InputManager im)
        {
            try
            {
                _pressTracked = true;
                bool over = OverWindow();
                for (int i = 0; i < PressOver.Length; i++)
                {
                    if (Input.GetMouseButtonDown(i)) PressOver[i] = over;
                    else if (!Input.GetMouseButton(i) && !Input.GetMouseButtonUp(i)) PressOver[i] = false;
                }
                if (!over || im == null) return;
                if (!_reflDone)
                {
                    _reflDone = true;
                    _setOverGui = AccessTools.PropertySetter(typeof(InputManager), "IsMouseOverGui");
                    _quickScene = AccessTools.Field(typeof(InputManager), "_quickClickOnScene");
                    _quick = AccessTools.Field(typeof(InputManager), "_quickClick");
                    _drag = AccessTools.Field(typeof(InputManager), "_dragButtonInfo");
                    Type di = AccessTools.Inner(typeof(InputManager), "DragInfo");
                    _dragStartOver = di == null ? null : AccessTools.Field(di, "StartDragWasOverGui");
                }
                if (_setOverGui != null) _setOverGui.Invoke(im, new object[] { true });
                var qs = _quickScene == null ? null : _quickScene.GetValue(im) as bool[];
                var q = _quick == null ? null : _quick.GetValue(im) as bool[];
                var drag = _drag == null ? null : _drag.GetValue(im) as Array;
                for (int i = 0; i < 3; i++)
                {
                    if (qs != null && i < qs.Length) qs[i] = false;
                    if (q != null && i < q.Length) q[i] = false;
                    if (drag != null && _dragStartOver != null && i < drag.Length && Input.GetMouseButtonDown(i))
                    {
                        object box = drag.GetValue(i);           // a struct: change the boxed copy, then put it back
                        _dragStartOver.SetValue(box, true);
                        drag.SetValue(box, i);
                    }
                }
            }
            catch (Exception) { }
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
    [HarmonyPatch] static class GateMouseUp { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetMouseUp"); } static bool Prefix(MouseButton mouseButton, ref bool __result) { return UiInput.HeldGate((int)mouseButton, ref __result); } }
    [HarmonyPatch] static class GateMouseHeld { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetMouse"); } static bool Prefix(MouseButton mouseButton, ref bool __result) { return UiInput.HeldGate((int)mouseButton, ref __result); } }
    [HarmonyPatch] static class GateMouseQuick { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "GetMouseQuick"); } static bool Prefix(ref bool __result) { return UiInput.MouseGate(ref __result); } }
    [HarmonyPatch] static class GateOverGui { static MethodBase TargetMethod() { return AccessTools.PropertyGetter(typeof(InputManager), "IsMouseOverGui"); } static void Postfix(ref bool __result) { UiInput.OverGuiPost(ref __result); } }
    // the stored "over UI" value and the click/drag state InputManager.Update derives from it (the getter patch above is bypassed where Mono inlines it)
    [HarmonyPatch] static class GateUpdate { static MethodBase TargetMethod() { return P.Find(typeof(InputManager), "Update"); } static void Postfix(InputManager __instance) { UiInput.AfterUpdate(__instance); } }
    [HarmonyPatch] static class GateRaycast
    {
        static MethodBase TargetMethod() { return P.Find(typeof(GraphicRaycaster), "Raycast", new[] { typeof(PointerEventData), typeof(List<RaycastResult>) }); }
        static bool Prefix(PointerEventData eventData) { return UiInput.RaycastGate(eventData); }
    }
}
