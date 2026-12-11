using System;
using System.Collections.Generic;
using System.Globalization;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// Game-free half of the stronger out-of-step check (src/Mod/Bridge/DigestHashes.cs). The game side turns each piece of
    /// request-first state (a placed item, a research desk, a staff salary) into one text line; here the lines are put in a fixed
    /// order and hashed, so two copies that hold the same set give the same value whatever order their lists are in.
    /// Positions are compared on a half-tile grid and rotations in whole degrees (0..359): an item placed at x.0 or x.5 lands far
    /// from a rounding edge, so float noise of a replayed position never changes the key.
    /// </summary>
    public static class DigestLines
    {
        /// <summary>32-bit FNV-1a over the lines in ordinal order (each followed by a newline), as "hash/count". The list is sorted in place.</summary>
        public static string Hash(List<string> lines)
        {
            lines.Sort(StringComparer.Ordinal);
            uint h = 2166136261;
            unchecked
            {
                foreach (string s in lines)
                {
                    foreach (char c in s) h = (h ^ c) * 16777619;
                    h = (h ^ '\n') * 16777619;
                }
            }
            return h.ToString("x8", CultureInfo.InvariantCulture) + "/" + lines.Count.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>A world coordinate on the half-tile grid (3.5 -> 7, 3.9999 -> 8, 4.0001 -> 8).</summary>
        public static int HalfTile(float v) { return (int)Math.Floor(v * 2.0 + 0.5); }

        /// <summary>A rotation in whole degrees, 0..359 (-90 and 270 are the same; 359.9996 is 0).</summary>
        public static int Degrees(float r)
        {
            int d = (int)Math.Floor(r + 0.5);
            d %= 360;
            return d < 0 ? d + 360 : d;
        }

        /// <summary>One placed item: definition name, half-tile x and z, rotation in degrees.</summary>
        public static string Item(string def, float x, float z, float rot)
        {
            return (def ?? "") + "@" + HalfTile(x).ToString(CultureInfo.InvariantCulture) + "," + HalfTile(z).ToString(CultureInfo.InvariantCulture) + "r" + Degrees(rot).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Flags as a string of 0/1 (plots bought, loans active), in list order.</summary>
        public static string Flags(IList<bool> flags)
        {
            var c = new char[flags.Count];
            for (int i = 0; i < c.Length; i++) c[i] = flags[i] ? '1' : '0';
            return new string(c);
        }
    }

    /// <summary>
    /// Finding a host-numbered object (pests, src/Mod/Bridge/Sim/SimPests.cs) that may not be bound yet. Objects that came with the
    /// host's save have the host's game id on every copy that loaded those bytes (Entity._ID is saved), so a message carries both the
    /// key and the host's game id: the key wins when bound; else the game id. A client looks only among its unbound objects (the
    /// ones it made from a host decision are bound, and their game ids come from its own counter); the host looks among all of its
    /// own. Two candidates with the same game id find nothing rather than a guess.
    /// </summary>
    public static class LooseBind
    {
        public static T Resolve<T>(NetIds<T> ids, int key, int gameId, IEnumerable<T> live, Func<T, int> gameIdOf, bool onlyUnbound) where T : class
        {
            var all = new List<T>(live);
            T o;
            if (key > 0 && ids.TryGet(key, out o))
            {
                if (all.Exists(x => ReferenceEquals(x, o))) return o;
                ids.Remove(key);   // stale: that object is gone here
            }
            if (gameId == 0) return null;
            T hit = null;
            foreach (T x in all)
            {
                if (gameIdOf(x) != gameId || (onlyUnbound && ids.IdOf(x) != 0)) continue;
                if (hit != null) return null;   // ambiguous
                hit = x;
            }
            if (hit != null && key > 0 && onlyUnbound) ids.Bind(key, hit);
            return hit;
        }
    }
}
