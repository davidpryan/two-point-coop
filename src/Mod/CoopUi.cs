using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using TwoPointCoop.Mod.Bridge;
using TwoPointCoop.Mod.Net;
using UnityEngine;

namespace TwoPointCoop.Mod
{
    /// <summary>The player-facing co-op UI, plain IMGUI (no game UI): a window (hotkey, default F8, plus a button on the main menu)
    /// to host, join and leave a session and see who is in it; and toast notices. All decisions live in Core/Coop/CoopController
    /// and CoopText (tested); this class only draws and forwards clicks. Never throws into the game: every OnGUI is guarded.</summary>
    public class CoopUi : MonoBehaviour
    {
        static readonly ToastQueue Toasts = new ToastQueue();
        static Rect _rect = new Rect(40, 60, 400, 10);
        static bool _open;
        static KeyCode _key = KeyCode.F8;
        string _nameText, _ipText, _portText, _codeText = "";
        int _linkSel;                               // 0 = TCP (LAN / VPN), 1 = Steam
        bool _inited;
        List<KeyValuePair<ulong, string>> _friends = new List<KeyValuePair<ulong, string>>();
        Vector2 _scroll;
        string _saveNote = "";
        float _scale = 1f;
        int _errorCount;

        /// <summary>Shows a notice on screen for a few seconds. Main thread only.</summary>
        public static void Toast(string text, ToastKind kind)
        {
            try { Toasts.Add(text, kind, Time.realtimeSinceStartup); } catch (Exception) { }
        }

        public static void Toggle() { _open = !_open; }

        void Init()
        {
            _inited = true;
            _nameText = Settings.PlayerName ?? "";
            _ipText = Settings.HostIp ?? "";
            _portText = Settings.Port.ToString();
            try { _key = (KeyCode)Enum.Parse(typeof(KeyCode), Settings.Hotkey, true); } catch (Exception) { _key = KeyCode.F8; Log.Write("coop.cfg: bad hotkey '" + Settings.Hotkey + "', using F8"); }
        }

        void OnGUI()
        {
            try
            {
                if (!_inited) Init();
                _scale = Mathf.Clamp(Screen.height / 1080f, 1f, 2.5f);
                Matrix4x4 old = GUI.matrix;
                GUI.matrix = Matrix4x4.Scale(new Vector3(_scale, _scale, 1f));
                try
                {
                    Event e = Event.current;
                    if (e != null && e.type == EventType.KeyDown && e.keyCode == _key) { _open = !_open; e.Use(); }
                    float w = Screen.width / _scale;
                    var bridge = GameBridge.Instance;
                    bool inLevel = bridge != null && bridge.InLevel;
                    if (!_open)
                    {
                        if (!inLevel && GUI.Button(new Rect(w - 150, 10, 140, 30), "Co-op (" + _key + ")")) _open = true;
                        else if (Settings.Ctl.Active) GUI.Label(new Rect(10, Screen.height / _scale - 28, 420, 24), "Co-op: " + CoopRunner.Phase + "  (" + _key + ")");
                    }
                    else
                    {
                        _rect = GUILayout.Window(0x7C0, _rect, DrawWindow, "Two Point Co-op   (" + _key + " to close)", GUILayout.Width(400));
                        _rect.x = Mathf.Clamp(_rect.x, 0, Mathf.Max(0, w - 100)); _rect.y = Mathf.Clamp(_rect.y, 0, Mathf.Max(0, Screen.height / _scale - 40));
                    }
                    DrawToasts(w);
                    LifecycleUi.Draw(w);
                }
                finally { GUI.matrix = old; }
            }
            catch (Exception ex) { if (_errorCount++ < 3) Log.Error("coop ui", ex); }
        }

        void DrawToasts(float w)
        {
            var list = Toasts.Visible(Time.realtimeSinceStartup);
            float y = 14;
            Color old = GUI.color;
            foreach (var t in list)
            {
                Color c = t.Kind == ToastKind.Good ? new Color(0.55f, 1f, 0.6f) : t.Kind == ToastKind.Warn ? new Color(1f, 0.9f, 0.45f) : t.Kind == ToastKind.Error ? new Color(1f, 0.55f, 0.5f) : Color.white;
                float bw = Mathf.Min(560f, 40f + t.Text.Length * 7.5f);
                var r = new Rect((w - bw) / 2f, y, bw, 28f);
                GUI.color = new Color(0f, 0f, 0f, 0.75f * t.Alpha);
                GUI.DrawTexture(r, Texture2D.whiteTexture);
                GUI.color = new Color(c.r, c.g, c.b, t.Alpha);
                var style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = false };
                GUI.Label(r, t.Text, style);
                y += 32f;
            }
            GUI.color = old;
        }

        // ---------------------------------------------------------------------------------------------------------------

        void DrawWindow(int id)
        {
            try
            {
                var ctl = Settings.Ctl;
                GUILayout.Label("Status: " + CoopRunner.Phase);
                if (!string.IsNullOrEmpty(ctl.LastError))
                {
                    var c = GUI.color; GUI.color = new Color(1f, 0.55f, 0.5f);
                    GUILayout.Label(ctl.LastError); GUI.color = c;
                }
                if (!ctl.Active) DrawSetup(); else DrawActive(ctl);
                DrawPlayers();
                GUILayout.Space(4);
                GUILayout.Label("Each player needs their own copy of the game. See the README for VPN (Tailscale / ZeroTier) tips.");
                GUI.DragWindow(new Rect(0, 0, 10000, 22));
            }
            catch (Exception ex) { if (_errorCount++ < 3) Log.Error("coop window", ex); }
        }

