// This computer's own network addresses: what a host gives to friends on the same network or VPN, where a search for games
// is sent, and whether an address a player typed is this computer.
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace TwoPointCoop.Core.Net
{
    /// <summary>One IPv4 address of this computer.</summary>
    public sealed class LocalAddress
    {
        public IPAddress Address, Broadcast;
        public AddressKind Kind;
        /// <summary>A VPN such as Tailscale or ZeroTier, not the network at home.</summary>
        public bool Vpn;
        /// <summary>A network that only exists inside this computer (virtual machines, containers): no friend can use it.</summary>
        public bool Internal;
        public bool HasRouter;

        public string Label { get { return Vpn ? "VPN address" : "Same network"; } }
        public override string ToString() { return Address + (Vpn ? " vpn" : "") + (Internal ? " internal" : ""); }
    }

    /// <summary>Cached, looked up in the background (asking the system can take tens of milliseconds): Current never waits.</summary>
    public sealed class LocalAddresses
    {
        volatile List<LocalAddress> _list = new List<LocalAddress>();
        int _busy;
        double _next = double.MinValue;
        /// <summary>The first look has finished.</summary>
        public volatile bool Ready;
        /// <summary>Tests replace it.</summary>
        public Func<List<LocalAddress>> Look = Read;

        public IList<LocalAddress> Current { get { return _list; } }

        /// <summary>Starts a look when the last one is older than maxAge seconds. One short pool job at a time; no thread stays.</summary>
        public void Refresh(double now, double maxAge)
        {
            if (now < _next || Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
            _next = now + maxAge;
            try
            {
                ThreadPool.QueueUserWorkItem(o =>
                {
                    try { _list = Look() ?? new List<LocalAddress>(); } catch (Exception) { }
                    Ready = true;
                    Interlocked.Exchange(ref _busy, 0);
                });
            }
            catch (Exception) { Ready = true; Interlocked.Exchange(ref _busy, 0); }
        }

        /// <summary>The addresses worth giving to a friend, best first: home network, then VPN; at most max.</summary>
        public static List<LocalAddress> ToShare(IList<LocalAddress> all, int max)
        {
            var res = new List<LocalAddress>();
            for (int pass = 0; pass < 3; pass++)
                foreach (var a in all)
                {
                    if (a.Internal || (a.Kind != AddressKind.Private && a.Kind != AddressKind.Shared)) continue;
                    int rank = a.Vpn ? 1 : a.HasRouter ? 0 : 2;
                    if (rank == pass && res.Count < max) res.Add(a);
                }
            return res;
        }

        /// <summary>The broadcast address of a network, or null for one without (a point-to-point VPN).</summary>
        public static IPAddress BroadcastOf(IPAddress a, IPAddress mask)
        {
            if (a == null || a.AddressFamily != AddressFamily.InterNetwork) return null;
            byte[] ip = a.GetAddressBytes(), m = mask == null ? new byte[] { 255, 255, 255, 0 } : mask.GetAddressBytes();
            if (m.Length != 4 || (m[0] == 0 && m[1] == 0 && m[2] == 0 && m[3] == 0)) m = new byte[] { 255, 255, 255, 0 };   // some runtimes cannot tell the mask
            if (m[3] >= 254) return null;
            for (int i = 0; i < 4; i++) ip[i] = (byte)(ip[i] | ~m[i]);
            return new IPAddress(ip);
        }

        static bool Has(string text, params string[] words)
        {
            foreach (string w in words) if (text.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>Sorts a network adapter by its name: a VPN, or one inside this computer only.</summary>
        public static void Classify(LocalAddress a, string adapter)
        {
            adapter = adapter ?? "";
            a.Kind = ConnectHelp.KindOf(a.Address);
            a.Vpn = a.Kind == AddressKind.Shared || Has(adapter, "tailscale", "zerotier", "wireguard", "hamachi", "radmin", "vpn", "wintun", "tap-windows");
            a.Internal = !a.Vpn && Has(adapter, "hyper-v", "vethernet", "virtualbox", "vmware", "docker", "wsl", "veth");
        }

        static List<LocalAddress> Read()
        {
            var res = new List<LocalAddress>();
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (n.OperationalStatus == OperationalStatus.Down || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var props = n.GetIPProperties();
                    bool router = false;
                    try { foreach (var g in props.GatewayAddresses) if (g.Address != null && g.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.Any.Equals(g.Address)) router = true; } catch (Exception) { }
                    foreach (UnicastIPAddressInformation u in props.UnicastAddresses)
                    {
                        if (u.Address == null || u.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(u.Address)) continue;
                        IPAddress mask = null;
                        try { mask = u.IPv4Mask; } catch (Exception) { }
                        var a = new LocalAddress { Address = u.Address, Broadcast = BroadcastOf(u.Address, mask), HasRouter = router };
                        Classify(a, n.Name + " " + n.Description);
                        res.Add(a);
                    }
                }
                catch (Exception) { }   // one odd adapter must not hide the others
            }
            return res;
        }

        /// <summary>True when connecting to a means connecting to this computer. Asks the system's routing (sends nothing).</summary>
        public static bool IsOwn(IPAddress a)
        {
            if (a == null) return false;
            if (IPAddress.IsLoopback(a)) return true;
            try
            {
                using (var u = new Socket(a.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
                {
                    u.Connect(a, 9);   // a UDP "connect" only picks the local address: the same one = this computer
                    return ((IPEndPoint)u.LocalEndPoint).Address.Equals(a);
                }
            }
            catch (Exception) { return false; }
        }
    }
}
