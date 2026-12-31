extern alias unitycore;
using System;
using System.Collections.Generic;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using UnityEngine;
using Color = unitycore::UnityEngine.Color;
using Matrix4x4 = unitycore::UnityEngine.Matrix4x4;
using Rect = unitycore::UnityEngine.Rect;
using Screen = unitycore::UnityEngine.Screen;
using Vector3 = unitycore::UnityEngine.Vector3;
using CoopPlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

namespace TpmCoop.Ui
{
    /// <summary>
    /// The player-facing co-op UI, ported from Hospital's CoopUi (0.6.0): a window (F8, plus a button at the main menu) to host,
    /// join and leave and see who is in the game with their ping; a status line while co-op runs; toasts.
    ///
    /// IL2CPP specifics: drawn from UiHost's borrowed OnGUI, with the IMGUI calls this build kept (GUI.Box / Label / TextField /
    /// Button(Rect, GUIContent, GUIStyle)); no GUI.Window or GUILayout.Window (they take a managed delegate, and delegate
    /// conversion needs ClassInjector), so the window is a fixed box laid out by hand. All decisions live in
    /// Core/Coop/CoopController and CoopText (tested in the Hospital repo); this class only draws and forwards clicks.
    /// Never throws into the game.
    /// </summary>
    public static class CoopUi
    {
        static readonly ToastQueue Toasts = new ToastQueue();
        static bool _open;
        static string _nameText, _ipText, _portText, _lobbyText = "";
        static List<KeyValuePair<ulong, string>> _online = new List<KeyValuePair<ulong, string>>();
        static double _onlineAt = -1;
        static bool _inited;
        static string _saveNote = "";
        static int _errors;
        static float _h = 300;
        const float W = 440, Line = 24, Pad = 10;

        public static void ToggleWindow() { _open = !_open; }

        // for the autotest bot (Testing/Steps.cs): window state, draw errors and every notice shown, in order
        public static bool WindowOpen { get { return _open; } set { _open = value; } }
        public static int DrawErrors { get { return _errors; } }
        public static readonly List<string> ToastLog = new List<string>();

        /// <summary>Shows a notice for a few seconds (and, when the window cannot draw, as a game in-world message).</summary>
        public static void Toast(string text, ToastKind kind)
        {
            try
            {
                Toasts.Add(text, kind, Runner.Now);
                if (ToastLog.Count < 500) ToastLog.Add(kind + ": " + text);
                TpmCoop.Testing.Bot.Trace("TOAST " + kind + ": " + text);
                if (UiHost.Dead) GameToast.Show(text);
            }
            catch (Exception) { }
        }

        /// <summary>Per frame from Runner.Tick: hotkeys and the window host.</summary>
        public static void Tick()
        {
            try { Hotkeys.Tick(); } catch (Exception ex) { if (_errors++ < 3) CoopPlugin.Error("hotkeys", ex); }
            var cfg = CoopCfg.Current;
            if (cfg != null && cfg.Ui && GameApp.Instance != null) UiHost.Ensure();
        }

        static void Init()
        {
            _inited = true;
            var c = CoopCfg.Current;
            _nameText = c == null ? "" : c.Name ?? "";
            _ipText = c == null ? "" : c.HostIp ?? "";
            _portText = c == null ? "7787" : c.Port.ToString();
        }

        static bool InLevel { get { var b = MuseumBridge.Instance; return b != null && b.InLevel; } }

        static GUIStyle _label, _button, _box;
        static void Styles()
        {
            if (_label != null) return;
            var skin = GUI.skin;
            _label = skin.label; _button = skin.button; _box = skin.box;
        }

        static bool Button(Rect r, string text) { return GUI.Button(r, new GUIContent(text), _button); }

