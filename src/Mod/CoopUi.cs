using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core;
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
        /// <summary>Who did what (applied actions of every player) and the chat log; filled by CoopRunner, drawn here.</summary>
        public static readonly ActivityFeed Feed = new ActivityFeed();
        public static readonly ChatLog Chat = new ChatLog();
        static bool _chatOpen, _focusChat; static string _chatText = ""; static int _chatOpenFrame = -10;
        static int _lastPerms = (int)PermCategory.All;
        static Rect _rect = new Rect(40, 60, 400, 10);
        static bool _open;
        static KeyCode _key = KeyCode.F8, _pingKey = KeyCode.G, _jumpKey = KeyCode.None;
        /// <summary>Live ping markers (every player, ourselves included); drawn by Overlay.</summary>
        public static readonly PingBoard Pings = new PingBoard();
        static readonly PingNotes _pingNotes = new PingNotes();
        static readonly ConfirmClick _removeClick = new ConfirmClick();
        // ---- the Settings part and the first-time help (Core PlayerSettings, HelpText)
        static readonly SettingsPanel Config = new SettingsPanel(
            new[] { PlayerSettings.WindowKey, PlayerSettings.PingKey, PlayerSettings.LookKey, PlayerSettings.Lan, PlayerSettings.Upnp, PlayerSettings.LoadTimeout, PlayerSettings.Retries },
            ShownSetting, ApplySetting, Settings.Save, UsedKeys);
        static bool _help;
        static int _keyTakenFrame = -10;   // the key press that chose a key is not the game's as well
        static CoopSession _sessionSeen;
        static bool _keysChecked;   // the look key was checked against the game's own keys (once per session)
        static Vector3 _lastWorld; static bool _haveWorld;   // the last world point under the pointer while it was NOT over the window (the Ping button uses it)
        string _nameText, _ipText, _portText, _codeText = "", _pwText = "";
        int _linkSel;                               // 0 = TCP (LAN / VPN), 1 = Steam
        bool _inited;
        List<KeyValuePair<ulong, string>> _friends = new List<KeyValuePair<ulong, string>>();
        Vector2 _scroll;
        string _saveNote = "";
        // what the join and host parts list; replaced only in a Layout pass (WatchLinks), so both passes draw the same rows
        List<LanGame> _games = new List<LanGame>();
        List<string> _recent = new List<string>();
        List<KeyValuePair<string, string>> _shares = new List<KeyValuePair<string, string>>();
        bool _searching; int _rowsShown = -1; string _reach = "";
        Vector2 _gamesScroll;
        static GUIStyle _plainStyle, _barStyle;
        float _scale = 1f;
        int _errorCount;
        // Clicks that change what the window draws (host, join, leave, the link toolbar, the friends list, F8) wait for the next Layout
        // event: IMGUI runs every event as a pair (Layout, then the event) and both passes must make the same controls, or Unity throws
        // "Getting control N's position in a group with only N controls" from inside GUILayout (mid-group: Begin/End left unmatched).
        readonly List<Action> _later = new List<Action>();
        void Later(Action a) { _later.Add(a); }
        // built once on first use (OnGUI runs several times a frame; a new GUIStyle per call was garbage every frame). No rich text:
        // player names and chat lines are other people's text, "<size=400>" must stay text.
        static GUIStyle _feedStyle, _chatStyle, _overlayStyle, _badgeStyle, _toastStyle, _nameStyle;
        static GUIStyle NameStyle { get { return _nameStyle ?? (_nameStyle = new GUIStyle(GUI.skin.label) { richText = false, wordWrap = true }); } }
        static GUIStyle MakeStyle(TextAnchor a, int fontSize)
        {
            var st = new GUIStyle(GUI.skin.label) { alignment = a, wordWrap = false, richText = false };
            if (fontSize > 0) st.fontSize = fontSize;
            return st;
        }

        /// <summary>Shows a notice on screen for a few seconds. Main thread only.</summary>
        public static void Toast(string text, ToastKind kind)
        {
            try { if (!Toasts.Add(text, kind, Time.realtimeSinceStartup)) return; } catch (Exception) { }
            Bot.MessageLog.Add("toast", kind + " " + text);
        }

        public static void Toggle() { SetOpen(!_open); }

        /// <summary>An action of any player was applied: one line in the feed (main thread).</summary>
        public static void Activity(int player, string name, string text)
        {
            try { Feed.Add(player, name, text, Time.realtimeSinceStartup); } catch (Exception) { }
            Bot.MessageLog.Add("feed", name + " " + text);
        }

        /// <summary>A chat line arrived (from = -1: a notice for us only).</summary>
        public static void ChatIn(int from, string name, string text)
        {
            try { Chat.Add(from, name, text, Time.realtimeSinceStartup); } catch (Exception) { }
            Bot.MessageLog.Add("chat", name + ": " + text);
        }

        /// <summary>A ping marker arrived (own included, relayed by the host).</summary>
        public static void PingIn(int from, string name, float x, float y, float z)
        {
            try { Pings.Add(from, string.IsNullOrEmpty(name) ? "player " + from : name, x, y, z, Time.realtimeSinceStartup); } catch (Exception) { }
            try
            {
                var s = CoopRunner.Session;
                string line = _pingNotes.Add(from, s == null ? -1 : s.LocalIndex, name, x, y, z, Time.realtimeSinceStartup, _jumpKey == KeyCode.None ? "" : KeyText(_jumpKey));
                if (line == null) return;
                if (string.IsNullOrEmpty(name)) name = "Player " + (from + 1);
                if (!Settings.ShowFeed && Settings.ShowChat) ChatIn(-1, "", name + " " + line); else Activity(from, name, line);   // where the player looks
            }
            catch (Exception) { }
        }

        /// <summary>The look key: this player's camera goes to the newest ping of another player.</summary>
        static void DoJump()
        {
            var m = _pingNotes.Latest(Time.realtimeSinceStartup);
            if (m == null) { Toast("No recent ping from another player", ToastKind.Info); return; }
            GoTo(m.X, m.Y, m.Z);
        }

        static void GoTo(float x, float y, float z)
        {
            if (!LocalView.LookAt(x, y, z)) Toast("The camera cannot move there right now", ToastKind.Warn);
        }

        /// <summary>Reads jumpkey= and keeps it clear of the game's own keys: the standard H moves to the next free key; a key the player chose stays.</summary>
        static void PickJumpKey()
        {
            _keysChecked = true;
            string want = Settings.JumpKey ?? "";
            if (string.Equals(want, "none", StringComparison.OrdinalIgnoreCase)) { _jumpKey = KeyCode.None; return; }
            KeyCode k;
            try { k = (KeyCode)Enum.Parse(typeof(KeyCode), want, true); } catch (Exception) { k = KeyCode.H; Log.Write("coop.cfg: bad jumpkey '" + want + "', using H"); }
            var used = LocalView.GameKeys();
            if (_pingKey != KeyCode.None && used.Contains(_pingKey)) Log.Write("[coop] the ping key " + _pingKey + " is also a key of the game (pingkey= in coop.cfg changes it)");
            used.Add(_key); used.Add(_pingKey); used.Add(KeyCode.T);
            if (used.Contains(k))
            {
                KeyCode free = KeyCode.None;
                if (k == KeyCode.H) foreach (var c in new[] { KeyCode.J, KeyCode.K, KeyCode.L, KeyCode.Y, KeyCode.U, KeyCode.N, KeyCode.M, KeyCode.Home }) if (!used.Contains(c)) { free = c; break; }
                Log.Write("[coop] the look key " + k + " is already used" + (free == KeyCode.None ? " (jumpkey= in coop.cfg changes it)" : ": using " + free + " instead"));
                if (free != KeyCode.None) k = free;
            }
            _jumpKey = k;
        }

        static void DoPing(CoopSession s, Vector3 w)
        {
            if (s == null || !s.SendPing(w.x, w.y, w.z)) Toast("Ping is not connected", ToastKind.Warn);
        }

        /// <summary>A new session starts or ends: forget the old feed and chat.</summary>
        public static void ResetSession() { Config.Cancel(); _haveWorld = false; Pings.Clear(); _pingNotes.Clear(); _keysChecked = false; Feed.Clear(); Chat.Clear(); if (_chatOpen) { try { GUIUtility.keyboardControl = 0; } catch (Exception) { } } _chatOpen = false; _chatText = ""; _lastPerms = (int)PermCategory.All; UiInput.Typing = false; }

        void Init()
        {
            _inited = true;
            Refill();
            _ipText = Settings.HostIp == "127.0.0.1" ? "" : Settings.HostIp ?? "";   // the setting's default is this computer: nobody to join there
            ReadKeys();
        }

        /// <summary>The boxes show the settings as they are now: Unity Mod Manager's panel may have changed them since.</summary>
        void Refill()
        {
            _nameText = _nameWas = Settings.PlayerName ?? ""; _pwText = _pwWas = Settings.Password ?? "";
            _portText = _portWas = Settings.Port.ToString();
        }
        string _nameWas = "", _pwWas = "", _portWas = "";
        bool _drawnOpen;

        /// <summary>Once per Layout: the window was opened or closed. What was typed is kept without Host or Join being pressed.</summary>
        void WatchOpen()
        {
            if (_open == _drawnOpen) return;
            _drawnOpen = _open;
            if (_open) { Refill(); return; }
            if (_nameText != _nameWas || _pwText != _pwWas || _portText != _portWas) { Commit(); Refill(); }
        }

        static void ReadKeys()
        {
            try { _key = (KeyCode)Enum.Parse(typeof(KeyCode), Settings.Hotkey, true); } catch (Exception) { _key = KeyCode.F8; Log.Write("coop.cfg: bad hotkey '" + Settings.Hotkey + "', using F8"); }
            try { _pingKey = string.Equals(Settings.PingKey, "none", StringComparison.OrdinalIgnoreCase) ? KeyCode.None : (KeyCode)Enum.Parse(typeof(KeyCode), Settings.PingKey, true); } catch (Exception) { _pingKey = KeyCode.G; Log.Write("coop.cfg: bad pingkey '" + Settings.PingKey + "', using G"); }
        }

        static string KeyText(KeyCode k) { return KeyNames.Label(k.ToString()) ?? k.ToString(); }

        /// <summary>The value in use: the look key may have moved away from a key of the game (PickJumpKey).</summary>
        static string ShownSetting(string key)
        {
            if (key == PlayerSettings.WindowKey) return _key.ToString();
            if (key == PlayerSettings.PingKey) return _pingKey.ToString();
            return key == PlayerSettings.LookKey && _keysChecked ? _jumpKey.ToString() : Settings.Get(key);
        }

        static void ApplySetting(string key, string value)
        {
            Settings.Set(key, value);
            if (PlayerSettings.Find(key).Type != SettingType.Key) return;
            ReadKeys(); _keysChecked = false;   // PickJumpKey runs again in a session
        }

        static KeysInUse UsedKeys()
        {
            var b = GameBridge.Instance;
            return new KeysInUse { Chat = "T", Game = LocalView.GameKeys(b == null || !b.InLevel).Select(k => k.ToString()).ToList() };
        }

        /// <summary>While the Settings wait for a key, every key press is theirs.</summary>
        void TakeKey(Event e)
        {
            if (Config.Capturing == null || (e.type != EventType.KeyDown && e.type != EventType.KeyUp)) return;
            if (e.type == EventType.KeyDown && e.keyCode != KeyCode.None)
            {
                var k = e.keyCode;
                Later(() => { _keyTakenFrame = Time.frameCount; if (k == KeyCode.Escape) Config.Cancel(); else Config.Press(k.ToString(), Time.realtimeSinceStartup); });
            }
            _keyTakenFrame = Time.frameCount;
            e.Use();
        }

        /// <summary>What drawing the interface costs (logged by CoopRunner).</summary>
        internal static readonly CostMeter Cost = new CostMeter("interface");

        void OnGUI() { Cost.Begin(Time.frameCount); int fb = FrameBudget.Enter(FrameBudget.S.Ui); try { Gui(); } finally { FrameBudget.Exit(fb); Cost.End(); } }

        void Gui()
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
                    // clicks from the last event (the window's function runs after this method, when Unity draws the windows) take
                    // effect at the start of the next Layout pass, so the Layout pass and the event after it draw the same controls
                    if (e.type == EventType.Layout) { RunLater(); if (_show.Count > 0) ShowParts(); WatchOpen(); WatchLinks(); FitWindow(Screen.height / _scale); if (_heldKey != KeyCode.None && !Input.GetKey(_heldKey)) _heldKey = KeyCode.None; }
                    TakeKey(e);
                    float w = Screen.width / _scale, h = Screen.height / _scale;
                    var bridge = GameBridge.Instance;
                    bool inLevel = bridge != null && bridge.InLevel;
                    var session = CoopRunner.Session;
                    bool live = session != null && session.State == ClientState.Active && inLevel;
                    if (e.type == EventType.Repaint) UiInput.BeginFrame();
                    if (e.type == EventType.MouseDown && !UiInput.OverWindow()) { if (Config.Capturing != null) Later(Config.Cancel); GUI.FocusControl(""); if (_chatOpen && Time.frameCount > _chatOpenFrame + 1) _chatOpen = false; }
                    // the chat line only exists while it is drawn: a session that stops being live (resync, level change, left) or a hidden
                    // chat closes it, or Typing stayed true with no field to type in and Esc to leave it (the game's keys were all blocked)
                    bool chatShown = live && Settings.ShowChat;
                    if (_chatOpen && !chatShown) { _chatOpen = false; _chatText = ""; GUIUtility.keyboardControl = 0; }   // the box is gone, its focus would keep the chat and ping keys dead
                    // a key held down repeats, and Alt+Enter and the like are not ours
                    bool press = e.type == EventType.KeyDown && e.keyCode != KeyCode.None && e.keyCode != _heldKey, plain = press && !e.alt && !e.control && !e.command;
                    if (press) _heldKey = e.keyCode;
                    if (press && e.keyCode == _key) { Later(() => SetOpen(!_open)); e.Use(); }
                    // not while any IMGUI field has the keyboard (ours, Unity Mod Manager's) or the game edits a text (hospital, staff names)
                    else if (plain && chatShown && !_chatOpen && !UiInput.Typing && GUIUtility.keyboardControl == 0 && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.keyCode == KeyCode.T)
                             && !UiInput.GameEditingText())
                    { _chatOpen = true; _focusChat = true; _chatText = ""; _chatOpenFrame = Time.frameCount; e.Use(); }
                    // the ping key: same guards as the chat keys (no field has the keyboard, the game edits no text), not over the window
                    if (live && !_open && plain && _pingKey != KeyCode.None && e.keyCode == _pingKey && !_chatOpen && !UiInput.Typing
                        && GUIUtility.keyboardControl == 0 && !UiInput.GameEditingText() && !UiInput.OverWindow())
                    { var cm = Game.CursorManager; if (cm != null) { Vector3 wp = cm.WorldPosition; Later(() => DoPing(session, wp)); } }
                    if (live && !_keysChecked) PickJumpKey();
                    // the look key: same guards as the ping key; only this player's camera moves
                    if (live && !_open && plain && _jumpKey != KeyCode.None && e.keyCode == _jumpKey && !_chatOpen && !UiInput.Typing
                        && GUIUtility.keyboardControl == 0 && !UiInput.GameEditingText() && !UiInput.OverWindow())
                        Later(DoJump);
                    if (live && e.type == EventType.Repaint && !UiInput.OverWindow()) { var cm2 = Game.CursorManager; if (cm2 != null) { _lastWorld = cm2.WorldPosition; _haveWorld = true; } }
                    if (!_open)
                    {
                        var menuBtn = new Rect(w - 150, 10, 140, 30);
                        if (!inLevel) { UiInput.AddRect(menuBtn, _scale); if (GUI.Button(menuBtn, "Co-op (" + KeyText(_key) + ")")) Later(() => SetOpen(true)); }
                        else if (Settings.Ctl.Active && !_chatOpen) GUI.Label(new Rect(10, h - 28, 700, 24), "Co-op: " + CoopRunner.Phase + "  (" + KeyText(_key) + ")", _chatStyle ?? (_chatStyle = MakeStyle(TextAnchor.MiddleLeft, 13)));
                        DrawJoinBar(w, h);
                    }
                    else
                    {
                        _rect = GUILayout.Window(0x7C0, _rect, DrawWindow, "Two Point Co-op   (" + KeyText(_key) + " to close)", GUILayout.Width(400));
                        _rect.x = Mathf.Clamp(_rect.x, 0, Mathf.Max(0, w - 100)); _rect.y = Mathf.Clamp(_rect.y, 0, Mathf.Max(0, h - _rect.height));   // whole on the screen: its last rows are buttons
                        UiInput.AddRect(_rect, _scale);
                    }
                    if (session != null) { if (e.type == EventType.Repaint) { WatchPermissions(session); DrawSyncBadge(session, w, live ? session.LoadingWait : null); } } else _lastPerms = (int)PermCategory.All;
                    if (live && Settings.ShowFeed && e.type == EventType.Repaint) DrawFeed(w);
                    if (live && Settings.ShowChat) DrawChat(w, LifecycleUi.Showing && (w - 720f) / 2f < 660f ? h - 70f : h, session);   // above the banner, where the two would meet
                    DrawToasts(w);
                    LifecycleUi.Draw(w);
                    if (live && !_chatOpen && Input.GetKey(KeyCode.Tab) && !UiInput.Typing && !UiInput.GameEditingText()) DrawPlayersOverlay(w, h, session);
                    // keys belong to the game unless a co-op text field has focus (a window field only while the window is drawn)
                    string focus = GUI.GetNameOfFocusedControl();
                    UiInput.Typing = Config.Capturing != null || Time.frameCount <= _keyTakenFrame + 1 || (_chatOpen && live && Settings.ShowChat) || (_open && !string.IsNullOrEmpty(focus) && focus.StartsWith("coop", StringComparison.Ordinal));
                }
                finally { GUI.matrix = old; }
            }
            catch (Exception ex)
            {
                // a throw must not leave the game's keyboard blocked: no typing until a draw gets through again
                UiInput.Typing = false; if (_chatOpen) GUIUtility.keyboardControl = 0; _chatOpen = false; _later.Clear(); Config.Cancel(); _keyTakenFrame = -10;
                _errorTotal++; if (_errorCount++ < 3) Log.Error("coop ui", ex);
            }
        }

        void RunLater()
        {
            if (_later.Count == 0) return;
            var list = _later.ToArray(); _later.Clear();
            foreach (var a in list)
            {
                try { a(); }
                catch (Exception ex) { _errorTotal++; if (_errorCount++ < 3) Log.Error("coop ui action", ex); }
            }
        }

        /// <summary>Opens or closes the window. Closing takes the keyboard away from its fields: the focus id would otherwise stay set,
        /// and the next control drawn with that id (or the focused-name lookup) kept reading as "typing".</summary>
        static void SetOpen(bool open)
        {
            if (_open && !open)
            {
                try
                {
                    GUIUtility.keyboardControl = 0;   // also when the box itself is gone already: the chat and ping keys wait for 0
                }
                catch (Exception) { }
            }
            if (open != _open) Config.SetOpen(false);   // stops waiting for a key too
            if (open && !_open) _help = HelpText.ShowByItself(Settings.HelpSeen, Settings.Recent.Items.Count, Settings.Ctl.Active, !string.IsNullOrEmpty(Settings.AutoTest));
            _open = open;
        }

        static Color PlayerCol(int index) { var c = CoopText.PlayerColor(index); return new Color(c[0], c[1], c[2]); }

        static void Shadowed(Rect r, string text, Color c, GUIStyle st)
        {
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, c.a); GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), text, st);
            GUI.color = c; GUI.Label(r, text, st);
            GUI.color = old;
        }

        static readonly GUIContent _measured = new GUIContent();
        /// <summary>Text on a dark ground just its size: a player's colour alone is hard to read on a busy hospital.</summary>
        static void Backed(Rect r, string text, Color c, GUIStyle st, bool right)
        {
            _measured.text = text;
            float bw = Mathf.Min(r.width, st.CalcSize(_measured).x + 6f);
            var old = GUI.color; GUI.color = new Color(0f, 0f, 0f, 0.6f * c.a);
            GUI.DrawTexture(new Rect(right ? r.xMax - bw + 3f : r.x - 3f, r.y, bw, r.height), Texture2D.whiteTexture); GUI.color = old;
            Shadowed(r, text, c, st);
        }

        /// <summary>The last few applied actions at the top right: "B built GP Office", coloured per player, fading out.</summary>
        void DrawFeed(float w)
        {
            const double MaxAge = 14, Fade = 3;
            double now = Time.realtimeSinceStartup;
            var list = Feed.Recent(now, 6, MaxAge);
            if (list.Count == 0) return;
            var st = _feedStyle ?? (_feedStyle = MakeStyle(TextAnchor.MiddleRight, 13));
            float y = 50;
            foreach (var en in list)
            {
                double left = MaxAge - (now - en.Born);
                float a = left >= Fade ? 1f : (float)Math.Max(0, left / Fade);
                var c = PlayerCol(en.Player); c.a = a;
                Backed(new Rect(w - 610, y, 600, 20), ActivityFeed.Line(en), c, st, true);
                y += 20;
            }
        }

        /// <summary>Chat lines above the badge (fade after a while), and the input line while open.</summary>
        void DrawChat(float w, float h, CoopSession s)
        {
            if (Event.current.type == EventType.Repaint) DrawChatLines(h);
            if (_chatOpen) DrawChatBox(h, s);
        }

        void DrawChatLines(float h)
        {
            double now = Time.realtimeSinceStartup;
            var lines = Chat.Recent(now, _chatOpen ? 12 : 7, _chatOpen ? 0 : 18);
            var st = _chatStyle ?? (_chatStyle = MakeStyle(TextAnchor.MiddleLeft, 13));
            float y = h - (_chatOpen ? 92 : 62);
            for (int i = lines.Count - 1; i >= 0; i--)   // upwards from the newest: a long one takes several lines
            {
                var l = lines[i];
                double left = 18 - (now - l.Born);
                float a = _chatOpen || left >= 3 ? 1f : (float)Math.Max(0, left / 3);
                var c = l.From < 0 ? new Color(1f, 0.9f, 0.45f, a) : PlayerCol(l.From); c.a = a;
                int n;
                string text = TextWrap.Break(l.From < 0 ? l.Text : l.Name + ": " + l.Text, 90, out n);
                y -= 16 * n + 4;
                Backed(new Rect(10, y, 1200, 16 * n + 4), text, c, st, false);
            }
        }

        void DrawChatBox(float h, CoopSession s)
        {
            var r = new Rect(10, h - 56, 520, 26);
            UiInput.AddRect(r, _scale);
            Event e = Event.current;
            if (e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                {
                    if (!string.IsNullOrEmpty((_chatText ?? "").Trim()) && !s.SendChat(_chatText)) Toast("Chat is not connected", ToastKind.Warn);
                    _chatOpen = false; _chatText = ""; GUI.FocusControl(""); e.Use(); return;
                }
                if (e.keyCode == KeyCode.Escape) { _chatOpen = false; _chatText = ""; GUI.FocusControl(""); e.Use(); return; }
                if (e.keyCode == KeyCode.None && Time.frameCount <= _chatOpenFrame + 1) e.Use();   // the typed character of the key that opened the chat
            }
            GUI.SetNextControlName("coopchat");
            _chatText = GUI.TextField(r, _chatText ?? "", ChatText.MaxLength);
            if (_focusChat) { GUI.FocusControl("coopchat"); if (e.type == EventType.Repaint) _focusChat = false; }
            GUI.Label(new Rect(10, h - 30, 520, 20), "Enter sends, Esc cancels");
            if (_quickWidths == null)
            {
                var widths = new float[QuickChat.Messages.Length];
                for (int i = 0; i < widths.Length; i++) widths[i] = Mathf.Ceil(GUI.skin.button.CalcSize(new GUIContent(QuickChat.Messages[i])).x) + 6f;
                _quickWidths = widths;
            }
            float x = 10;
            for (int i = 0; i < _quickWidths.Length; i++)
            {
                int n = i;
                if (GUI.Button(new Rect(x, h - 86, _quickWidths[i], 24), QuickChat.Messages[i]))
                    Later(() => { SendQuick(s, n); if ((_chatText ?? "").Trim().Length == 0) { _chatOpen = false; _chatText = ""; GUI.FocusControl(""); } });
                x += _quickWidths[i] + 4f;
            }
            UiInput.AddRect(new Rect(10, h - 86, x - 10, 24), _scale);
        }
        static float[] _quickWidths;

        /// <summary>A ready message: ordinary chat; "Look at my ping" pings the last spot pointed at first.</summary>
        static void SendQuick(CoopSession s, int n)
        {
            Func<bool> ping = null;
            if (_haveWorld) { var wp = _lastWorld; ping = () => s.SendPing(wp.x, wp.y, wp.z); }
            if (!QuickChat.Send(n, ping, s.SendChat)) Toast("Chat is not connected", ToastKind.Warn);
        }

        static IList<TwoPointCoop.Core.Coop.PlayerInfo> _players; static CoopSession _playersOf; static int _playersFrame = -1;
        /// <summary>The players as of this frame: OnGUI runs several times a frame, and the host makes the list anew on every read.</summary>
        static IList<TwoPointCoop.Core.Coop.PlayerInfo> PlayersOf(CoopSession s)
        {
            if (_players == null || _playersFrame != Time.frameCount || !ReferenceEquals(s, _playersOf)) { _players = s.Players; _playersOf = s; _playersFrame = Time.frameCount; }
            return _players;
        }

        /// <summary>Hold Tab: everybody in the game with ping, state and what the host lets them do.</summary>
        void DrawPlayersOverlay(float w, float h, CoopSession s)
        {
            IList<TwoPointCoop.Core.Coop.PlayerInfo> list;
            try { list = PlayersOf(s); } catch (Exception) { return; }
            float rw = 700, rh = 70 + 26 * list.Count;
            var r = new Rect((w - rw) / 2f, h * 0.2f, rw, rh);
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.8f); GUI.DrawTexture(r, Texture2D.whiteTexture); GUI.color = old;
            var st = _overlayStyle ?? (_overlayStyle = MakeStyle(TextAnchor.MiddleLeft, 15));
            GUI.Label(new Rect(r.x + 14, r.y + 6, rw - 28, 24), "Players", st);
            float y = r.y + 34;
            foreach (var p in list)
            {
                var c = PlayerCol(p.Index);
                string perms = Permissions.Denied(p.Perms);
                Shadowed(new Rect(r.x + 14, y, rw - 28, 24), CoopText.Row(p, s.LocalIndex) + (perms.Length > 0 ? "   [" + perms + "]" : ""), c, st);
                y += 26;
            }
            var sc = s.Sync == SyncLevel.Ok ? new Color(0.55f, 1f, 0.6f) : s.Sync == SyncLevel.Busy ? new Color(1f, 0.9f, 0.45f) : new Color(1f, 0.55f, 0.5f);
            Shadowed(new Rect(r.x + 14, y + 4, rw - 28, 24), s.SyncDetail, sc, st);
        }

        /// <summary>A small badge while this copy is not in step (loading, resyncing, out of sync, host away).</summary>
        void DrawSyncBadge(CoopSession s, float w, string wait)
        {
            // above the place of the sync badge and the client's banner (LifecycleUi): who everybody waits for
            if (wait != null) Badge(wait, new Color(1f, 0.9f, 0.45f), w, 112f, w - 20f);
            if (LifecycleUi.Showing) return;   // the banner in its place says it
            if (s.Sync == SyncLevel.Ok || (wait != null && s.Sync == SyncLevel.Busy)) return;
            var c = s.Sync == SyncLevel.Busy ? new Color(1f, 0.9f, 0.45f) : new Color(1f, 0.55f, 0.5f);
            Badge((s.Sync == SyncLevel.Bad ? "! " : "") + s.SyncDetail, c, w, 60f, Mathf.Min(760f, w - 20f));
        }

        void Badge(string text, Color c, float w, float fromBottom, float max)
        {
            var st = _badgeStyle ?? (_badgeStyle = MakeStyle(TextAnchor.MiddleCenter, 14));
            float bw = Mathf.Min(max, 40f + text.Length * 7.5f);
            var r = new Rect((w - bw) / 2f, Screen.height / _scale - fromBottom, bw, 26f);
            var old = GUI.color; GUI.color = new Color(0f, 0f, 0f, 0.7f); GUI.DrawTexture(r, Texture2D.whiteTexture); GUI.color = old;
            Shadowed(r, text, c, st);
        }

        /// <summary>A client is told when the host changes what it may do.</summary>
        void WatchPermissions(CoopSession s)
        {
            if (s.Role != TwoPointCoop.Core.Coop.Role.Client || s.State != ClientState.Active || s.LocalIndex < 0) return;
            int now = s.PermissionsOf(s.LocalIndex);
            if (now == _lastPerms) return;
            _lastPerms = now;
            if (now == (int)PermCategory.All) Toast("The host lets you do everything", ToastKind.Good);
            else Toast("The host changed your permissions: " + Permissions.Denied(now), ToastKind.Warn);
        }

        void DrawToasts(float w)
        {
            if (Event.current.type != EventType.Repaint) return;   // only draws: no controls, nothing to lay out
            var list = Toasts.Visible(Time.realtimeSinceStartup);
            if (list.Count == 0) return;
            float y = 14, max = Mathf.Min(560f, w - 20f);
            Color old = GUI.color;
            var style = _toastStyle ?? (_toastStyle = MakeStyle(TextAnchor.MiddleCenter, 0));
            foreach (var t in list)
            {
                Color c = t.Kind == ToastKind.Good ? new Color(0.55f, 1f, 0.6f) : t.Kind == ToastKind.Warn ? new Color(1f, 0.9f, 0.45f) : t.Kind == ToastKind.Error ? new Color(1f, 0.55f, 0.5f) : Color.white;
                var text = new GUIContent(t.Text);
                style.wordWrap = false;
                float bw = Mathf.Min(max, Mathf.Ceil(style.CalcSize(text).x) + 32f);
                style.wordWrap = true;
                float bh = Mathf.Max(28f, Mathf.Ceil(style.CalcHeight(text, bw - 24f)) + 8f);
                var r = new Rect((w - bw) / 2f, y, bw, bh);
                GUI.color = new Color(0f, 0f, 0f, 0.75f * t.Alpha);
                GUI.DrawTexture(r, Texture2D.whiteTexture);
                GUI.color = new Color(c.r, c.g, c.b, t.Alpha);
                GUI.Label(new Rect(r.x + 12f, r.y + 4f, bw - 24f, bh - 8f), text, style);
                y += bh + 4f;
            }
            GUI.color = old;
        }

        /// <summary>Once per frame, before anything is drawn: the lists of the join and host parts. The search for games on the network
        /// runs only while the join part is on screen.</summary>
        void WatchLinks()
        {
            try { WatchLinksCore(); }
            catch (Exception ex) { _errorTotal++; if (_errorCount++ < 3) Log.Error("coop ui links", ex); }
        }

        void OnDestroy() { LanLink.StopSearch(); }

        void WatchLinksCore()
        {
            var ctl = Settings.Ctl;
            Config.Tick(Time.realtimeSinceStartup);
            _reach = CoopRunner.Reach;   // the router answers on another thread, so perhaps between the two passes
            if (!ReferenceEquals(CoopRunner.Session, _sessionSeen)) { _sessionSeen = CoopRunner.Session; Config.Cancel(); }
            if (ctl.Active && !Settings.HelpSeen && string.IsNullOrEmpty(Settings.AutoTest)) { Settings.HelpSeen = true; _help = false; Settings.Save(); }   // hosting or joining: not new any more
            bool joinPart = _open && !Config.Open && !ctl.Active && _linkSel == 0, hostPart = _open && ctl.Mode == CoopMode.Host && ctl.Link == LinkKind.Tcp;
            // hosting or joining begins or ends: the text boxes go, so the keyboard is nobody's
            if (ctl.Active != _wasActive) { _wasActive = ctl.Active; if (_open) GUIUtility.keyboardControl = 0; }
            int part = joinPart ? 1 : hostPart ? 2 : 0;
            double at = Time.realtimeSinceStartup;
            bool fresh = part != _linkPart || at >= _linksAt || LanLink.Searching != _searching;
            if (fresh) { _linkPart = part; _linksAt = at + 0.5; }
            if (joinPart) LanLink.PollSearch(TypedPort());
            if (joinPart && fresh)
            {
                _games = LanLink.Games(); _searching = LanLink.Searching;
                _recent = new List<string>(Settings.Recent.Items);
            }
            else if (!joinPart) { LanLink.StopSearch(); _games.Clear(); _recent.Clear(); _searching = false; }
            if (hostPart && fresh)
            {
                _shares = LanLink.Shares(ctl.Port);
                string pub = CoopRunner.PublicAddress;
                if (pub.Length > 0) _shares.Add(new KeyValuePair<string, string>("Internet", pub));
            }
            else if (!hostPart) _shares.Clear();
            // a window only grows by itself: when rows go, let it find its size again
            int rows = !_open ? 0 : 1 + _games.Count + 100 * _recent.Count + 10000 * _shares.Count + (ctl.Active ? 1000000 : 0) + 2000000 * _linkSel + (Config.Open ? 4000000 : 0) + (_help ? 8000000 : 0) + (Config.Note != null ? 16000000 : 0);
            if (rows != _rowsShown) { _rowsShown = rows; _rect.height = 10; }
        }

        bool _wasActive; int _linkPart; double _linksAt; KeyCode _heldKey;

        int TypedPort() { int p; return int.TryParse((_portText ?? "").Trim(), out p) && CoopController.ValidPort(p) ? p : Settings.Port; }

        static void Bar(Rect r, JoinProgress p)
        {
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.75f); GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = new Color(0.2f, 0.5f, 0.3f, 1f); GUI.DrawTexture(new Rect(r.x + 2, r.y + 2, (r.width - 4) * p.Fraction, r.height - 4), Texture2D.whiteTexture);
            Shadowed(r, p.Text(Time.realtimeSinceStartup), Color.white, _barStyle ?? (_barStyle = MakeStyle(TextAnchor.MiddleCenter, 13)));
            GUI.color = old;
        }

        static JoinProgress Receiving()
        {
            var s = CoopRunner.Session; var p = CoopRunner.Progress;
            return s != null && s.Role == TwoPointCoop.Core.Coop.Role.Client && s.State == ClientState.Loading && p != null && p.Receiving ? p : null;
        }

        /// <summary>The download bar on screen while the window is closed.</summary>
        void DrawJoinBar(float w, float h)
        {
            var p = Receiving();
            if (p == null || Event.current.type != EventType.Repaint) return;
            float bw = Mathf.Min(480f, w - 20f);
            Bar(new Rect((w - bw) / 2f, h - 106f, bw, 24f), p);
        }

        // ---------------------------------------------------------------------------------------------------------------

        void DrawWindow(int id) { Cost.Begin(Time.frameCount); int fb = FrameBudget.Enter(FrameBudget.S.Ui); try { WindowBody(); } finally { FrameBudget.Exit(fb); Cost.End(); } }   // Unity calls it after OnGUI

        void WindowBody()
        {
            try
            {
                bool tall = _tall;
                if (tall) _bodyScroll = GUILayout.BeginScrollView(_bodyScroll, GUILayout.Height(_bodyMax));
                var ctl = Settings.Ctl;
                var cs = GUI.color; if (ctl.Stopped) GUI.color = new Color(1f, 0.55f, 0.5f);
                GUILayout.Label("Status: " + CoopRunner.Phase); GUI.color = cs;
                if (!string.IsNullOrEmpty(_reach)) GUILayout.Label(_reach);
                if (!Game.VersionTested) GUILayout.Label("WARNING: game " + Game.VersionString + " is not a version this mod was tested on (" + string.Join(", ", Game.TestedVersions) + "). Hooks may be broken; expect problems.");
                var ses = CoopRunner.Session;
                if (ses != null && ctl.Active)
                {
                    var c0 = GUI.color;
                    GUI.color = ses.Sync == SyncLevel.Ok ? new Color(0.55f, 1f, 0.6f) : ses.Sync == SyncLevel.Busy ? new Color(1f, 0.9f, 0.45f) : new Color(1f, 0.55f, 0.5f);
                    GUILayout.Label("Sync: " + SyncText.Of(ses.Sync) + " - " + ses.SyncDetail); GUI.color = c0;
                }
                if (!string.IsNullOrEmpty(ctl.LastError) && !ctl.Stopped)   // stopped for good: the status line says it already
                {
                    var c = GUI.color; GUI.color = new Color(1f, 0.55f, 0.5f);
                    GUILayout.Label(ctl.LastError); GUI.color = c;
                }
                if (Config.Open) DrawSettings();
                else
                {
                    if (_help) DrawHelp();
                    if (!ctl.Active) DrawSetup(); else DrawActive(ctl);
                    DrawPlayers();
                    GUILayout.Space(4);
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("Settings")) Later(() => { GUIUtility.keyboardControl = 0; _help = false; Config.SetOpen(true); });
                    if (GUILayout.Button("Help")) Later(() => _help = !_help);
                    GUILayout.EndHorizontal();
                }
                GUILayout.Label("Each player needs their own copy of the game. See the README for VPN (Tailscale / ZeroTier) tips.");
                if (tall)
                {
                    if (Event.current.type == EventType.Repaint) _bodyHeight = GUILayoutUtility.GetLastRect().yMax;
                    GUILayout.EndScrollView();
                }
                GUI.DragWindow(new Rect(0, 0, 10000, 22));
            }
            catch (Exception ex) { Config.Cancel(); _errorTotal++; if (_errorCount++ < 3) Log.Error("coop window", ex); }
        }

        // Too tall for the screen (a full lobby at 1280x720, the Settings): the part below the status scrolls. Decided in a Layout pass only.
        bool _tall; float _bodyMax, _bodyHeight; Vector2 _bodyScroll;
        const float Chrome = 60f;   // title bar, borders and margins around what scrolls

        void FitWindow(float h)
        {
            if (!_open) { _tall = false; _bodyHeight = 0; return; }
            float room = Mathf.Max(120f, h - Chrome);
            if (room != _bodyMax) { _bodyMax = room; _rect.height = 10; }   // another resolution: a window never shrinks by itself
            if (!_tall && _rect.height > h - 10f) { _tall = true; _bodyHeight = 0; _rect.height = 10; }
            else if (_tall && _bodyHeight > 0 && _bodyHeight < _bodyMax - 30f) { _tall = false; _rect.height = 10; }
        }

        static int _errorTotal;

        // ---- for the test bot (Bot/UxOps): the same parts a player opens, shown at the start of the next Layout pass
        static readonly List<string> _show = new List<string>();
        internal static UiCheckHost TestHost()
        {
            return new UiCheckHost
            {
                Show = _show.Add, WindowOpen = () => _open, ChatOpen = () => _chatOpen, Errors = () => _errorTotal, Drawing = () => UiInput.Drawing, KeysHeld = () => UiInput.TypingNow, Fit = Fit,
                Live = () => { var s = CoopRunner.Session; var b = GameBridge.Instance; return s != null && s.State == ClientState.Active && b != null && b.InLevel && Settings.ShowChat; },
            };
        }

        static string Fit()
        {
            float scale = Mathf.Clamp(Screen.height / 1080f, 1f, 2.5f), h = Screen.height / scale;
            return _rect.height > 50f && _rect.x >= 0f && _rect.y >= 0f && _rect.yMax <= h + 1f ? null : "the window does not fit: " + _rect + " on a screen " + h + " high (" + Screen.width + "x" + Screen.height + ")";
        }

        static void ShowParts()
        {
            foreach (string p in _show)
                switch (p)
                {
                    case "window": SetOpen(true); _help = false; break;
                    case "help": _help = true; break;
                    case "settings": _help = false; Config.SetOpen(true); break;
                    case "key": Config.Choose(PlayerSettings.Find(PlayerSettings.PingKey), Time.realtimeSinceStartup); break;
                    case "nokey": Config.Cancel(); break;
                    case "closed": SetOpen(false); break;
                    case "chat": _chatOpen = true; _focusChat = true; _chatText = ""; _chatOpenFrame = Time.frameCount; break;
                    case "nochat": _chatOpen = false; _chatText = ""; GUI.FocusControl(""); break;
                }
            _show.Clear();
        }

        /// <summary>The bot's ping: where this player's camera looks (no mouse moves in a test).</summary>
        internal static bool TestPing(Vector3 at) { var s = CoopRunner.Session; return s != null && s.SendPing(at.x, at.y, at.z); }
        /// <summary>The bot's look key. Null = no ping of another player yet.</summary>
        internal static Vector3? TestLook()
        {
            var m = _pingNotes.Latest(Time.realtimeSinceStartup);
            if (m == null) return null;
            DoJump();
            return new Vector3(m.X, m.Y, m.Z);
        }

        void DrawHelp()
        {
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(HelpText.Title);
            foreach (string line in HelpText.Lines("hospital", ShownSetting(PlayerSettings.WindowKey), "T", ShownSetting(PlayerSettings.PingKey), ShownSetting(PlayerSettings.LookKey))) GUILayout.Label(line, SmallStyle);
            if (GUILayout.Button(HelpText.Done)) Later(() =>
            {
                _help = false;
                if (Settings.HelpSeen || !string.IsNullOrEmpty(Settings.AutoTest)) return;
                Settings.HelpSeen = true; string err = Settings.Save(); _saveNote = err == null ? "" : "could not save coop.cfg: " + err;
            });
            GUILayout.EndVertical();
        }

        static GUIStyle _smallStyle;
        static GUIStyle SmallStyle { get { return _smallStyle ?? (_smallStyle = new GUIStyle(GUI.skin.label) { richText = false, wordWrap = true, fontSize = 12, margin = new RectOffset(4, 4, 0, 2), padding = new RectOffset(2, 2, 0, 0) }); } }

        /// <summary>The Settings part: one row per entry of Core's table. Every click waits for the next Layout pass.</summary>
        void DrawSettings()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Settings");
            if (GUILayout.Button("Back", GUILayout.Width(70))) Later(() => Config.SetOpen(false));
            GUILayout.EndHorizontal();
            var was = GUI.enabled; var old = GUI.color;
            foreach (var row in Config.Rows)
            {
                var s = row;
                GUILayout.BeginHorizontal();
                GUILayout.Label(s.Label, Plain());
                if (s.Type == SettingType.Key)
                {
                    if (GUILayout.Button(Config.Capturing == s ? "Press a key (or Esc)" : Config.Value(s), GUILayout.Width(140))) Later(() => Config.Choose(s, Time.realtimeSinceStartup));
                    if (s.CanBeOff)
                    {
                        GUI.enabled = was && !Config.IsOff(s);
                        if (GUILayout.Button("Off", GUILayout.Width(40))) Later(() => Config.SwitchOff(s));
                        GUI.enabled = was;
                    }
                }
                else if (s.Type == SettingType.Switch) { if (GUILayout.Button(Config.Value(s), GUILayout.Width(60))) Later(() => Config.Flip(s)); }
                else
                {
                    GUI.enabled = was && Config.CanStep(s, -1);
                    if (GUILayout.Button("-", GUILayout.Width(28))) Later(() => Config.Step(s, -1));
                    GUI.enabled = was;
                    GUILayout.Label(Config.Value(s), GUILayout.Width(74));
                    GUI.enabled = was && Config.CanStep(s, 1);
                    if (GUILayout.Button("+", GUILayout.Width(28))) Later(() => Config.Step(s, 1));
                    GUI.enabled = was;
                }
                GUILayout.EndHorizontal();
                GUILayout.Label(s.FullHelp, SmallStyle);
                if (Config.NoteKey == s.Key) { GUI.color = new Color(1f, 0.9f, 0.45f); GUILayout.Label(Config.Note, SmallStyle); GUI.color = old; }
            }
            if (GUILayout.Button("Use the standard settings")) Later(Config.Standard);
            if (Config.SaveError != null) { GUI.color = new Color(1f, 0.55f, 0.5f); GUILayout.Label("Could not save coop.cfg, so this only lasts until you close the game: " + Config.SaveError, SmallStyle); GUI.color = old; }
        }

        void Commit()
        {
            Settings.PlayerName = (_nameText ?? "").Trim();
            Settings.Password = (_pwText ?? "").Trim();   // as coop.cfg reads it back
            Settings.Port = TypedPort();
            string h, bad; int hp;
            if (AddressParser.TryParse(_ipText, Settings.Port, out h, out hp, out bad)) Settings.HostIp = hp == Settings.Port ? h : ConnectHelp.Join(h, hp);   // only a real address is kept, without what was pasted around it
            string err = Settings.Save();
            _saveNote = err == null ? "" : "could not save coop.cfg: " + err;
        }

        /// <summary>Joins the host in the address box (as text: typed, pasted, or put there by a Join button of a list).</summary>
        void JoinAddress()
        {
            Commit();
            string e;
            if (!Settings.Ctl.TryJoin(LinkKind.Tcp, _ipText, Settings.Port, out e)) Toast(e, ToastKind.Error);
        }

        void PasteAddress()
        {
            GUIUtility.keyboardControl = 0;   // a text box that has the keyboard keeps its own copy of the text
            string text = (GUIUtility.systemCopyBuffer ?? "").Trim(), h, e; int p;
            if (text.Length == 0) { Toast("There is nothing to paste. Copy the host's address first.", ToastKind.Warn); return; }
            if (AddressParser.TryParse(text, TypedPort(), out h, out p, out e)) _ipText = p == TypedPort() ? h : ConnectHelp.Join(h, p);
            else Toast(e, ToastKind.Error);
        }

        static GUIStyle Plain() { return _plainStyle ?? (_plainStyle = new GUIStyle(GUI.skin.label) { richText = false, wordWrap = true }); }

        /// <summary>Games on this network (they answer by themselves) and hosts joined before, each with a Join button.</summary>
        void DrawJoinLists()
        {
            if (LanLink.Enabled)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Games on your network" + (_searching ? " (looking...)" : ""));
                if (GUILayout.Button("Refresh", GUILayout.Width(70))) Later(() => LanLink.Search(TypedPort()));
                GUILayout.EndHorizontal();
                if (_games.Count == 0) GUILayout.Label("None found. The host must have a hospital open and be hosting. You can always join by address.");
                bool scroll = _games.Count > 4;
                if (scroll) _gamesScroll = GUILayout.BeginScrollView(_gamesScroll, GUILayout.Height(170));
                foreach (var g in _games)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(g.Line(Main.ModVersion), Plain());
                    var oe = GUI.enabled; GUI.enabled = oe && !g.Full && g.SameVersion(Main.ModVersion);
                    if (GUILayout.Button("Join", GUILayout.Width(70)))
                    {
                        var game = g;
                        Later(() =>
                        {
                            _ipText = game.Target;
                            if (game.Password && string.IsNullOrEmpty(_pwText)) Toast("That game has a password. Type it in the Password box, then press Join.", ToastKind.Warn);
                            else JoinAddress();
                        });
                    }
                    GUI.enabled = oe;
                    GUILayout.EndHorizontal();
                }
                if (scroll) GUILayout.EndScrollView();
            }
            if (_recent.Count > 0) GUILayout.Label("Joined before");
            foreach (string item in _recent)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(item, Plain());
                if (GUILayout.Button("Join", GUILayout.Width(70))) { string target = item; Later(() => { _ipText = target; JoinAddress(); }); }
                GUILayout.EndHorizontal();
            }
        }

        static readonly string[] LinkNames = { "LAN / VPN (TCP)", "Steam (experimental)" };

        void DrawSetup()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Your name", GUILayout.Width(90));
            GUI.SetNextControlName("coop.name"); _nameText = GUILayout.TextField(_nameText ?? "", 24);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Password", "Host: players must type it to join (empty = none). Joining: the host's password."), GUILayout.Width(90));
            GUI.SetNextControlName("coop.pw"); _pwText = GUILayout.PasswordField(_pwText ?? "", '*', 64);
            GUILayout.EndHorizontal();
            int sel = GUILayout.Toolbar(_linkSel, LinkNames);
            if (sel != _linkSel) Later(() => _linkSel = sel);
            var link = _linkSel == 1 ? LinkKind.Steam : LinkKind.Tcp;
            var bridge = GameBridge.Instance;
            bool inLevel = bridge != null && bridge.InLevel;
            GUILayout.Space(4);
            if (link == LinkKind.Tcp)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Port", GUILayout.Width(90));
                GUI.SetNextControlName("coop.port"); _portText = GUILayout.TextField(_portText ?? "", 5, GUILayout.Width(70));
                if (GUILayout.Button(inLevel ? "Host this game" : "Host (after loading a save)"))
                    Later(() =>
                    {
                        Commit();
                        int p; int.TryParse(_portText, out p);
                        string e; if (!Settings.Ctl.TryHost(LinkKind.Tcp, p, out e)) Toast(e, ToastKind.Error);
                    });
                GUILayout.EndHorizontal();
                GUILayout.Space(6);
                GUILayout.BeginHorizontal();
                GUILayout.Label("Host address", GUILayout.Width(90));
                GUI.SetNextControlName("coop.ip"); _ipText = GUILayout.TextField(_ipText ?? "", AddressParser.MaxText);
                if (GUILayout.Button("Paste", GUILayout.Width(52))) Later(PasteAddress);
                if (GUILayout.Button("Join", GUILayout.Width(70))) Later(JoinAddress);
                GUILayout.EndHorizontal();
                GUILayout.Label("Join works from the main menu: the host's hospital is loaded for you. Use the host's LAN, VPN (Tailscale / ZeroTier) or forwarded address; add :port if it is not " + Settings.Port + ".");
                DrawJoinLists();   // after every text box: rows that come and go must not move the box somebody is typing in
            }
            else
            {
                if (!SteamLink.Ready) { GUILayout.Label("Steam: " + SteamLink.Why); return; }
                if (GUILayout.Button(inLevel ? "Host via Steam" : "Host via Steam (after loading a save)"))
                    Later(() => { Commit(); string e; if (!Settings.Ctl.TryHost(LinkKind.Steam, Settings.Port, out e)) Toast(e, ToastKind.Error); });
                GUILayout.BeginHorizontal();
                GUILayout.Label("Lobby code", GUILayout.Width(90));
                GUI.SetNextControlName("coop.code"); _codeText = GUILayout.TextField(_codeText ?? "", 24);
                if (GUILayout.Button("Join", GUILayout.Width(70)))
                    Later(() => { Commit(); string e; if (!Settings.Ctl.TryJoin(LinkKind.Steam, _codeText, Settings.Port, out e)) Toast(e, ToastKind.Error); });
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label("Steam friends online");
                if (GUILayout.Button("Refresh", GUILayout.Width(70))) Later(() => _friends = SteamLink.Friends() ?? new List<KeyValuePair<ulong, string>>());
                GUILayout.EndHorizontal();
                _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(Mathf.Min(150f, 28f * Mathf.Max(1, _friends.Count))));
                foreach (var f in _friends)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(f.Value);
                    if (GUILayout.Button("Join", GUILayout.Width(70)))
                    {
                        var friend = f;
                        Later(() =>
                        {
                            Commit();
                            ulong lobby = SteamLink.FriendLobby(friend.Key);
                            string e;
                            if (lobby == 0) Toast(friend.Value + " is not hosting a co-op game right now", ToastKind.Warn);
                            else if (!Settings.Ctl.TryJoin(LinkKind.Steam, P2PTransport.LobbyCode(lobby), Settings.Port, out e)) Toast(e, ToastKind.Error);
                        });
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
            foreach (var sh in _shares)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(sh.Key + ": " + sh.Value, Plain());
                if (GUILayout.Button("Copy", GUILayout.Width(60))) { GUIUtility.systemCopyBuffer = sh.Value; Toast("Address copied. Send it to your friends.", ToastKind.Info); }
                GUILayout.EndHorizontal();
            }
            var bar = Receiving();
            if (bar != null) Bar(GUILayoutUtility.GetRect(100f, 24f, GUILayout.ExpandWidth(true)), bar);
            var bridge = GameBridge.Instance;
            if (ctl.Mode == CoopMode.Host && (bridge == null || !bridge.InLevel))
                GUILayout.Label("Load a save (or start a new hospital): joining opens once a level is running.");
            DrawResyncButton(CoopRunner.Session);
            DrawReportButton(CoopRunner.Session);
            if (GUILayout.Button(ctl.Mode == CoopMode.Host ? "Stop hosting" : "Leave")) Later(() => Settings.Ctl.Leave());
        }

        /// <summary>"Resync" (client: fresh copy of the host's hospital for this player; host: every client). Greyed during the cooldown and while loading.</summary>
        void DrawResyncButton(CoopSession ses)
        {
            if (ses == null) return;
            bool host = ses.Role == TwoPointCoop.Core.Coop.Role.Host;
            double wait = ses.ManualResyncWait;
            bool can = ses.CanManualResync;
            string label = (host ? "Resync all players" : "Resync with the host") + (wait > 0 ? " (" + (int)Math.Ceiling(wait) + " s)" : "");
            var old = GUI.enabled; GUI.enabled = old && can;
            if (GUILayout.Button(label))
                Later(() =>
                {
                    if (host) { if (ses.ResyncAll() == 0) Toast("Nobody to resync right now", ToastKind.Warn); }
                    else if (!ses.RequestManualResync()) Toast("Resync is not possible right now", ToastKind.Warn);
                });
            GUI.enabled = old;
            GUILayout.Label(host ? "Use it when somebody's game looks different from yours (missing rooms, wrong money). They reload your hospital." : "Use it when your game looks different from the host's. It reloads the host's hospital for you.");
        }

        /// <summary>"Report a desync": every player's copy writes a bundle (log tail, digest, summary) under CoopReports/ in the game folder.</summary>
        void DrawReportButton(CoopSession ses)
        {
            if (ses == null) return;
            if (GUILayout.Button("Report a desync"))
                Later(() => RequestReport(ses));
            GUILayout.Label("Saves this game's logs and state in the CoopReports folder on every player's PC. Zip those folders and send them.");
        }

        /// <summary>The report button's action (also used by the bot's report-desync step): asks every copy to write a bundle under one new id. Returns that id, or null when not connected.</summary>
        public static string RequestReport(CoopSession ses)
        {
            string id = DesyncReport.NewId(DateTime.Now);
            if (ses.SendReport(id)) return id;
            Toast("Not connected: nothing to report", ToastKind.Warn);
            return null;
        }

        /// <summary>Folder of the last bundle this copy wrote (for the bot's expect-report).</summary>
        public static string LastReportDir;

        /// <summary>A report was requested (by anybody): write this copy's bundle and show where it is. Main thread.</summary>
        public static void WriteReport(CoopSession ses, string id, string from)
        {
            try
            {
                string game = Testing.SecondInstance.GameFolder();
                string name = ses.NameOfPlayer(ses.LocalIndex);
                var f = new DesyncReport.Facts
                {
                    ReportId = id, Name = name, Role = ses.Role.ToString(), ModVersion = Main.ModVersion, GameVersion = Game.VersionString, AskedBy = from, Date = DateTime.Now,
                    Players = ses.Players.Select(p => p.Name).ToList(), ResyncReasons = ses.RecentResyncReasons, MismatchKeys = ses.LastMismatchKeys,
                };
                string dir = game == null ? null : DesyncReport.Write(System.IO.Path.Combine(game, "CoopReports"), f, Log.FilePath, ses.CurrentDigest(), null);
                if (dir == null) { Toast("Could not write the desync report", ToastKind.Error); return; }
                LastReportDir = dir;
                Log.Write("[coop] desync report " + id + " written to " + dir);
                Toast("Desync report saved: " + System.IO.Path.GetFileName(dir.TrimEnd('\\', '/')), ToastKind.Good);
            }
            catch (Exception ex) { Log.Write("desync report failed: " + ex.Message); Toast("Could not write the desync report", ToastKind.Error); }
        }

        void DrawPlayers()
        {
            var s = CoopRunner.Session;
            if (s == null) return;
            IList<TwoPointCoop.Core.Coop.PlayerInfo> list;
            try { list = PlayersOf(s); } catch (Exception) { return; }
            if (list.Count == 0) return;
            GUILayout.Space(4);
            GUILayout.Label("Players");
            var old = GUI.color;
            bool hosting = s.Role == TwoPointCoop.Core.Coop.Role.Host;
            double now = Time.realtimeSinceStartup;
            foreach (var p in list)
            {
                string perms = Permissions.Denied(p.Perms);
                GUILayout.BeginHorizontal();
                GUI.color = PlayerCol(p.Index);
                GUILayout.Label(CoopText.Row(p, s.LocalIndex) + (perms.Length > 0 ? "   [" + perms + "]" : ""), NameStyle);
                GUI.color = old;
                if (p.Index != s.LocalIndex)
                {
                    var was = GUI.enabled; GUI.enabled = was && s.State == ClientState.Active && PresenceText.HasSpot(p);
                    if (GUILayout.Button("Go to", GUILayout.Width(50))) { float gx = p.CursorX, gy = p.CursorY, gz = p.CursorZ; Later(() => GoTo(gx, gy, gz)); }
                    GUI.enabled = was;
                    if (hosting)
                    {
                        // name and index: the slot may belong to someone else by the second click
                        string who = p.Index + "|" + p.Name;
                        if (GUILayout.Button(_removeClick.Armed(who, now) ? "Sure?" : "Remove", GUILayout.Width(64)))
                        { int idx = p.Index; string nm = p.Name; Later(() => { if (_removeClick.Click(who, Time.realtimeSinceStartup) && !s.RemovePlayer(idx)) Toast(nm + " has already left", ToastKind.Info); }); }
                    }
                }
                GUILayout.EndHorizontal();
                if (s.Role == TwoPointCoop.Core.Coop.Role.Host && p.Index != 0)
                {
                    GUI.color = old;
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("  may:", GUILayout.Width(44));
                    foreach (var cat in Permissions.Each)
                    {
                        bool has = Permissions.Has(p.Perms, cat);
                        if (GUILayout.Toggle(has, Permissions.Label(cat), "Button") != has) { int who = p.Index; var c = cat; Later(() => s.TogglePermission(who, c)); }
                    }
                    var oe = GUI.enabled; GUI.enabled = oe && !p.Loading && s.ResyncWaitOf(p.Index) <= 0;
                    if (GUILayout.Button("Resync", GUILayout.Width(60))) { int who = p.Index; Later(() => { if (!s.ResyncPlayer(who)) Toast("Resync is not possible right now", ToastKind.Warn); }); }
                    GUI.enabled = oe;
                    GUILayout.EndHorizontal();
                }
            }
            GUI.color = old;
            if (hosting && s.Removed.Count > 0)
            {
                GUILayout.Label("Removed (cannot join while you host)");
                foreach (var gone in s.Removed)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("  " + gone.Name, NameStyle);
                    if (GUILayout.Button("Allow back", GUILayout.Width(90))) { int id = gone.Id; string nm = gone.Name; Later(() => { if (s.AllowBack(id)) Toast(nm + " can join again", ToastKind.Good); }); }
                    GUILayout.EndHorizontal();
                }
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Toggle(Settings.ShowFeed, "Show who did what") != Settings.ShowFeed) Later(() => { Settings.ShowFeed = !Settings.ShowFeed; Settings.Save(); });
            if (GUILayout.Toggle(Settings.ShowChat, "Show chat") != Settings.ShowChat) Later(() => { Settings.ShowChat = !Settings.ShowChat; Settings.Save(); });
            GUILayout.EndHorizontal();
            if (GUILayout.Toggle(Settings.ShowCursors, "Show other players' cursors and names") != Settings.ShowCursors) Later(() => { Settings.ShowCursors = !Settings.ShowCursors; Settings.Save(); });
            if (s.State == ClientState.Active && GUILayout.Button("Ping the last spot you pointed at" + (_pingKey == KeyCode.None ? "" : "  (" + KeyText(_pingKey) + ")")))
            {
                if (_haveWorld) { var wp = _lastWorld; Later(() => DoPing(s, wp)); } else Toast("Point at the hospital first", ToastKind.Info);
            }
            GUILayout.Label("Enter or T: chat.  Hold Tab: players and ping." + (_pingKey == KeyCode.None ? "" : "  " + KeyText(_pingKey) + ": ping marker.") + (_jumpKey == KeyCode.None ? "" : "  " + KeyText(_jumpKey) + ": look at the latest ping."));
            if (s.State == ClientState.Active && Settings.ShowChat)
            {
                for (int i = 0; i < QuickChat.Messages.Length; i++)
                {
                    if (i % 3 == 0) GUILayout.BeginHorizontal();
                    int n = i;
                    if (GUILayout.Button(QuickChat.Messages[i])) Later(() => SendQuick(s, n));
                    if (i % 3 == 2) GUILayout.EndHorizontal();
                }
            }
            GUI.color = old;
        }
    }
}
