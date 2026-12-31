using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>Who everybody is waiting for while the session holds the game for a player who loads.</summary>
    public static class LoadingText
    {
        /// <summary>"The game is paused while Bob is getting the hospital (43%) and Cy is opening it."; null when nobody else loads.</summary>
        public static string Of(IEnumerable<PlayerInfo> players, int localIndex, string place)
        {
            var who = new List<string>();
            foreach (var p in players)
            {
                if (!p.Loading || p.Index == localIndex) continue;
                who.Add((string.IsNullOrEmpty(p.Name) ? "Player " + (p.Index + 1).ToString(CultureInfo.InvariantCulture) : p.Name) + " is "
                    + (p.LoadPercent >= 100 ? "opening the " : "getting the ") + place + (p.LoadPercent >= 0 && p.LoadPercent < 100 ? " (" + p.LoadPercent.ToString(CultureInfo.InvariantCulture) + "%)" : ""));
            }
            if (who.Count == 0) return null;
            var sb = new StringBuilder("The game is paused while ");
            for (int i = 0; i < who.Count; i++) sb.Append(i == 0 ? "" : i == who.Count - 1 ? " and " : ", ").Append(who[i]);
            return sb.Append('.').ToString();
        }

        /// <summary>A percentage from the wire: 0 to 100, anything else is "unknown" (-1).</summary>
        public static int Percent(long v) { return v >= 0 && v <= 100 ? (int)v : -1; }
    }

    public sealed partial class CoopSession
    {
        bool _waitForLoader;   // client: the host says the pause is for a player who loads

        /// <summary>For players in the running game: why it is paused, while the session holds it for somebody else's loading. Null otherwise
        /// (also when a player paused it: then loading is not what everybody waits for).</summary>
        public string LoadingWait
        {
            get
            {
                if (_disposed || !(_role == Role.Host ? _pausedByJoin && !_levelAway : _waitForLoader && State == ClientState.Active && !_hostAway)) return null;
                return LoadingText.Of(Players, LocalIndex, _o.Place);
            }
        }

        /// <summary>Host + clients of this session (host only).</summary>
        public int MaxPlayers { get { return _o.MaxPlayers; } }
    }
}
