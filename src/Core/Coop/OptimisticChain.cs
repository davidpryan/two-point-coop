using System.Collections.Generic;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>Client side of optimistic changes (policy sliders, cosmetics, job exclusions, work-life sliders, outfits): the local value
    /// changes at once and the request carries the value it replaced ("was"). A slider drag sends one request per step, each with the
    /// step before it as "was"; when the whole drag is refused (host away, lock, no answer) only the last refusal finds the local value
    /// still at its target, and putting back its own "was" left the value one step short of where the drag began.
    ///
    /// A chain per changed thing (key) remembers the last value the host confirmed (or the value before the first open request) while
    /// requests for it are open; a refusal puts back that value. Requests are answered in order (ordered stream). A chain with no answer
    /// for <see cref="StaleSeconds"/> is forgotten when the next request for that key starts. Game-free.</summary>
    public sealed class OptimisticChain
    {
        sealed class Entry { public string Base; public int Open; public double At; }
        readonly Dictionary<string, Entry> _chains = new Dictionary<string, Entry>();
        public double StaleSeconds = 30;

        public int Count { get { return _chains.Count; } }

        /// <summary>A request changing <paramref name="key"/> away from <paramref name="was"/> was sent.</summary>
        public void Sent(string key, string was, double now)
        {
            if (key == null) return;
            Entry e;
            if (!_chains.TryGetValue(key, out e) || now - e.At > StaleSeconds || now < e.At) _chains[key] = e = new Entry { Base = was };
            e.Open++;
            e.At = now;
        }

        /// <summary>One of this player's requests for <paramref name="key"/> was accepted: <paramref name="value"/> is now confirmed.</summary>
        public void Accepted(string key, string value)
        {
            Entry e;
            if (key == null || !_chains.TryGetValue(key, out e)) return;
            e.Base = value;
            if (--e.Open <= 0) _chains.Remove(key);
        }

        /// <summary>Another player's change of <paramref name="key"/> to <paramref name="value"/> was accepted (its replay arrived) while this
        /// player's requests for it are open: that value is now the confirmed one, so a later refusal puts it back instead of undoing the other
        /// player's change (S25-P3). Leaves the count of open requests as it is; does nothing when no chain is open.</summary>
        public void OtherAccepted(string key, string value)
        {
            Entry e;
            if (key == null || !_chains.TryGetValue(key, out e)) return;
            e.Base = value;
        }

        /// <summary>One of this player's requests for <paramref name="key"/> was refused. Returns the value to put back: the last
        /// confirmed value of the chain, or <paramref name="was"/> when no chain is known.</summary>
        public string Refused(string key, string was)
        {
            Entry e;
            if (key == null || !_chains.TryGetValue(key, out e)) return was;
            string back = e.Base;
            if (--e.Open <= 0) _chains.Remove(key);
            return back;
        }

        /// <summary>The value the host last confirmed for <paramref name="key"/> while a request for it is open, or null when none is. A digest
        /// taken meanwhile compares this, not the optimistic local value: the host's state at the compared stream number does not hold the
        /// open request yet (once it does, its replay is in the stream and has closed the chain).</summary>
        public string ConfirmedWhileOpen(string key, double now)
        {
            Entry e;
            if (key == null || !_chains.TryGetValue(key, out e) || now - e.At > StaleSeconds || now < e.At) return null;
            return e.Base;
        }

        public void Clear() { _chains.Clear(); }
    }
}