        void Commit()
        {
            Settings.PlayerName = (_nameText ?? "").Trim();
            int p; if (int.TryParse((_portText ?? "").Trim(), out p) && CoopController.ValidPort(p)) Settings.Port = p;
            if (!string.IsNullOrEmpty((_ipText ?? "").Trim())) Settings.HostIp = _ipText.Trim();
            string err = Settings.Save();
            _saveNote = err == null ? "" : "could not save coop.cfg: " + err;
        }

        void DrawSetup()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Your name", GUILayout.Width(80));
            _nameText = GUILayout.TextField(_nameText ?? "", 24);
            GUILayout.EndHorizontal();
            _linkSel = GUILayout.Toolbar(_linkSel, new[] { "LAN / VPN (TCP)", "Steam (experimental)" });
            var link = _linkSel == 1 ? LinkKind.Steam : LinkKind.Tcp;
            var bridge = GameBridge.Instance;
            bool inLevel = bridge != null && bridge.InLevel;
            string err;
            GUILayout.Space(4);
            if (link == LinkKind.Tcp)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Port", GUILayout.Width(80));
                _portText = GUILayout.TextField(_portText ?? "", 5, GUILayout.Width(70));
                if (GUILayout.Button(inLevel ? "Host this game" : "Host (after loading a save)"))
                {
                    Commit();
                    int p; int.TryParse(_portText, out p);
                    if (!Settings.Ctl.TryHost(LinkKind.Tcp, p, out err)) Toast(err, ToastKind.Error);
                }
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label("Host IP", GUILayout.Width(80));
                _ipText = GUILayout.TextField(_ipText ?? "");
                if (GUILayout.Button("Join", GUILayout.Width(70)))
                {
                    Commit();
                    if (!Settings.Ctl.TryJoin(LinkKind.Tcp, _ipText, Settings.Port, out err)) Toast(err, ToastKind.Error);
                }
                GUILayout.EndHorizontal();
                GUILayout.Label("Join works from the main menu: the host's hospital is loaded for you. Use the host's LAN, VPN (Tailscale / ZeroTier) or forwarded address; add :port if it is not " + Settings.Port + ".");
            }
            else
            {
                if (!SteamLink.Ready) { GUILayout.Label("Steam: " + SteamLink.Why); return; }
                if (GUILayout.Button(inLevel ? "Host via Steam" : "Host via Steam (after loading a save)"))
                {
                    Commit();
                    if (!Settings.Ctl.TryHost(LinkKind.Steam, Settings.Port, out err)) Toast(err, ToastKind.Error);
                }
                GUILayout.BeginHorizontal();
                GUILayout.Label("Lobby code", GUILayout.Width(80));
                _codeText = GUILayout.TextField(_codeText ?? "", 24);
                if (GUILayout.Button("Join", GUILayout.Width(70)))
                {
                    Commit();
                    if (!Settings.Ctl.TryJoin(LinkKind.Steam, _codeText, Settings.Port, out err)) Toast(err, ToastKind.Error);
                }
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label("Steam friends online");
                if (GUILayout.Button("Refresh", GUILayout.Width(70))) _friends = SteamLink.Friends();
                GUILayout.EndHorizontal();
                _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(Mathf.Min(150f, 28f * Mathf.Max(1, _friends.Count))));
                foreach (var f in _friends)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(f.Value);
                    if (GUILayout.Button("Join", GUILayout.Width(70)))
                    {
                        Commit();
                        ulong lobby = SteamLink.FriendLobby(f.Key);
                        if (lobby == 0) Toast(f.Value + " is not hosting a co-op game right now", ToastKind.Warn);
                        else if (!Settings.Ctl.TryJoin(LinkKind.Steam, P2PTransport.LobbyCode(lobby), Settings.Port, out err)) Toast(err, ToastKind.Error);
                    }
                    GUILayout.EndHorizontal();
                }
                GUILayout.EndScrollView();
                GUILayout.Label("A friend's invite from Steam's overlay also joins automatically.");
            }
            if (!string.IsNullOrEmpty(_saveNote)) GUILayout.Label(_saveNote);
        }

        void DrawActive(CoopController ctl)
        {
            GUILayout.Label(ctl.Describe());
            if (ctl.Mode == CoopMode.Host && ctl.Link == LinkKind.Steam)
            {
                ulong lobby = CoopRunner.LobbyId;
                if (lobby == 0) GUILayout.Label("Opening the Steam lobby...");
                else
                {
                    string code = P2PTransport.LobbyCode(lobby);
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("Lobby code: " + code);
                    if (GUILayout.Button("Copy", GUILayout.Width(60))) { GUIUtility.systemCopyBuffer = code; Toast("Lobby code copied", ToastKind.Info); }
                    if (GUILayout.Button("Invite friends", GUILayout.Width(110))) CoopRunner.InviteFriends();
                    GUILayout.EndHorizontal();
                }
            }
            var bridge = GameBridge.Instance;
            if (ctl.Mode == CoopMode.Host && (bridge == null || !bridge.InLevel))
                GUILayout.Label("Load a save (or start a new hospital): joining opens once a level is running.");
            if (GUILayout.Button(ctl.Mode == CoopMode.Host ? "Stop hosting" : "Leave"))
            {
                Settings.Ctl.Leave();
            }
        }

        void DrawPlayers()
        {
            var s = CoopRunner.Session;
            if (s == null) return;
            IList<TwoPointCoop.Core.Coop.PlayerInfo> list;
            try { list = s.Players; } catch (Exception) { return; }
            if (list.Count == 0) return;
            GUILayout.Space(4);
            GUILayout.Label("Players");
            var old = GUI.color;
            foreach (var p in list)
            {
                var c = CoopText.PlayerColor(p.Index);
                GUI.color = new Color(c[0], c[1], c[2]);
                GUILayout.Label(CoopText.Row(p, s.LocalIndex));
            }
            GUI.color = old;
        }
    }
}
