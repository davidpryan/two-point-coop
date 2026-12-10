using System;
using System.Collections.Generic;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// Thread "pairclosest" (game data scan row 4 and the late-chapter clones), free of game types. Units that each
    /// copy makes with its own random id (script spawns, summons, encounter spawns) are paired with the host's by kind
    /// and distance: ScriptMatch (src/Campwire.cs) for units a level script made, GameBridge.PairSummons for every other
    /// unit the host's snapshot names that this copy does not know.
    /// Both took the host's units one by one and gave each the nearest free local unit of the same kind. With several
    /// units of one kind close together (a wave from one spawner group; the Lantern King's five clones, which share
    /// one blueprint and one name) that can cross the pairs: the first host unit takes the local unit that is the
    /// second's own twin, the second then takes a further one, and corrections pull both across the room. With the
    /// switch on, every possible pair (same kind, within the radius) is ranked by distance and the closest is taken
    /// first, then the next closest among the units left, and so on; a tie keeps the host's order, then the local one,
    /// so both copies' logs read the same. Off: the old one-by-one rule.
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
