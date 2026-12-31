extern alias unitycore;
using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using TPS.Game;
using UnityEngine;
using UnityEngine.UI;
using Color = unitycore::UnityEngine.Color;
using GameObject = unitycore::UnityEngine.GameObject;
using Rect = unitycore::UnityEngine.Rect;
using RectTransform = unitycore::UnityEngine.RectTransform;
using Screen = unitycore::UnityEngine.Screen;
using UObject = unitycore::UnityEngine.Object;
using Vector2 = unitycore::UnityEngine.Vector2;

namespace TpmCoop.Ui
{
    /// <summary>
    /// Keeps clicks on the co-op window from reaching the museum behind it. The window is IMGUI, which the game does not know about, so
    /// it took the pointer to be over the museum. This puts invisible images of the game's own UI kind under the parts the window covers,
    /// and registers their raycaster with the game's InputManager (AddGraphicRayCaster, as the game's own menus do): the game then finds
    /// "the pointer is over the interface" by itself. No hook. If any of it is missing in some game version, it stays off for good and
    /// clicks go through as before.
    /// </summary>
    static class ClickShield
    {
        static GameObject _root;
        static GraphicRaycaster _caster;
        static readonly List<RectTransform> _parts = new List<RectTransform>();
        static readonly List<Rect> _last = new List<Rect>();
        static float _lastScale; static int _lastH;
        static IntPtr _manager;
        static bool _failed, _shown;

        /// <summary>Once per frame: the areas the co-op window covers, in window units (origin top left).</summary>
        public static void Tick(List<Rect> areas, float scale)
        {
            if (_failed) return;
            try { Update(areas, scale); }
            catch (Exception ex)
            {
                _failed = true;
                CoopPlugin.Error("coop window: clicks may reach the museum behind it", ex);
                // off, and out of the game's list first: the game must never meet a destroyed raycaster there
                try { Unregister(); } catch (Exception) { }
                try { if (_root != null) _root.SetActive(false); } catch (Exception) { }
            }
        }

        static void Update(List<Rect> areas, float scale)
        {
            if (areas.Count == 0)
            {
                if (_shown) { _root.SetActive(false); _shown = false; }
                return;
            }
            var app = GameApp.Instance; var im = app == null ? null : app.InputManager;
            if (im == null) return;
            if (_root == null) Make();
            if (_parts.Count == 0) _parts.Add(MakePart());
            if (_manager != im.Pointer) { im.AddGraphicRayCaster(_caster); _manager = im.Pointer; }
            if (!_shown) { _root.SetActive(true); _shown = true; _last.Clear(); }
            if (Same(areas, scale)) return;
            for (int i = 0; i < Math.Max(areas.Count, _parts.Count); i++)
            {
                if (i >= _parts.Count) _parts.Add(MakePart());
                var t = _parts[i];
                t.gameObject.SetActive(i < areas.Count);
                if (i >= areas.Count) continue;
                var r = areas[i];
                t.anchoredPosition = new Vector2(r.x * scale, Screen.height - (r.y + r.height) * scale);   // from the bottom left, in pixels
                t.sizeDelta = new Vector2(r.width * scale, r.height * scale);
            }
            _last.Clear(); _last.AddRange(areas); _lastScale = scale; _lastH = Screen.height;
        }

        static void Unregister()
        {
            var app = GameApp.Instance; var im = app == null ? null : app.InputManager;
            if (im != null && _caster != null && _manager == im.Pointer) im.RemoveGraphicRayCaster(_caster);
            _manager = IntPtr.Zero;
        }

        static bool Same(List<Rect> a, float scale)
        {
            if (a.Count != _last.Count || scale != _lastScale || Screen.height != _lastH) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].x != _last[i].x || a[i].y != _last[i].y || a[i].width != _last[i].width || a[i].height != _last[i].height) return false;
            return true;
        }

        static void Make()
        {
            _root = new GameObject("TpmCoopClickShield");
            UObject.DontDestroyOnLoad(_root);
            var canvas = _root.AddComponent(Il2CppType.Of<Canvas>()).Cast<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;
            _caster = _root.AddComponent(Il2CppType.Of<GraphicRaycaster>()).Cast<GraphicRaycaster>();
            _shown = true;
            CoopPlugin.Say("[coop] ui: click shield ready");
        }

        static RectTransform MakePart()
        {
            var go = new GameObject("part");
            go.transform.SetParent(_root.transform, false);
            var img = go.AddComponent(Il2CppType.Of<Image>()).Cast<Image>();
            img.color = new Color(0f, 0f, 0f, 0f);
            img.raycastTarget = true;
            var t = img.rectTransform;
            t.anchorMin = t.anchorMax = t.pivot = new Vector2(0f, 0f);
            return t;
        }
    }
}
