// What the Museum co-op window uses of the game, of Unity's Input System and of the rest of the plugin, for tools/ui-check only.
using System;
using System.Collections.Generic;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using UnityEngine;
using UnityEngine.InputSystem;

namespace UnityEngine.InputSystem
{
    public enum Key
    {
        None, Space, Enter, Tab, Backquote, Quote, Semicolon, Comma, Period, Slash, Backslash, LeftBracket, RightBracket, Minus, Equals,
        A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
        Digit1, Digit2, Digit3, Digit4, Digit5, Digit6, Digit7, Digit8, Digit9, Digit0, LeftShift, RightShift, LeftAlt, RightAlt, LeftCtrl, RightCtrl, LeftMeta, RightMeta, ContextMenu, Escape,
        LeftArrow, RightArrow, UpArrow, DownArrow, Backspace, PageDown, PageUp, Home, End, Insert, Delete, CapsLock, NumLock, PrintScreen, ScrollLock, Pause,
        NumpadEnter, NumpadDivide, NumpadMultiply, NumpadPlus, NumpadMinus, NumpadPeriod, NumpadEquals, Numpad0, Numpad1, Numpad2, Numpad3, Numpad4, Numpad5, Numpad6, Numpad7, Numpad8, Numpad9,
        F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12, OEM1, OEM2
    }
    public class Keyboard
    {
        public static Keyboard current = new Keyboard();
        public static readonly HashSet<Key> Down = new HashSet<Key>(), Fresh = new HashSet<Key>();
        readonly Dictionary<Key, Controls.KeyControl> _all = new Dictionary<Key, Controls.KeyControl>();
        public IntPtr Pointer { get { return (IntPtr)1; } }
        public Controls.KeyControl this[Key k] { get { Controls.KeyControl c; if (!_all.TryGetValue(k, out c)) _all[k] = c = new Controls.KeyControl { K = k }; return c; } }
        public Controls.KeyControl escapeKey { get { return this[Key.Escape]; } } public Controls.KeyControl enterKey { get { return this[Key.Enter]; } } public Controls.KeyControl numpadEnterKey { get { return this[Key.NumpadEnter]; } }
        public Controls.KeyControl ctrlKey { get { return this[Key.LeftCtrl]; } } public Controls.KeyControl shiftKey { get { return this[Key.LeftShift]; } } public Controls.KeyControl altKey { get { return this[Key.LeftAlt]; } } public Controls.KeyControl rightAltKey { get { return this[Key.RightAlt]; } }
        public Controls.KeyControl leftCommandKey { get { return this[Key.LeftMeta]; } } public Controls.KeyControl rightCommandKey { get { return this[Key.RightMeta]; } }
        public Controls.KeyControl leftArrowKey { get { return this[Key.LeftArrow]; } } public Controls.KeyControl rightArrowKey { get { return this[Key.RightArrow]; } } public Controls.KeyControl homeKey { get { return this[Key.Home]; } } public Controls.KeyControl endKey { get { return this[Key.End]; } }
        public Controls.KeyControl deleteKey { get { return this[Key.Delete]; } } public Controls.KeyControl backspaceKey { get { return this[Key.Backspace]; } } public Controls.KeyControl anyKey { get { return new Controls.KeyControl { Any = true }; } }
    }
    public class Mouse
    {
        public static Mouse current = new Mouse(); public static bool Down, Fresh;
        public sealed class Button { public bool isPressed { get { return Down; } } public bool wasPressedThisFrame { get { return Fresh; } } }
        public sealed class Spot { public Vector2 ReadValue() { return UnityEngine.Input.mousePosition; } }
        public Button leftButton = new Button(); public Spot position = new Spot();
    }
}
namespace UnityEngine.InputSystem.Controls
{
    public class KeyControl { public Key K; public bool Any; public string displayName { get { return K.ToString(); } } public bool isPressed { get { return Any ? Keyboard.Down.Count > 0 : Keyboard.Down.Contains(K); } } public bool wasPressedThisFrame { get { return Any ? Keyboard.Fresh.Count > 0 : Keyboard.Fresh.Contains(K); } } }
}
namespace BepInEx { public static class Paths { public static string GameRootPath = ".", BepInExRootPath = "."; } }
namespace TPS.Game
{
    public class GameApp { public static GameApp Instance = new GameApp(); public Camera MainCamera = new Camera(); public GameInput InputManager = new GameInput(); }
    public class GameInput { public Vector2 GetMousePosition() { return Input.mousePosition; } }
}
namespace TpmCoop
{
    public static class CoopPlugin
    {
        public const string Version = "0.1.0"; public static readonly List<string> Errors = new List<string>();
        public static void Say(string s) { } public static void Error(string where, Exception ex) { Errors.Add(where + ": " + ex); }
    }
    public sealed class MuseumBridge { public static MuseumBridge Instance = new MuseumBridge(); public bool InLevel; public string GameVersion = "1.0"; public int LocalPlayer { get { var s = Runner.Session; return s == null ? -1 : s.LocalIndex; } } }
    static class DigestCounts { public static bool Enabled, Slow; }
    public static class JoinFlow { public static string Blocked; public static string JoinBlocked() { return Blocked; } }
    public sealed class FakeLan
    {
        public bool Enabled { get { return CoopCfg.Current.Lan; } } public bool Searching; public List<LanGame> Found = new List<LanGame>(); public List<KeyValuePair<string, string>> Addresses = new List<KeyValuePair<string, string>>();
        public void PollSearch(int port) { } public void Search(int port) { Searching = true; } public void StopSearch() { Searching = false; }
        public List<LanGame> Games() { return new List<LanGame>(Found); } public List<KeyValuePair<string, string>> Shares(int port) { return new List<KeyValuePair<string, string>>(Addresses); }
    }
    public sealed class FakeSteamLink { public bool Ready; public string Why = "Steam is not running"; public List<SteamFriendCoop> Friends = new List<SteamFriendCoop>(); }
    public static class Runner
    {
        public static CoopSession Session; public static JoinProgress Progress; public static string Reach = "", PublicAddress = "", Phase = "off"; public static int Frame;
        public static readonly FakeLan Lan = new FakeLan(); public static readonly FakeSteamLink Steam = new FakeSteamLink(); public static P2PTransport SteamTransport;
        public static readonly CostMeter UiCost = new CostMeter("interface"); public static double Now { get { return Time.realtimeSinceStartup; } }
    }
}
namespace TpmCoop.Testing { public static class Bot { public static void Trace(string s) { } } }
namespace TpmCoop.Ui
{
    public static class UiHost { public static bool Drawing = true, Dead; public static void Ensure() { } }
    public static class GameToast { public static void Show(string t) { } }
    static class ClickShield { public static List<Rect> Areas = new List<Rect>(); public static void Tick(List<Rect> areas, float scale) { Areas = new List<Rect>(areas); } }
    static class WorldSpots
    {
        public static bool Room(long id, out float x, out float y, out float z) { x = id % 90; y = 0; z = id % 50; return true; }
        public static bool Request(PlayerAction a, out float x, out float y, out float z) { x = 20; y = 0; z = 30; return true; }
    }
    /// <summary>The keys are held (Held) as the game sees it: what the driver watches.</summary>
    public static class LocalView
    {
        public static bool CanLook = true, Editing, Held; public static readonly HashSet<string> Keys = new HashSet<string> { "w", "a", "s", "d", "space", "h" };
        public static bool Pointer(out float x, out float y, out float z) { x = 10; y = 0; z = 10; return true; }
        public static bool LookAt(float x, float y, float z) { return CanLook; } public static void Tick(bool input) { } public static void Reset() { }
        public static string Noun(PlayerAction a) { return null; } public static bool GameEditingText() { return Editing && !Held; } public static bool HoldingKeys { get { return Held || Editing; } }
        public static void HoldGameKeys(bool on) { Held = on; } public static void KeepGameKeys() { } public static HashSet<string> UsedKeys() { return new HashSet<string>(Keys); }
    }
}
