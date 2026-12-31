extern alias unitycore;
using System;
using System.Collections.Generic;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using UnityEngine;
using UnityEngine.InputSystem;
using KeyCode = unitycore::UnityEngine.KeyCode;
using Rect = unitycore::UnityEngine.Rect;
using Screen = unitycore::UnityEngine.Screen;
using Vector2 = unitycore::UnityEngine.Vector2;

namespace TpmCoop.Ui
{
    /// <summary>
    /// Clicks and typing for the co-op window. The game runs on Unity's new Input System; whether Unity's old interface (IMGUI) still
    /// gets mouse and key events there is not certain, and most of its text box functions are stripped from this build. So:
    /// * IMGUI events are used as soon as one arrives; until then the mouse and keyboard are read from the Input System (Core InputPick).
    /// * Text boxes are our own (Core TextEntry): <see cref="Field"/> draws one and gives it the keyboard when clicked.
    /// Tick runs once per frame before anything is drawn; the rest is called from inside OnGUI. Each device read has its own try.
    /// </summary>
    public static class UiInput
    {
        static readonly InputPick<Vector2> Mouse = new InputPick<Vector2>();
        static readonly InputPick<string> Keys = new InputPick<string>();
        static readonly List<Rect> _rects = new List<Rect>(), _drawing = new List<Rect>();
        static readonly HashSet<string> _said = new HashSet<string>();
        static List<KeyValuePair<Key, string>> _charKeys;
        static float _scale = 1f;
        static Vector2 _pointer;      // where the mouse is, in window units
        static bool _click; static Vector2 _clickAt;   // the press this draw pass may use
        static bool _fieldHit;
        static int _frame, _mutedUntil, _fieldFrame;
        static double _repeatAt;
        static TextEntry _focus;

        /// <summary>The text box that has the keyboard, or null.</summary>
        public static TextEntry Focus
        {
            get { return _focus; }
            set
            {
                if (_focus == value) return;
                _focus = value; Keys.Forget(); _fieldFrame = _frame;
                if (value != null) LocalView.HoldGameKeys(true);   // given back in Tick, a moment later: the Esc or Enter that ends the typing is not the game's
            }
        }
        static int _typedFrame = -10;
        public static bool Typing { get { return _focus != null; } }
        /// <summary>Typing, or done with it only just now: the key that closed a text box is not a hotkey as well.</summary>
        public static bool JustTyped { get { return Typing || _choosing != null || _frame - _typedFrame <= 2; } }

        // ---- a key for the Settings: until one is pressed the keyboard is theirs
        static Action<string> _choosing;
        static int _chosenFrame = -10, _askedFrame;
        static List<KeyValuePair<Key, string>> _choices;
        public static bool ChoosingKey { get { return _choosing != null; } }
        /// <summary>A key is being chosen, or was only just: it is not a hotkey as well.</summary>
        public static bool JustChoseKey { get { return _choosing != null || _frame - _chosenFrame <= 2; } }

        /// <summary>Every key press goes to <paramref name="got"/> (a key name, or "Esc") and not to the game, until EndChoosing or until
        /// the window stops asking for it (KeepChoosing, once per frame that draws).</summary>
        public static void ChooseKey(Action<string> got) { Focus = null; _choosing = got; _askedFrame = _frame; LocalView.HoldGameKeys(true); }
        public static void KeepChoosing() { _askedFrame = _frame; }
        public static void EndChoosing() { if (_choosing == null) return; _choosing = null; _chosenFrame = _typedFrame = _frame; }

        static void ReadChoice()
        {
            _chosenFrame = _typedFrame = _frame;
            if (_frame - _askedFrame > 20) { EndChoosing(); return; }   // the window is not drawn any more
            var kb = Keyboard.current;
            if (kb == null) return;
            if (kb.escapeKey.wasPressedThisFrame) { _choosing("Esc"); return; }
            if (_choices == null)
            {
                var l = new List<KeyValuePair<Key, string>>();
                foreach (string n in KeyNames.InputSystem()) { Key k; if (Enum.TryParse(n, out k)) l.Add(new KeyValuePair<Key, string>(k, n)); }
                _choices = l;
            }
            foreach (var kv in _choices)
            {
                var c = kb[kv.Key];
                if (c != null && c.wasPressedThisFrame) { _choosing(kv.Value); return; }
            }
        }

