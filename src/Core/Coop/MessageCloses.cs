using System.Collections.Generic;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>Host rule for a client's close of a message every copy shows and the host closes for everyone (Hospital's level-script
    /// messages, "lsmsg"). The host numbers its closes per key and sends the number with each decision; a client sends the last number it
    /// saw (0 when none). Each player also has a baseline: the host's close count per key when that player's copy was saved for it (its
    /// load), since it never received the decisions sent before. Game-free.</summary>
    public static class MessageCloses
    {
        public enum Verdict
        {
            /// <summary>Close this copy's showing now (or when its script reaches it) and send a new decision.</summary>
            Take,
            /// <summary>A close of an earlier showing, sent before the client saw the host's close of it: ignore.</summary>
            Stale,
            /// <summary>The player's copy shows the showing the host closed before that player loaded: send that decision again.</summary>
            Resend,
            /// <summary>The player saw the host's last close and the host is not showing it now: a newer showing the host has not
            /// reached yet; close it when the host's script shows it.</summary>
            Later,
        }

        /// <param name="seen">the last close number the client saw (0: none)</param>
        /// <param name="closes">the host's close count for the key</param>
        /// <param name="baseline">the host's close count for the key when this player loaded (0: none or unknown)</param>
        /// <param name="closedHere">the host has closed its showing and has not shown the key again since</param>
        public static Verdict Judge(int seen, int closes, int baseline, bool closedHere)
        {
            if (seen < closes)
            {
                if (baseline < closes) return Verdict.Stale;
                return closedHere ? Verdict.Resend : Verdict.Take;
            }
            return closedHere ? Verdict.Later : Verdict.Take;
        }

        /// <summary>Client: a decision numbered <paramref name="n"/> for a key whose last seen number is <paramref name="seen"/> (-1: none)
        /// is a repeat (a resend for another player) when the client has already seen that number. Unnumbered (n &lt;= 0) never is.</summary>
        public static bool IsRepeat(int n, int seen) { return n > 0 && seen >= n; }

        /// <summary>The close count of <paramref name="key"/> in a per-player baseline map (0 when either is missing).</summary>
        public static int BaselineOf(Dictionary<string, int> baseline, string key)
        {
            int b; return baseline != null && key != null && baseline.TryGetValue(key, out b) ? b : 0;
        }
    }
}
