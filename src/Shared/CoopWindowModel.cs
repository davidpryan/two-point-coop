using System;
using System.Collections.Generic;
using System.Globalization;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using PlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

namespace TwoPointCoop.Shared
{
    public enum UiRowKind { Title, Label, Error, Field, Button, Player }

    /// <summary>One line of the co-op window. Field: Id names the text box (name, port, ip). Button: Id names the click.
    /// Player: Player is the peer index (for its colour). Buttons with Inline = true sit at the right end of the row before.</summary>
    public sealed class UiRow
    {
        public UiRowKind Kind;
        public string Text = "";
        public string Id = "";
        public int Player = -1;
        public bool Inline;
        public override string ToString() { return Kind + (Id.Length > 0 ? "[" + Id + "]" : "") + ": " + Text; }
    }

    /// <summary>Everything a game's co-op window (F8) and hotkeys decide, without Unity: which rows to show, what a click or a
    /// key does, the status line and toasts. Each plugin's IMGUI drawer only draws these rows and forwards clicks and text, so
    /// the behaviour is tested in the cloud (campus/tests/WindowTest.cs, campus/tests/SteamTest.cs). Shared by every game.</summary>
    public sealed class CoopWindowModel
    {
        readonly CoopCfgBase _cfg;
        readonly GameWords _w;
        readonly CoopController _ctl;
        readonly Func<bool> _inLevel;
        readonly Func<string> _phase;
        readonly Func<CoopSession> _session;
        readonly Func<double> _clock;
        public readonly ToastQueue Toasts = new ToastQueue();

        public string NameText, PortText, IpText, LobbyText = "";
        /// <summary>Steam friends co-op; null hides the Steam rows (TCP only).</summary>
        public SteamCoopLink Steam;
        /// <summary>The Steam transport while hosting via Steam (for invites), else null.</summary>
        public Func<P2PTransport> SteamHost = () => null;
        /// <summary>Most friends listed to join or invite.</summary>
        public int MaxFriendRows = 8;
        List<KeyValuePair<ulong, string>> _online = new List<KeyValuePair<ulong, string>>();
        double _onlineAt = -1;
        public bool Open;
        public string KeyName = "F8";
        string _saveNote = "";

        public CoopWindowModel(CoopCfgBase cfg, CoopController ctl, Func<bool> inLevel, Func<string> phase, Func<CoopSession> session, Func<double> clock, GameWords words = null)
        {
            _w = words ?? GameWords.Campus;
            _cfg = cfg; _ctl = ctl; _inLevel = inLevel; _phase = phase; _session = session; _clock = clock;
            NameText = cfg.Name ?? "";
            IpText = cfg.HostIp ?? "";
            PortText = cfg.Port.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(cfg.Hotkey)) KeyName = cfg.Hotkey;
        }

        public string HelpText { get { return KeyName + " window, Ctrl+" + KeyName + " host, Shift+" + KeyName + " join, Ctrl+Shift+" + KeyName + " leave"; } }

        public void Toast(string text, ToastKind kind) { Toasts.Add(text, kind, _clock()); }
        public List<Toast> VisibleToasts() { return Toasts.Visible(_clock()); }

        bool InLevel { get { try { return _inLevel(); } catch (Exception) { return false; } } }

        /// <summary>The main-menu button text when the window is closed and no level runs; null = no button.</summary>
        public string MenuButton { get { return !Open && !InLevel ? "Co-op (" + KeyName + ")" : null; } }

        /// <summary>The one-line status shown at the bottom while co-op runs and the window is closed; null = none.</summary>
        public string StatusLine { get { return !Open && _ctl.Active ? "Co-op: " + _phase() + "   (" + KeyName + ")" : null; } }

        public string Get(string id)
        {
            switch (id) { case "name": return NameText ?? ""; case "port": return PortText ?? ""; case "ip": return IpText ?? ""; case "lobby": return LobbyText ?? ""; default: return ""; }
        }

        public void Set(string id, string v)
        {
            switch (id) { case "name": NameText = v; break; case "port": PortText = v; break; case "ip": IpText = v; break; case "lobby": LobbyText = v; break; }
        }

