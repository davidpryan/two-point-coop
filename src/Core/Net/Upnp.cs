// Automatic port forwarding for the TCP host (UPnP IGD), and what the host's public address says about reaching it.
//
// A player who hosts over plain TCP must be reachable from the internet: friends connect to the host's public address,
// and the host's router must pass that port to the host's computer. Most home routers allow a program on the network to
// ask for that itself (UPnP "Internet Gateway Device"); UpnpMapper does that when hosting starts, keeps the mapping alive
// while hosting, and removes it when hosting stops. It also asks the router for its public (WAN) address:
//   - a public address: friends join with it ("Players can join at 203.0.113.7:7777");
//   - a private one (10.x, 172.16-31.x, 192.168.x): a second router in front of this one (double NAT), the mapping alone is not enough;
//   - 100.64.0.0/10: the line is behind the provider's carrier-grade NAT, no forward can work; Steam (relayed) or a VPN such as
//     Tailscale or ZeroTier is the way.
// Everything runs on a background thread and never blocks or fails hosting; the result is a line for the window and the log.
// Game-free: discovery, the HTTP calls and the parsing are plain sockets and strings (tests/UpnpTest.cs runs a fake router).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TwoPointCoop.Core.Net
{
    public enum UpnpState { Off, Working, Mapped, NoRouter, Failed, Removed }

    /// <summary>What kind of address the router says it has on the internet side.</summary>
    public enum WanKind { Unknown, Public, Private, Cgnat }

    public static class UpnpText
    {
        public const string Ssdp = "239.255.255.250";
        public const int SsdpPort = 1900;
        public static readonly string[] SearchTargets =
        {
            "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
            "urn:schemas-upnp-org:device:InternetGatewayDevice:2",
            "urn:schemas-upnp-org:service:WANIPConnection:1",
        };

        public static string Search(string st)
        {
            return "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: " + st + "\r\n\r\n";
        }

        /// <summary>The LOCATION header of an SSDP answer, or null.</summary>
        public static string Location(string answer)
        {
            if (answer == null) return null;
            foreach (string line in answer.Split('\n'))
            {
                int c = line.IndexOf(':');
                if (c <= 0) continue;
                if (string.Equals(line.Substring(0, c).Trim(), "LOCATION", StringComparison.OrdinalIgnoreCase))
                {
                    string v = line.Substring(c + 1).Trim();
                    Uri u;
                    return Uri.TryCreate(v, UriKind.Absolute, out u) && u.Scheme == "http" ? v : null;
                }
            }
            return null;
        }

        /// <summary>The first text of an element by local name (any namespace prefix), or null.</summary>
        public static string Tag(string xml, string name)
        {
            if (xml == null) return null;
            var m = Regex.Match(xml, "<(?:[A-Za-z0-9_]+:)?" + name + "(?:\\s[^>]*)?>(.*?)</(?:[A-Za-z0-9_]+:)?" + name + "\\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            return m.Success ? WebUtilityDecode(m.Groups[1].Value.Trim()) : null;
        }

        static string WebUtilityDecode(string s)
        {
            return s.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&apos;", "'").Replace("&amp;", "&");
        }

        static string Esc(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        /// <summary>From a device description: the WAN connection service (IP first, then PPP) and its absolute control URL.</summary>
        public static bool FindWanService(string xml, string location, out string serviceType, out string controlUrl)
        {
            serviceType = controlUrl = null;
            if (xml == null) return false;
            string best = null, bestUrl = null; int bestRank = 99;
            foreach (Match m in Regex.Matches(xml, "<(?:[A-Za-z0-9_]+:)?service(?:\\s[^>]*)?>(.*?)</(?:[A-Za-z0-9_]+:)?service\\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                string body = m.Groups[1].Value;
                string st = Tag(body, "serviceType"), ctl = Tag(body, "controlURL");
                if (st == null || string.IsNullOrEmpty(ctl)) continue;
                int rank = st.IndexOf(":WANIPConnection:2", StringComparison.OrdinalIgnoreCase) >= 0 ? 0
                    : st.IndexOf(":WANIPConnection:", StringComparison.OrdinalIgnoreCase) >= 0 ? 1
                    : st.IndexOf(":WANPPPConnection:", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 99;
                if (rank < bestRank) { bestRank = rank; best = st; bestUrl = ctl; }
            }
            if (best == null) return false;
            string baseUrl = Tag(xml, "URLBase");
            Uri b, abs;
            if (string.IsNullOrEmpty(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out b)) b = new Uri(location);
            if (!Uri.TryCreate(b, bestUrl, out abs)) return false;
            serviceType = best; controlUrl = abs.ToString();
            return true;
        }

        public static string SoapBody(string action, string serviceType, IList<KeyValuePair<string, string>> args)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\"?>\r\n<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>");
            sb.Append("<u:").Append(action).Append(" xmlns:u=\"").Append(Esc(serviceType)).Append("\">");
            if (args != null) foreach (var kv in args) sb.Append('<').Append(kv.Key).Append('>').Append(Esc(kv.Value)).Append("</").Append(kv.Key).Append('>');
            sb.Append("</u:").Append(action).Append("></s:Body></s:Envelope>");
            return sb.ToString();
        }

        /// <summary>What kind of address the router reports for its internet side.</summary>
        public static WanKind Classify(string ip)
        {
            IPAddress a;
            if (string.IsNullOrEmpty(ip) || !IPAddress.TryParse(ip.Trim(), out a) || a.AddressFamily != AddressFamily.InterNetwork) return WanKind.Unknown;
            byte[] b = a.GetAddressBytes();
            if (b[0] == 0 || b[0] == 127 || b[0] >= 224) return WanKind.Unknown;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return WanKind.Cgnat;
            if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254)) return WanKind.Private;
            return WanKind.Public;
        }

        /// <summary>The address to give to friends on the internet, or "" when the router did not open one that works.</summary>
        public static string JoinAddress(UpnpState state, string wanIp, int port)
        {
            return state == UpnpState.Mapped && Classify(wanIp) == WanKind.Public ? ConnectHelp.Join(wanIp.Trim(), port) : "";
        }

        /// <summary>One line for the host about how friends reach it, from what the router said.</summary>
        public static string Advice(UpnpState state, string wanIp, int port, string why)
        {
            string p = port.ToString(CultureInfo.InvariantCulture);
            switch (state)
            {
                case UpnpState.Mapped:
                    switch (Classify(wanIp))
                    {
                        case WanKind.Public: return "Router port " + p + " opened automatically. Players can join at " + wanIp + ":" + p + ".";
                        case WanKind.Cgnat: return "Your internet line is behind your provider's shared address (" + wanIp + "): players cannot reach you directly. Host through Steam, or use Tailscale/ZeroTier (see the hosting guide).";
                        case WanKind.Private: return "Port " + p + " opened on your router, but there is a second router in front of it (" + wanIp + "). Forward port " + p + " on that one too, or host through Steam.";
                        default: return "Router port " + p + " opened automatically. Players join at your public address (search \"what is my IP\") and port " + p + ".";
                    }
                case UpnpState.NoRouter: return "No router answered for automatic port forwarding. Over the internet, forward TCP " + p + " on your router by hand, or host through Steam (see the hosting guide).";
                case UpnpState.Failed: return "The router refused automatic port forwarding (" + why + "). Forward TCP " + p + " by hand, or host through Steam (see the hosting guide).";
                case UpnpState.Working: return "Asking the router to open port " + p + "...";
                default: return "";
            }
        }
    }

    /// <summary>
    /// Opens the host's TCP port on the router while hosting (UPnP IGD), renews it, and removes it on Dispose. Start returns at
    /// once; read State, WanIp and Advice from the game thread (they are set once the background work ends).
    /// </summary>
    public sealed class UpnpMapper : IDisposable
    {
        public const string Description = "Two Point Co-op";
        /// <summary>The mapping lasts this long and is renewed at half of it, so a crashed game leaves at most this behind.</summary>
        public static int LeaseSeconds = 3600;
        public static int TimeoutMs = 3000;

        /// <summary>Finds routers: SSDP answers' locations. Tests replace it with a fake router's address.</summary>
        public Func<int, List<string>> Discover = DiscoverSsdp;
        /// <summary>Overrides the address the router forwards to (tests); null = this computer's address towards the router.</summary>
        public string InternalClient;

        public volatile UpnpState State = UpnpState.Off;
        public volatile string WanIp, Why = "", Router;
        public int Port { get; private set; }
        public Action<string> Log;

        string _service, _control, _client;
        int _lease;
        volatile bool _disposed;
        // S22-N4: Add and Remove talk to the router one at a time. Without it a renewal's Add still on its way could land
        // after Dispose's Remove and leave the port forwarded for up to a lease (an hour). Add refuses once disposed;
        // the mapping is removed at most once.
        readonly object _soapGate = new object();
        volatile bool _mapped;
        bool _removed;
        Thread _thread;
        readonly AutoResetEvent _wake = new AutoResetEvent(false);

        public string Advice { get { return UpnpText.Advice(State, WanIp, Port, Why); } }
        /// <summary>"203.0.113.7:7777" when friends on the internet can join there (port open, public address known), else "".</summary>
        public string JoinAddress { get { return UpnpText.JoinAddress(State, WanIp, Port); } }

        public void Start(int port)
        {
            Port = port;
            State = UpnpState.Working;
            _thread = new Thread(Run) { IsBackground = true, Name = "Coop UPnP" };
            _thread.Start();
        }

        void Say(string s) { var l = Log; if (l != null) try { l("UPnP: " + s); } catch (Exception) { } }

        void Run()
        {
            try
            {
                List<string> found = Discover(TimeoutMs) ?? new List<string>();
                if (_disposed) return;
                foreach (string loc in found)
                {
                    string xml;
                    try { xml = Http("GET", loc, null, null); } catch (Exception ex) { Say("description at " + loc + " failed: " + ex.Message); continue; }
                    if (!UpnpText.FindWanService(xml, loc, out _service, out _control)) continue;
                    Router = new Uri(loc).Host;
                    break;
                }
                if (_control == null) { State = UpnpState.NoRouter; Say("no router with a WAN connection service answered (" + found.Count + " answers)"); return; }
                _client = InternalClient ?? LocalAddressTowards(Router);
                try { WanIp = UpnpText.Tag(Soap("GetExternalIPAddress", null), "NewExternalIPAddress"); } catch (Exception ex) { Say("public address unknown: " + ex.Message); }
                string err = Add(LeaseSeconds);
                if (err != null && err.Contains("725")) err = Add(0);   // OnlyPermanentLeasesSupported
                if (_disposed) { Remove(); return; }   // hosting stopped while the router answered: close it again (no-op if nothing was mapped)
                if (err != null) { Why = err; State = UpnpState.Failed; Say("mapping refused: " + err); return; }
                State = UpnpState.Mapped;
                Say("TCP " + Port + " -> " + _client + ":" + Port + " on " + Router + " (lease " + (_lease == 0 ? "permanent" : _lease + " s") + "), public address " + (WanIp ?? "?") + " (" + UpnpText.Classify(WanIp) + ")");
                while (!_disposed && _lease > 0)
                {
                    _wake.WaitOne(_lease * 1000 / 2);
                    if (_disposed) break;
                    string e2 = Add(_lease);
                    if (e2 != null && !_disposed) Say("renewal failed: " + e2);
                }
            }
            catch (Exception ex) { if (!_disposed) { Why = ex.Message; State = UpnpState.Failed; Say("failed: " + ex.Message); } }
        }

        string Add(int lease)
        {
            lock (_soapGate)
            try
            {
                if (_disposed || _removed) return "stopped";
                Soap("AddPortMapping", new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("NewRemoteHost", ""),
                    new KeyValuePair<string, string>("NewExternalPort", Port.ToString(CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("NewProtocol", "TCP"),
                    new KeyValuePair<string, string>("NewInternalPort", Port.ToString(CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("NewInternalClient", _client),
                    new KeyValuePair<string, string>("NewEnabled", "1"),
                    new KeyValuePair<string, string>("NewPortMappingDescription", Description),
                    new KeyValuePair<string, string>("NewLeaseDuration", lease.ToString(CultureInfo.InvariantCulture)),
                });
                _lease = lease;
                _mapped = true;
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>Stops renewing and removes the mapping on a background thread (the game thread is never held up).</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _wake.Set();
            if (!_mapped) return;   // an Add still on its way: Run removes it when it sees _disposed
            var t = new Thread(Remove) { IsBackground = true, Name = "Coop UPnP remove" };
            t.Start();
        }

        void Remove()
        {
            lock (_soapGate)
            try
            {
                if (!_mapped || _removed) return;
                _removed = true;
                Soap("DeletePortMapping", new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("NewRemoteHost", ""),
                    new KeyValuePair<string, string>("NewExternalPort", Port.ToString(CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("NewProtocol", "TCP"),
                });
                State = UpnpState.Removed;
                Say("TCP " + Port + " closed on the router again");
            }
            catch (Exception ex) { Say("could not remove the mapping (it ends with its lease): " + ex.Message); }
        }

        string Soap(string action, IList<KeyValuePair<string, string>> args)
        {
            string body = UpnpText.SoapBody(action, _service, args);
            return Http("POST", _control, "\"" + _service + "#" + action + "\"", body);
        }

        /// <summary>A plain HTTP/1.1 call with Connection: close. Throws on a non-2xx answer, with a SOAP error's code and text.</summary>
        static string Http(string method, string url, string soapAction, string body)
        {
            var u = new Uri(url);
            using (var c = new TcpClient(u.HostNameType == UriHostNameType.IPv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork))
            {
                IAsyncResult ar = c.BeginConnect(u.Host, u.Port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(TimeoutMs)) throw new IOException("no answer from " + u.Host + ":" + u.Port);
                c.EndConnect(ar);
                c.ReceiveTimeout = c.SendTimeout = TimeoutMs;
                var s = c.GetStream();
                byte[] b = body != null ? Encoding.UTF8.GetBytes(body) : new byte[0];
                var req = new StringBuilder();
                req.Append(method).Append(' ').Append(u.PathAndQuery).Append(" HTTP/1.1\r\nHost: ").Append(u.Host).Append(':').Append(u.Port).Append("\r\nConnection: close\r\n");
                if (soapAction != null) req.Append("Content-Type: text/xml; charset=\"utf-8\"\r\nSOAPAction: ").Append(soapAction).Append("\r\n");
                if (body != null) req.Append("Content-Length: ").Append(b.Length).Append("\r\n");
                req.Append("\r\n");
                byte[] head = Encoding.ASCII.GetBytes(req.ToString());
                s.Write(head, 0, head.Length);
                if (b.Length > 0) s.Write(b, 0, b.Length);
                var all = new MemoryStream();
                var buf = new byte[8192];
                int n;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while ((n = s.Read(buf, 0, buf.Length)) > 0) { all.Write(buf, 0, n); if (all.Length > 1 << 20 || watch.ElapsedMilliseconds > TimeoutMs * 2) break; }
                string text = Encoding.UTF8.GetString(all.ToArray());
                int split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                string headers = split >= 0 ? text.Substring(0, split) : text, content = split >= 0 ? text.Substring(split + 4) : "";
                if (headers.IndexOf("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase) >= 0) content = Unchunk(content);
                string status = headers.Split('\n')[0];
                string[] parts = status.Split(' ');
                int code;
                if (parts.Length < 2 || !int.TryParse(parts[1], out code)) throw new IOException("bad HTTP answer: " + status.Trim());
                if (code < 200 || code > 299)
                {
                    string ec = UpnpText.Tag(content, "errorCode"), ed = UpnpText.Tag(content, "errorDescription");
                    throw new IOException(ec != null ? "error " + ec + (ed != null ? " " + ed : "") : "HTTP " + code);
                }
                return content;
            }
        }

        internal static string Unchunk(string s)
        {
            var sb = new StringBuilder();
            int i = 0;
            while (i < s.Length)
            {
                int eol = s.IndexOf("\r\n", i, StringComparison.Ordinal);
                if (eol < 0) break;
                string hex = s.Substring(i, eol - i).Split(';')[0].Trim();
                int len;
                if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out len) || len <= 0) break;
                int start = eol + 2;
                if (start + len > s.Length) { sb.Append(s.Substring(start)); break; }
                sb.Append(s, start, len);
                i = start + len + 2;
            }
            return sb.ToString();
        }

        /// <summary>This computer's address on the way to host (the one the router must forward to).</summary>
        static string LocalAddressTowards(string host)
        {
            using (var u = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                u.Connect(host, UpnpText.SsdpPort);
                return ((IPEndPoint)u.LocalEndPoint).Address.ToString();
            }
        }

        /// <summary>SSDP search on the local network: the distinct LOCATION answers within the time.</summary>
        public static List<string> DiscoverSsdp(int timeoutMs)
        {
            var found = new List<string>();
            using (var u = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                u.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                u.Bind(new IPEndPoint(IPAddress.Any, 0));
                var to = new IPEndPoint(IPAddress.Parse(UpnpText.Ssdp), UpnpText.SsdpPort);
                foreach (string st in UpnpText.SearchTargets)
                {
                    byte[] m = Encoding.ASCII.GetBytes(UpnpText.Search(st));
                    u.SendTo(m, to);
                }
                var buf = new byte[4096];
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < timeoutMs)
                {
                    if (!u.Poll(100 * 1000, SelectMode.SelectRead)) continue;
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                    int n = u.ReceiveFrom(buf, ref from);
                    string loc = UpnpText.Location(Encoding.ASCII.GetString(buf, 0, n));
                    if (loc != null && !found.Contains(loc)) found.Add(loc);
                }
            }
            return found;
        }
    }
}