        /// <summary>Enter and Esc in the text box with the keyboard (set by the window): name "Enter" or "Esc".</summary>
        public static Action<string> OnEnterOrEsc;

        /// <summary>The key that opened a text box is not typed into it.</summary>
        public static void MuteTyping() { _mutedUntil = _frame + 2; Keys.Forget(); }

        static void Once(string what, Exception ex) { if (_said.Add(what)) CoopPlugin.Error("coop input: " + what, ex); }

        /// <summary>True when the player touched mouse or keyboard since the last frame (for "away").</summary>
        public static bool Active { get; private set; }

        // ---- once per frame

        public static void Tick()
        {
            _frame++;
            Active = false;
            LocalView.KeepGameKeys();
            if (_focus == null && _choosing == null && _frame - _typedFrame > 2) LocalView.HoldGameKeys(false);
            try { ReadMouse(); } catch (Exception ex) { Once("mouse", ex); }
            if (_focus != null)
            {
                _typedFrame = _frame;
                if (_frame - _fieldFrame > 20) { Focus = null; return; }   // its box is not drawn any more: the keys belong to the game again
                try { ReadKeys(); } catch (Exception ex) { Once("keyboard", ex); }
                string k;
                while (Keys.Take(Runner.Now, out k)) Type(k);
            }
            if (_choosing != null) { try { ReadChoice(); } catch (Exception ex) { EndChoosing(); Once("choosing a key", ex); } }
            try { ReadAnyKey(); } catch (Exception ex) { Once("any key", ex); }
        }

        /// <summary>Once per frame: the game treats the pointer over these areas as over its own interface (ClickShield).</summary>
        public static void Shield()
        {
            // our buttons act when the mouse goes down: what they closed stays covered until it is up again, or that click would end on the museum
            bool down = false;
            try { down = LeftDown(); } catch (Exception ex) { Once("mouse button", ex); }
            if (down && _covered.Count > 0) { _downFrame = _frame; if (_rects.Count > 0 && _frame - _paintFrame <= 5) KeepLarger(); }
            else if (_frame - _downFrame > 1) { _covered.Clear(); if (_frame - _paintFrame <= 5) _covered.AddRange(_rects); }   // nothing painted lately: nothing to cover
            ClickShield.Tick(_covered, _scale);
        }
        static void KeepLarger() { foreach (var r in _rects) if (!_covered.Contains(r)) _covered.Add(r); }
        static bool LeftDown() { var m = UnityEngine.InputSystem.Mouse.current; return m != null && m.leftButton.isPressed; }
        static readonly List<Rect> _covered = new List<Rect>();
        static int _downFrame = -10;
        /// <summary>Painted within the last frames.</summary>
        public static bool Drew { get { return _frame - _paintFrame <= 5; } }
        static int _paintFrame = -10;
        /// <summary>This GUI event draws (the others only lay out or carry input). True when that cannot be told.</summary>
        public static bool Painting { get { try { return PaintingCore(); } catch (Exception) { return true; } } }
        /// <summary>This GUI event only asks for sizes: everything here has fixed places, so there is nothing to do.</summary>
        public static bool LayingOut { get { try { return LayoutCore(); } catch (Exception) { return false; } } }
        static bool LayoutCore() { Event e = Event.current; return e != null && e.type == EventType.Layout; }
        static bool PaintingCore() { Event e = Event.current; return e == null || e.type == EventType.Repaint; }

        static void ReadMouse()
        {
            var m = UnityEngine.InputSystem.Mouse.current;
            if (m == null) return;
            Vector2 p = MousePixels(m);
            p = new Vector2(p.x / _scale, (Screen.height - p.y) / _scale);
            if (Math.Abs(p.x - _pointer.x) + Math.Abs(p.y - _pointer.y) > 1f) Active = true;
            _pointer = p;
            if (m.leftButton.wasPressedThisFrame) { Active = true; Mouse.Device(p, Runner.Now); }
        }

        static bool _noPosition;
        static Vector2 MousePixels(UnityEngine.InputSystem.Mouse m)
        {
            if (!_noPosition) { try { return GameMouse(); } catch (Exception ex) { _noPosition = true; Once("game mouse position", ex); } }
            return DeviceMouse(m);
        }
        static Vector2 GameMouse() { return GameApp.Instance.InputManager.GetMousePosition(); }
        static Vector2 DeviceMouse(UnityEngine.InputSystem.Mouse m) { return m.position.ReadValue(); }