        public List<UiRow> Rows()
        {
            var rows = new List<UiRow>();
            rows.Add(new UiRow { Kind = UiRowKind.Title, Text = _w.Title + " co-op   (" + KeyName + " to close)" });
            rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Status: " + _phase() });
            if (!string.IsNullOrEmpty(_ctl.LastError)) rows.Add(new UiRow { Kind = UiRowKind.Error, Text = _ctl.LastError });
            if (_ctl.Active)
            {
                rows.Add(new UiRow { Kind = UiRowKind.Label, Text = _ctl.Describe() });
                if (_ctl.Mode == CoopMode.Host && !InLevel) rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Load a save (or start a " + _w.Place + "): joining opens once a " + _w.Place + " is running." });
                if (_ctl.Mode == CoopMode.Join) rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Leaving takes you back to the main menu without saving the host's " + _w.Place + "." });
                rows.Add(new UiRow { Kind = UiRowKind.Button, Id = "leave", Text = _ctl.Mode == CoopMode.Host ? "Stop hosting" : "Leave" });
                SteamHostRows(rows);
            }
            else
            {
                rows.Add(new UiRow { Kind = UiRowKind.Field, Id = "name", Text = "Your name" });
                rows.Add(new UiRow { Kind = UiRowKind.Field, Id = "port", Text = "Port" });
                rows.Add(new UiRow { Kind = UiRowKind.Button, Id = "host", Inline = true, Text = InLevel ? "Host this " + _w.Place : "Host (after loading a save)" });
                rows.Add(new UiRow { Kind = UiRowKind.Field, Id = "ip", Text = "Host IP" });
                rows.Add(new UiRow { Kind = UiRowKind.Button, Id = "join", Inline = true, Text = "Join" });
                rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Join works from " + _w.JoinFrom + ": the host's " + _w.Place + " is loaded for you and nothing is saved on your side while you play in it. Add :port if it is not " + _cfg.Port + "." });
                if (!string.IsNullOrEmpty(_saveNote)) rows.Add(new UiRow { Kind = UiRowKind.Error, Text = _saveNote });
                SteamJoinRows(rows);
            }
            var s = _session();
            if (s != null)
            {
                IList<PlayerInfo> list = null;
                try { list = s.Players; } catch (Exception) { }
                if (list != null && list.Count > 0)
                {
                    rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Players (" + list.Count + "/" + _cfg.MaxPlayers + ")" });
                    foreach (var p in list) rows.Add(new UiRow { Kind = UiRowKind.Player, Player = p.Index, Text = CoopText.Row(p, s.LocalIndex) });
                }
            }
            rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Keys: " + HelpText + ". Each player needs their own copy; Steam friends, LAN or VPN (Tailscale / ZeroTier)." });
            return rows;
        }

