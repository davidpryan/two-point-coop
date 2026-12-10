using System;
using System.Collections.Generic;
using System.Globalization;
using TwoPointCoop.Core.Coop;
using PlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

namespace TpcCoop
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

    /// <summary>Everything the Campus co-op window and hotkeys decide, without Unity: which rows to show, what a click or a
    /// key does, the status line and toasts. The plugin's IMGUI drawer (src/Game/CoopWindow.cs) only draws these rows and
    /// forwards clicks and text, so the behaviour is tested in the cloud (campus/tests/WindowTest.cs).
    /// Ported from Museum's Ui/CoopUi.cs and Ui/Hotkeys.cs.</summary>
    public sealed class CoopWindowModel
    {
        readonly CoopCfg _cfg;
        readonly CoopController _ctl;
        readonly Func<bool> _inLevel;
        readonly Func<string> _phase;
        readonly Func<CoopSession> _session;
        readonly Func<double> _clock;
        public readonly ToastQueue Toasts = new ToastQueue();

        public string NameText, PortText, IpText;
        public bool Open;
        public string KeyName = "F8";
        string _saveNote = "";

        public CoopWindowModel(CoopCfg cfg, CoopController ctl, Func<bool> inLevel, Func<string> phase, Func<CoopSession> session, Func<double> clock)
        {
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
            switch (id) { case "name": return NameText ?? ""; case "port": return PortText ?? ""; case "ip": return IpText ?? ""; default: return ""; }
        }

        public void Set(string id, string v)
        {
            switch (id) { case "name": NameText = v; break; case "port": PortText = v; break; case "ip": IpText = v; break; }
        }

        public List<UiRow> Rows()
        {
            var rows = new List<UiRow>();
            rows.Add(new UiRow { Kind = UiRowKind.Title, Text = "Two Point Campus co-op   (" + KeyName + " to close)" });
            rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Status: " + _phase() });
            if (!string.IsNullOrEmpty(_ctl.LastError)) rows.Add(new UiRow { Kind = UiRowKind.Error, Text = _ctl.LastError });
            if (_ctl.Active)
            {
                rows.Add(new UiRow { Kind = UiRowKind.Label, Text = _ctl.Describe() });
                if (_ctl.Mode == CoopMode.Host && !InLevel) rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Load a save (or start a campus): joining opens once a campus is running." });
                if (_ctl.Mode == CoopMode.Join) rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Leaving takes you back to the main menu without saving the host's campus." });
                rows.Add(new UiRow { Kind = UiRowKind.Button, Id = "leave", Text = _ctl.Mode == CoopMode.Host ? "Stop hosting" : "Leave" });
            }
            else
            {
                rows.Add(new UiRow { Kind = UiRowKind.Field, Id = "name", Text = "Your name" });
                rows.Add(new UiRow { Kind = UiRowKind.Field, Id = "port", Text = "Port" });
                rows.Add(new UiRow { Kind = UiRowKind.Button, Id = "host", Inline = true, Text = InLevel ? "Host this campus" : "Host (after loading a save)" });
                rows.Add(new UiRow { Kind = UiRowKind.Field, Id = "ip", Text = "Host IP" });
                rows.Add(new UiRow { Kind = UiRowKind.Button, Id = "join", Inline = true, Text = "Join" });
                rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Join works from the main menu: the host's campus is loaded for you and nothing is saved on your side while you play in it. Add :port if it is not " + _cfg.Port + "." });
                if (!string.IsNullOrEmpty(_saveNote)) rows.Add(new UiRow { Kind = UiRowKind.Error, Text = _saveNote });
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
            rows.Add(new UiRow { Kind = UiRowKind.Label, Text = "Keys: " + HelpText + ". Each player needs their own copy; LAN or VPN (Tailscale / ZeroTier)." });
            return rows;
        }

        public void Click(string id)
        {
            string err = null;
            switch (id)
            {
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
