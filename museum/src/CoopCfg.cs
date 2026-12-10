using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace TpmCoop
{
    public enum CfgRole { Solo, Host, Client }

    /// <summary>coop.cfg next to TPM.exe, same format as the Hospital test copies (docs/TESTING.md):
    /// role=host|client|solo, ip=127.0.0.1, port=7787, name=A. Missing file = solo (the game stays vanilla).</summary>
    public sealed class CoopCfg
    {
        public CfgRole Role = CfgRole.Solo;
        public string HostIp = "127.0.0.1";
        public int Port = 7787;   // 7777 is the Hospital/Kingmaker test default; keep Museum apart
        public string Name = "";

        public static CoopCfg Load(string path, Action<string> log)
        {
            var c = new CoopCfg();
            if (!File.Exists(path)) { log("no " + path + ": solo"); return c; }
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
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
                    case "client": c.Role = CfgRole.Client; break;
                    default: c.Role = CfgRole.Solo; break;
                }
            }
            if (kv.TryGetValue("ip", out v) && v.Length > 0) c.HostIp = v;
            int p;
            if (kv.TryGetValue("port", out v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out p) && p > 0 && p < 65536) c.Port = p;
            if (kv.TryGetValue("name", out v)) c.Name = v;
            log("coop.cfg: role=" + c.Role + " ip=" + c.HostIp + " port=" + c.Port + " name=" + c.Name);
            return c;
        }
    }
}