        /// <summary>Not in co-op: host through Steam, join by lobby code, or join a friend who hosts (invites first).</summary>
        void SteamJoinRows(List<UiRow> rows)
        {
            if (Steam == null) return;
            rows.Add(new UiRow { Kind = UiRowKind.Title, Text = "Steam friends (no addresses, no port forwarding)" });
            if (!Steam.Ready) { rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Steam: " + Steam.Why }); return; }
            rows.Add(new UiRow { Kind = UiRowKind.Button, Id = "steamhost", Text = InLevel ? "Host via Steam" : "Host via Steam (after loading)" });
            rows.Add(new UiRow { Kind = UiRowKind.Field, Id = "lobby", Text = "Lobby code" });
            rows.Add(new UiRow { Kind = UiRowKind.Button, Id = "steamjoin", Inline = true, Text = "Join code" });
            int n = 0;
            foreach (var f in Steam.Friends)
            {
                if (f.Lobby == 0 || n >= MaxFriendRows) continue;
                n++;
                rows.Add(new UiRow { Kind = UiRowKind.Button, Id = "friend:" + f.Id.ToString(CultureInfo.InvariantCulture), Text = "Join " + f.Name + (f.InvitedMe ? " (invited you)" : "") });
            }
            if (n == 0) rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "No friend is hosting co-op right now. A friend's invite shows up here, or use Join Game in Steam." });
        }

        /// <summary>Hosting through Steam: the lobby code and an Invite button per online friend.</summary>
        void SteamHostRows(List<UiRow> rows)
        {
            if (Steam == null || _ctl.Mode != CoopMode.Host || _ctl.Link != LinkKind.Steam) return;
            var t = SteamHost();
            if (t == null || !t.LobbyReady) { rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Opening a Steam lobby..." }); return; }
            rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Lobby code: " + P2PTransport.LobbyCode(t.LobbyId) + "  (friends can also use Join Game in Steam)" });
            rows.Add(new UiRow { Kind = UiRowKind.Button, Id = "invitedlg", Text = "Steam invite dialog" });
            double now = _clock();
            if (_onlineAt < 0 || now - _onlineAt > 5) { _onlineAt = now; try { _online = t.OnlineFriends(); } catch (Exception) { _online = new List<KeyValuePair<ulong, string>>(); } }
            int n = 0;
            foreach (var f in _online)
            {
                if (n++ >= MaxFriendRows) break;
                rows.Add(new UiRow { Kind = UiRowKind.Button, Id = "invite:" + f.Key.ToString(CultureInfo.InvariantCulture), Text = "Invite " + f.Value });
            }
        }

        static ulong IdAfter(string id, string prefix)
        {
            ulong v;
            return id.StartsWith(prefix, StringComparison.Ordinal) && ulong.TryParse(id.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        public void Click(string id)
        {
            string err = null;
            ulong who;
            if ((who = IdAfter(id, "friend:")) != 0 && Steam != null)
            {
                ulong lobby = Steam.FriendLobby(who);
                if (lobby == 0) err = "That friend is not hosting any more.";
                else if (_ctl.TryJoin(LinkKind.Steam, P2PTransport.LobbyCode(lobby), _cfg.Port, out err)) Toast("Co-op: joining a friend through Steam", ToastKind.Info);
                if (err != null) Toast(err, ToastKind.Error);
                return;
            }
            if ((who = IdAfter(id, "invite:")) != 0)
            {
                var t = SteamHost();
                if (t != null && t.Invite(who)) Toast("Invite sent", ToastKind.Good);
                else Toast("Could not send the invite (is the lobby open?)", ToastKind.Error);
                return;
            }
            switch (id)
            {
                case "steamhost":
                    Commit();
                    _ctl.TryHost(LinkKind.Steam, _cfg.Port, out err);
                    break;
                case "steamjoin":
                    Commit();
                    _ctl.TryJoin(LinkKind.Steam, LobbyText, _cfg.Port, out err);
                    break;
                case "invitedlg":
                {
                    var t = SteamHost();
                    if (t != null) t.InviteFriends();
                    break;
                }
                case "host":
                {
                    Commit();
                    int p; int.TryParse(PortText, NumberStyles.Integer, CultureInfo.InvariantCulture, out p);
                    _ctl.TryHost(LinkKind.Tcp, p, out err);
                    break;
                }
                case "join":
                    Commit();
                    _ctl.TryJoin(LinkKind.Tcp, IpText, _cfg.Port, out err);
                    break;
                case "leave":
                    _ctl.Leave();
                    break;
            }
            if (err != null) Toast(err, ToastKind.Error);
        }

        /// <summary>The configured key was pressed this frame with these modifiers.</summary>
        public void Key(bool ctrl, bool shift)
        {
            string err = null;
            if (ctrl && shift) { _ctl.Leave(); Toast("Co-op: leaving", ToastKind.Info); }
            else if (ctrl) { if (_ctl.TryHost(LinkKind.Tcp, _cfg.Port, out err)) Toast("Co-op: hosting on port " + _cfg.Port, ToastKind.Info); }
            else if (shift) { if (_ctl.TryJoin(LinkKind.Tcp, _cfg.HostIp, _cfg.Port, out err)) Toast("Co-op: joining " + _cfg.HostIp + ":" + _cfg.Port, ToastKind.Info); }
            else Open = !Open;
            if (err != null) Toast(err, ToastKind.Error);
        }

        /// <summary>Name, port and IP from the text boxes go to coop.cfg (only valid values).</summary>
        void Commit()
        {
            _cfg.Name = (NameText ?? "").Trim();
            int p;
            if (int.TryParse((PortText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out p) && CoopController.ValidPort(p)) _cfg.Port = p;
            if (!string.IsNullOrEmpty((IpText ?? "").Trim())) _cfg.HostIp = IpText.Trim();
            if (string.IsNullOrEmpty(_cfg.Path)) { _saveNote = ""; return; }
            string err = _cfg.Save();
            _saveNote = err == null ? "" : "could not save coop.cfg: " + err;
        }
    }
}
