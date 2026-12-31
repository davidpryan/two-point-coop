extern alias unitycore;
using System;
using System.Collections.Generic;
using System.IO;
using TPS.Game;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using UnityEngine;
using Color = unitycore::UnityEngine.Color;
using Matrix4x4 = unitycore::UnityEngine.Matrix4x4;
using Rect = unitycore::UnityEngine.Rect;
using Screen = unitycore::UnityEngine.Screen;
using Vector3 = unitycore::UnityEngine.Vector3;
using CoopPlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TpmCoop.Ui
{
    /// <summary>
    /// What players see of co-op, the same as Hospital's CoopUi: a window (F8, plus a button at the main menu) to host, join and leave, with
    /// the players, their permissions, resync and reports; and on the museum itself notices, chat, the "who did what" list, the sync
    /// badge, the download bar and the Tab list.
    ///
    /// IL2CPP specifics: drawn from UiHost's borrowed OnGUI, laid out by hand (GUI.Window takes a delegate, which needs ClassInjector).
    /// Skin draws with the IMGUI calls this build kept, UiInput finds out about clicks and typing, LocalView talks to the game. A click
    /// that changes what is drawn goes through Later(), which runs in Tick, before the next frame draws. All decisions live in Core
    /// (tested); this class only draws and forwards clicks. Never throws into the game.
    /// </summary>
    public static class CoopUi
    {
        const float W = 500, Row = 26, Pad = 12, X0 = 40, Y0 = 60;
        static readonly ToastQueue Toasts = new ToastQueue();
        static readonly ActivityFeed Feed = new ActivityFeed();
        static readonly ChatLog Chat = new ChatLog();
        static readonly PingBoard Pings = new PingBoard();
        static readonly PingNotes PingWords = new PingNotes();
        static readonly ConfirmClick RemoveClick = new ConfirmClick();
        static readonly TextEntry _name = new TextEntry(24), _pw = new TextEntry(64), _port = new TextEntry(5), _ip = new TextEntry(AddressParser.MaxText),
            _code = new TextEntry(24), _chat = new TextEntry(ChatText.MaxLength);
        static readonly List<Action> _later = new List<Action>();
        static bool _open, _inited, _chatOpen, _steamPart;
        static int _errors, _lastPerms = (int)PermCategory.All;
        static float _h = 300;
        static string _saveNote = "";
        // what the join and host parts list; replaced only in Tick
        static List<LanGame> _games = new List<LanGame>();
        static List<string> _recent = new List<string>();
        static List<KeyValuePair<string, string>> _shares = new List<KeyValuePair<string, string>>();
        static List<KeyValuePair<ulong, string>> _online = new List<KeyValuePair<ulong, string>>();
        static double _onlineAt = -1;
        static float _px, _py, _pz; static bool _haveSpot;   // the last spot pointed at while the pointer was not over the window

        // the Settings part and the first-time help (Core PlayerSettings, HelpText)
        static readonly SettingsPanel Config = new SettingsPanel(new List<string>(Array.ConvertAll(PlayerSettings.All, s => s.Key)), Hotkeys.Shown, ApplySetting,
            () => CoopCfg.Current.Save(), () => new KeysInUse { Chat = Hotkeys.ChatName, Game = LocalView.UsedKeys() });
        static bool _help, _keyAsked;
        static CoopSession _sessionSeen;

        static bool TestRun { get { var c = CoopCfg.Current; return c == null || !string.IsNullOrEmpty(c.Autotest); } }

        static void ApplySetting(string key, string value)
        {
            CoopCfg.Current.Set(key, value);
            if (PlayerSettings.Find(key).Type == SettingType.Key) Hotkeys.Changed();
        }

        /// <summary>Opened or closed: the Settings start closed (that also ends waiting for a key), and a new player sees how co-op works.</summary>
        static void OpenChanged()
        {
            Config.SetOpen(false); UiInput.EndChoosing();
            var c = CoopCfg.Current;
            if (!_open && _inited && c != null && (_name.Text.Trim() != c.Name || _pw.Text.Trim() != c.Password || TypedPort() != c.Port || _ip.Text != _ipWas)) Commit();   // typed, and closed without Host or Join
            if (_open && c != null) _help = HelpText.ShowByItself(c.HelpSeen, c.Recent.Items.Count, CoopCfg.Ctl.Active, TestRun);
        }

        public static void ToggleWindow() { WindowOpen = !_open; }

        // for the autotest bot (Testing/Steps.cs): window state, draw errors and every notice shown, in order
        public static bool WindowOpen { get { return _open; } set { if (_open != value) { _open = value; OpenChanged(); } if (!value && UiInput.Focus != _chat) UiInput.Focus = null; } }
        internal static UiCheckHost TestHost()
        {
            return new UiCheckHost
            {
                Show = p => Later(() => ShowPart(p)), WindowOpen = () => _open, ChatOpen = () => _chatOpen, Errors = () => _errors + Overlay.Errors, Drawing = () => UiHost.Drawing && !UiHost.Dead && UiInput.Drew, KeysHeld = () => LocalView.HoldingKeys,
                Live = () => Live && CoopCfg.Current.ShowChat, Fit = Fit,
            };
        }

        static string Fit()
        {
            float h = Screen.height / ScaleFor(true);
            if (Screen.height < 700) return null;   // smaller than any screen the game supports: the smallest text size is used
            return _h > 50f && Y0 + _h <= h + 1f ? null : "the window does not fit: " + _h + " high from " + Y0 + " on a screen " + h + " high (" + Screen.width + "x" + Screen.height + ")";
        }

        static void ShowPart(string p)
        {
            switch (p)
            {
                case "window": WindowOpen = true; _help = false; break;
                case "help": _help = true; break;
                case "settings": _help = false; Config.SetOpen(true); break;
                case "key": Config.Choose(PlayerSettings.Find(PlayerSettings.PingKey), Runner.Now); break;
                case "nokey": Config.Cancel(); break;
                case "closed": WindowOpen = false; break;
                case "chat": OpenChat(); break;
                case "nochat": CloseChat(); break;
            }
        }

        /// <summary>The bot's look key. Null = no ping of another player yet.</summary>
        internal static Vector3? TestLook()
        {
            var m = PingWords.Latest(Runner.Now);
            if (m == null) return null;
            GoTo(m.X, m.Y, m.Z);
            return new Vector3(m.X, m.Y, m.Z);
        }

        public static int DrawErrors { get { return _errors; } }
        public static readonly List<string> ToastLog = new List<string>();
        public static bool ChatOpen { get { return _chatOpen; } }
        /// <summary>Folder of the last desync report this copy wrote.</summary>
        public static string LastReportDir;

        static void Later(Action a) { _later.Add(a); }

        /// <summary>Shows a notice for a few seconds (and, when the window cannot draw, as a game in-world message).</summary>
        public static void Toast(string text, ToastKind kind)
        {
            try
            {
                if (!Toasts.Add(text, kind, Runner.Now)) return;
                if (ToastLog.Count < 500) ToastLog.Add(kind + ": " + text);
                TpmCoop.Testing.Bot.Trace("TOAST " + kind + ": " + text);
                if (UiHost.Dead) GameToast.Show(text);
            }
            catch (Exception) { }
        }

        // ---- from the session (Runner.Listen)

        /// <summary>A new session starts: forget the old lists.</summary>
        public static void ResetSession()
        {
            Config.Cancel(); Pings.Clear(); PingWords.Clear(); Feed.Clear(); Chat.Clear(); CloseChat(); _lastPerms = (int)PermCategory.All; _haveSpot = false;
            Overlay.ResetSession(); LocalView.Reset(); Hotkeys.PickKeys();
        }

        /// <summary>An action of any player was applied: one line in the "who did what" list.</summary>
        public static void Activity(int player, string name, string text)
        {
            try { Feed.Add(player, name, text, Runner.Now); TpmCoop.Testing.Bot.Trace("FEED " + name + " " + text); } catch (Exception) { }
        }

        public static void ChatIn(int from, string name, string text)
        {
            try { Chat.Add(from, name, text, Runner.Now); TpmCoop.Testing.Bot.Trace("CHAT " + name + ": " + text); } catch (Exception) { }
        }

        public static void PingIn(int from, string name, float x, float y, float z)
        {
            try
            {
                if (string.IsNullOrEmpty(name)) name = "Player " + (from + 1);
                Pings.Add(from, name, x, y, z, Runner.Now);
                var s = Runner.Session; var c = CoopCfg.Current;
                string line = PingWords.Add(from, s == null ? -1 : s.LocalIndex, name, x, y, z, Runner.Now, Hotkeys.JumpName);
                if (line == null) return;
                if (c != null && !c.ShowFeed && c.ShowChat) ChatIn(-1, "", name + " " + line); else Activity(from, name, line);   // where the player looks
            }
            catch (Exception) { }
        }

        /// <summary>Somebody pressed "Report a desync": this copy writes its own bundle.</summary>
        public static void WriteReport(CoopSession s, string id, string from)
        {
            try
            {
                var names = new List<string>();
                foreach (var p in s.Players) names.Add(p.Name);
                var b = MuseumBridge.Instance;
                var f = new DesyncReport.Facts
                {
                    Game = "Two Point Museum", ReportId = id, Name = s.NameOfPlayer(s.LocalIndex), Role = s.Role.ToString(), ModVersion = CoopPlugin.Version, GameVersion = b == null ? "" : b.GameVersion,
                    AskedBy = from, Date = DateTime.Now, Players = names, ResyncReasons = s.RecentResyncReasons, MismatchKeys = s.LastMismatchKeys,
                };
                string dir = DesyncReport.Write(Path.Combine(BepInEx.Paths.GameRootPath, "CoopReports"), f, Path.Combine(BepInEx.Paths.BepInExRootPath, "LogOutput.log"), s.CurrentDigest(), null);
                if (dir == null) { Toast("Could not write the desync report", ToastKind.Error); return; }
                LastReportDir = dir;
                CoopPlugin.Say("[coop] desync report " + id + " written to " + dir);
                Toast("Desync report saved: " + Path.GetFileName(dir.TrimEnd('\\', '/')), ToastKind.Good);
            }
            catch (Exception ex) { CoopPlugin.Error("desync report", ex); Toast("Could not write the desync report", ToastKind.Error); }
        }

        // ---- once per frame

        static bool InLevel { get { return _inLevel; } }
        static bool _inLevel;   // asked once per frame, in Tick: the window reads it many times
        /// <summary>In the running game together: chat, pings and the lists are on.</summary>
        static bool Live { get { var s = Runner.Session; return s != null && s.State == ClientState.Active && InLevel; } }

        static void Guard(string what, Action a) { try { a(); } catch (Exception ex) { if (_errors++ < 5) CoopPlugin.Error("coop ui: " + what, ex); } }

        /// <summary>Per frame from Runner.Tick, before anything is drawn: clicks of the last frame, keys, lists, and the window host.</summary>
        public static void Tick()
        {
            if (!_inited) Guard("start", Init);
            var bridge = MuseumBridge.Instance; _inLevel = bridge != null && bridge.InLevel; _players = null;
            Guard("input", UiInput.Tick);
            Guard("click shield", UiInput.Shield);
            if (_later.Count > 0)
            {
                var list = _later.ToArray(); _later.Clear();
                foreach (var a in list) Guard("click", a);
            }
            Guard("settings", WatchSettings);
            Guard("hotkeys", Hotkeys.Tick);
            Guard("lists", WatchLinks);
            Guard("session", WatchSession);
            var cfg = CoopCfg.Current;
            if (cfg != null && cfg.Ui && GameApp.Instance != null) UiHost.Ensure();
        }

        static void Init()
        {
            _inited = true;
            UiInput.OnEnterOrEsc = EnterOrEsc;
            var c = CoopCfg.Current;
            if (c == null) return;
            _name.Text = c.Name; _pw.Text = c.Password; _port.Text = c.Port.ToString();
            _ip.Text = c.HostIp == "127.0.0.1" ? "" : c.HostIp;   // the setting's default is this computer: nobody to join there
            _ipWas = _ip.Text;
        }

        /// <summary>The keyboard is the Settings' exactly while they wait for a key.</summary>
        static void WatchSettings()
        {
            Config.Tick(Runner.Now);
            if (!ReferenceEquals(Runner.Session, _sessionSeen)) { _sessionSeen = Runner.Session; Config.Cancel(); }
            if (Config.Capturing != null && !_keyAsked) { _keyAsked = true; UiInput.ChooseKey(k => { if (k == "Esc") Config.Cancel(); else Config.Press(k, Runner.Now); }); }
            else if (Config.Capturing != null && !UiInput.ChoosingKey) Config.Cancel();   // a click elsewhere, or the window is not drawn
            if (Config.Capturing == null) { _keyAsked = false; UiInput.EndChoosing(); }
            var c = CoopCfg.Current;
            if (CoopCfg.Ctl.Active && !TestRun && !c.HelpSeen) { c.HelpSeen = true; _help = false; Save(); }   // hosting or joining: not new any more
        }

        static void WatchSession()
        {
            var s = Runner.Session;
            if (_chatOpen && !(Live && CoopCfg.Current.ShowChat && UiInput.Focus == _chat)) CloseChat();
            if (s == null) { _lastPerms = (int)PermCategory.All; return; }
            LocalView.Tick(UiInput.Active);
            float x, y, z;
            if (Live && !UiInput.OverWindow && LocalView.Pointer(out x, out y, out z)) { _px = x; _py = y; _pz = z; _haveSpot = true; }
            WatchPermissions(s);
        }

        /// <summary>A client is told when the host changes what it may do.</summary>
        static void WatchPermissions(CoopSession s)
        {
            if (s.Role != CoopRole.Client || s.State != ClientState.Active || s.LocalIndex < 0) return;
            int now = s.PermissionsOf(s.LocalIndex);
            if (now == _lastPerms) return;
            _lastPerms = now;
            if (now == (int)PermCategory.All) Toast("The host lets you do everything", ToastKind.Good);
            else Toast("The host changed your permissions: " + Permissions.Denied(now), ToastKind.Warn);
        }

        static int _linkPart; static double _linksAt; static bool _wasSearching;

        /// <summary>The lists of the join and host parts. The search for games on the network runs only while the join part is on screen.</summary>
        static void WatchLinks()
        {
            var ctl = CoopCfg.Ctl; var c = CoopCfg.Current;
            if (c == null) return;
            bool join = _open && !Config.Open && !ctl.Active && !_steamPart, host = _open && ctl.Mode == CoopMode.Host && ctl.Link == LinkKind.Tcp;
            int part = join ? 1 : host ? 2 : 0;
            if (join) Runner.Lan.PollSearch(TypedPort());
            if (part == _linkPart && part != 0 && Runner.Now < _linksAt && Runner.Lan.Searching == _wasSearching) return;   // the lists are made anew twice a second
            _linkPart = part; _linksAt = Runner.Now + 0.5; _wasSearching = Runner.Lan.Searching;
            if (join)
            {
                _games = Runner.Lan.Games(); _recent = new List<string>(c.Recent.Items);
            }
            else if (_games.Count > 0 || _recent.Count > 0 || Runner.Lan.Searching) { Runner.Lan.StopSearch(); _games = new List<LanGame>(); _recent = new List<string>(); }
            if (host)
            {
                _shares = Runner.Lan.Shares(ctl.Port);
                string pub = Runner.PublicAddress;
                if (pub.Length > 0) _shares.Add(new KeyValuePair<string, string>("Internet", pub));
            }
            else if (_shares.Count > 0) _shares = new List<KeyValuePair<string, string>>();
            if (_open && ctl.Mode == CoopMode.Host && ctl.Link == LinkKind.Steam && (_onlineAt < 0 || Runner.Now - _onlineAt > 5))
            {
                _onlineAt = Runner.Now;
                var t = Runner.SteamTransport;
                try { _online = t == null ? new List<KeyValuePair<ulong, string>>() : t.OnlineFriends(); } catch (Exception) { _online = new List<KeyValuePair<ulong, string>>(); }
            }
        }

        // ---- keys (Hotkeys.cs)

        public static bool CanOpenChat { get { var c = CoopCfg.Current; return c != null && c.ShowChat && Live && !_chatOpen && UiHost.Drawing; } }

        public static void OpenChat() { _chatOpen = true; _chat.Clear(); UiInput.Focus = _chat; UiInput.MuteTyping(); }

        static void CloseChat() { _chatOpen = false; _chat.Clear(); if (UiInput.Focus == _chat) UiInput.Focus = null; }

        static void EnterOrEsc(string key)
        {
            var f = UiInput.Focus;
            if (f != _chat) { UiInput.Focus = null; return; }
            var s = Runner.Session;
            if (key == "Enter" && _chat.Text.Trim().Length > 0 && (s == null || !s.SendChat(_chat.Text))) Toast("Chat is not connected", ToastKind.Warn);
            CloseChat();
        }

        /// <summary>The ping key: the spot under the pointer.</summary>
        public static void PingHere() { if (Live && !_open && !UiInput.OverWindow) DoPing(); }

        static void DoPing()
        {
            var s = Runner.Session;
            if (!_haveSpot) Toast("Point at the museum first", ToastKind.Info);
            else if (s == null || !s.SendPing(_px, _py, _pz)) Toast("Ping is not connected", ToastKind.Warn);
        }

        /// <summary>The look key: this player's camera goes to the newest ping of another player.</summary>
        public static void LookAtPing()
        {
            if (!Live || _open) return;
            var m = PingWords.Latest(Runner.Now);
            if (m == null) Toast("No recent ping from another player", ToastKind.Info); else GoTo(m.X, m.Y, m.Z);
        }

        static void GoTo(float x, float y, float z) { if (!LocalView.LookAt(x, y, z)) Toast("The camera cannot move there right now", ToastKind.Warn); }

        // ---- drawing

        /// <summary>From UiHost's OnGUI prefix.</summary>
        public static void Draw() { Runner.UiCost.Begin(Runner.Frame); try { DrawGuarded(); } finally { Runner.UiCost.End(); } }

        static void DrawGuarded()
        {
            try
            {
                if (!_inited || UiInput.LayingOut) return;
                float scale = ScaleFor(_open);
                Matrix4x4 old = GUI.matrix;
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
                try { UiInput.BeginDraw(scale); DrawAll(scale); }
                finally { UiInput.EndDraw(); GUI.matrix = old; }
            }
            catch (Exception ex)
            {
                UiInput.Focus = null; _chatOpen = false; Config.Cancel(); UiInput.EndChoosing();   // a throw must not leave the game's keyboard blocked
                if (_errors++ < 5) CoopPlugin.Error("coop ui", ex);
            }
        }

        /// <summary>The window has no scroll bar: it shrinks to fit a small screen.</summary>
        static float ScaleFor(bool window)
        {
            float scale = Math.Max(1f, Math.Min(2.5f, Screen.height / 1080f));
            return window ? Math.Max(0.6f, Math.Min(scale, Screen.height / (_h + (_chatOpen ? Y0 + 96f : 70f)))) : scale;   // the chat box and its buttons below it
        }

        static void DrawAll(float scale)
        {
            float sw = Screen.width / scale, sh = Screen.height / scale;
            var s = Runner.Session; var c = CoopCfg.Current;
            bool live = Live && c != null;
            bool paint = UiInput.Painting;   // what only shows something is drawn once a frame
            if (live && paint) Overlay.Draw(scale, s, Pings, c.ShowCursors);
            if (live && paint && c.ShowFeed) DrawFeed(sw);
            if (live && c.ShowChat) DrawChat(sh, paint);
            if (s != null && paint) DrawBadge(s, sw, sh, live ? s.LoadingWait : null);
            if (_open) DrawWindow();
            else
            {
                var r = new Rect(sw - 160, 10, 150, 30);
                if (!InLevel) { UiInput.Cover(r); if (Skin.Button(r, "Co-op (" + Hotkeys.KeyName + ")")) Later(() => WindowOpen = true); }
                else if (CoopCfg.Ctl.Active) Skin.Shadow(new Rect(10, sh - 26, 900, 20), "Co-op: " + CoopText.NoMarkup(Runner.Phase) + "   (" + Hotkeys.KeyName + ")", Skin.White);
                var p = Receiving();
                if (p != null) { float bw = Math.Min(480f, sw - 20f); Bar(new Rect((sw - bw) / 2f, sh - 106f, bw, 24f), p); }
            }
            if (paint) DrawToasts(sw);
            if (live && paint && !_chatOpen && !UiInput.JustTyped && UiInput.Held(UnityEngine.InputSystem.Key.Tab) && !LocalView.GameEditingText()) DrawPlayerList(s, sw, sh);
        }

        static void DrawToasts(float sw)
        {
            float y = 14, max = Math.Min(620f, sw - 20f);
            foreach (var t in Toasts.Visible(Runner.Now))
            {
                Color c = t.Kind == ToastKind.Good ? Skin.Good : t.Kind == ToastKind.Warn ? Skin.Warn : t.Kind == ToastKind.Error ? Skin.Bad : Skin.White;
                int lines;
                string text = TextWrap.Break(CoopText.NoMarkup(t.Text), (int)((max - 28f) / Skin.CharWidth), out lines);
                float bw = lines > 1 ? max : Math.Min(max, text.Length * Skin.CharWidth + 40f), bh = lines * Skin.LineHeight + 12f;
                var r = new Rect((sw - bw) / 2f, y, bw, bh);
                Skin.Fill(r, new Color(0f, 0f, 0f, 0.78f * t.Alpha));
                Skin.Lines(r, text, new Color(c.r, c.g, c.b, t.Alpha));
                y += bh + 4f;
            }
        }

        static float Fade(double born, double life) { return (float)Math.Max(0, Math.Min(1, (life - (Runner.Now - born)) / 3)); }

        /// <summary>The last few actions at the top right: "Bob moved the Cafe", in the player's colour, fading out.</summary>
        static void DrawFeed(float sw)
        {
            float y = 50;
            foreach (var en in Feed.Recent(Runner.Now, 6, 14))
            {
                Skin.Backed(new Rect(sw - 610, y, 600, 20), CoopText.NoMarkup(ActivityFeed.Line(en)), Skin.Player(en.Player, Fade(en.Born, 14)), true);
                y += 20;
            }
        }

        /// <summary>Chat lines at the bottom left, and the box to type in while it is open.</summary>
        static void DrawChat(float sh, bool paint)
        {
            if (paint) DrawChatLines(sh);
            if (_chatOpen) DrawChatBox(sh);
        }

        static void DrawChatLines(float sh)
        {
            int lines;
            var list = Chat.Recent(Runner.Now, _chatOpen ? 12 : 7, _chatOpen ? 0 : 18);
            float y = sh - (_chatOpen ? 96 : 66);
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var l = list[i];
                string text = TextWrap.Break(CoopText.NoMarkup(l.From < 0 ? l.Text : l.Name + ": " + l.Text), 90, out lines);
                float a = _chatOpen ? 1f : Fade(l.Born, 18);
                y -= lines * Skin.LineHeight + 2;
                Skin.Backed(new Rect(10, y, 780, lines * Skin.LineHeight + 4), text, l.From < 0 ? new Color(Skin.Warn.r, Skin.Warn.g, Skin.Warn.b, a) : Skin.Player(l.From, a));
            }
        }

        static void DrawChatBox(float sh)
        {
            var r = new Rect(10, sh - 58, 560, 24);
            UiInput.Cover(r);
            UiInput.Field(r, _chat);
            Skin.Shadow(new Rect(580, sh - 56, 260, 20), "Enter sends, Esc cancels", Skin.Dim);
            float x = 10;
            for (int i = 0; i < QuickChat.Messages.Length; i++)
            {
                int n = i;
                float bw = QuickChat.Messages[i].Length * Skin.CharWidth + 18;
                var b = new Rect(x, sh - 90, bw, 24);
                UiInput.Cover(b);
                if (Skin.Button(b, QuickChat.Messages[i])) Later(() => { SendQuick(n); if (_chat.Text.Trim().Length == 0) CloseChat(); });
                x += bw + 4;
            }
        }

        /// <summary>A ready message: ordinary chat; "Look at my ping" pings the last spot pointed at first.</summary>
        static void SendQuick(int n)
        {
            var s = Runner.Session;
            Func<bool> ping = null;
            if (_haveSpot && s != null) ping = () => s.SendPing(_px, _py, _pz);
            if (s == null || !QuickChat.Send(n, ping, s.SendChat)) Toast("Chat is not connected", ToastKind.Warn);
        }

        static Color SyncColor(SyncLevel l) { return l == SyncLevel.Ok ? Skin.Good : l == SyncLevel.Busy ? Skin.Warn : Skin.Bad; }

        /// <summary>Shown only while this copy is not in step: loading, resyncing, out of sync.</summary>
        static void DrawBadge(CoopSession s, float sw, float sh, string wait)
        {
            if (wait != null) Badge(wait, Skin.Warn, sw, sh - 106f, sw - 20f);   // who everybody waits for
            if (s.Sync == SyncLevel.Ok || (wait != null && s.Sync == SyncLevel.Busy)) return;
            Badge((s.Sync == SyncLevel.Bad ? "! " : "") + s.SyncDetail, SyncColor(s.Sync), sw, sh - 72f, 620f);
        }

        static void Badge(string text, Color c, float sw, float y, float max)
        {
            text = CoopText.NoMarkup(text);
            float bw = Math.Min(max, 40f + text.Length * Skin.CharWidth);
            var r = new Rect((sw - bw) / 2f, y, bw, 26f);
            Skin.Fill(r, new Color(0f, 0f, 0f, 0.7f));
            Skin.Shadow(r, text, c, 1);
        }

        static JoinProgress Receiving()
        {
            var s = Runner.Session; var p = Runner.Progress;
            return s != null && s.Role == CoopRole.Client && s.State == ClientState.Loading && p != null && p.Receiving ? p : null;
        }

        static void Bar(Rect r, JoinProgress p)
        {
            Skin.Fill(r, new Color(0f, 0f, 0f, 0.75f));
            Skin.Fill(new Rect(r.x + 2, r.y + 2, (r.width - 4) * Math.Max(0f, Math.Min(1f, p.Fraction)), r.height - 4), new Color(0.2f, 0.5f, 0.3f, 1f));
            Skin.Shadow(r, p.Text(Runner.Now), Skin.White, 1);
        }

        static IList<CoopPlayerInfo> _players; static CoopSession _playersOf;
        /// <summary>The players as of this frame (the host makes the list anew on every read).</summary>
        static IList<CoopPlayerInfo> PlayersOf(CoopSession s) { if (_players == null || !ReferenceEquals(s, _playersOf)) { _players = s.Players; _playersOf = s; } return _players; }

        static string PlayerRow(CoopPlayerInfo p, CoopSession s)
        {
            string perms = Permissions.Denied(p.Perms);
            return CoopText.NoMarkup(CoopText.Row(p, s.LocalIndex)) + (perms.Length > 0 ? "   [" + perms + "]" : "");
        }

        /// <summary>Hold Tab: everybody in the game with ping, state and what the host lets them do.</summary>
        static void DrawPlayerList(CoopSession s, float sw, float sh)
        {
            var list = PlayersOf(s);
            float rw = 700, rh = 74 + 24 * list.Count, y = sh * 0.2f;
            var r = new Rect((sw - rw) / 2f, y, rw, rh);
            Skin.Fill(r, new Color(0f, 0f, 0f, 0.82f));
            Skin.Shadow(new Rect(r.x + 14, y + 8, rw - 28, 22), "Players", Skin.White);
            y += 34;
            foreach (var p in list) { Skin.Shadow(new Rect(r.x + 14, y, rw - 28, 22), PlayerRow(p, s), Skin.Player(p.Index)); y += 24; }
            Skin.Shadow(new Rect(r.x + 14, y + 6, rw - 28, 22), CoopText.NoMarkup(s.SyncDetail), SyncColor(s.Sync));
        }

        // ---- the window

        static void DrawWindow()
        {
            var box = new Rect(X0, Y0, W, _h);
            UiInput.Cover(box);
            Skin.Panel(box);
            Skin.Fill(new Rect(X0, Y0, W, 26), new Color(0.16f, 0.22f, 0.32f, 1f));
            Skin.Shadow(new Rect(X0 + Pad, Y0 + 4, W - 80, 20), "Two Point Museum co-op", Skin.White);
            if (Skin.Button(new Rect(X0 + W - 78, Y0 + 2, 74, 22), "Close (" + Hotkeys.KeyName + ")")) Later(() => WindowOpen = false);
            float y = Y0 + 34, x = X0 + Pad, w = W - 2 * Pad;
            var ctl = CoopCfg.Ctl; var s = Runner.Session;
            y += Skin.Text(x, y, w, "Status: " + CoopText.NoMarkup(Runner.Phase), ctl.Stopped ? Skin.Bad : Skin.White);
            string reach = Runner.Reach;
            if (!string.IsNullOrEmpty(reach)) y += Skin.Text(x, y, w, reach, Skin.Dim);
            if (s != null && ctl.Active) y += Skin.Text(x, y, w, "Sync: " + SyncText.Of(s.Sync) + " - " + CoopText.NoMarkup(s.SyncDetail), SyncColor(s.Sync));
            if (!string.IsNullOrEmpty(ctl.LastError) && !ctl.Stopped) y += Skin.Text(x, y, w, CoopText.NoMarkup(ctl.LastError), Skin.Bad);   // stopped for good: the status line says it already
            y += 4;
            if (Config.Open) { _h = DrawSettings(x, y, w) - Y0 + 6; return; }
            if (_help) y = DrawHelp(x, y, w);
            y = ctl.Active ? DrawActive(ctl, s, x, y, w) : DrawSetup(x, y, w);
            if (s != null) y = DrawPlayers(s, x, y, w);
            y += 4;
            float half = (w - 6) / 2;
            if (Skin.Button(new Rect(x, y, half, 24), "Settings")) Later(() => { UiInput.Focus = null; _help = false; Config.SetOpen(true); });
            if (Skin.Button(new Rect(x + half + 6, y, half, 24), "Help")) Later(() => _help = !_help);
            y += Row + 2;
            y += Skin.Text(x, y, w, "Keys: " + Hotkeys.Help, Skin.Dim);
            y += Skin.Text(x, y, w, "Each player needs their own copy of the game.", Skin.Dim);
            _h = y - Y0 + 6;
        }

        static float DrawHelp(float x, float y, float w)
        {
            var lines = HelpText.Lines("museum", Hotkeys.Shown(PlayerSettings.WindowKey), Hotkeys.ChatName, Hotkeys.Shown(PlayerSettings.PingKey), Hotkeys.Shown(PlayerSettings.LookKey));
            float h = 26;
            foreach (string l in lines) h += Skin.HeightOf(l, w - 12);
            Skin.Fill(new Rect(x - 4, y, w + 8, h + 32), new Color(0.16f, 0.22f, 0.32f, 1f));
            Label(x + 6, y + 2, w, HelpText.Title); y += 26;
            foreach (string l in lines) y += Skin.Text(x + 6, y, w - 12, l);
            if (Skin.Button(new Rect(x + w - 106, y, 100, 24), HelpText.Done)) Later(() =>
            {
                _help = false;
                if (!CoopCfg.Current.HelpSeen && !TestRun) { CoopCfg.Current.HelpSeen = true; Save(); }
            });
            return y + 40;
        }

        /// <summary>The Settings part: one row per entry of Core's table.</summary>
        static float DrawSettings(float x, float y, float w)
        {
            Label(x, y, w - 80, "Settings");
            if (Skin.Button(new Rect(x + w - 74, y, 74, 23), "Back")) Later(() => Config.SetOpen(false));
            y += Row + 4;
            if (Config.Capturing != null) UiInput.KeepChoosing();
            foreach (var row in Config.Rows)
            {
                var s = row;
                float r = x + w;
                Label(x, y, w - 200, s.Label);
                if (s.Type == SettingType.Key)
                {
                    if (Skin.Button(new Rect(r - 200, y, 150, 23), Config.Capturing == s ? "Press a key (or Esc)" : Config.Value(s))) Later(() => Config.Choose(s, Runner.Now));
                    if (s.CanBeOff && Skin.Button(new Rect(r - 46, y, 46, 23), "Off", !Config.IsOff(s))) Later(() => Config.SwitchOff(s));
                }
                else if (s.Type == SettingType.Switch) { if (Skin.Button(new Rect(r - 60, y, 60, 23), Config.Value(s))) Later(() => Config.Flip(s)); }
                else
                {
                    if (Skin.Button(new Rect(r - 150, y, 28, 23), "-", Config.CanStep(s, -1))) Later(() => Config.Step(s, -1));
                    Skin.Shadow(new Rect(r - 120, y + 3, 90, 20), Config.Value(s), Skin.White, 1);
                    if (Skin.Button(new Rect(r - 28, y, 28, 23), "+", Config.CanStep(s, 1))) Later(() => Config.Step(s, 1));
                }
                y += Row - 2;
                y += Skin.Text(x, y, w, s.FullHelp, Skin.Dim);
                if (Config.NoteKey == s.Key) y += Skin.Text(x, y, w, Config.Note, Skin.Warn);
            }
            y += 4;
            if (Skin.Button(new Rect(x, y, w, 24), "Use the standard settings")) Later(Config.Standard);
            y += Row + 2;
            if (Config.SaveError != null) y += Skin.Text(x, y, w, "Could not save coop.cfg, so this only lasts until you close the game: " + Config.SaveError, Skin.Bad);
            return y;
        }

        static int TypedPort() { int p; return int.TryParse(_port.Text.Trim(), out p) && CoopController.ValidPort(p) ? p : CoopCfg.Current.Port; }

        static void Commit()
        {
            var c = CoopCfg.Current;
            c.Name = _name.Text.Trim(); c.Password = _pw.Text.Trim(); c.Port = TypedPort();
            string h, bad; int hp;
            if (AddressParser.TryParse(_ip.Text, c.Port, out h, out hp, out bad)) c.HostIp = hp == c.Port ? h : ConnectHelp.Join(h, hp);   // only a real address is kept
            _ipWas = _ip.Text;
            Save();
        }
        static string _ipWas = "";

        static void Save() { string err = CoopCfg.Current.Save(); _saveNote = err == null ? "" : "Could not save coop.cfg: " + err; }

        static bool JoinWaits()
        {
            string b = JoinFlow.JoinBlocked();
            if (b != null) Toast("Co-op: wait a moment, " + b, ToastKind.Warn);
            return b != null;
        }

        static void Host(LinkKind link)
        {
            Commit();
            int p; string err;
            if (!int.TryParse(_port.Text.Trim(), out p)) p = 0;   // TryHost says what is wrong with it
            if (!CoopCfg.Ctl.TryHost(link, link == LinkKind.Steam ? CoopCfg.Current.Port : p, out err)) Toast(err, ToastKind.Error);
        }

        static void Join(LinkKind link, string target)
        {
            Commit();
            string err;
            if (JoinWaits()) return;
            if (!CoopCfg.Ctl.TryJoin(link, target, CoopCfg.Current.Port, out err)) Toast(err, ToastKind.Error);
        }

        static void PasteAddress()
        {
            string text = UiInput.Clipboard.Trim(), h, e; int p;
            if (text.Length == 0) { Toast("There is nothing to paste. Copy the host's address first.", ToastKind.Warn); return; }
            if (AddressParser.TryParse(text, TypedPort(), out h, out p, out e)) _ip.Text = p == TypedPort() ? h : ConnectHelp.Join(h, p);
            else Toast(e, ToastKind.Error);
        }

        static void CopyText(string text, string said)
        {
            if (UiInput.Copy(text)) Toast(said, ToastKind.Info); else Toast("Copying does not work here. Please type it over: " + text, ToastKind.Warn);
        }

        static void Label(float x, float y, float w, string text) { Skin.Shadow(new Rect(x, y + 3, w, 20), text, Skin.White); }

        static float DrawSetup(float x, float y, float w)
        {
            const float L = 95;
            Label(x, y, L, "Your name"); UiInput.Field(new Rect(x + L, y, w - L, 22), _name); y += Row;
            Label(x, y, L, "Password"); UiInput.Field(new Rect(x + L, y, w - L, 22), _pw, true); y += Row;
            y += Skin.Text(x, y, w, "Hosting: friends must type this password (empty = none). Joining: the host's password.", Skin.Dim);
            float half = (w - 6) / 2;
            if (Skin.Button(new Rect(x, y, half, 24), _steamPart ? "LAN / VPN / internet" : "[ LAN / VPN / internet ]")) Later(() => { _steamPart = false; UiInput.Focus = null; });
            if (Skin.Button(new Rect(x + half + 6, y, half, 24), _steamPart ? "[ Steam friends ]" : "Steam friends")) Later(() => { _steamPart = true; UiInput.Focus = null; });
            y += Row + 6;
            y = _steamPart ? DrawSteamSetup(x, y, w, L) : DrawTcpSetup(x, y, w, L);
            if (_saveNote.Length > 0) y += Skin.Text(x, y, w, _saveNote, Skin.Bad);
            return y;
        }

        static float DrawTcpSetup(float x, float y, float w, float l)
        {
            Label(x, y, l, "Port"); UiInput.Field(new Rect(x + l, y, 70, 22), _port);
            if (Skin.Button(new Rect(x + l + 80, y, w - l - 80, 23), InLevel ? "Host this museum" : "Host (after loading a save)")) Later(() => Host(LinkKind.Tcp));
            y += Row + 2;
            Label(x, y, l, "Host address"); UiInput.Field(new Rect(x + l, y, w - l - 130, 22), _ip);
            if (Skin.Button(new Rect(x + w - 124, y, 56, 23), "Paste")) Later(PasteAddress);
            if (Skin.Button(new Rect(x + w - 62, y, 62, 23), "Join")) Later(() => Join(LinkKind.Tcp, _ip.Text));
            y += Row;
            y += Skin.Text(x, y, w, "Join works from the main menu or the career map: the host's museum is loaded for you, and nothing is saved on your side while you play in it. Use the host's LAN, VPN (Tailscale / ZeroTier) or forwarded address.", Skin.Dim);
            if (Runner.Lan.Enabled)
            {
                Label(x, y, w - 90, "Games on your network" + (Runner.Lan.Searching ? " (looking...)" : ""));
                if (Skin.Button(new Rect(x + w - 80, y, 80, 23), "Refresh")) Later(() => Runner.Lan.Search(TypedPort()));
                y += Row;
                if (_games.Count == 0) y += Skin.Text(x, y, w, "None found. The host must have a museum open and be hosting. You can always join by address.", Skin.Dim);
                int n = 0;
                foreach (var g0 in _games)
                {
                    var g = g0;
                    if (n++ >= 5) { y += Skin.Text(x, y, w, "and " + (_games.Count - 5) + " more", Skin.Dim); break; }
                    string line = CoopText.NoMarkup(g.Line(CoopPlugin.Version));
                    float th = Math.Max(Row, Skin.HeightOf(line, w - 80));
                    Skin.Text(x + 6, y + 3, w - 80, line);
                    if (Skin.Button(new Rect(x + w - 62, y, 62, 23), "Join", !g.Full && (g.SameVersion(CoopPlugin.Version) || CoopCfg.Current.AllowOtherVersion)))
                        Later(() =>
                        {
                            _ip.Text = g.Target;
                            if (g.Password && _pw.Text.Trim().Length == 0) Toast("That game has a password. Type it in the Password box, then press Join.", ToastKind.Warn);
                            else Join(LinkKind.Tcp, g.Target);
                        });
                    y += th;
                }
            }
            if (_recent.Count > 0) { Label(x, y, w, "Joined before"); y += Row - 4; }
            foreach (string item in _recent)
            {
                string target = item;
                Label(x + 6, y, w - 80, CoopText.NoMarkup(item));
                if (Skin.Button(new Rect(x + w - 62, y, 62, 23), "Join")) Later(() => { _ip.Text = target; Join(LinkKind.Tcp, target); });
                y += Row;
            }
            return y;
        }

        /// <summary>Steam friends: host via Steam, join by lobby code, or join a friend who hosts (invites first).</summary>
        static float DrawSteamSetup(float x, float y, float w, float l)
        {
            var st = Runner.Steam;
            if (!st.Ready) return y + Skin.Text(x, y, w, "Steam: " + st.Why, Skin.Warn);
            if (Skin.Button(new Rect(x, y, w, 24), InLevel ? "Host via Steam" : "Host via Steam (after loading a save)")) Later(() => Host(LinkKind.Steam));
            y += Row + 2;
            Label(x, y, l, "Lobby code"); UiInput.Field(new Rect(x + l, y, w - l - 130, 22), _code);
            if (Skin.Button(new Rect(x + w - 124, y, 56, 23), "Paste")) Later(() => _code.Text = UiInput.Clipboard.Trim());
            if (Skin.Button(new Rect(x + w - 62, y, 62, 23), "Join")) Later(() => Join(LinkKind.Steam, _code.Text));
            y += Row + 2;
            int n = 0;
            foreach (var f0 in st.Friends)
            {
                var f = f0;
                if (f.Lobby == 0 || n >= 8) continue;
                n++;
                if (Skin.Button(new Rect(x, y, w, 24), "Join " + CoopText.NoMarkup(f.Name) + (f.InvitedMe ? " (invited you)" : ""))) Later(() => Join(LinkKind.Steam, P2PTransport.LobbyCode(f.Lobby)));
                y += Row;
            }
            if (n == 0) y += Skin.Text(x, y, w, "No friend is hosting co-op right now. A friend's invite shows up here, or use Join Game in Steam.", Skin.Dim);
            return y;
        }

        static float DrawActive(CoopController ctl, CoopSession s, float x, float y, float w)
        {
            y += Skin.Text(x, y, w, CoopText.NoMarkup(ctl.Describe()));
            if (ctl.Mode == CoopMode.Host && ctl.Link == LinkKind.Steam) y = DrawSteamHost(x, y, w);
            foreach (var sh0 in _shares)
            {
                var sh = sh0;
                Label(x, y, w - 70, sh.Key + ": " + sh.Value);
                if (Skin.Button(new Rect(x + w - 62, y, 62, 23), "Copy")) Later(() => CopyText(sh.Value, "Address copied. Send it to your friends."));
                y += Row;
            }
            var bar = Receiving();
            if (bar != null) { Bar(new Rect(x, y, w, 24), bar); y += Row + 2; }
            if (ctl.Mode == CoopMode.Host && !InLevel) y += Skin.Text(x, y, w, "Load a save (or start a museum): joining opens once a museum is running.", Skin.Warn);
            if (ctl.Mode == CoopMode.Join) y += Skin.Text(x, y, w, "Leaving takes you back to the main menu without saving the host's museum.", Skin.Dim);
            if (s != null)
            {
                bool host = s.Role == CoopRole.Host;
                double wait = s.ManualResyncWait;
                if (Skin.Button(new Rect(x, y, w, 24), (host ? "Resync all players" : "Resync with the host") + (wait > 0 ? " (" + (int)Math.Ceiling(wait) + " s)" : ""), s.CanManualResync))
                    Later(() =>
                    {
                        if (host) { if (s.ResyncAll() == 0) Toast("Nobody to resync right now", ToastKind.Warn); }
                        else if (!s.RequestManualResync()) Toast("Resync is not possible right now", ToastKind.Warn);
                    });
                y += Row;
                y += Skin.Text(x, y, w, host ? "Use it when somebody's game looks different from yours. They reload your museum." : "Use it when your game looks different from the host's. It reloads the host's museum for you.", Skin.Dim);
                if (Skin.Button(new Rect(x, y, w, 24), "Report a desync")) Later(() => { if (!s.SendReport(DesyncReport.NewId(DateTime.Now))) Toast("Not connected: nothing to report", ToastKind.Warn); });
                y += Row;
                y += Skin.Text(x, y, w, "Saves this game's logs and state in the CoopReports folder on every player's PC. Zip those folders and send them.", Skin.Dim);
            }
            if (Skin.Button(new Rect(x, y, w, 24), ctl.Mode == CoopMode.Host ? "Stop hosting" : "Leave")) Later(() => CoopCfg.Ctl.Leave());
            return y + Row + 6;
        }

        /// <summary>Hosting through Steam: the lobby code and an Invite button per online friend.</summary>
        static float DrawSteamHost(float x, float y, float w)
        {
            var t = Runner.SteamTransport;
            if (t == null || !t.LobbyReady) return y + Skin.Text(x, y, w, "Opening a Steam lobby...");
            string code = P2PTransport.LobbyCode(t.LobbyId);
            Label(x, y, w - 200, "Lobby code: " + code);
            if (Skin.Button(new Rect(x + w - 190, y, 60, 23), "Copy")) Later(() => CopyText(code, "Lobby code copied"));
            if (Skin.Button(new Rect(x + w - 124, y, 124, 23), "Invite friends")) Later(() => t.InviteFriends());
            y += Row;
            int n = 0;
            foreach (var f0 in _online)
            {
                var f = f0;
                if (n++ >= 6) break;
                if (Skin.Button(new Rect(x, y, w, 24), "Invite " + CoopText.NoMarkup(f.Value)))
                    Later(() => { if (t.Invite(f.Key)) Toast("Invite sent to " + f.Value, ToastKind.Good); else Toast("Could not send the invite", ToastKind.Error); });
                y += Row;
            }
            return y;
        }

        static float DrawPlayers(CoopSession s, float x, float y, float w)
        {
            var list = PlayersOf(s);
            if (list.Count == 0) return y;
            var c = CoopCfg.Current;
            bool hosting = s.Role == CoopRole.Host;
            Label(x, y, w, "Players (" + list.Count + (hosting ? "/" + s.MaxPlayers : "") + ")"); y += Row - 4;
            foreach (var p0 in list)
            {
                var p = p0;
                bool other = p.Index != s.LocalIndex;
                float tw = w - 6 - (other ? 62 : 0) - (other && hosting ? 74 : 0);
                string row = PlayerRow(p, s);
                float th = Math.Max(Row, Skin.HeightOf(row, tw) + 3);
                Skin.Text(x + 6, y + 3, tw, row, Skin.Player(p.Index));
                if (other)
                {
                    float gx = p.CursorX, gy = p.CursorY, gz = p.CursorZ;
                    if (Skin.Button(new Rect(x + w - (hosting ? 132 : 56), y, 56, 23), "Go to", s.State == ClientState.Active && PresenceText.HasSpot(p))) Later(() => GoTo(gx, gy, gz));
                    if (hosting)
                    {
                        string who = p.Index + "|" + p.Name;   // the slot may belong to someone else by the second click
                        if (Skin.Button(new Rect(x + w - 70, y, 70, 23), RemoveClick.Armed(who, Runner.Now) ? "Sure?" : "Remove"))
                            Later(() => { if (RemoveClick.Click(who, Runner.Now) && !s.RemovePlayer(p.Index)) Toast(p.Name + " has already left", ToastKind.Info); });
                    }
                }
                y += th;
                if (!hosting || !other) continue;
                float bw = (w - 6 - 80) / Permissions.Each.Length, bx = x + 6;
                foreach (var cat0 in Permissions.Each)
                {
                    var cat = cat0;
                    if (Skin.Button(new Rect(bx, y, bw - 4, 23), Permissions.Label(cat) + ": " + (Permissions.Has(p.Perms, cat) ? "on" : "OFF"))) Later(() => s.TogglePermission(p.Index, cat));
                    bx += bw;
                }
                if (Skin.Button(new Rect(x + w - 74, y, 74, 23), "Resync", !p.Loading && s.ResyncWaitOf(p.Index) <= 0)) Later(() => { if (!s.ResyncPlayer(p.Index)) Toast("Resync is not possible right now", ToastKind.Warn); });
                y += Row + 2;
            }
            if (hosting && s.Removed.Count > 0)
            {
                Label(x, y, w, "Removed (cannot join while you host)"); y += Row - 4;
                foreach (var gone0 in s.Removed)
                {
                    var gone = gone0;
                    Label(x + 6, y, w - 110, CoopText.NoMarkup(gone.Name));
                    if (Skin.Button(new Rect(x + w - 96, y, 96, 23), "Allow back")) Later(() => { if (s.AllowBack(gone.Id)) Toast(gone.Name + " can join again", ToastKind.Good); });
                    y += Row;
                }
            }
            y += 4;
            float third = (w - 12) / 3;
            if (Skin.Button(new Rect(x, y, third, 23), "Who did what: " + OnOff(c.ShowFeed))) Later(() => { c.ShowFeed = !c.ShowFeed; Save(); });
            if (Skin.Button(new Rect(x + third + 6, y, third, 23), "Chat: " + OnOff(c.ShowChat))) Later(() => { c.ShowChat = !c.ShowChat; Save(); });
            if (Skin.Button(new Rect(x + 2 * third + 12, y, third, 23), "Other pointers: " + OnOff(c.ShowCursors))) Later(() => { c.ShowCursors = !c.ShowCursors; Save(); });
            y += Row;
            if (s.State == ClientState.Active)
            {
                if (Skin.Button(new Rect(x, y, w, 24), "Ping the last spot you pointed at" + (Hotkeys.PingName.Length > 0 ? "  (" + Hotkeys.PingName + ")" : ""))) Later(DoPing);
                y += Row;
                y += Skin.Text(x, y, w, Hotkeys.InGameHelp, Skin.Dim);
                for (int i = 0; i < QuickChat.Messages.Length && c.ShowChat; i++)
                {
                    int n = i;
                    if (Skin.Button(new Rect(x + i % 3 * (third + 6), y, third, 23), QuickChat.Messages[i])) Later(() => SendQuick(n));
                    if (i % 3 == 2) y += Row;
                }
            }
            return y;
        }

        static string OnOff(bool on) { return on ? "on" : "off"; }
    }
}
