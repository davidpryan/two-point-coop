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
    /// may take to get its game ready and load the save before it is dropped).</summary>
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
        public static int Retries = 5;
        public static float RetrySeconds = 2f, RetryMaxSeconds = 30f;
        public static float LoadTimeoutSeconds = 300f;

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
                    else if (k == "retries") { int n; if (int.TryParse(v, out n) && n >= 0) Retries = n; }
                    else if (k == "retry_seconds") { float f; if (TryF(v, out f) && f > 0f) RetrySeconds = f; }
                    else if (k == "retry_max_seconds") { float f; if (TryF(v, out f) && f > 0f) RetryMaxSeconds = f; }
                    else if (k == "load_timeout") { float f; if (TryF(v, out f) && f >= 10f) LoadTimeoutSeconds = f; }
                    else if (k == "allow_untested") AllowUntestedVersion = v == "1" || v.ToLowerInvariant() == "true";
                }
                Log.Write("coop.cfg read from " + path + ": role=" + Role + " ip=" + HostIp + " port=" + Port + " allow_untested=" + AllowUntestedVersion
                    + " retries=" + Retries + " retry_seconds=" + RetrySeconds + " retry_max_seconds=" + RetryMaxSeconds + " load_timeout=" + LoadTimeoutSeconds);
            }
            catch (Exception ex) { Log.Error("coop.cfg", ex); }
        }

        static bool TryF(string v, out float f) { return float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f); }

        /// <summary>Wait before reconnect attempt n (1-based): RetrySeconds, doubled each attempt, at most RetryMaxSeconds.</summary>
        public static float RetryDelay(int attempt)
        {
            double d = RetrySeconds * Math.Pow(2, Math.Max(0, attempt - 1));
            return (float)Math.Min(RetryMaxSeconds, d);
        }
    }
}
