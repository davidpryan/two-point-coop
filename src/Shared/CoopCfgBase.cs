using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using TwoPointCoop.Core.Coop;

namespace TwoPointCoop.Shared
{
    public enum CfgRole { Solo, Host, Client }

    /// <summary>coop.cfg next to the game exe, same format as the Hospital test copies (docs/TESTING.md). Every key is optional;
    /// a missing file means the game starts solo (vanilla) and the co-op window (F8) hosts or joins at runtime.
    ///
    ///   role=host|client|solo   start hosting / joining at boot (solo = wait for the window)
    ///   ip=127.0.0.1            host address for role=client and the window's default
    ///   port=...                each game has its own default (Hospital 7777, Museum 7787, Campus 7797)
    ///   name=A                  player name shown to the others
    ///   retries=5               client: reconnect attempts after a lost link (0 = never)
    ///   retry_seconds=2         client: first wait, doubled per attempt ...
    ///   retry_max_seconds=30    ... up to this
    ///   load_timeout=300        host: seconds a joining client may take to load the save
    ///   max_players=4           host + clients (2..4)
    ///   hotkey=F8               opens the co-op window (F1..F12)
    ///   ui=1                    0 = no IMGUI window (hotkeys and log only)
    ///   allow_other_version=0   1 = accept a peer with a different mod version
    ///
    /// The window writes name, ip and port back (Save): known lines are updated in place, comments and other keys stay.
    /// Role is never written, so a game only starts in co-op when the player put role= there by hand.
    /// A game adds its own keys by overriding ReadExtra (and LogExtra).</summary>
    public class CoopCfgBase
    {
        public CfgRole Role = CfgRole.Solo;
        public string HostIp = "127.0.0.1";
        public int Port = 7787;
        public string Name = "";
        public int Retries = 5;
        public double RetrySeconds = 2, RetryMaxSeconds = 30;
        public double LoadTimeoutSeconds = 300;
        public int MaxPlayers = 4;
        public string Hotkey = "F8";
        public bool Ui = true;
        public bool AllowOtherVersion;
        public string Path = "";

        /// <summary>What the player wants the session to be right now (window, hotkeys and coop.cfg role set it; Runner carries it out).</summary>
        public static readonly CoopController Ctl = new CoopController();

        /// <summary>Reads path into c (a game's subclass with its default port set). A missing file leaves the defaults.</summary>
        public static T Load<T>(T c, string path, Action<string> log) where T : CoopCfgBase
        {
            c.Path = path;
            if (!File.Exists(path)) { log("no " + path + ": solo until the co-op window (" + c.Hotkey + ") hosts or joins"); return c; }
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                int h = line.IndexOf('#'); if (h >= 0) line = line.Substring(0, h).Trim();
                if (line.Length == 0 || line[0] == ';') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                kv[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            string v;
            if (kv.TryGetValue("role", out v))
            {
                switch (v.ToLowerInvariant())
                {
                    case "host": c.Role = CfgRole.Host; break;
                    case "client": case "join": c.Role = CfgRole.Client; break;
                    default: c.Role = CfgRole.Solo; break;
                }
            }
            if (kv.TryGetValue("ip", out v) && v.Length > 0) c.HostIp = v;
            int i; double d;
            if (kv.TryGetValue("port", out v) && TryI(v, out i) && CoopController.ValidPort(i)) c.Port = i;
            if (kv.TryGetValue("name", out v)) c.Name = v;
            if (kv.TryGetValue("retries", out v) && TryI(v, out i) && i >= 0) c.Retries = i;
            if (kv.TryGetValue("retry_seconds", out v) && TryD(v, out d) && d > 0) c.RetrySeconds = d;
            if (kv.TryGetValue("retry_max_seconds", out v) && TryD(v, out d) && d > 0) c.RetryMaxSeconds = d;
            if (kv.TryGetValue("load_timeout", out v) && TryD(v, out d) && d >= 10) c.LoadTimeoutSeconds = d;
            if (kv.TryGetValue("max_players", out v) && TryI(v, out i)) c.MaxPlayers = Math.Max(2, Math.Min(4, i));
            if (kv.TryGetValue("hotkey", out v) && v.Length > 0) c.Hotkey = v;
            if (kv.TryGetValue("ui", out v)) c.Ui = !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase));
            if (kv.TryGetValue("allow_other_version", out v)) c.AllowOtherVersion = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
            log("coop.cfg: role=" + c.Role + " ip=" + c.HostIp + " port=" + c.Port + " name=" + c.Name + " retries=" + c.Retries
                + " retry_seconds=" + c.RetrySeconds + " retry_max_seconds=" + c.RetryMaxSeconds + " load_timeout=" + c.LoadTimeoutSeconds
                + " max_players=" + c.MaxPlayers + " hotkey=" + c.Hotkey + " ui=" + (c.Ui ? 1 : 0) + c.LogExtra());
            c.ReadExtra(kv, log);
            return c;
        }

