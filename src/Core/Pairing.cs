using System;
using System.Collections.Generic;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// Pairing of objects that each copy makes with its own id (the game's per-session ids differ between copies) with
    /// the host's objects, by kind and distance, free of game types: for a spawn the client made itself (a patient that
    /// walked in, a delivered item) and the host's NetId for it. With several objects of one kind close together the
    /// old one-by-one rule (each host object takes the nearest free local one) can cross the pairs. The closest rule
    /// ranks every possible pair (same kind, within the radius) by distance and takes the closest first, then the next
    /// closest among those left; a tie keeps the host's order, then the local one, so both copies' logs read the same.
    /// </summary>
    public static class Pairing
    {
        /// <summary>A unit to pair: its id, kind (blueprint, compared without case) and position.</summary>
        public struct Spot
        {
            public string Id, Kind; public float X, Y, Z;
            public Spot(string id, string kind, float x, float y, float z) { Id = id; Kind = kind ?? ""; X = x; Y = y; Z = z; }
            public float Distance(Spot o) { float dx = X - o.X, dy = Y - o.Y, dz = Z - o.Z; return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz); }
        }

        /// <summary>One pair: indexes into the host list and the local list, and their distance.</summary>
        public struct Match { public int Host, Local; public float Distance; }

        static bool SameKind(Spot a, Spot b) { return string.Equals(a.Kind, b.Kind, StringComparison.OrdinalIgnoreCase); }

        /// <summary>
        /// Pairs host units with local units of the same kind within radius. closest true: the closest pairs first
        /// (see the class); false: each host unit in turn takes its nearest free local unit (the rule before).
        /// A unit is in at most one pair; units without a partner are left out.
        /// </summary>
        public static List<Match> Pair(IList<Spot> host, IList<Spot> local, float radius, bool closest)
        {
            var result = new List<Match>();
            if (host == null || local == null || host.Count == 0 || local.Count == 0) return result;
            var localTaken = new bool[local.Count];
            if (!closest)
            {
                for (int h = 0; h < host.Count; h++)
                {
                    int best = -1; float bestDistance = radius;
                    for (int l = 0; l < local.Count; l++)
                    {
                        if (localTaken[l] || !SameKind(host[h], local[l])) continue;
                        float d = host[h].Distance(local[l]);
                        if (d <= bestDistance) { best = l; bestDistance = d; }
                    }
                    if (best < 0) continue;
                    localTaken[best] = true;
                    result.Add(new Match { Host = h, Local = best, Distance = bestDistance });
                }
                return result;
            }
            var all = new List<Match>();
            for (int h = 0; h < host.Count; h++)
                for (int l = 0; l < local.Count; l++)
                {
                    if (!SameKind(host[h], local[l])) continue;
                    float d = host[h].Distance(local[l]);
                    if (d <= radius) all.Add(new Match { Host = h, Local = l, Distance = d });
                }
            // A stable order: distance, then the host's order, then the local one.
            all.Sort((a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Host != b.Host ? a.Host.CompareTo(b.Host) : a.Local.CompareTo(b.Local));
            var hostTaken = new bool[host.Count];
            foreach (Match m in all)
            {
                if (hostTaken[m.Host] || localTaken[m.Local]) continue;
                hostTaken[m.Host] = true; localTaken[m.Local] = true;
                result.Add(m);
            }
            result.Sort((a, b) => a.Host.CompareTo(b.Host));
            return result;
        }

        /// <summary>The sum of the pairs' distances (for the log and the tests).</summary>
        public static float Total(IList<Match> pairs)
        {
            float t = 0; foreach (Match m in pairs) t += m.Distance; return t;
        }
    }
}
