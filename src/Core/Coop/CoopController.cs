using System;
using System.Globalization;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Core.Coop
{
    public enum CoopMode { Off, Host, Join }
    public enum LinkKind { Tcp, Steam }

    /// <summary>
    /// What the player wants the co-op session to be, as a small game-free state machine: Off (solo), Host or Join,
    /// over TCP or Steam. The UI calls TryHost / TryJoin / Leave; the runner in the game watches <see cref="Generation"/>:
    /// every change bumps it, and the runner then tears the old session down and starts the one described here. Nothing
    /// in this class touches the network or the game, so every transition is covered by tests.
    /// </summary>
    public sealed class CoopController
    {
        public CoopMode Mode { get; private set; }
        public LinkKind Link { get; private set; }
        /// <summary>Host: port to listen on. Join over TCP: the host's port.</summary>
        public int Port { get; private set; }
        /// <summary>Join over TCP: the host's address. Join over Steam: empty.</summary>
        public string Address { get; private set; }
        /// <summary>Join over Steam: the lobby id (from a code or a number).</summary>
        public ulong Lobby { get; private set; }
        /// <summary>Bumps on every change of intent (also a second Join to another host).</summary>
        public int Generation { get; private set; }
        /// <summary>The last thing that went wrong for the player: bad input, a host refusal, a port in use. Cleared by the next TryHost/TryJoin/Leave.</summary>
        public string LastError { get; private set; }
        /// <summary>True when the runner gave up for good (no more attempts until the player acts).</summary>
        public bool Stopped { get; private set; }

        public CoopController() { Address = ""; Port = 7777; LastError = ""; }

        public bool Active { get { return Mode != CoopMode.Off; } }

        public bool TryHost(LinkKind link, int port, out string error)
        {
            error = null;
            if (link == LinkKind.Tcp && !ValidPort(port)) { error = "Port must be a number from 1 to 65535."; LastError = error; return false; }
            Set(CoopMode.Host, link, link == LinkKind.Tcp ? port : Port, "", 0);
            return true;
        }

        /// <summary>Join over TCP: target is "ip", "ip:port", "name:port" or "[v6]:port"; defaultPort fills a missing port.
        /// Join over Steam: target is a lobby code ("K7Q-2M9X") or a full lobby number.</summary>
        public bool TryJoin(LinkKind link, string target, int defaultPort, out string error)
        {
            error = null;
            if (link == LinkKind.Steam)
            {
                ulong lobby = P2PTransport.ParseLobbyCode(target);
                if (lobby == 0) { error = "That is not a lobby code. Ask the host for the code shown in their co-op window (like K7Q-2M9X)."; LastError = error; return false; }
                Set(CoopMode.Join, link, Port, "", lobby);
                return true;
            }
            string host; int port;
            if (!AddressParser.TryParse(target, defaultPort, out host, out port, out error)) { LastError = error; return false; }
            Set(CoopMode.Join, link, port, host, 0);
            return true;
        }

        /// <summary>Back to solo: stops hosting or leaves the host's game.</summary>
        public void Leave()
        {
            if (Mode == CoopMode.Off && string.IsNullOrEmpty(LastError) && !Stopped) return;
            Set(CoopMode.Off, Link, Port, "", 0);
        }

        /// <summary>From the runner: it will not retry (port in use, host refusal, retries used up). The mode stays so the window can show why.</summary>
        public void ReportStopped(string reason)
        {
            Stopped = true;
            LastError = reason ?? "";
        }

        /// <summary>From the runner: a refusal or failure that is worth showing but the session carries on (a refused action).</summary>
        public void ReportNote(string text) { LastError = text ?? ""; }

        public static bool ValidPort(int p) { return p >= 1 && p <= 65535; }

        void Set(CoopMode mode, LinkKind link, int port, string address, ulong lobby)
        {
            Mode = mode; Link = link; Port = port; Address = address ?? ""; Lobby = lobby;
            LastError = ""; Stopped = false;
            Generation++;
        }

        /// <summary>One line for the window: what we are set to do.</summary>
        public string Describe()
        {
            switch (Mode)
            {
                case CoopMode.Host: return Link == LinkKind.Steam ? "Hosting via Steam" : "Hosting on port " + Port;
                case CoopMode.Join: return Link == LinkKind.Steam ? "Joining Steam lobby " + P2PTransport.LobbyCode(Lobby) : "Joining " + Address + ":" + Port;
                default: return "Solo";
            }
        }
    }

    /// <summary>Parses what a player types into a Join box.</summary>
    public static class AddressParser
    {
        public static bool TryParse(string text, int defaultPort, out string host, out int port, out string error)
        {
            host = ""; port = defaultPort; error = null;
            string t = (text ?? "").Trim();
            if (t.Length == 0) { error = "Type the host's address (like 192.168.1.20 or 100.64.0.5:7777)."; return false; }
            string portText = null;
            if (t[0] == '[')   // [::1]:7777
            {
                int close = t.IndexOf(']');
                if (close < 0) { error = "Missing ']' in the address."; return false; }
                host = t.Substring(1, close - 1);
                string rest = t.Substring(close + 1);
                if (rest.Length > 0) { if (rest[0] != ':') { error = "Unexpected text after ']'."; return false; } portText = rest.Substring(1); }
            }
            else
            {
                int colon = t.LastIndexOf(':');
                bool v6 = colon >= 0 && t.IndexOf(':') != colon;   // several colons and no brackets: a bare IPv6 address, no port
                if (colon >= 0 && !v6) { host = t.Substring(0, colon); portText = t.Substring(colon + 1); }
                else host = t;
            }
            host = host.Trim();
            if (host.Length == 0 || host.IndexOf(' ') >= 0) { error = "That does not look like an address."; return false; }
            if (portText != null)
            {
                int p;
                if (!int.TryParse(portText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out p) || !CoopController.ValidPort(p)) { error = "Port must be a number from 1 to 65535."; return false; }
                port = p;
            }
            else if (!CoopController.ValidPort(port)) { error = "Port must be a number from 1 to 65535."; return false; }
            return true;
        }
    }
}