        /// <summary>From UiHost's OnGUI prefix.</summary>
        public static void Draw()
        {
            try
            {
                if (!_inited) Init();
                Styles();
                float scale = Math.Max(1f, Math.Min(2.5f, Screen.height / 1080f));
                Matrix4x4 old = GUI.matrix;
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
                try
                {
                    float sw = Screen.width / scale, sh = Screen.height / scale;
                    if (_open) DrawWindow(40, 60);
                    else if (!InLevel && Button(new Rect(sw - 160, 10, 150, 30), "Co-op (" + Hotkeys.KeyName + ")")) _open = true;
                    else if (CoopCfg.Ctl.Active) GUI.Label(new Rect(10, sh - 28, 700, 24), "Co-op: " + Runner.Phase + "   (" + Hotkeys.KeyName + ")");
                    DrawToasts(sw);
                }
                finally { GUI.matrix = old; }
            }
            catch (Exception ex) { if (_errors++ < 5) CoopPlugin.Error("coop ui", ex); }
        }

        /// <summary>How many lines a text needs at this width, from the average letter (long connection messages wrap).</summary>
        static int TextLines(string text, float width) { return Math.Max(1, (int)Math.Ceiling((text ?? "").Length * 7.5f / Math.Max(50f, width))); }

        static void DrawToasts(float sw)
        {
            List<TwoPointCoop.Core.Coop.Toast> list = Toasts.Visible(Runner.Now);
            float y = 14;
            Color old = GUI.color;
            foreach (var t in list)
            {
                Color c = t.Kind == ToastKind.Good ? new Color(0.55f, 1f, 0.6f, t.Alpha) : t.Kind == ToastKind.Warn ? new Color(1f, 0.9f, 0.45f, t.Alpha)
                        : t.Kind == ToastKind.Error ? new Color(1f, 0.55f, 0.5f, t.Alpha) : new Color(1f, 1f, 1f, t.Alpha);
                float bw = Math.Min(620f, 40f + t.Text.Length * 7.5f);
                float bh = 28f + 18f * (TextLines(t.Text, bw - 20f) - 1);
                var r = new Rect((sw - bw) / 2f, y, bw, bh);
                GUI.color = c;
                GUI.Box(r, t.Text);
                y += bh + 4f;
            }
            GUI.color = old;
        }

        static void DrawWindow(float x, float y0)
        {
            GUI.Box(new Rect(x, y0, W, _h), "Two Point Museum co-op   (" + Hotkeys.KeyName + " to close)");
            float y = y0 + 26, lx = x + Pad, w = W - 2 * Pad;
            var ctl = CoopCfg.Ctl;
            string status = "Status: " + Runner.Phase;
            float th = Line * Math.Max(1.6f, 0.8f * TextLines(status, w));
            GUI.Label(new Rect(lx, y, w, th + Line * 0.4f), status); y += th;
            if (!string.IsNullOrEmpty(ctl.LastError))
            {
                var c = GUI.color; GUI.color = new Color(1f, 0.55f, 0.5f, 1f);
                th = Line * Math.Max(1.6f, 0.8f * TextLines(ctl.LastError, w));
                GUI.Label(new Rect(lx, y, w, th + Line * 0.4f), ctl.LastError); y += th;
                GUI.color = c;
            }
            y = ctl.Active ? DrawActive(ctl, lx, y, w) : DrawSetup(lx, y, w);
            y = DrawPlayers(lx, y, w);
            GUI.Label(new Rect(lx, y, w, Line * 2), "Keys: " + Hotkeys.Help + ". Each player needs their own copy; Steam friends, LAN or VPN (Tailscale / ZeroTier)."); y += Line * 2;
            _h = y - y0 + Pad;
        }

        static void Commit()
        {
            var c = CoopCfg.Current; if (c == null) return;
            c.Name = (_nameText ?? "").Trim();
            int p; if (int.TryParse((_portText ?? "").Trim(), out p) && CoopController.ValidPort(p)) c.Port = p;
            if (!string.IsNullOrEmpty((_ipText ?? "").Trim())) c.HostIp = _ipText.Trim();
            string err = c.Save();
            _saveNote = err == null ? "" : "could not save coop.cfg: " + err;
        }

