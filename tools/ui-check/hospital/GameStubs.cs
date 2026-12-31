// What the co-op window and the overlay use of the game and of the rest of the Hospital mod, for tools/ui-check only.
using System;
using System.Collections.Generic;
using System.Reflection;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using UnityEngine;

namespace HarmonyLib
{
    [AttributeUsage(AttributeTargets.Class)] public class HarmonyPatch : Attribute { }
    public class Harmony { public Harmony CreateClassProcessor(Type t) { return this; } public void Patch() { } }
    public static class AccessTools
    {
        public static MethodInfo PropertySetter(Type t, string n) { return null; } public static MethodInfo PropertyGetter(Type t, string n) { return null; }
        public static FieldInfo Field(Type t, string n) { return null; } public static Type Inner(Type t, string n) { return null; }
    }
}
namespace TH20 { public class InputManager { } public enum MouseButton { Left } }
namespace TMPro { public class TMP_InputField { } }
namespace UnityEngine.UI { public class InputField { } public class GraphicRaycaster { } }
namespace UnityEngine.EventSystems
{
    public class EventSystem { public static EventSystem current = new EventSystem(); public GameObject currentSelectedGameObject; }
    public class PointerEventData { public Vector2 position; } public class RaycastResult { }
}

namespace TwoPointCoop.Mod
{
    public static class Main { public const string ModVersion = "0.1.0"; }
    public static class Log
    {
        public static readonly List<string> Errors = new List<string>(); public static string FilePath = "ui-check.log";
        public static void Write(string s) { } public static void Error(string where, Exception ex) { Errors.Add(where + ": " + ex); }
    }
    public static class FrameBudget { public enum S { Game, Ui } public static int Enter(S s) { return 0; } public static void Exit(int t) { } }
    public sealed class FakeCursor { public Vector3 WorldPosition; }
    public sealed class FakeApp { public bool IsLoading; }
    public static class Game
    {
        public static FakeCursor CursorManager = new FakeCursor(); public static FakeApp App = new FakeApp();
        public static string VersionString = "1.30.0"; public static readonly string[] TestedVersions = { "1.30.0" }; public static bool VersionTested = true;
    }
}
namespace TwoPointCoop.Mod.Probes { public static class P { public static MethodBase Find(Type t, string n, Type[] a = null) { return null; } } }
namespace TwoPointCoop.Mod.Testing
{
    public static class SecondInstance { public static string Folder; public static string GameFolder() { return Folder; } }
    public static class LowMemory { public static bool NoInput; }
}
namespace TwoPointCoop.Mod.Bot { public static class TestBot { public static bool Running; } public static class MessageLog { public static void Add(string kind, string text) { } } }
namespace TwoPointCoop.Mod.Bridge
{
    public sealed class GameBridge
    {
        public static GameBridge Instance = new GameBridge();
        public bool InLevel, HostDataLoaded, CanKeepSolo, Spots = true;
        public static string LifecycleBanner, HostFrozenWhy; public static bool HostFrozen; public static float HostFrozenSince;
        public string KeepPlayingSolo() { return CanKeepSolo ? null : "the game is busy"; }
        public bool RoomSpot(long room, out float x, out float y, out float z) { x = room % 90; y = 0; z = room % 50; return Spots; }
        public bool RequestSpot(PlayerAction a, out float x, out float y, out float z) { x = 20; y = 0; z = 30; return Spots; }
    }
    static class LocalView
    {
        public static bool CanLook = true; public static readonly HashSet<KeyCode> Keys = new HashSet<KeyCode> { KeyCode.H, KeyCode.Space, KeyCode.W, KeyCode.A, KeyCode.S, KeyCode.D };
        public static bool LookAt(float x, float y, float z) { return CanLook; } public static HashSet<KeyCode> GameKeys(bool all = false) { return new HashSet<KeyCode>(Keys); }
    }
    static class LocalActivity { public static void Reset() { } public static void Tick() { } }
}
namespace TwoPointCoop.Mod.Net
{
    public static class CoopRunner
    {
        public static CoopSession Session; public static JoinProgress Progress; public static string Reach = "", PublicAddress = "", Phase = "off"; public static ulong LobbyId;
        public static void InviteFriends() { } internal static string ActionNoun(PlayerAction a) { return null; }
    }
    public static class SteamLink
    {
        public static bool Ready; public static string Why = "Steam is not running"; public static List<KeyValuePair<ulong, string>> List = new List<KeyValuePair<ulong, string>>(); public static ulong Lobby;
        public static List<KeyValuePair<ulong, string>> Friends() { return List; } public static ulong FriendLobby(ulong f) { return Lobby; }
    }
    static class LanLink
    {
        public static bool Enabled { get { return Settings.Lan; } } public static bool Searching; public static List<LanGame> Found = new List<LanGame>(); public static List<KeyValuePair<string, string>> Addresses = new List<KeyValuePair<string, string>>();
        public static void PollSearch(int port) { } public static void Search(int port) { Searching = true; } public static void StopSearch() { Searching = false; }
        public static List<LanGame> Games() { return new List<LanGame>(Found); } public static List<KeyValuePair<string, string>> Shares(int port) { return new List<KeyValuePair<string, string>>(Addresses); }
    }
}
