using System;
using System.Collections.Generic;
using System.IO;

namespace TwoPointCoop.Mod
{
    public enum Role { Solo, Host, Client }

    /// <summary>Role/ip/port from the settings GUI, overridden by an optional coop.cfg in the game folder
    /// (lines "role=host|client|solo", "ip=1.2.3.4", "port=7777", "allow_untested=1"; '#' starts a comment).</summary>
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
                    else if (k == "allow_untested") AllowUntestedVersion = v == "1" || v.ToLowerInvariant() == "true";
                }
                Log.Write("coop.cfg read from " + path + ": role=" + Role + " ip=" + HostIp + " port=" + Port + " allow_untested=" + AllowUntestedVersion);
            }
            catch (Exception ex) { Log.Error("coop.cfg", ex); }
        }
    }
}