        static float DrawSetup(float lx, float y, float w)
        {
            string err;
            GUI.Label(new Rect(lx, y, 90, Line), "Your name");
            _nameText = GUI.TextField(new Rect(lx + 95, y, w - 95, Line - 2), _nameText ?? ""); y += Line + 4;

            GUI.Label(new Rect(lx, y, 90, Line), "Port");
            _portText = GUI.TextField(new Rect(lx + 95, y, 70, Line - 2), _portText ?? "");
            if (Button(new Rect(lx + 175, y, w - 175, Line), InLevel ? "Host this museum" : "Host (after loading a save)"))
            {
                Commit();
                int p; int.TryParse(_portText, out p);
                if (!CoopCfg.Ctl.TryHost(LinkKind.Tcp, p, out err)) Toast(err, ToastKind.Error);
            }
            y += Line + 4;

            GUI.Label(new Rect(lx, y, 90, Line), "Host IP");
            _ipText = GUI.TextField(new Rect(lx + 95, y, w - 95 - 80, Line - 2), _ipText ?? "");
            if (Button(new Rect(lx + w - 75, y, 75, Line), "Join"))
            {
                Commit();
                var c = CoopCfg.Current;
                if (JoinFlow.JoinBlocked() != null) Toast("Co-op: wait a moment, " + JoinFlow.JoinBlocked(), ToastKind.Warn); else if (!CoopCfg.Ctl.TryJoin(LinkKind.Tcp, _ipText, c == null ? 7787 : c.Port, out err)) Toast(err, ToastKind.Error);
            }
            y += Line + 4;
            GUI.Label(new Rect(lx, y, w, Line * 3), "Join works from the main menu or the career map: the host's museum is loaded for you and nothing is saved on your side while you play in it. Add :port if it is not " + (CoopCfg.Current == null ? 7787 : CoopCfg.Current.Port) + ".");
            y += Line * 3;
            if (!string.IsNullOrEmpty(_saveNote)) { GUI.Label(new Rect(lx, y, w, Line), _saveNote); y += Line; }
            return DrawSteamSetup(lx, y, w);
        }

        /// <summary>Steam friends: host via Steam, join by lobby code, or join a friend who hosts (invites first).</summary>
        static float DrawSteamSetup(float lx, float y, float w)
        {
            var st = Runner.Steam;
            string err;
            y += 4;
            GUI.Label(new Rect(lx, y, w, Line), "Steam friends (no addresses, no port forwarding)"); y += Line;
            if (!st.Ready) { GUI.Label(new Rect(lx, y, w, Line * 2), "Steam: " + st.Why); return y + Line * 2; }
            if (Button(new Rect(lx, y, 220, Line + 2), InLevel ? "Host via Steam" : "Host via Steam (after loading)"))
            {
                Commit();
                if (!CoopCfg.Ctl.TryHost(LinkKind.Steam, CoopCfg.Current == null ? 7787 : CoopCfg.Current.Port, out err)) Toast(err, ToastKind.Error);
            }
            y += Line + 6;
            GUI.Label(new Rect(lx, y, 90, Line), "Lobby code");
            _lobbyText = GUI.TextField(new Rect(lx + 95, y, w - 95 - 100, Line - 2), _lobbyText ?? "");
            if (Button(new Rect(lx + w - 95, y, 95, Line), "Join code"))
            {
                Commit();
                if (JoinFlow.JoinBlocked() != null) Toast("Co-op: wait a moment, " + JoinFlow.JoinBlocked(), ToastKind.Warn); else if (!CoopCfg.Ctl.TryJoin(LinkKind.Steam, _lobbyText, 7787, out err)) Toast(err, ToastKind.Error);
            }
            y += Line + 4;
            int n = 0;
            foreach (var f in st.Friends)
            {
                if (f.Lobby == 0 || n >= 8) continue;
                n++;
                if (Button(new Rect(lx, y, w, Line + 2), "Join " + f.Name + (f.InvitedMe ? " (invited you)" : "")))
                {
                    if (JoinFlow.JoinBlocked() != null) Toast("Co-op: wait a moment, " + JoinFlow.JoinBlocked(), ToastKind.Warn); else if (CoopCfg.Ctl.TryJoin(LinkKind.Steam, P2PTransport.LobbyCode(f.Lobby), 7787, out err)) Toast("Co-op: joining a friend through Steam", ToastKind.Info);
                    else Toast(err, ToastKind.Error);
                }
                y += Line + 4;
            }
            if (n == 0) { GUI.Label(new Rect(lx, y, w, Line * 2), "No friend is hosting co-op right now. A friend's invite shows up here, or use Join Game in Steam."); y += Line * 2; }
            return y;
        }

