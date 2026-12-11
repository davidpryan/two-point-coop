using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TwoPointCoop.Core
{
    // Game-free parts of the host rolls that used to stay local (docs/GAPS-REVIEW.md N9): raccoon raids, alien flash appearances and
    // low-hygiene status effects (src/Mod/Bridge/Sim/SimHostRolls.cs). Tests: tests/HostRollsTest.cs.

    /// <summary>Client: host events about one numbered character (a status effect on or off, an alien flash) that can arrive before the
    /// character exists here (an entity frame or a late bind brings it). Kept in arrival order per id and handed out once the id
    /// resolves; an id that never resolves is dropped after <see cref="Ttl"/> seconds. Unlike FollowupBook these are one-shot events:
    /// a recreated character is not given them again (the snapshot or the next event carries the state).</summary>
    public sealed class RollQueue
    {
        sealed class Ev { public int Id; public byte[] Payload; public double At; }
        readonly List<Ev> _q = new List<Ev>();
        public double Ttl = 60;
        public int Max = 512;
        public int Expired, Dropped;

        public void Add(int id, byte[] payload, double now)
        {
            if (id <= 0) return;
            _q.Add(new Ev { Id = id, Payload = payload, At = now });
            while (_q.Count > Max) { _q.RemoveAt(0); Dropped++; }
        }

        /// <summary>The events whose id resolves now, oldest first (removed from the queue); expired ones are dropped.</summary>
        public List<KeyValuePair<int, byte[]>> Take(Func<int, bool> exists, double now)
        {
            var ready = new List<KeyValuePair<int, byte[]>>();
            if (_q.Count == 0) return ready;
            var keep = new List<Ev>(_q.Count);
            var known = new Dictionary<int, bool>();
            foreach (Ev e in _q)
            {
                bool ok;
                if (!known.TryGetValue(e.Id, out ok)) { ok = exists(e.Id); known[e.Id] = ok; }
                if (ok) ready.Add(new KeyValuePair<int, byte[]>(e.Id, e.Payload));
                else if (now - e.At > Ttl) Expired++;
                else keep.Add(e);
            }
            _q.Clear(); _q.AddRange(keep);
            return ready;
        }

        public int Count { get { return _q.Count; } }
        public void Clear() { _q.Clear(); }
    }

    /// <summary>Raccoon raid (ChallengeRacoonAttack): which bins are still to be raided. The host picks them (FindBinsToAttack,
    /// RandomItem) and pops one per attack on its own random timer; a client's own attacks are blocked and each host attack carries
    /// the host's remaining list (bin NetIds), which becomes the client's.</summary>
    public static class RaccoonBins
    {
        /// <summary>The client's new to-raid list: the host's remaining bins, in the host's order, that exist here (0 = no NetId here),
        /// without the bin being attacked now and without repeats.</summary>
        public static List<int> Merge(int attacked, IEnumerable<int> hostRemaining, Func<int, bool> existsHere)
        {
            var seen = new HashSet<int>();
            var res = new List<int>();
            foreach (int id in hostRemaining ?? Enumerable.Empty<int>())
            {
                if (id <= 0 || id == attacked || !seen.Add(id)) continue;
                if (existsHere != null && !existsHere(id)) continue;
                res.Add(id);
            }
            return res;
        }
    }

    /// <summary>Order-free lines for the bot digest keys of these rolls: "id:value" pairs sorted by id, joined with ';'.</summary>
    public static class RollDigest
    {
        public static string Line(IEnumerable<KeyValuePair<int, string>> pairs)
        {
            var l = (pairs ?? Enumerable.Empty<KeyValuePair<int, string>>()).Where(kv => kv.Key > 0).OrderBy(kv => kv.Key).ThenBy(kv => kv.Value, StringComparer.Ordinal)
                .Select(kv => kv.Key.ToString(CultureInfo.InvariantCulture) + ":" + (kv.Value ?? ""));
            return string.Join(";", l.ToArray());
        }
    }
}
