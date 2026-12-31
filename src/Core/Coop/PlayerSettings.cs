using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TwoPointCoop.Core.Coop
{
    public enum SettingType { Key, Switch, Number }
    public enum SettingWhen { AtOnce, NextHost, NextSession }

    /// <summary>One setting of the co-op window's Settings part: its coop.cfg key and what players read about it.</summary>
    public sealed class SettingInfo
    {
        public string Key, Label, Help;
        public SettingType Type;
        public SettingWhen When;
        /// <summary>As written to coop.cfg: a key name, "1"/"0", or a whole number.</summary>
        public string Default;
        /// <summary>Numbers: the range the window offers and the size of one click.</summary>
        public int Min, Max, Step = 1;
        /// <summary>Keys: may be switched off ("none").</summary>
        public bool CanBeOff;

        /// <summary>The help sentence, with when a change counts if that is not at once.</summary>
        public string FullHelp
        {
            get { return When == SettingWhen.AtOnce ? Help : Help + (When == SettingWhen.NextHost ? " A change counts from the next time you host." : " A change counts from the next time you host or join."); }
        }
    }

    /// <summary>Every setting players may change in the window, for both games. Test and developer keys are never listed here (a test checks it).</summary>
    public static class PlayerSettings
    {
        public const string WindowKey = "hotkey", PingKey = "pingkey", LookKey = "jumpkey", Upnp = "upnp", Lan = "lan", Retries = "retries", LoadTimeout = "load_timeout", MaxPlayers = "max_players";

        public static readonly SettingInfo[] All =
        {
            new SettingInfo { Key = WindowKey, Label = "Window key", Type = SettingType.Key, Default = "F8", Help = "Opens and closes this window." },
            new SettingInfo { Key = PingKey, Label = "Ping key", Type = SettingType.Key, Default = "G", CanBeOff = true, Help = "Shows everyone the spot under your pointer." },
            new SettingInfo { Key = LookKey, Label = "Look key", Type = SettingType.Key, Default = "H", CanBeOff = true, Help = "Moves your camera to the latest ping of another player." },
            new SettingInfo { Key = Lan, Label = "Show me in \"Games on your network\"", Type = SettingType.Switch, Default = "1", When = SettingWhen.NextSession, Help = "Players on your network find your game without typing an address, and you find theirs." },
            new SettingInfo { Key = Upnp, Label = "Open the port automatically", Type = SettingType.Switch, Default = "1", When = SettingWhen.NextHost, Help = "Asks your router to let friends in over the internet while you host." },
            new SettingInfo { Key = MaxPlayers, Label = "Most players", Type = SettingType.Number, Default = "4", Min = 2, Max = 4, When = SettingWhen.NextHost, Help = "How many can play in a game you host, you included." },
            new SettingInfo { Key = LoadTimeout, Label = "Wait for a slow loader", Type = SettingType.Number, Default = "300", Min = 60, Max = 1800, Step = 60, When = SettingWhen.NextHost, Help = "How long a joining player may take to load after the download before they are dropped." },
            new SettingInfo { Key = Retries, Label = "Reconnect by itself", Type = SettingType.Number, Default = "5", Min = 0, Max = 20, Help = "How often your game tries again after losing the host." },
        };

        public static SettingInfo Find(string key) { foreach (var s in All) if (s.Key == key) return s; return null; }

        /// <summary>A stored value in words ("5 minutes", "on", "Page Up", "off").</summary>
        public static string Show(SettingInfo s, string value)
        {
            value = value ?? "";
            if (s.Type == SettingType.Switch) return value == "1" ? "on" : "off";
            if (s.Type == SettingType.Key) return KeyNames.IsNone(value) ? "off" : KeyNames.Label(value) ?? value;
            double n = Number(s, value);
            if (s.Key == LoadTimeout) return n % 60 == 0 ? Count(n / 60, "minute") : Count(n, "second");
            if (s.Key == Retries) return n == 0 ? "never" : Count(n, "time");
            return n.ToString("0.##", CultureInfo.InvariantCulture);
        }

        static string Count(double n, string what) { return n.ToString("0.##", CultureInfo.InvariantCulture) + " " + what + (n == 1 ? "" : "s"); }

        static double Number(SettingInfo s, string value)
        {
            double n;
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && !double.IsNaN(n) && !double.IsInfinity(n) ? n : double.Parse(s.Default, CultureInfo.InvariantCulture);
        }

        /// <summary>One click up or down: the next whole step, inside the range (a value typed into the file may lie between steps or outside).</summary>
        public static string StepNumber(SettingInfo s, string value, int direction)
        {
            double n = Number(s, value) / s.Step;
            double to = direction > 0 ? Math.Floor(n) + 1 : Math.Ceiling(n) - 1;
            return Math.Max(s.Min, Math.Min(s.Max, to * s.Step)).ToString("0", CultureInfo.InvariantCulture);
        }

        public static bool CanStep(SettingInfo s, string value, int direction) { double n = Number(s, value); return direction > 0 ? n < s.Max : n > s.Min; }
    }

    /// <summary>Keyboard keys by the names both of Unity's input systems use ("Alpha1" and "Digit1" are the same key).</summary>
    public static class KeyNames
    {
        static readonly string[] Signs = { "Minus", "Equals", "LeftBracket", "RightBracket", "Semicolon", "Quote", "Comma", "Period", "Slash", "Backslash", "Backquote" };
        const string SignChars = "-=[];',./\\`";
        static readonly string[] Others = { "Insert", "Delete", "Home", "End", "PageUp", "PageDown" }, OtherLabels = { "Insert", "Delete", "Home", "End", "Page Up", "Page Down" };

        public static bool IsNone(string name) { return string.IsNullOrEmpty(name) || name.Equals("none", StringComparison.OrdinalIgnoreCase); }

        /// <summary>What players read for a key ("1", "Numpad 1", "Page Up"), or null for a key that cannot be chosen (Shift, Enter, Tab, Esc...).</summary>
        public static string Label(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string n = name.ToLowerInvariant();
            if (n.Length == 1) return n[0] >= 'a' && n[0] <= 'z' || n[0] >= '0' && n[0] <= '9' ? n.ToUpperInvariant() : null;
            foreach (string p in new[] { "alpha", "digit" }) if (Digit(n, p)) return n.Substring(5);
            foreach (string p in new[] { "keypad", "numpad" }) if (Digit(n, p)) return "Numpad " + n.Substring(6);
            int f;
            if (n[0] == 'f' && n.Length <= 3 && n[1] != '0' && int.TryParse(n.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out f) && f >= 1 && f <= 12) return "F" + f;
            for (int i = 0; i < Signs.Length; i++) if (Signs[i].ToLowerInvariant() == n) return SignChars[i].ToString();
            for (int i = 0; i < Others.Length; i++) if (Others[i].ToLowerInvariant() == n) return OtherLabels[i];
            return null;
        }

        static bool Digit(string n, string prefix) { return n.Length == prefix.Length + 1 && n.StartsWith(prefix, StringComparison.Ordinal) && n[n.Length - 1] >= '0' && n[n.Length - 1] <= '9'; }

        /// <summary>The window key also works while a text is typed, so it must be a key that types and edits nothing.</summary>
        public static bool FitsWindow(string name)
        {
            string l = Label(name);
            return l != null && (l.Length > 1 && l[0] == 'F' || l == "Insert" || l == "Page Up" || l == "Page Down");
        }

        public static bool Same(string a, string b) { return !IsNone(a) && !IsNone(b) && string.Equals(Label(a) ?? a, Label(b) ?? b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>Every key that can be chosen, by its Input System name (a game without key events asks them one by one).</summary>
        public static List<string> InputSystem()
        {
            var l = new List<string>();
            for (char c = 'A'; c <= 'Z'; c++) l.Add(c.ToString());
            for (int i = 0; i <= 9; i++) { l.Add("Digit" + i); l.Add("Numpad" + i); }
            for (int i = 1; i <= 12; i++) l.Add("F" + i);
            l.AddRange(Signs); l.AddRange(Others);
            return l;
        }
    }

    /// <summary>What keys are taken, asked when the player presses one.</summary>
    public sealed class KeysInUse
    {
        /// <summary>Names of the keys the game's own controls use; empty = they could not be read.</summary>
        public ICollection<string> Game = new List<string>();
        /// <summary>Co-op's own chat key ("" = none).</summary>
        public string Chat = "";
    }

    /// <summary>The Settings part of the window: open or closed, the key being chosen, refusals. The window draws Rows and forwards clicks; a
    /// game gives it how to read, apply and save a value. While Capturing the next key press belongs to it: the window must keep it from the
    /// game, and call Cancel whenever it closes, a session starts or ends, or drawing fails.</summary>
    public sealed class SettingsPanel
    {
        public const double CaptureSeconds = 15;
        readonly List<SettingInfo> _rows = new List<SettingInfo>();
        readonly Func<string, string> _read; readonly Action<string, string> _apply; readonly Func<string> _save; readonly Func<KeysInUse> _keys;
        double _until;

        /// <param name="rows">coop.cfg keys this game has, of PlayerSettings.All</param>
        /// <param name="read">the value in use now</param>
        /// <param name="apply">takes a new value over (and remembers it for the next save)</param>
        /// <param name="save">writes coop.cfg; an error text or null</param>
        public SettingsPanel(ICollection<string> rows, Func<string, string> read, Action<string, string> apply, Func<string> save, Func<KeysInUse> keys)
        {
            foreach (var s in PlayerSettings.All) if (rows.Contains(s.Key)) _rows.Add(s);
            _read = read; _apply = apply; _save = save; _keys = keys;
        }

        public IList<SettingInfo> Rows { get { return _rows; } }
        public bool Open { get; private set; }
        /// <summary>The key setting that waits for a key press, or null.</summary>
        public SettingInfo Capturing { get; private set; }
        /// <summary>What to say under a row: why a key was refused.</summary>
        public string Note { get; private set; }
        public string NoteKey { get; private set; }
        public string SaveError { get; private set; }

        public void SetOpen(bool open) { Open = open; Cancel(); SaveError = null; }

        /// <summary>Stops waiting for a key.</summary>
        public void Cancel() { Capturing = null; Note = NoteKey = null; }

        public void Tick(double now) { if (Capturing != null && now >= _until) Cancel(); }

        public string Value(SettingInfo s) { return PlayerSettings.Show(s, _read(s.Key)); }
        public bool IsOff(SettingInfo s) { return s.Type == SettingType.Key ? KeyNames.IsNone(_read(s.Key)) : _read(s.Key) != "1"; }
        public bool CanStep(SettingInfo s, int direction) { return PlayerSettings.CanStep(s, _read(s.Key), direction); }

        public void Flip(SettingInfo s) { Cancel(); Set(s, _read(s.Key) == "1" ? "0" : "1"); }
        public void Step(SettingInfo s, int direction) { Cancel(); if (CanStep(s, direction)) Set(s, PlayerSettings.StepNumber(s, _read(s.Key), direction)); }
        public void SwitchOff(SettingInfo s) { Cancel(); if (s.CanBeOff) Set(s, "none"); }

        /// <summary>Click on a key's button: wait for a key, or stop waiting when it already does.</summary>
        public void Choose(SettingInfo s, double now)
        {
            bool stop = Capturing == s;
            Cancel();
            if (!stop && Open && s.Type == SettingType.Key) { Capturing = s; _until = now + CaptureSeconds; }
        }

        /// <summary>A key went down while Capturing. A key that cannot be used is refused with a note and the wait goes on.</summary>
        public void Press(string name, double now)
        {
            var s = Capturing;
            if (s == null) return;
            string why = Refuse(s, name);
            if (why != null) { Note = why; NoteKey = s.Key; _until = now + CaptureSeconds; return; }
            Cancel();
            if (!KeyNames.Same(name, _read(s.Key))) Set(s, name);
        }

        /// <summary>Everything as after a fresh install.</summary>
        public void Standard()
        {
            Cancel();
            foreach (var s in _rows) if (!string.Equals(_read(s.Key), s.Default, StringComparison.OrdinalIgnoreCase)) _apply(s.Key, s.Default);
            SaveError = _save();
        }

        void Set(SettingInfo s, string value) { _apply(s.Key, value); SaveError = _save(); }

        string Refuse(SettingInfo s, string name)
        {
            string label = KeyNames.Label(name);
            if (label == null) return "That key cannot be used. Press a letter, a number or a function key.";
            if (KeyNames.Same(name, _read(s.Key))) return null;   // the key it has already
            if (s.Key == PlayerSettings.WindowKey && !KeyNames.FitsWindow(name)) return "The window key can be F1 to F12, Insert, Page Up or Page Down.";
            foreach (var o in _rows)
                if (o != s && o.Type == SettingType.Key && KeyNames.Same(name, _read(o.Key))) return label + " is already the " + char.ToLowerInvariant(o.Label[0]) + o.Label.Substring(1) + ". Press another key.";
            var used = _keys() ?? new KeysInUse();
            if (KeyNames.Same(name, used.Chat)) return label + " opens the chat. Press another key.";
            foreach (string g in used.Game) if (KeyNames.Same(name, g)) return "The game itself uses " + label + ". Press another key.";
            return null;
        }
    }

    /// <summary>Changing values in the text of coop.cfg.</summary>
    public static class CfgText
    {
        /// <summary>The password on a "password=" line, from what stands after the "=". A # belongs to the password ("a#b"), but a # after
        /// a space starts a comment, as it always did in these files. A password that has " #" itself is written in quotes (Quoted).</summary>
        public static string ReadPassword(string afterEquals)
        {
            string s = (afterEquals ?? "").Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"' && NeedsQuotes(s.Substring(1, s.Length - 2))) return s.Substring(1, s.Length - 2);
            int c = CommentAt(afterEquals ?? "");
            return c < 0 ? s : afterEquals.Substring(0, c).Trim();
        }

        static string Quoted(string password) { return NeedsQuotes(password) ? "\"" + password + "\"" : password; }
        static bool NeedsQuotes(string p) { return CommentAt(p) >= 0 || p.Length >= 2 && p[0] == '"' && p[p.Length - 1] == '"'; }
        static int CommentAt(string s) { for (int i = 1; i < s.Length; i++) if (s[i] == '#' && char.IsWhiteSpace(s[i - 1])) return i; return -1; }

        /// <summary>The lines with these values: a line that is there is changed in place and keeps its comment, comments and every other
        /// setting stay as they are, a missing one is added at the end. A key that stands there twice is changed twice: the reader takes the
        /// last. <paramref name="noComment"/>: the password key (ReadPassword); a comment on its line is not kept.</summary>
        public static List<string> Update(IEnumerable<string> lines, IEnumerable<KeyValuePair<string, string>> values, string noComment = null)
        {
            var want = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in values) want[kv.Key] = kv.Key == noComment ? Quoted(OneLine(kv.Value).Trim()) : OneLine(kv.Value).Replace("#", "");   // a # starts a comment: it would cut the value off and add one more comment on every save
            var res = new List<string>(); var done = new HashSet<string>();
            foreach (string raw in lines)
            {
                int h = raw.IndexOf('#');
                string code = h >= 0 ? raw.Substring(0, h) : raw, comment = h >= 0 ? raw.Substring(h) : "";
                int eq = code.IndexOf('=');
                string k = eq <= 0 ? "" : code.Substring(0, eq).Trim().ToLowerInvariant(), val;
                if (k.Length == 0 || !want.TryGetValue(k, out val)) { res.Add(raw); continue; }
                done.Add(k);
                res.Add(k + "=" + val + (comment.Length > 0 && k != noComment ? "   " + comment : ""));
            }
            foreach (var kv in values) if (done.Add(kv.Key)) res.Add(kv.Key + "=" + want[kv.Key]);
            return res;
        }

        static string OneLine(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "") if (c != '\r' && c != '\n') sb.Append(c);
            return sb.ToString();
        }
    }
}
