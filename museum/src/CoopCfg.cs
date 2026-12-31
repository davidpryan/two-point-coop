using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    public enum CfgRole { Solo, Host, Client }

    /// <summary>coop.cfg next to TPM.exe, same format as the Hospital test copies (docs/TESTING.md). Every key is optional;
    /// a missing file means the game starts solo (vanilla) and the co-op window (F8) hosts or joins at runtime.
    ///
    ///   role=host|client|solo   start hosting / joining at boot (solo = wait for the window)
    ///   ip=127.0.0.1            host address for role=client and the window's default
    ///   port=7787               7777 is the Hospital/Kingmaker test default; Museum keeps apart
    ///   name=A                  player name shown to the others
    ///   retries=5               client: reconnect attempts after a lost link (0 = never)
    ///   retry_seconds=2         client: first wait, doubled per attempt ...
    ///   retry_max_seconds=30    ... up to this
    ///   load_timeout=300        host: seconds a joining client may take to load the save
    ///   max_players=4           host + clients (2..4)
    ///   password=               host: joining players must type it (empty = none); client: the host's password
    ///   lan=1                   answer and look for games on the local network (0 = off; never during autotest)
    ///   recent=                 hosts joined before (the window writes this)
    ///   show_feed=1             the "who did what" list
    ///   show_chat=1             chat
    ///   show_cursors=1          other players' names at their pointer, and arrows at the screen edge
    ///   pingkey=G               ping the spot under the pointer (a letter or key name, or none)
    ///   jumpkey=H               look at the newest ping of another player (or none)
    ///   hotkey=F8               opens the co-op window (F1..F12)
    ///   help_seen=1             this player knows how co-op works (the window writes this)
    ///   ui=1                    0 = no IMGUI window (hotkeys and log only)
    ///   allow_other_version=0   1 = accept a peer with a different mod version
    ///   steam=1                 0 = the mod never calls Steam (no invites or lobbies; TCP only). For two copies on one account
    ///   upnp=1                  host over TCP: ask the router to forward the port while hosting (0 = off; never during autotest)
    ///
    /// Test keys (museum/AUTOTEST.md):
    ///   autotest=<scenario>     run a scripted scenario (Testing/Bot.cs); log in BepInEx\coop-autotest.log
    ///   mute=1                  all game audio off (AudioListener); default on when autotest is set
    ///   skip_patches=A,B        patch classes not to apply (names as in the log; the TPMCOOP_SKIP environment variable adds more)
    ///   only_patches=A,B        apply only these patch classes (the frame pump always), for bisecting a crash
    ///   trace_hits=1            log the first call of every patched method (finds the hook running when the process dies)
    ///
    /// The window writes name, ip, port, password, recent, the show_ switches and what its Settings changed (Core PlayerSettings) back (Save): known lines are updated in place, comments and other keys stay.
    /// Role is never written, so a game only starts in co-op when the player put role= there by hand.</summary>
    public sealed class CoopCfg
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
        public bool Upnp = true;
        public bool Steam = true;
        public string Password = "";
        public bool Lan = true;
        public readonly RecentHosts Recent = new RecentHosts();
        public bool ShowFeed = true, ShowChat = true, ShowCursors = true;
        public string PingKey = "G", JumpKey = "H";
        /// <summary>The player named the key in coop.cfg: it stays, even when the game uses it too.</summary>
        public bool PingKeyChosen, JumpKeyChosen;
        /// <summary>This player pressed "Got it" in the first-time help, or has hosted or joined.</summary>
        public bool HelpSeen;
        /// <summary>What the window's Settings changed since the start: only these keys are added to the file by Save.</summary>
        readonly Dictionary<string, string> _changed = new Dictionary<string, string>();
        public string Path = "";
        public string Autotest = "";
        public bool Mute;
        public bool TraceHits;
        public readonly HashSet<string> SkipPatches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> OnlyPatches;

        /// <summary>skip_patches / only_patches / TPMCOOP_SKIP.</summary>
        public bool WantsPatch(string cls)
        {
            if (SkipPatches.Contains(cls)) return false;
            return OnlyPatches == null || OnlyPatches.Contains(cls);
        }

        static string Num(double v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }

        /// <summary>A setting of the window's Settings part, as coop.cfg has it.</summary>
        public string Get(string key)
        {
            switch (key)
            {
                case PlayerSettings.WindowKey: return Hotkey;
                case PlayerSettings.PingKey: return PingKey;
                case PlayerSettings.LookKey: return JumpKey;
                case PlayerSettings.Upnp: return Upnp ? "1" : "0";
                case PlayerSettings.Lan: return Lan ? "1" : "0";
                case PlayerSettings.Retries: return Num(Retries);
                case PlayerSettings.LoadTimeout: return Num(LoadTimeoutSeconds);
                case PlayerSettings.MaxPlayers: return Num(MaxPlayers);
                default: return "";
            }
        }

        public void Set(string key, string value) { Take(key, value); _changed[key] = value; }

        /// <summary>One line of coop.cfg that the window can change too.</summary>
        void Take(string key, string v)
        {
            int i; double d;
            switch (key)
            {
                case PlayerSettings.Retries: if (TryI(v, out i) && i >= 0) Retries = i; break;
                case PlayerSettings.LoadTimeout: if (TryD(v, out d) && d >= 10) LoadTimeoutSeconds = d; break;
                case PlayerSettings.MaxPlayers: if (TryI(v, out i)) MaxPlayers = Math.Max(2, Math.Min(4, i)); break;
                case PlayerSettings.WindowKey: if (v.Length > 0) Hotkey = v; break;
                case PlayerSettings.Upnp: Upnp = Flag(v); break;
                case PlayerSettings.Lan: Lan = Flag(v); break;
                case PlayerSettings.PingKey: if (v.Length > 0) { PingKey = v; PingKeyChosen = !v.Equals("G", StringComparison.OrdinalIgnoreCase); } break;
                case PlayerSettings.LookKey: if (v.Length > 0) { JumpKey = v; JumpKeyChosen = !v.Equals("H", StringComparison.OrdinalIgnoreCase); } break;
            }
        }

        static void AddList(ICollection<string> to, string v)
        {
            if (string.IsNullOrEmpty(v)) return;
            foreach (var w in v.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)) to.Add(w.Trim());
        }

        /// <summary>What the player wants the session to be right now (window, hotkeys and coop.cfg role set it; Runner carries it out).</summary>
        public static readonly CoopController Ctl = new CoopController();
        public static CoopCfg Current { get; private set; }

        public static CoopCfg Load(string path, Action<string> log)
        {
            var c = new CoopCfg { Path = path };
            Current = c;
            try { AddList(c.SkipPatches, Environment.GetEnvironmentVariable("TPMCOOP_SKIP")); } catch (Exception) { }
            if (!File.Exists(path)) { log("no " + path + ": solo until the co-op window (" + c.Hotkey + ") hosts or joins"); return c; }
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                int at = line.IndexOf('=');
                bool secret = at > 0 && line.Substring(0, at).Trim().Equals("password", StringComparison.OrdinalIgnoreCase);
                if (secret) { kv["password"] = CfgText.ReadPassword(line.Substring(at + 1)); continue; }   // "a#b" is a password, " # note" a comment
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
            foreach (var s in PlayerSettings.All) if (kv.TryGetValue(s.Key, out v)) c.Take(s.Key, v);
            if (kv.TryGetValue("help_seen", out v)) c.HelpSeen = Flag(v);
            if (kv.TryGetValue("retry_seconds", out v) && TryD(v, out d) && d > 0) c.RetrySeconds = d;
            if (kv.TryGetValue("retry_max_seconds", out v) && TryD(v, out d) && d > 0) c.RetryMaxSeconds = d;
            if (kv.TryGetValue("ui", out v)) c.Ui = !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase));
            if (kv.TryGetValue("allow_other_version", out v)) c.AllowOtherVersion = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
            if (kv.TryGetValue("steam", out v)) c.Steam = Flag(v);
            if (kv.TryGetValue("password", out v)) c.Password = v;
            if (kv.TryGetValue("recent", out v)) c.Recent.FromCfg(v, c.Port);
            if (kv.TryGetValue("show_feed", out v)) c.ShowFeed = Flag(v);
            if (kv.TryGetValue("show_chat", out v)) c.ShowChat = Flag(v);
            if (kv.TryGetValue("show_cursors", out v)) c.ShowCursors = Flag(v);
            if (kv.TryGetValue("digest_counts", out v)) DigestCounts.Enabled = !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase));
            if (kv.TryGetValue("digest_slow", out v)) DigestCounts.Slow = !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase));
            if (kv.TryGetValue("autotest", out v)) c.Autotest = v;
            c.Mute = c.Autotest.Length > 0;
            if (kv.TryGetValue("mute", out v)) c.Mute = Flag(v);
            if (kv.TryGetValue("trace_hits", out v)) c.TraceHits = Flag(v);
            if (kv.TryGetValue("skip_patches", out v)) AddList(c.SkipPatches, v);
            if (kv.TryGetValue("only_patches", out v) && v.Trim().Length > 0) { c.OnlyPatches = new HashSet<string>(StringComparer.OrdinalIgnoreCase); AddList(c.OnlyPatches, v); }
            if (c.Autotest.Length > 0 || c.Mute || c.TraceHits || c.SkipPatches.Count > 0 || c.OnlyPatches != null)
                log("coop.cfg test keys: autotest=" + c.Autotest + " mute=" + (c.Mute ? 1 : 0) + " trace_hits=" + (c.TraceHits ? 1 : 0)
                    + " skip_patches=" + string.Join(",", new List<string>(c.SkipPatches).ToArray())
                    + (c.OnlyPatches != null ? " only_patches=" + string.Join(",", new List<string>(c.OnlyPatches).ToArray()) : ""));
            log("coop.cfg: role=" + c.Role + " ip=" + c.HostIp + " port=" + c.Port + " name=" + c.Name + " retries=" + c.Retries
                + " retry_seconds=" + c.RetrySeconds + " retry_max_seconds=" + c.RetryMaxSeconds + " load_timeout=" + c.LoadTimeoutSeconds
                + " max_players=" + c.MaxPlayers + " hotkey=" + c.Hotkey + " ui=" + (c.Ui ? 1 : 0) + " upnp=" + (c.Upnp ? 1 : 0) + " steam=" + (c.Steam ? 1 : 0)
                + " lan=" + (c.Lan ? 1 : 0) + " password=" + (c.Password.Length > 0 ? "set" : "none"));
            return c;
        }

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

        /// <summary>Writes what the window changes back to coop.cfg (lines updated in place, missing ones appended, file created if
        /// needed). Returns an error text or null.</summary>
        public string Save()
        {
            try
            {
                var values = new Dictionary<string, string>
                {
                    { "name", Name ?? "" }, { "ip", HostIp ?? "" }, { "port", Port.ToString(CultureInfo.InvariantCulture) },
                    { "password", OneLine(Password) }, 
                    { "show_feed", ShowFeed ? "1" : "0" }, { "show_chat", ShowChat ? "1" : "0" }, { "show_cursors", ShowCursors ? "1" : "0" },
                };
                if (Recent.Items.Count > 0) values["recent"] = Recent.ToCfg();
                if (Autotest.Length == 0)   // a test run writes only what it always wrote
                {
                    if (HelpSeen) values["help_seen"] = "1";
                    foreach (var kv in _changed) values[kv.Key] = kv.Value;
                }
                var lines = CfgText.Update(File.Exists(Path) ? File.ReadAllLines(Path) : new string[0], values, "password");
                File.WriteAllLines(Path, lines.ToArray());
                CoopPlugin.Say("[coop] coop.cfg saved: name=" + Name + " ip=" + HostIp + " port=" + Port);
                return null;
            }
            catch (Exception ex) { CoopPlugin.Error("coop.cfg save", ex); return ex.Message; }
        }

        static string OneLine(string s) { return (s ?? "").Replace("\r", "").Replace("\n", "").Trim(); }
        static bool Flag(string v) { return v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("on", StringComparison.OrdinalIgnoreCase); }
        static bool TryI(string v, out int i) { return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out i); }
        static bool TryD(string v, out double d) { return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d); }
    }
}
