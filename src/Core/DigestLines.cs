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
        public static string Item(string def, float x, float z, float rot) { return Item(def, HalfTile(x), HalfTile(z), Degrees(rot)); }

        /// <summary>The same line from grid values already rounded (<see cref="HalfTile"/>, <see cref="Degrees"/>).</summary>
        public static string Item(string def, int hx, int hz, int deg)
        {
            return (def ?? "") + "@" + hx.ToString(CultureInfo.InvariantCulture) + "," + hz.ToString(CultureInfo.InvariantCulture) + "r" + deg.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>A room's "who can use" membership (WhoCanUseRoom groups of member flags) as 0/1 per member, groups split by '|'
        /// ("" for a room type with no groups). Sweep 36 (S36-S2): part of world.roomsettings.</summary>
        public static string Groups(IList<bool[]> groups)
        {
            if (groups == null) return "";
            var parts = new string[groups.Count];
            for (int i = 0; i < parts.Length; i++) parts[i] = groups[i] == null ? "" : Flags(groups[i]);
            return string.Join("|", parts);
        }

        /// <summary>Sweep 36 (S36-S1): the open flag a copy reports for a room in slow.roomopen. A room this copy has in blueprint edit is
        /// closed by the edit here only (BuildingLogic.TransitionToEditRoomBlueprintState), so it reports the state it had before the edit,
        /// which every other copy still has.</summary>
        public static bool ReportedOpen(bool isOpen, bool inLocalEdit, bool openBeforeEdit) { return inLocalEdit ? openBeforeEdit : isOpen; }

        /// <summary>Sweep 36 (S36-S1): after a cancelled blueprint edit (LeaveCurrentState(false), which calls Room.Open() unconditionally on
        /// the editor's copy only) the room must be closed again when it was closed before the edit and is open now.</summary>
        public static bool CloseAfterEditCancel(bool openBeforeEdit, bool isOpenNow) { return !openBeforeEdit && isOpenNow; }

        /// <summary>Sweep 37 (S37-S1): one job applicant in slow.applicants, "Type:key" ("?" for an applicant without the host's key, which
        /// no other copy can match). Hashed order-free (<see cref="Hash"/>), so pool order never matters.</summary>
        public static string Applicant(string type, string key) { return (type ?? "") + ":" + (string.IsNullOrEmpty(key) ? "?" : key); }

        /// <summary>Sweep 53 (S53-1): one price modifier in world.prices, "Type/Name=value", or null for 0. PriceModifiers adds an entry only
        /// on SetModifier, so a copy that never touched a row (no entry) and one that set it back to 0 hold the same price: 0 is left out.</summary>
        public static string Price(string type, string name, int value)
        {
            if (value == 0) return null;
            return (type ?? "") + "/" + (name ?? "") + "=" + value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Sweep 56 (S56-1): one hospital setting in slow.policy, "name=value". The value is the last one the host confirmed while
        /// this copy has a request for it open (<paramref name="confirmedWhileOpen"/>, OptimisticChain.ConfirmedWhileOpen), else the
        /// local value; floats come in round-trip ("R") text, the same text the request and the host's replay carry.</summary>
        public static string Setting(string name, string local, string confirmedWhileOpen = null)
        {
            return (name ?? "") + "=" + (confirmedWhileOpen ?? local ?? "");
        }

        /// <summary>Sweep 56 (S56-1): one work-life balance slider in slow.policy, "wlb/type/rank=value" (rank -1: every rank).</summary>
        public static string WorkLife(int type, int rank, string local, string confirmedWhileOpen = null)
        {
            return Setting("wlb/" + type.ToString(CultureInfo.InvariantCulture) + "/" + rank.ToString(CultureInfo.InvariantCulture), local, confirmedWhileOpen);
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
    /// Sweep 11 (performance): the digest runs every second on the host and on each client, and a late-game hospital has about 2000
    /// counted items. This keeps each item's line between digests (keyed by the item object, checked against the definition key and
    /// the rounded grid values, so the text is exactly what <see cref="DigestLines.Item(string,float,float,float)"/> gives) and only
    /// builds a new string when one of them changed. Call <see cref="Line"/> for every item of a pass, then <see cref="EndPass"/>:
    /// items not seen in the pass are forgotten.
    /// </summary>
    public sealed class ItemLineCache
    {
        sealed class Entry { public string Def, Text; public int X, Z, Deg; }
        sealed class ByRef : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) { return ReferenceEquals(a, b); }
            public int GetHashCode(object o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }
        }
        Dictionary<object, Entry> _cur = new Dictionary<object, Entry>(new ByRef()), _prev = new Dictionary<object, Entry>(new ByRef());
        public int Built;   // lines built (not reused) since the cache was made; for tests and the benchmark

        public string Line(object item, string def, float x, float z, float rot)
        {
            def = def ?? "";
            int hx = DigestLines.HalfTile(x), hz = DigestLines.HalfTile(z), deg = DigestLines.Degrees(rot);
            Entry e;
            if (!_cur.TryGetValue(item, out e) && _prev.TryGetValue(item, out e)) _cur[item] = e;
            if (e == null) { e = new Entry(); _cur[item] = e; }
            else if (e.X == hx && e.Z == hz && e.Deg == deg && string.Equals(e.Def, def, StringComparison.Ordinal)) return e.Text;
            e.Def = def; e.X = hx; e.Z = hz; e.Deg = deg; e.Text = DigestLines.Item(def, hx, hz, deg); Built++;
            return e.Text;
        }

        public void EndPass() { var t = _prev; _prev = _cur; _cur = t; _cur.Clear(); }
    }

    /// <summary>
    /// <see cref="DigestLines.Hash"/> with a memory of the last input: the same lines in the same order (the digest walks rooms and
    /// floor plans in a stable order) give the last value back without sorting or hashing again. The value is always exactly
    /// DigestLines.Hash of the lines; the given list may be sorted.
    /// </summary>
    public sealed class LineHasher
    {
        List<string> _last;
        string _value;

        public string Hash(List<string> lines)
        {
            if (_last != null && _last.Count == lines.Count)
            {
                int i = 0;
                while (i < lines.Count && string.Equals(lines[i], _last[i], StringComparison.Ordinal)) i++;
                if (i == lines.Count) return _value;
            }
            if (_last == null) _last = new List<string>(lines); else { _last.Clear(); _last.AddRange(lines); }
            _value = DigestLines.Hash(lines);
            return _value;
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
