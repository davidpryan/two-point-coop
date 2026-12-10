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
