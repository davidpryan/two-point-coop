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
    /// A copy that reaches a value the host had meanwhile is following, not stuck: the seconds then count from when the host left that
    /// value. Without this a copy a few seconds behind through a chain of objectives added those seconds up, when no digest happened to
    /// be comparable in the moments the two agreed (a far-away link; SessionStressTest).
    /// </summary>
    public sealed class SlowKeys
    {
        public const string Prefix = "slow.";
        readonly Dictionary<string, double> _since = new Dictionary<string, double>(StringComparer.Ordinal);
        readonly HashSet<string> _muted = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _suspect = new HashSet<string>(StringComparer.Ordinal);   // counted before the last load

        public static bool IsSlow(string key) { return key != null && key.StartsWith(Prefix, StringComparison.Ordinal); }

        /// <summary>Longer than this between two digests is time nobody compared: the host away from its level (a menu, the map; the copies
        /// stand still then and cannot catch up) or a stalled link. It does not count as time a difference lasted.</summary>
        public const double MaxDigestGap = 5;
        double _digestAt = double.NaN;

        /// <summary>A digest came (comparable or not); call before looking at its keys.</summary>
        public void Digest(double now)
        {
            double gap = now - _digestAt; _digestAt = now;
            if (!(gap > MaxDigestGap)) return;
            foreach (string key in new List<string>(_since.Keys)) _since[key] += gap;
            foreach (var seen in _host.Values) for (int i = 0; i < seen.Count; i++) seen[i] = new KeyValuePair<string, double>(seen[i].Key, seen[i].Value + gap);
        }

        const int MaxHostValues = 64;
        readonly Dictionary<string, List<KeyValuePair<string, double>>> _host = new Dictionary<string, List<KeyValuePair<string, double>>>(StringComparer.Ordinal);   // the host's values during this difference, and when each was first seen

        /// <summary>As the other Counts, with both values: catching up to a value the host had restarts the seconds (see the class).</summary>
        public bool Counts(string key, string host, string mine, double now, double grace)
        {
            List<KeyValuePair<string, double>> seen;
            if (!_host.TryGetValue(key, out seen) || !_since.ContainsKey(key)) _host[key] = seen = new List<KeyValuePair<string, double>>();
            if (seen.Count == 0 || seen[seen.Count - 1].Key != host) seen.Add(new KeyValuePair<string, double>(host, now));
            if (seen.Count > MaxHostValues) seen.RemoveAt(0);
            int at = mine == null ? -1 : seen.FindLastIndex(x => x.Key == mine);
            if (at >= 0 && at < seen.Count - 1)
            {
                seen.RemoveRange(0, at + 1);
                _since[key] = seen[0].Value; _suspect.Remove(key);
            }
            return Counts(key, now, grace);
        }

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
        public void Matched(string key) { _since.Remove(key); _host.Remove(key); _suspect.Remove(key); }

        /// <summary>A load (resync or join): differences start over. A key that had already differed for <paramref name="grace"/>
        /// seconds is muted for the rest of the session if it then differs for the whole grace again.</summary>
        public void Loaded(double now, double grace)
        {
            foreach (var kv in _since) if (now - kv.Value >= grace) _suspect.Add(kv.Key);
            _since.Clear(); _host.Clear();
        }

        /// <summary>A new level: what was muted or suspect in the last one says nothing about this one (sweep 20, S20-S4).</summary>
        public void NewLevel() { _since.Clear(); _host.Clear(); _suspect.Clear(); _muted.Clear(); }

        /// <summary>True when a difference in <paramref name="key"/> no longer counts (a load did not end it before).</summary>
        public bool Muted(string key) { return _muted.Contains(key); }

        public int Pending { get { return _since.Count; } }
    }
}
