using System;
using System.Collections.Generic;
using System.Text;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>One line of text being typed, for a game whose own text boxes cannot be used (Two Point Museum: Unity's are partly
    /// stripped and may never see a key). The game side feeds characters and editing keys; this keeps the text and the caret.</summary>
    public sealed class TextEntry
    {
        public readonly int Max;
        string _text = "";
        int _caret;

        public TextEntry(int max, string text = "") { Max = max; Text = text; }

        public string Text
        {
            get { return _text; }
            set { _text = Clean(value); if (_text.Length > Max) _text = _text.Substring(0, Max); _caret = _text.Length; }
        }
        public int Caret { get { return _caret; } }

        /// <summary>Typed or pasted text goes in at the caret; control characters and line breaks do not, and it stops at Max.</summary>
        public void Insert(string s)
        {
            s = Clean(s);
            if (s.Length > Max - _text.Length) s = s.Substring(0, Math.Max(0, Max - _text.Length));
            if (s.Length > 0 && char.IsHighSurrogate(s[s.Length - 1])) s = s.Substring(0, s.Length - 1);
            if (s.Length == 0) return;
            _text = _text.Insert(_caret, s); _caret += s.Length;
        }
        public void Insert(char c) { Insert(c.ToString()); }

        // a pair of surrogates (an emoji) counts as one step
        int Before { get { return _caret >= 2 && char.IsLowSurrogate(_text[_caret - 1]) && char.IsHighSurrogate(_text[_caret - 2]) ? 2 : _caret > 0 ? 1 : 0; } }
        int After { get { return _caret + 1 < _text.Length && char.IsHighSurrogate(_text[_caret]) && char.IsLowSurrogate(_text[_caret + 1]) ? 2 : _caret < _text.Length ? 1 : 0; } }

        public void Backspace() { int n = Before; if (n > 0) { _text = _text.Remove(_caret - n, n); _caret -= n; } }
        public void Delete() { int n = After; if (n > 0) _text = _text.Remove(_caret, n); }
        public void Left() { _caret -= Before; }
        public void Right() { _caret += After; }
        public void Home() { _caret = 0; }
        public void End() { _caret = _text.Length; }
        public void Clear() { _text = ""; _caret = 0; }

        /// <summary>What to draw: the text (or as many stars, for a password) with a bar at the caret while it has the keyboard. Only the
        /// part around the caret when it is longer than <paramref name="chars"/>.</summary>
        public string Shown(bool focused, bool secret, bool bar, int chars)
        {
            string t = secret ? new string('*', _text.Length) : _text;
            int caret = _caret;
            chars = Math.Max(4, chars);
            if (t.Length >= chars)
            {
                int from = focused ? Math.Max(0, Math.Min(caret - chars * 3 / 4, t.Length - chars + 1)) : 0;
                t = t.Substring(from, Math.Min(chars - 1, t.Length - from)); caret = Math.Max(0, Math.Min(t.Length, caret - from));
            }
            return focused ? t.Insert(caret, bar ? "|" : " ") : t;
        }

        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder();
            foreach (char c in s) if (!char.IsControl(c) && c != '\uFFFF') sb.Append(c);
            return sb.ToString();
        }
    }

    /// <summary>Characters from key names, for when the only thing that can be read is which key went down (no typed characters).
    /// The key's own label on this keyboard ("ö", "q" on a French one) wins; signs above the digits are those of a US keyboard.</summary>
    public static class KeyChars
    {
        const string Plain = "`-=[]\\;',./1234567890", Shifted = "~_+{}|:\"<>?!@#$%^&*()";
        static readonly string[] Names = { "Backquote", "Minus", "Equals", "LeftBracket", "RightBracket", "Backslash", "Semicolon", "Quote", "Comma", "Period", "Slash",
            "Digit1", "Digit2", "Digit3", "Digit4", "Digit5", "Digit6", "Digit7", "Digit8", "Digit9", "Digit0" };

        /// <summary>Every key name that can give a character (names as in Unity's Input System).</summary>
        public static List<string> All()
        {
            var l = new List<string>(Names) { "Space", "NumpadPeriod", "NumpadMinus" };
            for (char c = 'A'; c <= 'Z'; c++) l.Add(c.ToString());
            for (int i = 0; i <= 9; i++) l.Add("Numpad" + i);
            return l;
        }

        /// <summary>The character for a key, or '\0'.</summary>
        public static char Of(string key, string label, bool shift)
        {
            if (string.IsNullOrEmpty(key)) return '\0';
            if (key == "Space") return ' ';
            if (key == "NumpadPeriod") return '.';
            if (key == "NumpadMinus") return '-';
            if (key.StartsWith("Numpad", StringComparison.Ordinal)) return key.Length == 7 && char.IsDigit(key[6]) ? key[6] : '\0';
            int at = Array.IndexOf(Names, key);
            char basic = at >= 0 ? Plain[at] : key.Length == 1 && key[0] >= 'A' && key[0] <= 'Z' ? char.ToLowerInvariant(key[0]) : '\0';
            if (basic == '\0') return '\0';
            char own = !string.IsNullOrEmpty(label) && label.Length == 1 && !char.IsControl(label[0]) ? char.ToLowerInvariant(label[0]) : basic;
            // a digit row that gives signs without shift (French) gives its digits with it
            if (basic >= '0' && basic <= '9') return own == basic ? (shift ? Shifted[at] : basic) : (shift ? basic : own);
            if (char.IsLetter(own)) return shift ? char.ToUpperInvariant(own) : own;
            if (at < 0) return own;
            if (!shift) return own;
            int s = Plain.IndexOf(own);
            return s >= 0 ? Shifted[s] : own;
        }
    }

    /// <summary>Lines for a label whose style cannot be asked to wrap.</summary>
    public static class TextWrap
    {
        /// <summary>The text with line breaks so that no line is longer than <paramref name="chars"/>; breaks at blanks, and inside a word
        /// only when the word alone is too long.</summary>
        public static string Break(string text, int chars, out int lines)
        {
            chars = Math.Max(8, chars); lines = 1;
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder();
            int col = 0;
            foreach (string para in text.Replace("\r", "").Split('\n'))
            {
                if (sb.Length > 0) { sb.Append('\n'); lines++; col = 0; }
                foreach (string w0 in para.Split(' '))
                {
                    string w = w0;
                    if (col > 0 && col + 1 + w.Length > chars) { sb.Append('\n'); lines++; col = 0; }
                    else if (col > 0) { sb.Append(' '); col++; }
                    while (w.Length > chars) { sb.Append(w.Substring(0, chars)).Append('\n'); lines++; w = w.Substring(chars); }
                    sb.Append(w); col += w.Length;
                }
            }
            return sb.ToString();
        }
    }

    /// <summary>A game may or may not hand Unity's old interface (IMGUI) its clicks and keys: with the new input system alone it draws, but
    /// nothing can be pressed. So both sides report what they see, and this says which one to believe: IMGUI as soon as it has seen
    /// one event of that kind, the game's input devices for presses that IMGUI stayed silent about.</summary>
    public sealed class InputPick<T>
    {
        /// <summary>How long a press waits for IMGUI to report the same one; shorter once IMGUI has missed one.</summary>
        public double Grace = 0.12, LaterGrace = 0.04;
        readonly Queue<KeyValuePair<double, T>> _waiting = new Queue<KeyValuePair<double, T>>();
        bool _missed;
        public bool ImguiWorks { get; private set; }

        /// <summary>IMGUI delivered an event of this kind: from now on it is the only source.</summary>
        public void Imgui() { ImguiWorks = true; _waiting.Clear(); }

        /// <summary>The input device saw a press.</summary>
        public void Device(T what, double now) { if (!ImguiWorks && _waiting.Count < 32) _waiting.Enqueue(new KeyValuePair<double, T>(now, what)); }

        /// <summary>The next press that must be handled from the device, in order; false when there is none (yet).</summary>
        public bool Take(double now, out T what)
        {
            what = default(T);
            if (ImguiWorks || _waiting.Count == 0 || now - _waiting.Peek().Key < (_missed ? LaterGrace : Grace)) return false;
            what = _waiting.Dequeue().Value; _missed = true;
            return true;
        }

        public void Forget() { _waiting.Clear(); }
    }

    /// <summary>Which keyboard keys a game's own controls use, read from its Input System actions as JSON (InputActionAsset.ToJson).</summary>
    public static class GameKeys
    {
        const string Mark = "<Keyboard>/";

        /// <summary>Lower-case key names ("g", "tab", "f8"). Empty when nothing can be read.</summary>
        public static HashSet<string> FromJson(string json)
        {
            var res = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; json != null && (i = json.IndexOf(Mark, i, StringComparison.OrdinalIgnoreCase)) >= 0;)
            {
                i += Mark.Length;
                int j = i;
                while (j < json.Length && char.IsLetterOrDigit(json[j])) j++;
                if (j > i) res.Add(json.Substring(i, j - i).ToLowerInvariant());
            }
            return res;
        }

        /// <summary>The wanted key when it is free or the player chose it; else the first free one of the others; "" = none is free.</summary>
        public static string Pick(string want, bool chosen, ICollection<string> used, params string[] others)
        {
            if (string.IsNullOrEmpty(want) || want.Equals("none", StringComparison.OrdinalIgnoreCase)) return "";
            if (chosen || !used.Contains(want.ToLowerInvariant())) return want;
            foreach (string o in others) if (!used.Contains(o.ToLowerInvariant())) return o;
            return "";
        }
    }
}
