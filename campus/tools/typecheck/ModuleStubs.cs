// Compile-only stand-ins for the interop UnityEngine.IMGUIModule and UnityEngine.InputLegacyModule (global, as on the PC).
extern alias unitycore;
using Rect = unitycore::UnityEngine.Rect;
using Color = unitycore::UnityEngine.Color;
using Matrix4x4 = unitycore::UnityEngine.Matrix4x4;
using KeyCode = unitycore::UnityEngine.KeyCode;

namespace UnityEngine
{
    public class GUIContent { public GUIContent(string t) { } }
    public class GUIStyle { }
    public class GUISkin { public GUIStyle label = new GUIStyle(), button = new GUIStyle(), box = new GUIStyle(), textField = new GUIStyle(); }
    public static class GUI
    {
        public static GUISkin skin = new GUISkin();
        public static Color color;
        public static Matrix4x4 matrix;
        public static void Box(Rect r, string t) { }
        public static void Label(Rect r, string t) { }
        public static bool Button(Rect r, GUIContent c, GUIStyle s) { return false; }
        public static string TextField(Rect r, string t) { return t; }
    }
    public static class Input { public static bool GetKeyDown(KeyCode k) { return false; } public static bool GetKey(KeyCode k) { return false; } }
}
