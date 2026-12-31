using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>
    /// Finds the host's address in what a player types or pastes into the Join box: a bare address ("192.168.1.20",
    /// "100.64.0.5:7780", "[2001:db8::5]:7777", "myhost.example"), or a line somebody sent that holds one ("Players can join at
    /// 203.0.113.7:7777.", quoted, "203.0.113.7 port 7777"). Anything else is refused with a text that says what to do.
    /// </summary>
    public static class AddressParser
    {
        /// <summary>Longest text looked at: nobody pastes a page into the box on purpose.</summary>
        public const int MaxText = 500;
        const string Example = "like 192.168.1.20 or 203.0.113.7:7777";
        const string NotAnAddress = "That does not look like an address. Ask the host for the one shown in their co-op window (" + Example + ").";
        const string BadPort = "Port must be a number from 1 to 65535.";

        enum Found { No, Yes, PortWrong }

        public static bool TryParse(string text, int defaultPort, out string host, out int port, out string error)
        {
            host = ""; port = defaultPort; error = null;
            string t = (text ?? "").Trim();
            if (t.Length == 0) { error = "Type or paste the host's address (" + Example + ")."; return false; }
            if (t.Length > MaxText) { error = "That is too much text. Paste only the host's address (" + Example + ")."; return false; }
            // "203.0.113.7 : 7777"
            t = Regex.Replace(t, @"(\d+\.\d+\.\d+\.\d+|\])\s*:\s*(\d+)(?![\d.:])", "$1:$2");
            string[] words = t.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            string h; int p; bool hasPort;
            if (words.Length == 1)
            {
                switch (Word(words[0], true, out h, out p, out hasPort))
                {
                    case Found.PortWrong: error = BadPort; return false;
                    case Found.No: error = NotAnAddress; return false;
                }
                host = h;
                if (hasPort) port = p;
            }
            else
            {
                // a sentence: only what cannot be an ordinary word counts, and there must be exactly one address in it
                bool portWrong = false, gotPort = false; int count = 0;
                foreach (string w in words)
                {
                    var f = Word(w, false, out h, out p, out hasPort);
                    if (f == Found.PortWrong) portWrong = true;
                    if (f != Found.Yes) continue;
                    if (count > 0 && string.Equals(h, host, StringComparison.OrdinalIgnoreCase) && (!hasPort || !gotPort || p == port)) { if (hasPort) { port = p; gotPort = true; } continue; }
                    count++; host = h;
                    if (hasPort) { port = p; gotPort = true; }
                }
                if (count > 1) { host = ""; port = defaultPort; error = "There is more than one address in that text. Keep only the one you want to join."; return false; }
                if (count == 0) { error = portWrong ? BadPort : NotAnAddress; return false; }
                if (!gotPort)
                {
                    var m = Regex.Match(t, @"\bport\b\W{0,3}(?:is\s+)?(\d+)", RegexOptions.IgnoreCase);
                    if (m.Success)
                    {
                        if (!ParsePort(m.Groups[1].Value, out p)) { host = ""; error = BadPort; return false; }
                        port = p;
                    }
                }
            }
            if (!CoopController.ValidPort(port)) { host = ""; error = BadPort; return false; }
            return true;
        }

        static bool ParsePort(string s, out int p)
        {
            return int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out p) && CoopController.ValidPort(p);
        }

        /// <summary>One word as an address. alone: it is all the player typed, so a plain computer name counts too.</summary>
        static Found Word(string w, bool alone, out string host, out int port, out bool hasPort)
        {
            host = ""; port = 0; hasPort = false;
            // quotes, brackets and the punctuation of a sentence around it; '[' and ']' belong to an IPv6 address
            w = w.Trim('"', '\'', '`', '<', '>', '(', ')', '{', '}', '*', ',', ';', '!', '?', '\u201c', '\u201d', '\u2018', '\u2019', '\u00ab', '\u00bb', '\u200b', '\ufeff').TrimEnd('.', ',', ';', '!', '?', '"', '\'', ')');
            int scheme = w.IndexOf("://", StringComparison.Ordinal);
            if (scheme > 0) { w = w.Substring(scheme + 3); int slash = w.IndexOfAny(new[] { '/', '?', '#' }); if (slash >= 0) w = w.Substring(0, slash); }
            if (w.Length == 0) return Found.No;
            string portText = null;
            IPAddress v6;
            if (w[0] == '[')   // [::1]:7777
            {
                int close = w.IndexOf(']');
                if (close < 0 || !IsV6(w.Substring(1, close - 1), out v6)) return Found.No;
                host = w.Substring(1, close - 1);
                string rest = w.Substring(close + 1);
                if (rest.Length > 0) { if (rest[0] != ':') return Found.No; portText = rest.Substring(1); }
            }
            else
            {
                int colon = w.LastIndexOf(':');
                if (colon >= 0 && w.IndexOf(':') != colon)   // several colons and no brackets: a bare IPv6 address, no port
                {
                    if (!IsV6(w, out v6)) return Found.No;
                    host = w;
                    return Found.Yes;
                }
                if (colon >= 0) { host = w.Substring(0, colon); portText = w.Substring(colon + 1); }
                else host = w;
                bool number = IsV4(host), name = !number && IsName(host);
                if (!number && !name) return Found.No;
                if (!alone && name)
                {
                    // "at:", "e.g", "3.Then": in a sentence a name needs a port, or at least two dots and a real ending ("me.duckdns.org")
                    int p0;
                    bool named = portText != null ? ParsePort(portText, out p0) : host.Split('.').Length >= 3 && char.IsLetter(host[host.Length - 1]) && host.Length - host.LastIndexOf('.') > 2;
                    if (!named) return Found.No;
                }
            }
            if (portText == null) return Found.Yes;
            hasPort = ParsePort(portText, out port);
            return hasPort ? Found.Yes : Found.PortWrong;
        }

        /// <summary>Four numbers, and one a computer can have (not 0.0.0.0, not a broadcast or multicast address). "1.2" or "7777" is no address, whatever IPAddress makes of it.</summary>
        static bool IsV4(string s)
        {
            string[] q = s.Split('.');
            if (q.Length != 4) return false;
            int first = 0;
            for (int i = 0; i < 4; i++)
            {
                int n;
                if (q[i].Length > 3 || !int.TryParse(q[i], NumberStyles.None, CultureInfo.InvariantCulture, out n) || n > 255) return false;
                if (q[i].Length > 1 && q[i][0] == '0') return false;   // "010" is read as 8 by some systems
                if (i == 0) first = n;
            }
            return first != 0 && first < 224;
        }

        static bool IsV6(string s, out IPAddress a)
        {
            return IPAddress.TryParse(s, out a) && a.AddressFamily == AddressFamily.InterNetworkV6 && ConnectHelp.KindOf(a) != AddressKind.Unknown;
        }

        /// <summary>A computer or internet name: letters, digits, '-', '_' and single dots, with a letter in it.</summary>
        static bool IsName(string s)
        {
            if (s.Length == 0 || s.Length > 253) return false;
            bool letter = false;
            foreach (string part in s.Split('.'))
            {
                if (part.Length == 0 || part.Length > 63 || part[0] == '-' || part[part.Length - 1] == '-') return false;
                foreach (char c in part)
                {
                    if (char.IsLetter(c)) letter = true;
                    else if (!((c >= '0' && c <= '9') || c == '-' || c == '_')) return false;
                }
            }
            return letter;
        }
    }

    /// <summary>The last few addresses this player joined, newest first: one-click buttons, one line in coop.cfg. Never a password.</summary>
    public sealed class RecentHosts
    {
        public const int Max = 5;
        readonly List<string> _list = new List<string>();

        /// <summary>"192.168.1.20:7777", newest first.</summary>
        public IList<string> Items { get { return _list; } }

        /// <summary>A join that worked. True when the list changed.</summary>
        public bool Add(string host, int port)
        {
            string h, err; int p;
            string item = ConnectHelp.Join((host ?? "").Trim(), port);
            if (!AddressParser.TryParse(item, port, out h, out p, out err)) return false;
            if (_list.Count > 0 && Same(_list[0], item)) return false;
            _list.RemoveAll(x => Same(x, item));
            _list.Insert(0, item);
            if (_list.Count > Max) _list.RemoveRange(Max, _list.Count - Max);
            return true;
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>The coop.cfg value ("a:7777, b:7777").</summary>
        public string ToCfg() { return string.Join(", ", _list.ToArray()); }

        /// <summary>Reads the coop.cfg value; entries that are no address are left out.</summary>
        public void FromCfg(string value, int defaultPort)
        {
            _list.Clear();
            foreach (string part in (value ?? "").Split(','))
            {
                string h, err; int p;
                if (_list.Count >= Max || part.Trim().Length == 0 || !AddressParser.TryParse(part, defaultPort, out h, out p, out err)) continue;
                string item = ConnectHelp.Join(h, p);
                if (!_list.Exists(x => Same(x, item))) _list.Add(item);
            }
        }
    }
}