        static void ReadAnyKey() { var kb = Keyboard.current; if (kb != null && kb.anyKey.isPressed) Active = true; }

        static void ReadKeys()
        {
            if (Keys.ImguiWorks) return;
            var kb = Keyboard.current;
            if (kb == null) return;
            double now = Runner.Now;
            bool ctrl = kb.ctrlKey.isPressed || Command(kb), shift = kb.shiftKey.isPressed;
            if (ctrl) { if (kb[Key.V].wasPressedThisFrame) Keys.Device("Paste", now); }
            else if (!kb.altKey.isPressed || kb.rightAltKey.isPressed)
            {
                if (_charKeys == null)
                {
                    _charKeys = new List<KeyValuePair<Key, string>>();
                    foreach (string n in KeyChars.All()) { Key k; if (Enum.TryParse(n, out k)) _charKeys.Add(new KeyValuePair<Key, string>(k, n)); }
                }
                foreach (var kv in _charKeys)
                {
                    var c = kb[kv.Key];
                    if (c == null || !c.wasPressedThisFrame) continue;
                    char ch = KeyChars.Of(kv.Value, c.displayName, shift);
                    if (ch != '\0') Keys.Device("=" + ch, now);
                }
            }
            if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame) Keys.Device("Enter", now);
            if (kb.escapeKey.wasPressedThisFrame) Keys.Device("Esc", now);
            if (kb.leftArrowKey.wasPressedThisFrame) Keys.Device("Left", now);
            if (kb.rightArrowKey.wasPressedThisFrame) Keys.Device("Right", now);
            if (kb.homeKey.wasPressedThisFrame) Keys.Device("Home", now);
            if (kb.endKey.wasPressedThisFrame) Keys.Device("End", now);
            if (kb.deleteKey.wasPressedThisFrame) Keys.Device("Delete", now);
            if (kb.backspaceKey.wasPressedThisFrame) { Keys.Device("Back", now); _repeatAt = now + 0.45; }
            else if (kb.backspaceKey.isPressed && now >= _repeatAt) { Keys.Device("Back", now); _repeatAt = now + 0.05; }
        }

        static bool Command(Keyboard kb) { return kb.leftCommandKey.isPressed || kb.rightCommandKey.isPressed; }

        /// <summary>A key by its name, pressed this frame (hotkeys: always from the Input System, as F8).</summary>
        public static bool Pressed(Key k) { try { return k != Key.None && PressedCore(k); } catch (Exception ex) { Once("hotkey", ex); return false; } }
        static bool PressedCore(Key k) { var c = Control(k); return c != null && c.wasPressedThisFrame; }
        public static bool Held(Key k) { try { return HeldCore(k); } catch (Exception ex) { Once("held key", ex); return false; } }
        // the hotkeys are read every frame: each key is looked up once per keyboard
        static readonly Dictionary<Key, UnityEngine.InputSystem.Controls.KeyControl> _controls = new Dictionary<Key, UnityEngine.InputSystem.Controls.KeyControl>();
        static IntPtr _controlsOf;
        static UnityEngine.InputSystem.Controls.KeyControl Control(Key k)
        {
            var kb = Keyboard.current;
            if (kb == null) return null;
            if (kb.Pointer != _controlsOf) { _controls.Clear(); _controlsOf = kb.Pointer; }
            UnityEngine.InputSystem.Controls.KeyControl c;
            if (!_controls.TryGetValue(k, out c)) _controls[k] = c = kb[k];
            return c;
        }
        static bool HeldCore(Key k) { var c = Control(k); return c != null && c.isPressed; }

        // ---- typing

        static void Type(string k)
        {
            var f = _focus;
            if (f == null) return;
            if (k[0] == '=') { if (_frame > _mutedUntil) f.Insert(k.Substring(1)); return; }
            switch (k)
            {
                case "Back": f.Backspace(); break;
                case "Delete": f.Delete(); break;
                case "Left": f.Left(); break;
                case "Right": f.Right(); break;
                case "Home": f.Home(); break;
                case "End": f.End(); break;
                case "Paste": f.Insert(Clipboard); break;
                case "Enter": case "Esc":
                    if (_frame <= _mutedUntil) break;
                    var h = OnEnterOrEsc;
                    if (h != null) h(k);
                    break;
            }
        }

