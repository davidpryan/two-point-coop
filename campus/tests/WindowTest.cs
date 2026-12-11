using System;
using System.IO;
using System.Linq;
using TpcCoop;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Shared;

/// <summary>The co-op window and hotkeys without Unity: rows per state, clicks, keys, coop.cfg write-back.</summary>
static class WindowTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[window] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try { Rows(); Clicks(); Keys(); Cfg(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "WINDOW PASSED" : "WINDOW: " + failed + " FAILED");
        return failed;
    }

    static CoopWindowModel Make(out CoopController ctl, out CoopCfg cfg, bool inLevel, string path = "")
    {
        cfg = new CoopCfg { Name = "Ann", HostIp = "10.0.0.2", Path = path };
        ctl = new CoopController();
        var c = ctl;
        return new CoopWindowModel(cfg, ctl, () => inLevel, () => c.Active ? "busy" : "solo (co-op off)", () => null, () => 0);
    }

    static void Rows()
    {
        CoopController ctl; CoopCfg cfg;
        var m = Make(out ctl, out cfg, false);
        Check(m.MenuButton == "Co-op (F8)" && m.StatusLine == null, "main menu: a Co-op button, no status line");
        var rows = m.Rows();
        Check(rows.Any(r => r.Id == "name") && rows.Any(r => r.Id == "ip") && rows.Any(r => r.Text == "Host (after loading a save)"), "setup rows outside a level");
        Check(m.Get("port") == "7797" && m.Get("ip") == "10.0.0.2" && m.Get("name") == "Ann", "text boxes start from coop.cfg");
        var lv = Make(out ctl, out cfg, true);
        Check(lv.MenuButton == null && lv.Rows().Any(r => r.Text == "Host this campus"), "in a level: no menu button, Host this campus");
        string e; ctl.TryHost(LinkKind.Tcp, 7797, out e);
        Check(lv.StatusLine == "Co-op: busy   (F8)", "hosting with the window closed: status line");
        var hr = lv.Rows();
        Check(hr.Any(r => r.Id == "leave" && r.Text == "Stop hosting") && !hr.Any(r => r.Kind == UiRowKind.Field), "hosting: Stop hosting, no setup fields");
        lv.Open = true;
        Check(lv.StatusLine == null, "window open: no status line");
    }

    static void Clicks()
    {
        string path = Path.Combine(Path.GetTempPath(), "tpc-window-" + Guid.NewGuid().ToString("N") + ".cfg");
        File.WriteAllText(path, "# mine\nrole=solo\nname=Old\n");
        try
        {
            CoopController ctl; CoopCfg cfg;
            var m = Make(out ctl, out cfg, true, path);
            m.Set("port", "99999");
            m.Click("host");
            Check(!ctl.Active && m.VisibleToasts().Any(t => t.Kind == ToastKind.Error), "a bad port is refused with a toast");
            m.Set("port", "7801"); m.Set("name", " Bea ");
            m.Click("host");
            Check(ctl.Mode == CoopMode.Host && ctl.Port == 7801 && cfg.Port == 7801 && cfg.Name == "Bea", "Host uses the typed port and saves name/port to the cfg");
            var text = File.ReadAllText(path);
            Check(text.Contains("name=Bea") && text.Contains("port=7801") && text.Contains("# mine") && text.Contains("role=solo"), "coop.cfg keeps comments and role, updates name and port");
            m.Click("leave");
            Check(!ctl.Active, "Leave stops hosting");
            m.Set("ip", "192.168.1.9:7900");
            m.Click("join");
            Check(ctl.Mode == CoopMode.Join && ctl.Address == "192.168.1.9" && ctl.Port == 7900, "Join parses ip:port");
            Check(m.Rows().Any(r => r.Text.Contains("without saving")), "joining: the leave warning shows");
        }
        finally { File.Delete(path); }
    }

    static void Cfg()
    {
        string path = Path.Combine(Path.GetTempPath(), "tpc-cfg-" + Guid.NewGuid().ToString("N") + ".cfg");
        try
        {
            var none = CoopCfg.Load(path, s => { });
            Check(none.Port == 7797 && !none.Probe && none.Role == CfgRole.Solo, "no coop.cfg: solo, port 7797, probe off");
            File.WriteAllText(path, "role=client\nip=10.1.1.1:7000\nport=7801\nprobe=1\nmax_players=9\n");
            var c = CoopCfg.Load(path, s => { });
            Check(c.Role == CfgRole.Client && c.Port == 7801 && c.Probe && c.MaxPlayers == 4, "coop.cfg keys parse (max_players capped at 4)");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    static void Keys()
    {
        CoopController ctl; CoopCfg cfg;
        var m = Make(out ctl, out cfg, true);
        m.Key(false, false);
        Check(m.Open, "F8 opens the window");
        m.Key(false, false);
        Check(!m.Open, "F8 again closes it");
        m.Key(true, false);
        Check(ctl.Mode == CoopMode.Host && ctl.Port == 7797, "Ctrl+F8 hosts on the cfg port");
        m.Key(true, true);
        Check(!ctl.Active, "Ctrl+Shift+F8 leaves");
        m.Key(false, true);
        Check(ctl.Mode == CoopMode.Join && ctl.Address == "10.0.0.2", "Shift+F8 joins the cfg ip");
    }
}
