// Compile-only stand-in for the interop UnityEngine.CoreModule (referenced with extern alias unitycore, as on the PC).
using System;

namespace UnityEngine
{
    public class Object { }
    public class Component : Object { }
    public class Behaviour : Component { }
    public class MonoBehaviour : Behaviour { public MonoBehaviour(IntPtr ptr) { } }
    public static class Application { public static string version = ""; }
}

namespace UnityEngine
{
    public struct Rect { public Rect(float x, float y, float w, float h) { } }
    public struct Color { public Color(float r, float g, float b, float a) { } }
    public struct Vector3 { public Vector3(float x, float y, float z) { } }
    public struct Matrix4x4 { public static Matrix4x4 Scale(Vector3 v) { return default(Matrix4x4); } }
    public static class Screen { public static int width = 1920, height = 1080; }
    public enum KeyCode { None = 0, F1 = 282, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12, LeftShift = 304, RightShift = 303, LeftControl = 306, RightControl = 305 }
    public static class Time { public static float realtimeSinceStartup; }
    public static class Random { public struct State { public int s0, s1, s2, s3; } public static State state; }
}