        /// <summary>The clipboard ("" when it cannot be read).</summary>
        public static string Clipboard
        {
            get { try { return ReadClip(); } catch (Exception ex) { Once("paste", ex); return ""; } }
        }
        static string ReadClip() { return GUIUtility.systemCopyBuffer ?? ""; }
        public static bool Copy(string text) { try { WriteClip(text); return true; } catch (Exception ex) { Once("copy", ex); return false; } }
        static void WriteClip(string text) { GUIUtility.systemCopyBuffer = text; }

        // ---- inside OnGUI

        /// <summary>At the start of every OnGUI call.</summary>
        public static void BeginDraw(float scale)
        {
            _scale = scale; _click = false; _fieldHit = false;
            try { BeginCore(); } catch (Exception ex) { Once("events", ex); }
        }

        static void BeginCore()
        {
            Event e = Event.current;
            if (e == null) return;
            switch (e.type)
            {
                case EventType.MouseDown:
                    Mouse.Imgui();
                    if (e.button == 0) { _click = true; _clickAt = e.mousePosition; }
                    break;
                case EventType.KeyDown:
                    Keys.Imgui();
                    if (_focus != null) { ImguiKey(e); e.Use(); } else if (_choosing != null) e.Use();
                    break;
                case EventType.Repaint:
                    _drawing.Clear();
                    Vector2 at;
                    if (Mouse.Take(Runner.Now, out at)) { _click = true; _clickAt = at; }
                    break;
            }
        }

        static void ImguiKey(Event e)
        {
            char c = e.character;
            if (c != '\0' && c != '\n' && c != '\r' && c != '\t' && c != 27 && c != 8 && c != 127) { if ((!e.control || e.alt) && !e.command) { Type("=" + c); return; } if (e.keyCode == KeyCode.None) return; }
            switch (e.keyCode)
            {
                case KeyCode.Backspace: Type("Back"); break;
                case KeyCode.Delete: Type("Delete"); break;
                case KeyCode.LeftArrow: Type("Left"); break;
                case KeyCode.RightArrow: Type("Right"); break;
                case KeyCode.Home: Type("Home"); break;
                case KeyCode.End: Type("End"); break;
                case KeyCode.Return: case KeyCode.KeypadEnter: Type("Enter"); break;
                case KeyCode.Escape: Type("Esc"); break;
                case KeyCode.V: if (e.control || e.command) Type("Paste"); break;
            }
        }

        /// <summary>At the end of every OnGUI call: a click beside every text box takes the keyboard away from it, and one beside every button ends choosing a key.</summary>
        public static void EndDraw()
        {
            if (_click && !_fieldHit && _focus != null) Focus = null;
            if (_click) EndChoosing();   // a click that no button took
            _click = false;
            try { EndCore(); } catch (Exception) { }
        }
        static void EndCore()
        {
            Event e = Event.current;
            if (e != null && e.type == EventType.Repaint) { _rects.Clear(); _rects.AddRange(_drawing); _paintFrame = _frame; }
        }

        /// <summary>A part of the screen that belongs to the co-op window: no ping through it.</summary>
        public static void Cover(Rect r) { _drawing.Add(r); }
        public static bool OverWindow { get { foreach (var r in _rects) if (In(r, _pointer)) return true; return false; } }

        static bool In(Rect r, Vector2 p) { return p.x >= r.x && p.x < r.x + r.width && p.y >= r.y && p.y < r.y + r.height; }

        /// <summary>The left mouse button went down inside r. One press is used once.</summary>
        public static bool Clicked(Rect r)
        {
            if (!_click || !In(r, _clickAt)) return false;
            _click = false;
            try { UseCore(); } catch (Exception) { }
            return true;
        }
        static void UseCore() { Event e = Event.current; if (e != null && e.type == EventType.MouseDown) e.Use(); }

        /// <summary>A one-line text box.</summary>
        public static void Field(Rect r, TextEntry entry, bool secret = false)
        {
            if (Clicked(r)) { Focus = entry; _fieldHit = true; }
            bool on = _focus == entry;
            if (on) _fieldFrame = _frame;
            Skin.FieldBox(r, entry.Shown(on, secret, on && (int)(Runner.Now * 2) % 2 == 0, (int)((r.width - 10) / Skin.CharWidth)), on);
        }
    }
}
