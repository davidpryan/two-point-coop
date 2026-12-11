extern alias unitycore;
using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Coop;
using UnityEngine;
using Color = unitycore::UnityEngine.Color;
using KeyCode = unitycore::UnityEngine.KeyCode;
using Matrix4x4 = unitycore::UnityEngine.Matrix4x4;
using Rect = unitycore::UnityEngine.Rect;
using Screen = unitycore::UnityEngine.Screen;
using Vector3 = unitycore::UnityEngine.Vector3;

namespace TpcCoop.Game
{
    /// <summary>Draws <see cref="CoopWindowModel"/> with IMGUI from CampusPump.OnGUI and reads the hotkey. No decisions here:
    /// rows, clicks and keys are handled (and tested) in src/Shared. A fixed box laid out by hand with only GUI.Box / Label /
    /// TextField / Button, as Museum does, so it keeps working even where GUI.Window's delegate would need ClassInjector.
    /// Never throws into the game.</summary>
    public static class CoopWindow
    {
        public static CoopWindowModel Model;
        static GUIStyle _button;
        static int _errors;
        static float _h = 300;
        const float W = 460, Line = 24, Pad = 10;
        static KeyCode _key = KeyCode.F8;
        static bool _keyInited, _legacyInputDead;

        public static void Toast(string text, ToastKind kind)
        {
            var m = Model;
            if (m != null) m.Toast(text, kind);
            CampusLog.Say("[coop] toast " + kind + ": " + text);
        }

        /// <summary>Once per frame from CampusPump.Update.</summary>
        public static void Keys()
        {
            var m = Model;
            if (m == null || _legacyInputDead) return;
            try
            {
                if (!_keyInited)
                {
                    _keyInited = true;
                    KeyCode k;
                    if (Enum.TryParse(m.KeyName, true, out k) && k != KeyCode.None) _key = k;
                    else CampusLog.Say("[coop] coop.cfg: bad hotkey '" + m.KeyName + "', using F8");
                    m.KeyName = _key.ToString();
                }
                if (!Input.GetKeyDown(_key)) return;
                bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
                bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                m.Key(ctrl, shift);
            }
            catch (Exception ex)
            {
                // the game may use only the new Input System (legacy Input throws): the window button still works
                _legacyInputDead = true;
                CampusLog.Error("hotkeys off (legacy Input unavailable); use the Co-op button at the main menu", ex);
            }
        }

        static bool Button(Rect r, string text) { return GUI.Button(r, new GUIContent(text), _button); }

        /// <summary>From CampusPump.OnGUI.</summary>
        public static void Draw()
        {
            var m = Model;
            if (m == null) return;
            try
            {
                if (_button == null) _button = GUI.skin.button;
                float scale = Math.Max(1f, Math.Min(2.5f, Screen.height / 1080f));
                Matrix4x4 old = GUI.matrix;
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
                try
                {
                    float sw = Screen.width / scale, sh = Screen.height / scale;
                    string menu = m.MenuButton, status = m.StatusLine;
                    if (m.Open) DrawWindow(m, 40, 60);
                    else if (menu != null) { if (Button(new Rect(sw - 170, 10, 160, 30), menu)) m.Open = true; }
                    else if (status != null) GUI.Label(new Rect(10, sh - 28, 760, 24), status);
                    DrawToasts(m, sw);
                }
                finally { GUI.matrix = old; }
            }
            catch (Exception ex) { if (_errors++ < 5) CampusLog.Error("coop window", ex); }
        }

        static void DrawToasts(CoopWindowModel m, float sw)
        {
            float y = 14;
            Color old = GUI.color;
            foreach (var t in m.VisibleToasts())
            {
                GUI.color = t.Kind == ToastKind.Good ? new Color(0.55f, 1f, 0.6f, t.Alpha) : t.Kind == ToastKind.Warn ? new Color(1f, 0.9f, 0.45f, t.Alpha)
                          : t.Kind == ToastKind.Error ? new Color(1f, 0.55f, 0.5f, t.Alpha) : new Color(1f, 1f, 1f, t.Alpha);
                float bw = Math.Min(640f, 40f + t.Text.Length * 7.5f);
                GUI.Box(new Rect((sw - bw) / 2f, y, bw, 28f), t.Text);
                y += 32f;
            }
            GUI.color = old;
        }

        static void DrawWindow(CoopWindowModel m, float x, float y0)
        {
            List<UiRow> rows = m.Rows();
            float lx = x + Pad, w = W - 2 * Pad, y = y0 + 26;
            GUI.Box(new Rect(x, y0, W, _h), rows.Count > 0 ? rows[0].Text : "");
            string click = null;
            float lastY = y;
            for (int i = 1; i < rows.Count; i++)
            {
                var r = rows[i];
                bool inlineNext = i + 1 < rows.Count && rows[i + 1].Inline;
                switch (r.Kind)
                {
                    case UiRowKind.Title:
                        GUI.Label(new Rect(lx, y + 4, w, Line), r.Text);
                        lastY = y; y += Line + 6;
                        break;
                    case UiRowKind.Label:
                    case UiRowKind.Error:
                    {
                        float hgt = r.Text.Length > 60 ? Line * 2 : Line;
                        Color c = GUI.color;
                        if (r.Kind == UiRowKind.Error) GUI.color = new Color(1f, 0.55f, 0.5f, 1f);
                        GUI.Label(new Rect(lx, y, w, hgt), r.Text);
                        GUI.color = c;
                        lastY = y; y += hgt + 2;
                        break;
                    }
                    case UiRowKind.Field:
                    {
                        float fw = inlineNext ? (r.Id == "port" ? 70 : w - 95 - 140) : w - 95;
                        GUI.Label(new Rect(lx, y, 90, Line), r.Text);
                        m.Set(r.Id, GUI.TextField(new Rect(lx + 95, y, fw, Line - 2), m.Get(r.Id)));
                        lastY = y; y += Line + 4;
                        break;
                    }
                    case UiRowKind.Button:
                        if (r.Inline)
                        {
                            float bx = lx + 95 + (r.Id == "host" ? 80 : w - 95 - 135);
                            if (Button(new Rect(bx, lastY, lx + w - bx, Line), r.Text)) click = r.Id;
                        }
                        else
                        {
                            if (Button(new Rect(lx, y, Math.Max(170f, Math.Min(w, 30f + r.Text.Length * 7.5f)), Line + 2), r.Text)) click = r.Id;
                            lastY = y; y += Line + 8;
                        }
                        break;
                    case UiRowKind.Player:
                    {
                        var pc = CoopText.PlayerColor(r.Player);
                        Color c = GUI.color;
                        GUI.color = new Color(pc[0], pc[1], pc[2], 1f);
                        GUI.Label(new Rect(lx + 10, y, w - 10, Line), r.Text);
                        GUI.color = c;
                        lastY = y; y += Line;
                        break;
                    }
                }
            }
            _h = y - y0 + Pad;
            if (click != null) m.Click(click);
        }
    }
}