        /// <summary>Hosting through Steam: the lobby code and an Invite button per online friend.</summary>
        static float DrawSteamHost(CoopController ctl, float lx, float y, float w)
        {
            if (ctl.Mode != CoopMode.Host || ctl.Link != LinkKind.Steam) return y;
            var t = Runner.SteamTransport;
            if (t == null || !t.LobbyReady) { GUI.Label(new Rect(lx, y, w, Line), "Opening a Steam lobby..."); return y + Line; }
            GUI.Label(new Rect(lx, y, w, Line), "Lobby code: " + P2PTransport.LobbyCode(t.LobbyId) + "  (friends can also use Join Game in Steam)"); y += Line + 2;
            if (Button(new Rect(lx, y, 200, Line + 2), "Steam invite dialog")) t.InviteFriends();
            y += Line + 6;
            if (_onlineAt < 0 || Runner.Now - _onlineAt > 5) { _onlineAt = Runner.Now; try { _online = t.OnlineFriends(); } catch (Exception) { _online = new List<KeyValuePair<ulong, string>>(); } }
            int n = 0;
            foreach (var f in _online)
            {
                if (n++ >= 8) break;
                if (Button(new Rect(lx, y, w, Line + 2), "Invite " + f.Value))
                {
                    if (t.Invite(f.Key)) Toast("Invite sent to " + f.Value, ToastKind.Good);
                    else Toast("Could not send the invite", ToastKind.Error);
                }
                y += Line + 4;
            }
            return y;
        }

        static float DrawActive(CoopController ctl, float lx, float y, float w)
        {
            GUI.Label(new Rect(lx, y, w, Line), ctl.Describe()); y += Line;
            if (ctl.Mode == CoopMode.Host && !InLevel) { GUI.Label(new Rect(lx, y, w, Line * 2), "Load a save (or start a museum): joining opens once a museum is running."); y += Line * 2; }
            if (ctl.Mode == CoopMode.Join) { GUI.Label(new Rect(lx, y, w, Line * 2), "Leaving takes you back to the main menu without saving the host's museum."); y += Line * 2; }
            if (Button(new Rect(lx, y, 160, Line + 2), ctl.Mode == CoopMode.Host ? "Stop hosting" : "Leave")) ctl.Leave();
            return DrawSteamHost(ctl, lx, y + Line + 8, w);
        }

        static float DrawPlayers(float lx, float y, float w)
        {
            var s = Runner.Session;
            if (s == null) return y;
            IList<CoopPlayerInfo> list;
            try { list = s.Players; } catch (Exception) { return y; }
            if (list.Count == 0) return y;
            GUI.Label(new Rect(lx, y, w, Line), "Players (" + list.Count + "/" + (CoopCfg.Current == null ? 4 : CoopCfg.Current.MaxPlayers) + ")"); y += Line;
            var old = GUI.color;
            foreach (var p in list)
            {
                var c = CoopText.PlayerColor(p.Index);
                GUI.color = new Color(c[0], c[1], c[2], 1f);
                GUI.Label(new Rect(lx + 10, y, w - 10, Line), CoopText.Row(p, s.LocalIndex)); y += Line;
            }
            GUI.color = old;
            return y + 4;
        }
    }
}
