using System;
using System.Collections.Generic;
using System.IO;

namespace TwoPointCoop.Mod
{
    public enum Role { Solo, Host, Client }

    /// <summary>Role/ip/port from the settings GUI, overridden by an optional coop.cfg in the game folder
    /// (lines "role=host|client|solo", "ip=1.2.3.4", "port=7777", "allow_untested=1"; '#' starts a comment).
    /// Client reconnects: "retries=5" (attempts after a lost or failed connection; 0 = never retry), "retry_seconds=2"
    /// (first wait, doubled per attempt up to "retry_max_seconds=30"). Host: "load_timeout=300" (seconds a joining client
    /// may take to get its game ready and load the save before it is dropped; counted from the end of the save transfer).
    /// Host over TCP: "upnp=0" stops it asking the router to forward the port. "lan=0": no "games on your network" (neither
    /// answering nor asking). "recent=" is the window's own list of hosts joined before.</summary>
    public static class Settings
    {
        public static Role Role = Role.Solo;
        public static string HostIp = "127.0.0.1";
        public static int Port = 7777;
        public static bool AllowUntestedVersion;
        public static string CfgSource = "(none)";
        // AUTOTEST (test bot, src/Mod/Bot): scenario name from "autotest=<name>" in coop.cfg; empty = bot off.
        public static string AutoTest = "";
        public static string PlayerName = "";
        /// <summary>Lobby password ("password=" in coop.cfg; "" = none). Host: required from joiners. Joining: the host's.</summary>
        public static string Password = "";
        public static int Retries = 5;
        public static float RetrySeconds = 2f, RetryMaxSeconds = 30f;
        public static float LoadTimeoutSeconds = 300f;
        /// <summary>Host over TCP: ask the router to forward the port (UPnP) while hosting. "upnp=0" in coop.cfg turns it off.</summary>
        public static bool Upnp = true;
        /// <summary>"Games on your network": answer when hosting, ask when joining. "lan=0" in coop.cfg turns it off.</summary>
        public static bool Lan = true;
        /// <summary>The last hosts joined over TCP ("recent=" in coop.cfg, written by the window's Save).</summary>
        public static readonly TwoPointCoop.Core.Coop.RecentHosts Recent = new TwoPointCoop.Core.Coop.RecentHosts();
        /// <summary>Key that opens the co-op window ("hotkey=F8" in coop.cfg; any UnityEngine.KeyCode name).</summary>
        public static string Hotkey = "F8";
        /// <summary>Key that drops a ping marker at the cursor ("pingkey=G" in coop.cfg; any KeyCode name, "none" turns it off).</summary>
        public static string PingKey = "G";
        /// <summary>Key that moves the camera to the latest ping of another player ("jumpkey=H" in coop.cfg; any KeyCode name, "none" turns it off).
        /// The standard H gives way to the next free key when the game itself uses H.</summary>
        public static string JumpKey = "H";
        /// <summary>What the window's toggles show ("show_feed", "show_chat", "show_cursors" in coop.cfg, 1 or 0; the window saves them).</summary>
        public static bool ShowFeed = true, ShowChat = true, ShowCursors = true;
        /// <summary>Draw a marker at our own cursor too (cfg "own_cursor=1"; for checking the overlay alignment).</summary>
        public static bool ShowOwnCursor;
        /// <summary>What the player wants the co-op session to be right now (the window and coop.cfg set it; CoopRunner carries it out).
        /// Role above mirrors it for the test bot; HostIp/Port above are only the saved defaults.</summary>
        public static readonly TwoPointCoop.Core.Coop.CoopController Ctl = new TwoPointCoop.Core.Coop.CoopController();

