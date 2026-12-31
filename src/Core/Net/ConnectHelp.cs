// What kind of address a player typed, and what a failed connection to it most likely means, in plain words.
// Game-free and without any network call (LocalAddresses.cs looks at this computer's own addresses): tests/ConnectTest.cs.
using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace TwoPointCoop.Core.Net
{
    /// <summary>Where an address can be reached from.</summary>
    public enum AddressKind
    {
        Unknown,
        /// <summary>127.x / ::1: this computer itself.</summary>
        Loopback,
        /// <summary>10.x, 172.16-31.x, 192.168.x, fc00::/7: only inside one home, office or VPN network.</summary>
        Private,
        /// <summary>169.254.x / fe80::: a computer that got no address from a router.</summary>
        LinkLocal,
        /// <summary>100.64-127.x: Tailscale, or a provider's shared address (CGNAT).</summary>
        Shared,
        Public
    }

    public static class ConnectHelp
    {
        /// <summary>In every "refused" text: the runner counts these (a host that closed its game) by looking for it.</summary>
        public const string NobodyHosting = "nobody is hosting there now";

        public static AddressKind KindOf(IPAddress a)
        {
            if (a == null) return AddressKind.Unknown;
            if (a.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (a.IsIPv4MappedToIPv6) return KindOf(a.MapToIPv4());
                if (IPAddress.IPv6Loopback.Equals(a)) return AddressKind.Loopback;
                if (IPAddress.IPv6Any.Equals(a) || a.IsIPv6Multicast) return AddressKind.Unknown;
                byte[] v6 = a.GetAddressBytes();
                if (v6[0] == 0xfe && (v6[1] & 0xc0) == 0x80) return AddressKind.LinkLocal;
                return (v6[0] & 0xfe) == 0xfc ? AddressKind.Private : AddressKind.Public;
            }
            if (a.AddressFamily != AddressFamily.InterNetwork) return AddressKind.Unknown;
            byte[] b = a.GetAddressBytes();
            if (b[0] == 127) return AddressKind.Loopback;
            if (b[0] == 0 || b[0] >= 224) return AddressKind.Unknown;
            if (b[0] == 169 && b[1] == 254) return AddressKind.LinkLocal;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return AddressKind.Shared;
            if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)) return AddressKind.Private;
            return AddressKind.Public;
        }

        /// <summary>An address that can only belong to this computer or a network it is on (LAN, VPN), never to the open internet.</summary>
        public static bool IsNearby(IPAddress a)
        {
            var k = KindOf(a);
            return k == AddressKind.Loopback || k == AddressKind.Private || k == AddressKind.LinkLocal || k == AddressKind.Shared;
        }

        /// <summary>"192.168.1.20:7777", "[2001:db8::5]:7777".</summary>
        public static string Join(string host, int port)
        {
            host = host ?? "";
            return (host.IndexOf(':') >= 0 && !host.StartsWith("[", StringComparison.Ordinal) ? "[" + host + "]" : host) + ":" + port.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Of two failures of one attempt (a name with several addresses): the one that tells more about the host.</summary>
        public static int Weight(SocketError e)
        {
            switch (e)
            {
                case SocketError.ConnectionRefused: return 4;
                case SocketError.TimedOut: return 3;
                case SocketError.HostUnreachable: case SocketError.NetworkUnreachable: case SocketError.NetworkDown: case SocketError.HostDown: return 1;
                default: return 2;
            }
        }

        /// <summary>
        /// The whole message for a failed connection: what happened, what is likely wrong, what to do next.
        /// target: what the player typed; tried: the address that gave this result (null: none, the name was not found);
        /// ownComputer: tried is one of this computer's own addresses; detail: the system's text, for errors with no words of our own.
        /// </summary>
        public static string Text(string target, int port, IPAddress tried, SocketError error, bool ownComputer, string detail)
        {
            string at = Join(target, port), p = port.ToString(CultureInfo.InvariantCulture);
            string no = "Could not connect to " + at + ": ";
            var kind = KindOf(tried);
            if (kind == AddressKind.Loopback) ownComputer = true;
            switch (error)
            {
                case SocketError.ConnectionRefused:
                    if (ownComputer) return no + NobodyHosting + ", and that address is this computer. To join a friend, use the address shown in their co-op window.";
                    return no + NobodyHosting + ". The host's computer answered, but no co-op game is open on port " + p + ". Ask the host to load a level and press Host, and check that the port is the same.";
                case SocketError.HostNotFound: case SocketError.NoData:
                    return no + "there is no computer with that name. Check the spelling, or ask the host for the address with numbers from their co-op window.";
                case SocketError.TryAgain: case SocketError.NoRecovery:
                    return no + "that name could not be looked up. Check that your internet connection works, then try again.";
                case SocketError.TimedOut:
                    return no + "there was no answer. " + Silent(kind, ownComputer, p);
                case SocketError.HostUnreachable: case SocketError.NetworkUnreachable: case SocketError.NetworkDown: case SocketError.HostDown:
                    return no + "your computer has no way to reach that address. " + NoRoute(kind);
                case SocketError.AccessDenied:
                    return no + "a security program on this computer blocked it. Allow the game in Windows Firewall or your antivirus program, then try again.";
                case SocketError.AddressNotAvailable: case SocketError.InvalidArgument: case SocketError.DestinationAddressRequired: case SocketError.Fault:
                    return no + "that is not an address you can join. Ask the host for the address shown in their co-op window.";
                case SocketError.AddressFamilyNotSupported: case SocketError.ProtocolFamilyNotSupported: case SocketError.ProtocolNotSupported:
                    return no + "this computer cannot use that kind of address (IPv6). Ask the host for an address with four numbers, like 203.0.113.7.";
                case SocketError.ConnectionReset: case SocketError.ConnectionAborted: case SocketError.Shutdown: case SocketError.Disconnecting:
                    return no + "the connection was closed at once. Check with the host that port " + p + " is the one for their co-op game, then try again.";
                default:
                    return no + (string.IsNullOrEmpty(detail) ? "something went wrong" : detail.Trim().TrimEnd('.')) + ". Check the address and your internet connection, then try again.";
            }
        }

        static string Silent(AddressKind kind, bool ownComputer, string p)
        {
            if (ownComputer) return "That address is this computer. To join a friend, use the address shown in their co-op window.";
            switch (kind)
            {
                case AddressKind.Private:
                    return "That address only works on the host's own network. In the same building: check that you are both on the same network and that the host allowed the game in Windows Firewall. Somewhere else: ask the host for their internet address, or use Tailscale or Steam.";
                case AddressKind.Shared:
                    return "Addresses that start with 100 usually belong to Tailscale: check that it is turned on and connected on both computers. If the host does not use Tailscale, their internet provider shares that address and nobody can reach it. The host can use Steam or Tailscale instead.";
                case AddressKind.LinkLocal:
                    return "An address like that means the host's computer is not properly connected to its network. Ask the host to check their connection and give you the new address.";
                case AddressKind.Public:
                    return "The host may not be hosting yet, their router may not let port " + p + " through, or Windows Firewall may be blocking the game. Ask the host to read the line about their router in their co-op window. Tailscale and Steam work without router changes.";
                default:
                    return "Check the address and port with the host.";
            }
        }

        static string NoRoute(AddressKind kind)
        {
            switch (kind)
            {
                case AddressKind.Private: return "It belongs to another network. If the host is somewhere else, ask for their internet address, or use Tailscale or Steam.";
                case AddressKind.Shared: return "If it is a Tailscale address, check that Tailscale is turned on and connected on both computers.";
                case AddressKind.LinkLocal: return "Ask the host to check their network connection and give you the new address.";
                default: return "Check that your internet connection works, then try again.";
            }
        }
    }
}
