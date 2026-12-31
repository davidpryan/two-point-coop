using System;
using System.Collections.Generic;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>
    /// Digest keys named "slow.*" hold state that each copy changes on its own clock but that must end up the same: a level script's
    /// objectives (each copy creates them when its own script gets there, src/Mod/Bridge/LevelMessages.cs) or anything else that follows
    /// the stream only loosely. A difference in such a key counts as a mismatch only once it has lasted SlowKeySeconds without a
    /// digest in which the key matched, so the seconds one copy runs ahead never read as a desync, while a copy that stays behind for
    /// good (PC run, coop-career on level 906, 0.14.45: a client an objective behind, which nothing noticed) is resynced.
    /// A key that differed long enough to count when a load came (the resync it caused, as a rule) and then differs for the whole
    /// grace again after that load is not counted again in that session: the host's save did not end it, so the copies differ in
    /// something a load does not carry (each player's own career data a level script may read), and resyncing for it again would
    /// only repeat. It is still reported (Muted).
    /// </summary>
    public sealed class SlowKeys
    {
        public const string Prefix = "slow.";
        readonly Dictionary<string, double> _since = new Dictionary<string, double>(StringComparer.Ordinal);
        readonly HashSet<string> _muted = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _suspect = new HashSet<string>(StringComparer.Ordinal);   // counted before the last load

        public static bool IsSlow(string key) { return key != null && key.StartsWith(Prefix, StringComparison.Ordinal); }

        /// <summary>The key differs in this digest: true once it has differed for at least <paramref name="grace"/> seconds.</summary>
        public bool Counts(string key, double now, double grace)
        {
            double first;
            if (!_since.TryGetValue(key, out first)) { _since[key] = now; first = now; }
            if (now - first < grace || _muted.Contains(key)) return false;
            if (_suspect.Remove(key)) { _muted.Add(key); return false; }   // the load it caused did not end it
            return true;
        }

        /// <summary>The key matched in this digest.</summary>
        public void Matched(string key) { _since.Remove(key); _suspect.Remove(key); }

        /// <summary>A load (resync or join): differences start over. A key that had already differed for <paramref name="grace"/>
        /// seconds is muted for the rest of the session if it then differs for the whole grace again.</summary>
        public void Loaded(double now, double grace)
        {
            foreach (var kv in _since) if (now - kv.Value >= grace) _suspect.Add(kv.Key);
            _since.Clear();
        }

        /// <summary>A new level: what was muted or suspect in the last one says nothing about this one (sweep 20, S20-S4).</summary>
        public void NewLevel() { _since.Clear(); _suspect.Clear(); _muted.Clear(); }

        /// <summary>True when a difference in <paramref name="key"/> no longer counts (a load did not end it before).</summary>
        public bool Muted(string key) { return _muted.Contains(key); }

        public int Pending { get { return _since.Count; } }
    }
}