        public static void LoadCfg()
        {
            try
            {
                string path = Path.Combine(Directory.GetCurrentDirectory(), "coop.cfg");
                if (!File.Exists(path)) return;
                CfgSource = path;
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    int h = line.IndexOf('#'); if (h >= 0) line = line.Substring(0, h).Trim();
                    int eq = line.IndexOf('='); if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant(), v = line.Substring(eq + 1).Trim();
                    if (k == "role") { try { Role = (Role)Enum.Parse(typeof(Role), v, true); } catch (Exception) { Log.Write("coop.cfg: bad role '" + v + "'"); } }
                    else if (k == "ip") HostIp = v;
                    else if (k == "port") { int p; if (int.TryParse(v, out p)) Port = p; }
                    else if (k == "autotest") AutoTest = v;
                    else if (k == "name") PlayerName = v;
                    else if (k == "password") Password = v;
                    else if (k == "retries") { int n; if (int.TryParse(v, out n) && n >= 0) Retries = n; }
                    else if (k == "retry_seconds") { float f; if (TryF(v, out f) && f > 0f) RetrySeconds = f; }
                    else if (k == "retry_max_seconds") { float f; if (TryF(v, out f) && f > 0f) RetryMaxSeconds = f; }
                    else if (k == "upnp") Upnp = !(v == "0" || v.ToLowerInvariant() == "false" || v.ToLowerInvariant() == "off");
                    else if (k == "lan") Lan = !(v == "0" || v.ToLowerInvariant() == "false" || v.ToLowerInvariant() == "off");
                    else if (k == "recent") Recent.FromCfg(v, Port);
                    else if (k == "load_timeout") { float f; if (TryF(v, out f) && f >= 10f) LoadTimeoutSeconds = f; }
                    else if (k == "hotkey") { if (v.Length > 0) Hotkey = v; }
                    else if (k == "pingkey") { if (v.Length > 0) PingKey = v; }
                    else if (k == "jumpkey") { if (v.Length > 0) JumpKey = v; }
                    else if (k == "show_feed") ShowFeed = !IsOff(v);
                    else if (k == "show_chat") ShowChat = !IsOff(v);
                    else if (k == "show_cursors") ShowCursors = !IsOff(v);
                    else if (k == "own_cursor") ShowOwnCursor = v == "1" || v.ToLowerInvariant() == "true";
                    else if (k == "allow_untested") AllowUntestedVersion = v == "1" || v.ToLowerInvariant() == "true";
                }
                Log.Write("coop.cfg read from " + path + ": role=" + Role + " ip=" + HostIp + " port=" + Port + " allow_untested=" + AllowUntestedVersion
                    + " retries=" + Retries + " retry_seconds=" + RetrySeconds + " retry_max_seconds=" + RetryMaxSeconds + " load_timeout=" + LoadTimeoutSeconds + " upnp=" + (Upnp ? 1 : 0) + " lan=" + (Lan ? 1 : 0));
            }
            catch (Exception ex) { Log.Error("coop.cfg", ex); }
        }

        /// <summary>Writes name, ip, port, password and the recent hosts back to coop.cfg: lines already there are updated in place (comments and every other
        /// setting stay as they are), missing ones are appended, and a missing file is created. Role is never written: a game
        /// starts solo unless the file says otherwise. Returns an error text or null.</summary>
        public static string Save()
        {
            try
            {
                string path = Path.Combine(Directory.GetCurrentDirectory(), "coop.cfg");
                var values = new Dictionary<string, string> { { "name", PlayerName ?? "" }, { "ip", HostIp ?? "" }, { "port", Port.ToString() }, { "password", Password ?? "" } };
                if (Recent.Items.Count > 0) values["recent"] = Recent.ToCfg();
                values["show_feed"] = ShowFeed ? "1" : "0"; values["show_chat"] = ShowChat ? "1" : "0"; values["show_cursors"] = ShowCursors ? "1" : "0";
                var lines = File.Exists(path) ? new List<string>(File.ReadAllLines(path)) : new List<string>();
                var done = new HashSet<string>();
                for (int i = 0; i < lines.Count; i++)
                {
                    string raw = lines[i];
                    int h = raw.IndexOf('#');
                    string code = h >= 0 ? raw.Substring(0, h) : raw, comment = h >= 0 ? raw.Substring(h) : "";
                    int eq = code.IndexOf('='); if (eq <= 0) continue;
                    string k = code.Substring(0, eq).Trim().ToLowerInvariant();
                    string val;
                    if (!values.TryGetValue(k, out val) || done.Contains(k)) continue;
                    done.Add(k);
                    lines[i] = k + "=" + val + (comment.Length > 0 ? "   " + comment : "");
                }
                foreach (var kv in values) if (!done.Contains(kv.Key)) lines.Add(kv.Key + "=" + kv.Value);
                File.WriteAllLines(path, lines.ToArray());
                CfgSource = path;
                Log.Write("coop.cfg saved: name=" + PlayerName + " ip=" + HostIp + " port=" + Port);
                return null;
            }
            catch (Exception ex) { Log.Error("coop.cfg save", ex); return ex.Message; }
        }

        static bool IsOff(string v) { v = v.ToLowerInvariant(); return v == "0" || v == "false" || v == "off" || v == "no"; }
        static bool TryF(string v, out float f) { return float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f); }

        /// <summary>Wait before reconnect attempt n (1-based): RetrySeconds, doubled each attempt, at most RetryMaxSeconds.</summary>
        public static float RetryDelay(int attempt)
        {
            double d = RetrySeconds * Math.Pow(2, Math.Max(0, attempt - 1));
            return (float)Math.Min(RetryMaxSeconds, d);
        }
    }
}
