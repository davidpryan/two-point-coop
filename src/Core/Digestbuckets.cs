using System;
using System.Collections.Generic;
using System.Linq;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// Gap 11 (state digest): the periodic digest is a flat list of named values. A bucket is the part of a key before its
    /// first dot ("money", "rooms", "staff", ...). A check that finds differences says which buckets they are in, and a
    /// bucket fingerprint (one number over a bucket's keys and values) lets two copies' reports be compared at a glance.
    /// Game-free. No wire change: the values themselves still travel, the buckets are made on each side from them.
    /// </summary>
    public static class Digestbuckets
    {
        public const string NoBucket = "(none)";

        public static string BucketOf(string key)
        {
            if (string.IsNullOrEmpty(key)) return NoBucket;
            int dot = key.IndexOf('.');
            return dot <= 0 ? NoBucket : key.Substring(0, dot);
        }

        /// <summary>Fingerprint of one bucket: FNV-1a over its keys and values in ordinal key order; 0 when it has none.</summary>
        public static uint Fingerprint(Dictionary<string, string> digest, string bucket)
        {
            if (digest == null) return 0;
            uint h = 2166136261; bool any = false;
            foreach (var kv in digest.Where(x => BucketOf(x.Key) == bucket).OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                any = true;
                foreach (char c in kv.Key) h = (h ^ c) * 16777619;
                h = (h ^ 0x1F) * 16777619;
                foreach (char c in kv.Value ?? "") h = (h ^ c) * 16777619;
                h = (h ^ 0x1E) * 16777619;
            }
            return any ? h : 0;
        }

        /// <summary>All buckets of a digest with their fingerprints, sorted by name.</summary>
        public static SortedDictionary<string, uint> Fingerprints(Dictionary<string, string> digest)
        {
            var r = new SortedDictionary<string, uint>(StringComparer.Ordinal);
            if (digest == null) return r;
            foreach (string b in digest.Keys.Select(BucketOf).Distinct()) r[b] = Fingerprint(digest, b);
            return r;
        }

        /// <summary>The buckets whose fingerprints differ between two digests (a bucket only one side has counts), sorted.</summary>
        public static List<string> DifferingBuckets(Dictionary<string, string> host, Dictionary<string, string> mine)
        {
            var a = Fingerprints(host); var b = Fingerprints(mine);
            var names = new SortedSet<string>(a.Keys.Concat(b.Keys), StringComparer.Ordinal);
            return names.Where(n => { uint x, y; bool ha = a.TryGetValue(n, out x), hb = b.TryGetValue(n, out y); return ha != hb || (ha && x != b[n]); }).ToList();
        }

        /// <summary>"money 3, rooms 1" from difference lines ("key: host=.. here=.."); "" when there are none.</summary>
        public static string Summary(IEnumerable<string> differences)
        {
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (string d in differences)
            {
                int colon = d.IndexOf(':');
                string b = BucketOf(colon < 0 ? d : d.Substring(0, colon));
                int n; counts.TryGetValue(b, out n); counts[b] = n + 1;
            }
            return string.Join(", ", counts.Select(kv => kv.Key + " " + kv.Value).ToArray());
        }
    }
}
