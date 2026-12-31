using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>What a runner knows about its session, for the one status line players read (PhaseText.Of).</summary>
    public sealed class PhaseInfo
    {
        public CoopMode Mode;
        public LinkKind Link;
        /// <summary>"hospital", "museum": what a level is called.</summary>
        public string Place = "hospital";
        /// <summary>The runner stopped for good and says why; null while it goes on.</summary>
        public string Stopped;
        /// <summary>A session is running; without one the runner waits for something (Waiting, Retry...).</summary>
        public bool HasSession;
        /// <summary>No session: a problem outside the session that will be tried again by itself ("Steam is not running").</summary>
        public string Waiting;
        public int Port;

        // host
        public bool LobbyReady = true;
        public string LobbyCode = "";
        public int Playing, Connecting;
        /// <summary>Names of loading players with LoadPercentOf (-1: unknown).</summary>
        public List<KeyValuePair<string, int>> Loading = new List<KeyValuePair<string, int>>();
        /// <summary>The last player who left, while nobody is there; null: nobody has been.</summary>
        public string LastLeft;

        // joining player
        public string Address = "";
        public ClientState State;
        /// <summary>Failed tries since the last join that worked, how many are allowed, and whether the host was ever reached.</summary>
        public int Attempt, Retries;
        public bool Reached;
        /// <summary>No session: why the last one ended, and how long until the next try.</summary>
        public string Why;
        public double RetryIn;
        public string RejectReason;
        /// <summary>The save is here and the game is being changed over to it (the bridge's join flow runs).</summary>
        public bool Opening;
        public JoinProgress Progress;
        public double Now;
        public bool InLevel;
        public int PlayerNumber;
    }

    /// <summary>The status line of the co-op window and the corner of the screen: what is going on, in words for players. Pure.</summary>
    public static class PhaseText
    {
        public static string Of(PhaseInfo i)
        {
            if (i.Mode == CoopMode.Off) return "Not in a co-op game";
            if (!string.IsNullOrEmpty(i.Stopped)) return "Stopped. " + Sentence(i.Stopped);
            return i.Mode == CoopMode.Host ? Host(i) : Client(i);
        }

        /// <summary>First letter large, one full stop at the end.</summary>
        public static string Sentence(string s)
        {
            s = (s ?? "").Trim();
            if (s.Length == 0) return "";
            s = char.ToUpperInvariant(s[0]) + s.Substring(1);
            char last = s[s.Length - 1];
            return last == '.' || last == '!' || last == '?' ? s : s + ".";
        }

        static string Players(int n) { return n == 1 ? "1 player" : n.ToString(CultureInfo.InvariantCulture) + " players"; }

        static string Host(PhaseInfo i)
        {
            if (!i.HasSession) return !string.IsNullOrEmpty(i.Waiting) ? Sentence(i.Waiting) + " Trying again..." : "Waiting for you to load a " + i.Place + ". Friends can join after that.";
            if (i.Link == LinkKind.Steam && !i.LobbyReady) return "Opening a Steam lobby...";
            var sb = new StringBuilder();
            if (i.Playing > 0) sb.Append("Playing with ").Append(i.Playing == 1 ? "1 other player" : i.Playing.ToString(CultureInfo.InvariantCulture) + " other players").Append('.');
            if (i.Loading.Count > 0)
            {
                if (sb.Length > 0) sb.Append(' ');
                for (int k = 0; k < i.Loading.Count; k++)
                {
                    var p = i.Loading[k];
                    if (k > 0) sb.Append(", ");
                    sb.Append(string.IsNullOrEmpty(p.Key) ? "A player" : p.Key).Append(" is ").Append(p.Value >= 100 ? "opening your " + i.Place : "getting your " + i.Place + (p.Value >= 0 ? " (" + p.Value.ToString(CultureInfo.InvariantCulture) + "%)" : ""));
                }
                sb.Append('.');
            }
            if (sb.Length > 0) return sb.ToString();
            if (i.Connecting > 0) return Players(i.Connecting) + (i.Connecting == 1 ? " is" : " are") + " connecting...";
            string open = i.Link == LinkKind.Steam ? "Your game is open (lobby code " + i.LobbyCode + ")." : "Your game is open on port " + i.Port.ToString(CultureInfo.InvariantCulture) + ".";
            return open + (i.LastLeft == null ? " Waiting for players to join." : " Nobody else is here now (" + (i.LastLeft.Length > 0 ? i.LastLeft : "the last player") + " left).");
        }

        static string Client(PhaseInfo i)
        {
            string where = i.Link == LinkKind.Steam ? "the Steam lobby" : ConnectHelp.Join(i.Address, i.Port);
            if (!i.HasSession)
            {
                if (!string.IsNullOrEmpty(i.Waiting)) return Sentence(i.Waiting) + " Trying again...";
                if (string.IsNullOrEmpty(i.Why)) return "Getting ready to join " + where + "...";
                int s = (int)Math.Ceiling(Math.Max(0, i.RetryIn));
                return Sentence(i.Why) + " Trying again" + (s > 0 ? " in " + s.ToString(CultureInfo.InvariantCulture) + (s == 1 ? " second" : " seconds") : " now") + Try(i) + ".";
            }
            switch (i.State)
            {
                case ClientState.Idle: case ClientState.Connecting: return (i.Reached ? "Reconnecting to " : "Connecting to ") + where + Try(i) + "...";
                case ClientState.Handshake: return "Connected. Asking the host to let you in...";
                case ClientState.Loading:
                    if (i.Progress != null && i.Progress.Receiving) return "Getting the host's " + i.Place + ": " + i.Progress.Text(i.Now);
                    if (i.Opening) return "Opening the host's " + i.Place + "...";
                    return i.Progress != null && i.Progress.Total > 0 ? "Opening the host's " + i.Place + "..." : "Waiting for the host to send the " + i.Place + "...";
                case ClientState.Active:
                    return i.InLevel ? "Playing in the host's " + i.Place + " as player " + i.PlayerNumber.ToString(CultureInfo.InvariantCulture) + "." : "Joined. Waiting for the " + i.Place + " to open...";
                default: return string.IsNullOrEmpty(i.RejectReason ?? i.Why) ? "Disconnected from the host." : Sentence(i.RejectReason ?? i.Why);
            }
        }

        static string Try(PhaseInfo i)
        {
            if (i.Attempt <= 0) return "";
            return i.Reached ? " (try " + i.Attempt.ToString(CultureInfo.InvariantCulture) + " of " + i.Retries.ToString(CultureInfo.InvariantCulture) + ")" : " (try " + (i.Attempt + 1).ToString(CultureInfo.InvariantCulture) + ")";
        }
    }
}
