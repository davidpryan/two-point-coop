extern alias unitycore;
using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Coop;
using UnityEngine;
using Color = unitycore::UnityEngine.Color;
using Rect = unitycore::UnityEngine.Rect;
using TextAnchor = UnityEngine.TextAnchor;
using Texture2D = unitycore::UnityEngine.Texture2D;

namespace TpmCoop.Ui
{
    /// <summary>Drawing with what this build of Unity kept of IMGUI (no DrawTexture, no word wrap or rich text switches, no CalcSize):
    /// filled areas are boxes with a white background, long text is broken into lines here, and other people's text goes through
    /// CoopText.NoMarkup. A style that cannot be made falls back to the game's plain one.</summary>
    static class Skin
    {
        /// <summary>Average width of a letter at the sizes used here.</summary>
        public const float CharWidth = 7.2f, LineHeight = 18f;
        static GUIStyle _left, _right, _center, _button, _field, _fill;
        static bool _fillFailed;

        static GUIStyle Label(TextAnchor a)
        {
            var plain = GUI.skin.label;
            try { return Aligned(plain, a); } catch (Exception) { return plain; }
        }
        static GUIStyle Aligned(GUIStyle from, TextAnchor a) { return new GUIStyle(from) { alignment = a, fontSize = 13 }; }

        static GUIStyle Left { get { return _left ?? (_left = Label(TextAnchor.UpperLeft)); } }
        static GUIStyle Right { get { return _right ?? (_right = Label(TextAnchor.UpperRight)); } }
        static GUIStyle Center { get { return _center ?? (_center = Label(TextAnchor.MiddleCenter)); } }

        static readonly Dictionary<string, GUIContent> _content = new Dictionary<string, GUIContent>(StringComparer.Ordinal);
        static GUIContent Content(string s)
        {
            GUIContent c;
            s = s ?? "";
            if (_content.TryGetValue(s, out c)) return c;
            if (_content.Count > 400) _content.Clear();
            return _content[s] = new GUIContent(s);
        }

        public static void Fill(Rect r, Color c)
        {
            var old = GUI.color;
            GUI.color = c;
            if (!_fillFailed) { try { FillCore(r); GUI.color = old; return; } catch (Exception ex) { _fillFailed = true; CoopPlugin.Error("coop ui: filled boxes", ex); } }
            GUI.Box(r, "");
            GUI.color = old;
        }
        static void FillCore(Rect r)
        {
            if (_fill == null)
            {
                var st = new GUIStyle(GUI.skin.label);
                st.normal.background = Texture2D.whiteTexture;
                _fill = st;
            }
            GUI.Box(r, Content(""), _fill);
        }

        /// <summary>One line of text with a dark shadow, readable on any background.</summary>
        public static void Shadow(Rect r, string text, Color c, int align = 0)
        {
            var st = align == 0 ? Left : align == 1 ? Center : Right;
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, c.a); GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), Content(text), st);
            GUI.color = c; GUI.Label(r, Content(text), st);
            GUI.color = old;
        }

        /// <summary>Text (already in lines) on a dark ground about its size: a player's colour alone is hard to read on a busy museum.</summary>
        public static void Backed(Rect r, string text, Color c, bool right = false)
        {
            int most = 0, at = 0;
            for (int i = 0; i <= text.Length; i++) if (i == text.Length || text[i] == '\n') { most = Math.Max(most, i - at); at = i + 1; }
            float w = Math.Min(r.width, most * CharWidth + 8f);
            Fill(new Rect(right ? r.x + r.width - w + 3f : r.x - 3f, r.y, w, r.height), new Color(0f, 0f, 0f, 0.6f * c.a));
            Shadow(r, text, c, right ? 2 : 0);
        }

        /// <summary>Text over as many lines as it needs; returns the height used.</summary>
        public static float Text(float x, float y, float w, string text, Color c)
        {
            int lines;
            string t = TextWrap.Break(text, (int)(w / CharWidth), out lines);
            float h = lines * LineHeight + 4;
            var old = GUI.color; GUI.color = c;
            GUI.Label(new Rect(x, y, w + 20, h + 4), Content(t), Left);
            GUI.color = old;
            return h;
        }
        public static float Text(float x, float y, float w, string text) { return Text(x, y, w, text, White); }

        public static float HeightOf(string text, float w) { int lines; TextWrap.Break(text, (int)(w / CharWidth), out lines); return lines * LineHeight + 4; }

        public static void Lines(Rect r, string broken, Color c) { var old = GUI.color; GUI.color = c; GUI.Label(r, Content(broken), Center); GUI.color = old; }

        public static readonly Color White = new Color(1f, 1f, 1f, 1f), Good = new Color(0.55f, 1f, 0.6f, 1f), Warn = new Color(1f, 0.9f, 0.45f, 1f), Bad = new Color(1f, 0.55f, 0.5f, 1f), Dim = new Color(0.8f, 0.8f, 0.8f, 1f);

        public static Color Player(int index, float a = 1f) { var c = CoopText.PlayerColor(index); return new Color(c[0], c[1], c[2], a); }

        /// <summary>True when pressed. Greyed and dead when not enabled.</summary>
        public static bool Button(Rect r, string text, bool enabled = true)
        {
            bool hit = enabled && UiInput.Clicked(r);
            var old = GUI.color;
            if (!enabled) GUI.color = new Color(old.r, old.g, old.b, 0.4f);
            if (_button == null) _button = GUI.skin.button;
            GUI.Button(r, Content(text), _button);   // drawn only: UiInput decides about clicks, whichever way they arrive
            GUI.color = old;
            return hit;
        }

        public static void FieldBox(Rect r, string text, bool focused)
        {
            Fill(r, focused ? new Color(0.1f, 0.14f, 0.2f, 0.95f) : new Color(0f, 0f, 0f, 0.6f));
            Fill(new Rect(r.x, r.y + r.height - 1f, r.width, 1f), focused ? White : Dim);
            if (_field == null) _field = Left;
            GUI.Label(new Rect(r.x + 4, r.y + 2, r.width - 6, r.height - 2), Content(CoopText.NoMarkup(text)), _field);
        }

        public static void Panel(Rect r) { Fill(r, new Color(0.07f, 0.09f, 0.13f, 0.93f)); }
    }
}