        /// <summary>A game's own keys (kv holds every key=value of the file, keys case-insensitive).</summary>
        protected virtual void ReadExtra(Dictionary<string, string> kv, Action<string> log) { }
        /// <summary>Appended to the "coop.cfg:" log line.</summary>
        protected virtual string LogExtra() { return ""; }

        /// <summary>"1", "true" or "on".</summary>
        public static bool Flag(string v) { return v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("on", StringComparison.OrdinalIgnoreCase); }

        /// <summary>coop.cfg role= becomes the first intent (the window can change it later).</summary>
        public void ApplyStartupRole(Action<string> log)
        {
            string err;
            if (Role == CfgRole.Host && !Ctl.TryHost(LinkKind.Tcp, Port, out err)) log("coop.cfg role=host: " + err);
            if (Role == CfgRole.Client && !Ctl.TryJoin(LinkKind.Tcp, HostIp, Port, out err)) log("coop.cfg role=client: " + err);
        }

        /// <summary>Wait before reconnect attempt n (1-based): RetrySeconds, doubled each attempt, at most RetryMaxSeconds.</summary>
        public double RetryDelay(int attempt)
        {
            double d = RetrySeconds * Math.Pow(2, Math.Max(0, attempt - 1));
            return Math.Min(RetryMaxSeconds, d);
        }

        /// <summary>Writes name, ip and port back to coop.cfg (lines updated in place, missing ones appended, file created if
        /// needed). Returns an error text or null.</summary>
        public string Save()
        {
            try
            {
                var values = new Dictionary<string, string>
                {
                    { "name", Name ?? "" }, { "ip", HostIp ?? "" }, { "port", Port.ToString(CultureInfo.InvariantCulture) },
                };
                var lines = File.Exists(Path) ? new List<string>(File.ReadAllLines(Path)) : new List<string>();
                var done = new HashSet<string>();
                for (int n = 0; n < lines.Count; n++)
                {
                    string raw = lines[n];
                    int h = raw.IndexOf('#');
                    string code = h >= 0 ? raw.Substring(0, h) : raw, comment = h >= 0 ? raw.Substring(h) : "";
                    int eq = code.IndexOf('='); if (eq <= 0) continue;
                    string k = code.Substring(0, eq).Trim().ToLowerInvariant();
                    string val;
                    if (!values.TryGetValue(k, out val) || done.Contains(k)) continue;
                    done.Add(k);
                    lines[n] = k + "=" + val + (comment.Length > 0 ? "   " + comment : "");
                }
                foreach (var kv in values) if (!done.Contains(kv.Key)) lines.Add(kv.Key + "=" + kv.Value);
                File.WriteAllLines(Path, lines.ToArray());
                CoopLog.Say("[coop] coop.cfg saved: name=" + Name + " ip=" + HostIp + " port=" + Port);
                return null;
            }
            catch (Exception ex) { CoopLog.Error("coop.cfg save", ex); return ex.Message; }
        }

        protected static bool TryI(string v, out int i) { return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out i); }
        protected static bool TryD(string v, out double d) { return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d); }
    }
}
