// A stand-in for Unity's immediate-mode GUI, for tools/ui-check only (never part of a mod): enough of UnityEngine to compile and run
// the co-op window here. It keeps Unity's rules that broke the window before:
//  - every event is a pair, Layout then the event, and GUILayout must meet the same controls in both (Unity throws "Getting control N's
//    position in a group with only N controls"); a control of another kind in the same place, which Unity lets through with a wrong
//    rectangle, is reported too;
//  - Begin and End calls must match; window functions run after OnGUI; a used event asks for no rectangles;
//  - a window only grows by itself.
// Sizes are those of Unity's standard skin with Arial 13, close enough to see a row that is wider or a window that is taller than its place.
using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityEngine
{
    public class Object { }
    public class Component : Object { public T GetComponent<T>() where T : class { return null; } }
    public class MonoBehaviour : Component { }
    public class GameObject : Object { public bool activeInHierarchy = true; public bool Editing; public T GetComponent<T>() where T : class, new() { return Editing ? new T() : null; } }

    public struct Vector2
    {
        public float x, y; public Vector2(float a, float b) { x = a; y = b; }
        public static implicit operator Vector2(Vector3 v) { return new Vector2(v.x, v.y); }
    }
    public struct Vector3
    {
        public float x, y, z; public Vector3(float a, float b, float c) { x = a; y = b; z = c; }
        public static Vector3 one { get { return new Vector3(1, 1, 1); } }
    }
    public struct Quaternion { public static Quaternion identity { get { return default(Quaternion); } } public static Quaternion Euler(float x, float y, float z) { return default(Quaternion); } }
    /// <summary>Only the scale is kept: nothing here is drawn turned.</summary>
    public struct Matrix4x4
    {
        float _s; public float S { get { return _s == 0 ? 1 : _s; } }
        public static Matrix4x4 Scale(Vector3 v) { return new Matrix4x4 { _s = v.x }; }
        public static Matrix4x4 TRS(Vector3 p, Quaternion q, Vector3 s) { return new Matrix4x4 { _s = s.x }; }
        public static Matrix4x4 operator *(Matrix4x4 a, Matrix4x4 b) { return new Matrix4x4 { _s = a.S * b.S }; }
    }
    public struct Color
    {
        public float r, g, b, a;
        public Color(float r, float g, float b, float a = 1f) { this.r = r; this.g = g; this.b = b; this.a = a; }
        public static Color white { get { return new Color(1, 1, 1); } }
        public override string ToString() { return r + "," + g + "," + b + "," + a; }
    }
    public struct Rect
    {
        public float x, y, width, height;
        public Rect(float x, float y, float w, float h) { this.x = x; this.y = y; width = w; height = h; }
        public float xMax { get { return x + width; } } public float yMax { get { return y + height; } }
        public bool Contains(Vector2 p) { return p.x >= x && p.x < xMax && p.y >= y && p.y < yMax; }
        public override string ToString() { return "(x:" + x + ", y:" + y + ", w:" + width + ", h:" + height + ")"; }
    }
    public static class Mathf
    {
        public static float Abs(float a) { return Math.Abs(a); } public static float Ceil(float a) { return (float)Math.Ceiling(a); }
        public static float Max(float a, float b) { return Math.Max(a, b); } public static int Max(int a, int b) { return Math.Max(a, b); }
        public static float Min(float a, float b) { return Math.Min(a, b); }
        public static float Clamp(float v, float lo, float hi) { return v < lo ? lo : v > hi ? hi : v; } public static float Clamp01(float v) { return Clamp(v, 0, 1); }
    }
    public enum TextureFormat { ARGB32 } public enum HideFlags { HideAndDontSave }
    public class Texture2D : Object
    {
        public static readonly Texture2D whiteTexture = new Texture2D(1, 1, TextureFormat.ARGB32, false);
        public HideFlags hideFlags; public Texture2D(int w, int h, TextureFormat f, bool mips) { }
        public void SetPixel(int x, int y, Color c) { } public void Apply() { }
    }
    public class Camera : Object
    {
        public static Camera main;
        public Func<Vector3, Vector3> Project = v => new Vector3(v.x, v.z, v.y);
        public Vector3 WorldToScreenPoint(Vector3 v) { return Project(v); }
    }
    public static class Screen { public static int width = 1920, height = 1080; }
    public static class Time { public static int frameCount; public static float realtimeSinceStartup; }
    public static class Input
    {
        public static readonly HashSet<KeyCode> Held = new HashSet<KeyCode>(); public static Vector3 mousePosition;
        public static bool GetKey(KeyCode k) { return Held.Contains(k); }
        public static bool GetMouseButton(int i) { return false; } public static bool GetMouseButtonDown(int i) { return false; } public static bool GetMouseButtonUp(int i) { return false; }
    }
    public enum KeyCode
    {
        None = 0, Backspace = 8, Tab = 9, Return = 13, Escape = 27, Space = 32, Alpha0 = 48, Alpha1, Alpha2, Alpha3, Alpha4, Alpha5, Alpha6, Alpha7, Alpha8, Alpha9,
        A = 97, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z, Delete = 127, KeypadEnter = 271, UpArrow = 273, DownArrow, RightArrow, LeftArrow, Insert, Home, End,
        F1 = 282, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12, RightShift = 303, LeftShift, RightControl, LeftControl, RightAlt, LeftAlt, Mouse0 = 323
    }
    public enum EventType { MouseDown, MouseUp, MouseMove, MouseDrag, KeyDown, KeyUp, ScrollWheel, Repaint, Layout, Used }
    public class Event
    {
        public static Event current;
        public EventType type; public KeyCode keyCode; public char character; public bool alt, control, command, shift; public Vector2 delta; public int button;
        public Vector2 Screen;   // pixels, from the top left
        public Vector2 mousePosition { get { return new Vector2(Screen.x / GUI.matrix.S - Ui.Origin.x, Screen.y / GUI.matrix.S - Ui.Origin.y); } }
        public void Use() { if (type == EventType.Layout || type == EventType.Repaint) Ui.Fault("Event.Use() on a " + type + " event"); else type = EventType.Used; }
    }
    public enum TextAnchor { UpperLeft, UpperRight, MiddleLeft, MiddleCenter, MiddleRight }
    public class RectOffset { public int left, right, top, bottom; public RectOffset(int l, int r, int t, int b) { left = l; right = r; top = t; bottom = b; } }
    public class GUIContent { public string text = "", tooltip = ""; public GUIContent() { } public GUIContent(string t) { text = t; } public GUIContent(string t, string tip) { text = t; tooltip = tip; } }
    public class GUIStyle
    {
        public TextAnchor alignment; public bool wordWrap, richText = true; public int fontSize; public string Name = "";
        public RectOffset margin = new RectOffset(4, 4, 4, 4), padding = new RectOffset(3, 3, 3, 3);
        public sealed class State { public Texture2D background; } public State normal = new State();
        public GUIStyle() { }
        public GUIStyle(GUIStyle o) { Name = o.Name; alignment = o.alignment; wordWrap = o.wordWrap; richText = o.richText; fontSize = o.fontSize; margin = o.margin; padding = o.padding; }
        int Size { get { return fontSize > 0 ? fontSize : 13; } }
        // Arial (Helvetica) widths, thousandths of the size, from the space to the tilde
        static readonly int[] W = { 278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,556,556,333,500,278,556,500,722,500,500,500,334,260,334,584 };
        float Text(string t) { float w = 0; foreach (char c in t) w += c >= ' ' && c <= '~' ? W[c - ' '] : 600; return w * Size / 1000f; }
        public Vector2 CalcSize(GUIContent c) { var lines = (c.text ?? "").Split('\n'); return new Vector2(lines.Max(l => Text(l)) + padding.left + padding.right, lines.Length * Line + padding.top + padding.bottom); }
        public float LineH { get { return Line; } }
        public List<string> Break(string t, float width)
        {
            var res = new List<string>(); float room = Math.Max(1, width - padding.left - padding.right);
            foreach (string line in t.Split('\n'))
            {
                string cur = "";
                foreach (string word in line.Split(' ')) if (wordWrap && cur.Length > 0 && Text(cur + " " + word) > room) { res.Add(cur); cur = word; } else cur = cur.Length > 0 ? cur + " " + word : word;
                res.Add(cur);
            }
            return res;
        }
        float Line { get { return (float)Math.Ceiling(Size * 1.15f); } }
        public float CalcHeight(GUIContent c, float width)
        {
            if (!wordWrap) return CalcSize(c).y;
            float room = Math.Max(1, width - padding.left - padding.right); int n = 0;
            foreach (string line in (c.text ?? "").Split('\n'))
            {
                n++; float x = 0;
                foreach (string word in line.Split(' ')) { float ww = Text(word), sp = x > 0 ? Text(" ") : 0; if (x > 0 && x + sp + ww > room) { n++; x = ww; } else x += sp + ww; while (x > room) { n++; x -= room; } }
            }
            return n * Line + padding.top + padding.bottom;
        }
        public static implicit operator GUIStyle(string name) { return name == "Button" ? GUI.skin.button : GUI.skin.label; }
    }
    public class GUISkin { public GUIStyle label = new GUIStyle { Name = "label", wordWrap = true }, button = new GUIStyle { Name = "button", padding = new RectOffset(6, 6, 3, 3) }, box = new GUIStyle { Name = "box" }, textField = new GUIStyle { Name = "text" }, toggle = new GUIStyle { Name = "toggle", padding = new RectOffset(18, 3, 3, 3) }, window = new GUIStyle { Name = "window" }; }

    /// <summary>The bookkeeping behind GUI and GUILayout, and what the driver reads: the controls of the last Repaint, and the faults.</summary>
    public static class Ui
    {
        public sealed class Control { public string Kind, Text, Name; public Rect Screen; public bool Enabled, Visible; public int Id, Window; }
        public static readonly List<Control> Controls = new List<Control>();      // of the last Repaint, screen pixels
        public static readonly List<string> Drawn = new List<string>();           // every text of the last Repaint
        public static readonly List<string> Faults = new List<string>();
        public static string Where = ""; internal static bool On; internal static GUIStyle Style; public static bool CheckText;
        public static void Fault(string what) { Faults.Add(what + (Where.Length > 0 ? "   [" + Where + "]" : "")); }

        internal sealed class Node
        {
            public string Kind, Text; public GUIStyle Style; public float FixW = -1, FixH = -1, SpaceH; public Rect R; public readonly List<Node> Kids = new List<Node>(); public int Cursor; public bool Group, Horizontal;
            public float Content;   // a scroll view's inner height
        }
        internal static Vector2 Origin;                 // of the window or scroll view that is drawn, GUI units
        internal static Rect Clip; internal static int Window; internal static bool Hot = true;   // Hot: this event may land in the window that is drawn
        internal static readonly List<Node> Stack = new List<Node>();
        static readonly Dictionary<int, Node> Roots = new Dictionary<int, Node>();
        static int _nextId; internal static string NextName;
        public static readonly Dictionary<int, string> Names = new Dictionary<int, string>();
        static EventType Now { get { return Event.current.type; } }

        sealed class Win { public int Id; public Rect R; public Action<int> F; public string Title; public Color C; public Matrix4x4 M; }
        static readonly List<Win> Windows = new List<Win>();
        static readonly Dictionary<int, float> Grown = new Dictionary<int, float>();

        /// <summary>Runs between a Layout pass and its event: what other threads change there, and time that passes.</summary>
        public static Action Between;
        /// <summary>One event as Unity sends it: Layout, then the event itself.</summary>
        public static void Send(Event e, params Action[] onGui)
        {
            Pass(new Event { type = EventType.Layout, Screen = e.Screen }, onGui); Time.realtimeSinceStartup += 0.0004f;
            if (Between != null) Between();
            Pass(e, onGui); Time.realtimeSinceStartup += 0.0004f;
        }

        static void Pass(Event e, Action[] all)
        {
            Event.current = e;
            if (e.type == EventType.Repaint) { Controls.Clear(); Drawn.Clear(); }
            if (e.type != EventType.Layout && e.type != EventType.Used) Names.Clear();
            _nextId = 1; Windows.Clear();
            foreach (var a in all) { Fresh(); Begin(0); a(); End(0); }
            foreach (var w in Windows)
            {
                Fresh(); GUI.matrix = w.M; Window = w.Id; Origin = new Vector2(w.R.x, w.R.y); Clip = w.R; _nextId = 1000 * (Windows.IndexOf(w) + 1);
                var m = new Vector2(e.Screen.x / w.M.S, e.Screen.y / w.M.S); Hot = w.R.Contains(m);
                if (Painting) { Clip = new Rect(0, 0, 100000, 100000); Origin = default(Vector2); PaintBox(w.R, new Color(0.12f, 0.12f, 0.12f, 0.93f), new Color(0.6f, 0.6f, 0.6f, 1f)); PaintText(new Rect(w.R.x, w.R.y, w.R.width, 20), w.Title, new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter }); Origin = new Vector2(w.R.x, w.R.y); Clip = w.R; }
                Begin(w.Id); w.F(w.Id); var root = End(w.Id);
                if (e.type == EventType.Layout && root != null) { float h = Place(root, 8, 22, w.R.width - 16) + 30; Grown[w.Id] = Math.Max(h, w.R.height); }
                // a click on a window never reaches what is below it, and takes the keyboard from the text boxes elsewhere
                if (e.type == EventType.MouseDown && Hot) { GUIUtility.keyboardControl = 0; e.Use(); }
            }
            Fresh();
        }
        static void Fresh() { GUI.color = Color.white; GUI.enabled = true; GUI.matrix = default(Matrix4x4); Origin = default(Vector2); Window = 0; Hot = !Windows.Any(w => w.R.Contains(new Vector2(Event.current.Screen.x / w.M.S, Event.current.Screen.y / w.M.S))); Clip = new Rect(0, 0, 100000, 100000); }

        static void Begin(int id)
        {
            Stack.Clear(); Node n;
            if (Now == EventType.Layout) Roots[id] = n = new Node { Kind = "root", Group = true }; else if (!Roots.TryGetValue(id, out n)) n = new Node { Kind = "root", Group = true };
            Rewind(n); Stack.Add(n);
        }
        static void Rewind(Node n) { n.Cursor = 0; foreach (var k in n.Kids) Rewind(k); }
        static Node End(int id)
        {
            if (!GUI.enabled) Fault("GUI.enabled left off"); if (GUI.color.ToString() != "1,1,1,1") Fault("GUI.color left at " + GUI.color);
            if (Stack.Count != 1) { Fault("Begin/End do not match: " + (Stack.Count - 1) + " group(s) left open in window " + id + " on " + Now); return Stack[0]; }
            if (Now != EventType.Layout && Now != EventType.Used && Stack[0].Cursor != Stack[0].Kids.Count) Fault("window " + id + ": " + Stack[0].Cursor + " controls on " + Now + ", " + Stack[0].Kids.Count + " on Layout");
            return Stack[0];
        }

        internal static Node Next(string kind, string text, GUIStyle st, GUILayoutOption[] o, bool group = false, bool horizontal = false)
        {
            var top = Stack[Stack.Count - 1];
            if (Now == EventType.Layout)
            {
                var n = new Node { Kind = kind, Text = text, Style = st, Group = group, Horizontal = horizontal };
                if (o != null) foreach (var x in o) if (x.Name == "w") n.FixW = x.V; else if (x.Name == "h") n.FixH = x.V;
                top.Kids.Add(n); if (group) Stack.Add(n); return n;
            }
            if (Now == EventType.Used) { var d = new Node { Kind = kind, Group = group }; if (group) Stack.Add(d); return d; }
            if (top.Cursor >= top.Kids.Count) throw new ArgumentException("Getting control " + top.Cursor + "'s position in a group with only " + top.Kids.Count + " controls when doing " + Now + " (" + kind + " '" + text + "')");
            var k = top.Kids[top.Cursor++];
            if (k.Kind != kind) Fault("Layout had a " + k.Kind + " '" + k.Text + "' where " + Now + " has a " + kind + " '" + text + "'");
            if (group) Stack.Add(k);
            return k;
        }
        internal static Node Close(string kind)
        {
            if (Stack.Count < 2) throw new InvalidOperationException("End" + kind + " without a Begin" + kind);
            var n = Stack[Stack.Count - 1]; Stack.RemoveAt(Stack.Count - 1);
            if (n.Kind != kind) Fault("End" + kind + " closes a " + n.Kind);
            if (Now != EventType.Layout && Now != EventType.Used && n.Cursor != n.Kids.Count) Fault("a " + kind + " group has " + n.Cursor + " controls on " + Now + ", " + n.Kids.Count + " on Layout");
            return n;
        }

        static float Natural(Node n)
        {
            if (n.FixW >= 0) return n.FixW;
            if (n.Group) return n.Horizontal ? n.Kids.Sum(k => Natural(k) + 4) : n.Kids.Count == 0 ? 0 : n.Kids.Max(k => Natural(k));
            return n.Kind == "space" ? 0 : n.Style.CalcSize(new GUIContent(n.Text)).x;
        }
        /// <summary>The least width it can take without being cut: wrapped text and text boxes give way, the rest do not.</summary>
        static float Least(Node n)
        {
            if (n.FixW >= 0) return n.FixW;
            if (n.Group) return n.Horizontal ? n.Kids.Sum(k => Least(k) + 4) : n.Kids.Count == 0 ? 0 : n.Kids.Max(k => Least(k));
            return n.Kind == "space" ? 0 : n.Kind == "text" || n.Style.wordWrap ? 20 : Natural(n);
        }

        static float Place(Node n, float x, float y, float w)
        {
            if (n.FixW >= 0) w = n.FixW;
            n.R = new Rect(x, y, w, 0);
            if (n.Kind == "space") return n.R.height = n.SpaceH;
            if (!n.Group)
            {
                if ((n.Kind == "button" || n.Kind == "toggle") && n.Style.CalcSize(new GUIContent(n.Text)).x > w + 3) Fault("a " + n.Kind + " is cut off: '" + n.Text + "' needs " + (int)n.Style.CalcSize(new GUIContent(n.Text)).x + ", has " + (int)w);
                return n.R.height = n.FixH >= 0 ? n.FixH : n.Style.CalcHeight(new GUIContent(n.Text), w);
            }
            bool scroll = n.Kind == "scroll"; if (scroll) { x = 0; y = 0; w -= 16; }
            float h = 0;
            if (n.Horizontal)
            {
                float least = n.Kids.Sum(k => Least(k)) + 4 * Math.Max(0, n.Kids.Count - 1), natural = n.Kids.Sum(k => Natural(k)) + 4 * Math.Max(0, n.Kids.Count - 1);
                if (least > w + 3) Fault("a row is too wide: needs " + (int)least + ", has " + (int)w + ": " + string.Join(" | ", n.Kids.Select(k => k.Text ?? k.Kind).ToArray()));
                float free = Math.Max(0, w - least), give = n.Kids.Sum(k => k.FixW >= 0 ? 0 : Math.Max(1, Natural(k) - Least(k)) + (natural < w ? 100 : 0)), at = x;
                foreach (var k in n.Kids)
                {
                    float kw = Least(k) + (k.FixW >= 0 || give <= 0 ? 0 : free * (Math.Max(1, Natural(k) - Least(k)) + (natural < w ? 100 : 0)) / give);
                    h = Math.Max(h, Place(k, at, y, kw)); at += kw + 4;
                }
            }
            else foreach (var k in n.Kids) { float kh = Place(k, x, y + h, w); h += kh + (k.Kind == "space" ? 0 : 4); }
            n.Content = h;
            return n.R.height = n.FixH >= 0 ? n.FixH : h;
        }

        internal static Rect AddWindow(int id, Rect r, Action<int> f, string title)
        {
            float g; if (Now != EventType.Layout && Grown.TryGetValue(id, out g)) r.height = Math.Max(r.height, g);
            Windows.Add(new Win { Id = id, R = r, F = f, Title = title, M = GUI.matrix });
            return r;
        }

        /// <summary>A control at r (in the current group's units): remembered for the driver, and true when this event presses it.</summary>
        internal static bool Touch(string kind, string text, Rect r, out int id)
        {
            id = ++_nextId; string name = NextName; NextName = null; if (name != null && Now != EventType.Layout) Names[id] = name;
            var e = Event.current; float s = GUI.matrix.S;
            var abs = new Rect(r.x + Origin.x, r.y + Origin.y, r.width, r.height);
            float top = Math.Max(abs.y, Clip.y), bottom = Math.Min(abs.yMax, Clip.yMax);
            if (e.type == EventType.Repaint) Controls.Add(new Control { Kind = kind, Text = text, Name = name, Id = id, Window = Window, Enabled = GUI.enabled && GUI.color.a > 0.5f, Visible = bottom - top > 8, Screen = new Rect(abs.x * s, top * s, abs.width * s, Math.Max(0, bottom - top) * s) });
            return GUI.enabled && Hot && Clip.Contains(new Vector2(e.Screen.x / s, e.Screen.y / s)) && abs.Contains(new Vector2(e.Screen.x / s, e.Screen.y / s));
        }
        /// <summary>A text box the window draws and handles by itself (Museum).</summary>
        public static void Box(string name, Rect r) { int id; NextName = name; Touch("text", "", r, out id); }
        /// <summary>What a Repaint draws, as SVG (Snap): close to the game's plain skin, for looking at places and texts.</summary>
        public static System.Text.StringBuilder Picture;
        static string N(float v) { return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); }
        static string Rgb(Color c) { return "rgb(" + (int)(c.r * 255) + "," + (int)(c.g * 255) + "," + (int)(c.b * 255) + ")"; }
        static bool Painting { get { return Picture != null && Now == EventType.Repaint; } }
        internal static void PaintBox(Rect r, Color fill, Color line)
        {
            if (!Painting) return; float s = GUI.matrix.S; var a = Cut(r); if (a.height <= 0) return;
            Picture.Append("<rect x='" + N(a.x * s) + "' y='" + N(a.y * s) + "' width='" + N(Math.Max(0, a.width) * s) + "' height='" + N(a.height * s) + "' fill='" + Rgb(fill) + "' fill-opacity='" + N(fill.a) + "' stroke='" + Rgb(line) + "' stroke-opacity='" + N(line.a) + "'/>\n");
        }
        static Rect Cut(Rect r) { float y = Math.Max(r.y + Origin.y, Clip.y), b = Math.Min(r.yMax + Origin.y, Clip.yMax); return new Rect(r.x + Origin.x, y, r.width, b - y); }
        internal static void PaintText(Rect r, string t, GUIStyle st)
        {
            if (!Painting || string.IsNullOrEmpty(t)) return; float s = GUI.matrix.S; var lines = st.Break(t, r.width); float lh = st.LineH, x = r.x + Origin.x + st.padding.left, y = r.y + Origin.y + st.padding.top; string anchor = "start";
            if (st.alignment == TextAnchor.MiddleLeft || st.alignment == TextAnchor.MiddleCenter || st.alignment == TextAnchor.MiddleRight) y = r.y + Origin.y + (r.height - lines.Count * lh) / 2;
            if (st.alignment == TextAnchor.MiddleCenter) { anchor = "middle"; x = r.x + Origin.x + r.width / 2; } else if (st.alignment == TextAnchor.MiddleRight || st.alignment == TextAnchor.UpperRight) { anchor = "end"; x = r.xMax + Origin.x - st.padding.right; }
            foreach (string l in lines)
            {
                y += lh; if (y - lh / 2 < Clip.y || y - lh / 2 > Clip.yMax) continue;
                Picture.Append("<text x='" + N(x * s) + "' y='" + N((y - lh * 0.2f) * s) + "' font-size='" + N(lh / 1.15f * s) + "' text-anchor='" + anchor + "' fill='" + Rgb(GUI.color) + "' fill-opacity='" + N(GUI.color.a * (GUI.enabled ? 1f : 0.5f)) + "'>" + System.Security.SecurityElement.Escape(l) + "</text>\n");
            }
        }
        internal static bool Press(string kind, string text, Rect r)
        {
            if (Painting)
            {
                if (kind == "toggle" && GUI.skin.toggle == Style) { PaintBox(new Rect(r.x + 1, r.y + 4, 13, 13), new Color(0.15f, 0.15f, 0.15f, 1f), Color.white); if (On) PaintBox(new Rect(r.x + 4, r.y + 7, 7, 7), Color.white, Color.white); PaintText(r, text, GUI.skin.toggle); }
                else { float g = kind == "toggle" && On ? 0.45f : 0.25f; PaintBox(r, new Color(g, g, g, 0.95f * GUI.color.a), new Color(0.55f, 0.55f, 0.55f, 1f)); PaintText(r, text, new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleCenter }); }
            }
            int id; bool on = Touch(kind, text, r, out id);
            if (Now == EventType.Repaint) Drawn.Add(text);
            if (!on) return false;
            if (Now == EventType.MouseDown) { Event.current.Use(); return false; }   // the press arms it, the release is the click
            if (Now != EventType.MouseUp) return false;
            Event.current.Use(); return true;
        }
        internal static string Edit(string kind, string text, Rect r, int max)
        {
            int id; bool on = Touch(kind, text, r, out id); var e = Event.current;
            PaintBox(r, new Color(0.1f, 0.1f, 0.1f, 1f), new Color(0.6f, 0.6f, 0.6f, 1f)); PaintText(r, kind == "secret" ? new string('*', text.Length) : text, GUI.skin.textField);
            if (Now == EventType.MouseDown && on) { GUIUtility.keyboardControl = id; e.Use(); }
            else if (Now == EventType.KeyDown && GUIUtility.keyboardControl == id && GUI.enabled)
            {
                if (e.keyCode == KeyCode.Backspace) { if (text.Length > 0) text = text.Substring(0, text.Length - 1); e.Use(); }
                else if (e.character >= ' ') { text += e.character; if (max > 0 && text.Length > max) text = text.Substring(0, max); e.Use(); }
            }
            return text;
        }
    }

    public static class GUIUtility { public static int keyboardControl; public static string systemCopyBuffer = ""; }
    public static class GUILayoutUtility { internal static Rect Last; public static Rect GetLastRect() { return Last; } public static Rect GetRect(float w, float h, params GUILayoutOption[] o) { return GUILayout.R("rect", "", GUI.skin.box, new[] { GUILayout.Height(h) }); } }
    public static class GUI
    {
        public static GUISkin skin = new GUISkin(); public static Color color; public static bool enabled = true; public static Matrix4x4 matrix;
        public static void Label(Rect r, string t) { Label(r, t, skin.label); }
        public static void Label(Rect r, string t, GUIStyle s) 
        {
            if (Event.current.type != EventType.Repaint) return;
            Ui.Drawn.Add(t); Ui.PaintText(r, t, s);
            // a line that wraps below its place, or runs past it, is text the player never sees
            if (Ui.CheckText && r.width > 0) { var c = new GUIContent(t); if (s.wordWrap ? s.CalcHeight(c, r.width) > r.height + 6 : s.CalcSize(c).x > r.width + 6) Ui.Fault("text is cut off: '" + t + "' in " + (int)r.width + "x" + (int)r.height + ", needs " + (int)s.CalcSize(c).x + "x" + (int)s.CalcHeight(c, r.width)); }
        }
        public static void Label(Rect r, GUIContent t, GUIStyle s) { Label(r, t.text, s); }
        public static void DrawTexture(Rect r, Texture2D t) { if (r.width < 0 || r.height < 0) Ui.Fault("a texture with a negative size " + r); Ui.PaintBox(r, color, default(Color)); }
        public static void Box(Rect r, string t) { DrawTexture(r, null); } public static void Box(Rect r, GUIContent t, GUIStyle s) { DrawTexture(r, null); }
        public static bool Button(Rect r, GUIContent t, GUIStyle s) { return Button(r, t.text); }
        public static bool Button(Rect r, string t) { if (skin.button.CalcSize(new GUIContent(t)).x > r.width + 3) Ui.Fault("a button is cut off: '" + t + "'"); return Ui.Press("button", t, r); }
        public static string TextField(Rect r, string t, int max) { return Ui.Edit("text", t, r, max); }
        public static void SetNextControlName(string n) { Ui.NextName = n; }
        public static void FocusControl(string n) { GUIUtility.keyboardControl = string.IsNullOrEmpty(n) ? 0 : Ui.Names.Where(k => k.Value == n).Select(k => k.Key).FirstOrDefault(); }
        public static string GetNameOfFocusedControl() { string n; return Ui.Names.TryGetValue(GUIUtility.keyboardControl, out n) ? n : ""; }
        public static void DragWindow(Rect r) { }
        public delegate void WindowFunction(int id);
    }
    public sealed class GUILayoutOption { public string Name; public float V; }
    public static class GUILayout
    {
        static readonly GUILayoutOption[] None = new GUILayoutOption[0];
        public static GUILayoutOption Width(float v) { return new GUILayoutOption { Name = "w", V = v }; }
        public static GUILayoutOption Height(float v) { return new GUILayoutOption { Name = "h", V = v }; }
        public static GUILayoutOption ExpandWidth(bool v) { return new GUILayoutOption { Name = "x" }; }
        internal static Rect R(string kind, string text, GUIStyle s, GUILayoutOption[] o) { var n = Ui.Next(kind, text, s, o); GUILayoutUtility.Last = n.R; return n.R; }
        public static void Label(string t, params GUILayoutOption[] o) { Label(t, GUI.skin.label, o); }
        public static void Label(GUIContent t, params GUILayoutOption[] o) { Label(t.text, GUI.skin.label, o); }
        public static void Label(string t, GUIStyle s, params GUILayoutOption[] o) { var r = R("label", t, s, o); GUI.Label(r, t, s); }
        public static bool Button(string t, params GUILayoutOption[] o) { var r = R("button", t, GUI.skin.button, o); return Ui.Press("button", t, r); }
        public static bool Toggle(bool v, string t, params GUILayoutOption[] o) { return Toggle(v, t, GUI.skin.toggle, o); }
        public static bool Toggle(bool v, string t, GUIStyle s, params GUILayoutOption[] o) { var r = R("toggle", t, s, o); Ui.On = v; Ui.Style = s; return Ui.Press("toggle", t, r) ? !v : v; }
        public static int Toolbar(int sel, string[] names, params GUILayoutOption[] o)
        {
            var r = R("toolbar", string.Join("  ", names), GUI.skin.button, o); float w = r.width / names.Length;
            for (int i = 0; i < names.Length; i++) if (Ui.Press("button", names[i], new Rect(r.x + w * i, r.y, w, r.height))) sel = i;
            return sel;
        }
        public static string TextField(string t, params GUILayoutOption[] o) { return TextField(t, -1, o); }
        public static string TextField(string t, int max, params GUILayoutOption[] o) { var r = R("text", t, GUI.skin.textField, o); return Ui.Edit("text", t, r, max); }
        public static string PasswordField(string t, char mask, int max, params GUILayoutOption[] o) { var r = R("text", new string(mask, t.Length), GUI.skin.textField, o); return Ui.Edit("secret", t, r, max); }
        public static void Space(float h) { var n = Ui.Next("space", "", GUI.skin.label, null); n.SpaceH = h; }
        public static void BeginHorizontal(params GUILayoutOption[] o) { Ui.Next("horizontal", null, null, o, true, true); }
        public static void EndHorizontal() { Ui.Close("horizontal"); }
        public static void BeginVertical(params GUILayoutOption[] o) { Ui.Next("vertical", null, null, o, true); }
        public static void BeginVertical(GUIStyle s, params GUILayoutOption[] o) { Ui.Next("vertical", null, s, o, true); }
        public static void EndVertical() { Ui.Close("vertical"); }
        static readonly Stack<KeyValuePair<Vector2, Rect>> Outer = new Stack<KeyValuePair<Vector2, Rect>>();
        public static Vector2 BeginScrollView(Vector2 at, params GUILayoutOption[] o)
        {
            var n = Ui.Next("scroll", null, null, o, true); var e = Event.current;
            Outer.Push(new KeyValuePair<Vector2, Rect>(Ui.Origin, Ui.Clip));
            var abs = new Rect(n.R.x + Ui.Origin.x, n.R.y + Ui.Origin.y, n.R.width, n.R.height); float s = GUI.matrix.S;
            if (e.type != EventType.Layout && e.type != EventType.Used)
            {
                if (e.type == EventType.ScrollWheel && Ui.Hot && abs.Contains(new Vector2(e.Screen.x / s, e.Screen.y / s))) at.y += e.delta.y * 20;
                at.y = Mathf.Clamp(at.y, 0, Math.Max(0, n.Content - n.R.height));
                Ui.Origin = new Vector2(abs.x, abs.y - at.y);
                float top = Math.Max(abs.y, Ui.Clip.y); Ui.Clip = new Rect(abs.x, top, abs.width, Math.Max(0, Math.Min(abs.yMax, Ui.Clip.yMax) - top));
            }
            return at;
        }
        public static void EndScrollView() { Ui.Close("scroll"); if (Outer.Count > 0) { var o = Outer.Pop(); Ui.Origin = o.Key; Ui.Clip = o.Value; } }
        public static Rect Window(int id, Rect r, GUI.WindowFunction f, string title, params GUILayoutOption[] o) { foreach (var x in o) if (x.Name == "w") r.width = x.V; return Ui.AddWindow(id, r, i => f(i), title); }
    }
}
