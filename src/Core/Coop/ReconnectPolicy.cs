using System;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>What a joining player's runner does after its session closed: stop for good (with the words for the player), or
    /// try again after a wait. One rule set for every game. Pure; the runner keeps one of these per join and calls
    /// <see cref="Reset"/> when the player picks something new and <see cref="Joined"/> when a join worked.</summary>
    public sealed class ReconnectPolicy
    {
        public sealed class Verdict
        {
            /// <summary>No more tries. <see cref="Text"/> says why, in a sentence for the player.</summary>
            public bool Stop;
            /// <summary>Show <see cref="Text"/> as a notice (false: the player has read it already, or it only repeats).</summary>
            public bool Tell;
            public string Text = "";
            /// <summary>Seconds until the next try.</summary>
            public double Wait;
        }

        /// <summary>Tries since the last join that worked (0 = the first connection).</summary>
        public int Attempt { get; private set; }
        /// <summary>The host was reached at least once. Before that a refused connection does not count against the limit: the host may
        /// still be loading.</summary>
        public bool Reached { get; private set; }

        public void Reset() { Attempt = 0; Reached = false; }
        public void Joined() { Attempt = 0; }

        /// <param name="why">why the session closed</param>
        /// <param name="everIn">the session had a player number: the host let this player in</param>
        /// <param name="rejected">the host refused this player (or trying again cannot help: not an address, another mod version)</param>
        /// <param name="hostLeft">the host ended the session on purpose</param>
        /// <param name="permanent">the host's game cannot be loaded here and never will be (a missing DLC, no career save), or null</param>
        /// <param name="retries">how many tries after a lost link (0 = none)</param>
        /// <param name="delay">the wait before try n, in seconds</param>
        public Verdict Closed(string why, bool everIn, bool rejected, bool hostLeft, string permanent, int retries, Func<int, double> delay)
        {
            bool firstIn = everIn && !Reached;   // the host let this player in for the first time and the session closed after all
            if (everIn) Reached = true;
            if (rejected) return new Verdict { Stop = true, Text = why ?? "" };   // told when it arrived
            if (hostLeft) return Final("The host ended the co-op session.");
            if (!string.IsNullOrEmpty(permanent)) return Final("Can't join: " + permanent.TrimEnd('.') + ".");
            Attempt++;
            // a host whose game closed or crashed refuses the port until it hosts again: the same tries as any lost link, without a notice each
            bool gone = why != null && why.Contains(ConnectHelp.NobodyHosting);
            if (Reached && gone && Attempt > retries) return Final("The host has closed the game: nobody is hosting there now. Join again from the co-op window when they host again.");
            if (Reached && Attempt > retries)
                return Final("Could not get back into the host's game after " + retries + (retries == 1 ? " try. " : " tries. ") + PhaseText.Sentence(why));
            // the first failure of a new join, or the first since a join worked or since the host first let this player in (a load that
            // failed after the welcome was silent, S27-J2): say it once; later tries only show in the status line
            return new Verdict { Tell = Attempt == 1 || firstIn, Text = PhaseText.Sentence(why), Wait = delay(Attempt) };
        }

        static Verdict Final(string text) { return new Verdict { Stop = true, Tell = true, Text = text }; }
    }
}
