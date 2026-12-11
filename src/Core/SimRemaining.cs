using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace TwoPointCoop.Core
{
    // Game-free bookkeeping of the second sim-authority wave (src/Mod/Bridge/Sim/SimRouting.cs, SimChallenges.cs, SimEmergency.cs,
    // SimStats.cs): patient routing mirror, field snapshots of challenge counters and month/year statistics, ambulance loads.
    // Tests: tests/SimRemainingTest.cs.

    /// <summary>Client: when to send a patient to the room the host's copy sends it to (diagnosis/treatment routing is a per-copy shuffle).
    /// The host's target must have been stable for <see cref="Settle"/> seconds (the entity frames lag the host's own sim), the local target
    /// must differ, the patient must be free to walk (caller's <c>canRedirect</c>), and one patient is redirected at most once per
    /// <see cref="Cooldown"/>. A patient with no local target at all waits <see cref="SettleIdle"/> (it may be about to pick one itself).</summary>
    public sealed class RouteBook
    {
        sealed class Entry { public int Host; public double Since; public double LastFix = double.NegativeInfinity; }
        readonly Dictionary<int, Entry> _e = new Dictionary<int, Entry>();
        public double Settle = 1.5, SettleIdle = 4, Cooldown = 6;
        public int Redirected, Agreed;

        /// <param name="hostTarget">NetId of the room the host's copy routes the patient to (0 = none / not a diagnosis or treatment trip).</param>
        /// <param name="localTarget">NetId of the room this copy routes it to (0 = none).</param>
        public bool ShouldRedirect(int patient, int hostTarget, int localTarget, bool canRedirect, double now)
        {
            if (patient <= 0) return false;
            if (hostTarget <= 0) { _e.Remove(patient); return false; }
            Entry e;
            if (!_e.TryGetValue(patient, out e)) { e = new Entry { Host = hostTarget, Since = now }; _e[patient] = e; }
            else if (e.Host != hostTarget) { e.Host = hostTarget; e.Since = now; }
            if (localTarget == hostTarget) { Agreed++; return false; }
            if (!canRedirect) return false;
            if (now - e.Since < (localTarget == 0 ? SettleIdle : Settle)) return false;
            if (now - e.LastFix < Cooldown) return false;
            e.LastFix = now; Redirected++;
            return true;
        }

        public void Forget(int patient) { _e.Remove(patient); }
        public void Clear() { _e.Clear(); }
        public int Count { get { return _e.Count; } }
        public string Report() { return "routes: redirected " + Redirected; }

        /// <summary>The entity-frame property: "room:reason".</summary>
        public static string Encode(int room, int reason) { return room.ToString(CultureInfo.InvariantCulture) + ":" + reason.ToString(CultureInfo.InvariantCulture); }
        public static bool Decode(string v, out int room, out int reason)
        {
            room = 0; reason = -1;
            if (string.IsNullOrEmpty(v)) return false;
            int c = v.IndexOf(':');
            return c > 0 && int.TryParse(v.Substring(0, c), NumberStyles.Integer, CultureInfo.InvariantCulture, out room)
                && int.TryParse(v.Substring(c + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out reason) && room > 0;
        }
    }

    /// <summary>Text snapshot of an object's fields (numbers, bools, strings, 1-D and 2-D arrays of those): what the host sends of its month
    /// and year statistics and challenge counters, and what a client writes back onto its own object of the same type. Fields of other types
    /// (dates, lists, references) are skipped. One "name=value" per line; arrays are "[a,b,c" and "{rows,cols|a,b,...".</summary>
    public static class FieldBlob
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        static bool Simple(Type t)
        {
            return t == typeof(int) || t == typeof(long) || t == typeof(float) || t == typeof(double) || t == typeof(bool) || t == typeof(string) || t == typeof(short) || t == typeof(byte);
        }

        public static bool Supported(Type t)
        {
            if (Simple(t)) return true;
            return t.IsArray && Simple(t.GetElementType()) && (t.GetArrayRank() == 1 || t.GetArrayRank() == 2);
        }

        static string One(object v)
        {
            if (v == null) return "";
            if (v is float) return ((float)v).ToString("R", CultureInfo.InvariantCulture);
            if (v is double) return ((double)v).ToString("R", CultureInfo.InvariantCulture);
            if (v is bool) return (bool)v ? "1" : "0";
            if (v is string) return ((string)v).Replace("\\", "\\\\").Replace("\n", "\\n").Replace(",", "\\c").Replace("|", "\\p");
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        static object Parse(string s, Type t)
        {
            if (t == typeof(string)) return s.Replace("\\p", "|").Replace("\\c", ",").Replace("\\n", "\n").Replace("\\\\", "\\");
            if (t == typeof(bool)) return s == "1";
            if (t == typeof(float)) return float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (t == typeof(double)) return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
            return Convert.ChangeType(long.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture), t, CultureInfo.InvariantCulture);
        }

        static IEnumerable<FieldInfo> Fields(Type t, IList<string> names)
        {
            if (names == null)
            {
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public))
                    if (!f.IsInitOnly && Supported(f.FieldType)) yield return f;
                yield break;
            }
            foreach (string n in names)
            {
                FieldInfo f = Find(t, n);
                if (f != null && Supported(f.FieldType)) yield return f;
            }
        }

        // Sweep 11 (performance): the field of a name on a type (any visibility, base classes too; null when none), kept once found.
        // Sub-goal counters ("sgoal") are encoded every 2 s on the host and applied every second on a client.
        static readonly Dictionary<Type, Dictionary<string, FieldInfo>> Found = new Dictionary<Type, Dictionary<string, FieldInfo>>();

        static FieldInfo Find(Type t, string name)
        {
            lock (Found)
            {
                Dictionary<string, FieldInfo> byName; FieldInfo f;
                if (!Found.TryGetValue(t, out byName)) Found[t] = byName = new Dictionary<string, FieldInfo>(StringComparer.Ordinal);
                if (byName.TryGetValue(name, out f)) return f;
                for (Type c = t; c != null && f == null; c = c.BaseType) f = c.GetField(name, Any | BindingFlags.DeclaredOnly);
                if (f != null) byName[name] = f;   // misses are not kept: names in an Apply blob come from the network
                return f;
            }
        }

        /// <summary>The fields named (any visibility, base classes too), or every public writable field when <paramref name="names"/> is null.</summary>
        public static string Encode(object o, IList<string> names = null)
        {
            if (o == null) return "";
            var sb = new StringBuilder();
            foreach (FieldInfo f in Fields(o.GetType(), names))
            {
                object v = f.GetValue(o);
                sb.Append(f.Name).Append('=');
                var a = v as Array;
                if (a != null && a.Rank == 1)
                {
                    sb.Append('[');
                    for (int i = 0; i < a.Length; i++) { if (i > 0) sb.Append(','); sb.Append(One(a.GetValue(i))); }
                }
                else if (a != null)
                {
                    int r = a.GetLength(0), c = a.GetLength(1);
                    sb.Append('{').Append(r).Append(',').Append(c).Append('|');
                    for (int i = 0; i < r; i++) for (int j = 0; j < c; j++) { if (i + j > 0) sb.Append(','); sb.Append(One(a.GetValue(i, j))); }
                }
                else sb.Append(One(v));
                sb.Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>Write the values of <paramref name="blob"/> onto <paramref name="o"/>. Unknown names, other types and bad values are skipped;
        /// an array of another size is replaced. Returns the number of fields that changed.</summary>
        public static int Apply(object o, string blob)
        {
            if (o == null || string.IsNullOrEmpty(blob)) return 0;
            int changed = 0;
            Type t = o.GetType();
            foreach (string line in blob.Split('\n'))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string name = line.Substring(0, eq), val = line.Substring(eq + 1);
                FieldInfo f = Find(t, name);
                if (f == null || f.IsInitOnly && !f.FieldType.IsArray || !Supported(f.FieldType)) continue;
                try
                {
                    Type ft = f.FieldType;
                    if (ft.IsArray && ft.GetArrayRank() == 1)
                    {
                        if (val.Length == 0 || val[0] != '[') continue;
                        string body = val.Substring(1);
                        string[] parts = body.Length == 0 ? new string[0] : body.Split(',');
                        Type et = ft.GetElementType();
                        var cur = f.GetValue(o) as Array;
                        bool diff = cur == null || cur.Length != parts.Length;
                        Array next = diff ? Array.CreateInstance(et, parts.Length) : cur;
                        for (int i = 0; i < parts.Length; i++)
                        {
                            object v = Parse(parts[i], et);
                            if (!diff && Equals(cur.GetValue(i), v)) continue;
                            next.SetValue(v, i); diff = true;
                        }
                        if (diff) { if (!ReferenceEquals(next, cur)) f.SetValue(o, next); changed++; }
                    }
                    else if (ft.IsArray)
                    {
                        if (val.Length == 0 || val[0] != '{') continue;
                        int bar = val.IndexOf('|');
                        string[] dims = val.Substring(1, bar - 1).Split(',');
                        int r = int.Parse(dims[0], CultureInfo.InvariantCulture), c = int.Parse(dims[1], CultureInfo.InvariantCulture);
                        string body = val.Substring(bar + 1);
                        string[] parts = body.Length == 0 ? new string[0] : body.Split(',');
                        if (parts.Length != r * c) continue;
                        Type et = ft.GetElementType();
                        var cur = f.GetValue(o) as Array;
                        bool diff = cur == null || cur.GetLength(0) != r || cur.GetLength(1) != c;
                        Array next = diff ? Array.CreateInstance(et, r, c) : cur;
                        for (int i = 0; i < r; i++)
                            for (int j = 0; j < c; j++)
                            {
                                object v = Parse(parts[i * c + j], et);
                                if (!diff && Equals(cur.GetValue(i, j), v)) continue;
                                next.SetValue(v, i, j); diff = true;
                            }
                        if (diff) { if (!ReferenceEquals(next, cur)) f.SetValue(o, next); changed++; }
                    }
                    else
                    {
                        object v = Parse(val, ft);
                        if (Equals(f.GetValue(o), v)) continue;
                        f.SetValue(o, v); changed++;
                    }
                }
                catch (FormatException) { }
                catch (OverflowException) { }
            }
            return changed;
        }
    }

    /// <summary>Host: the last snapshot sent per key, so a snapshot goes out only when it changed.</summary>
    public sealed class SentBook
    {
        readonly Dictionary<string, string> _last = new Dictionary<string, string>(StringComparer.Ordinal);
        public bool Changed(string key, string value)
        {
            string old;
            if (_last.TryGetValue(key, out old) && old == value) return false;
            _last[key] = value; return true;
        }
        /// <summary>Drop keys that are not live any more (ended challenges).</summary>
        public void Keep(ICollection<string> live)
        {
            var gone = new List<string>();
            foreach (string k in _last.Keys) if (!live.Contains(k)) gone.Add(k);
            foreach (string k in gone) _last.Remove(k);
        }
        public void Clear() { _last.Clear(); }
        public int Count { get { return _last.Count; } }
    }

    /// <summary>Client: patients the host put into one of its player ambulances (keyed by the ambulance item's NetId), waiting for this
    /// copy's ambulance with that item to pick them up at the emergency. Entries older than <see cref="MaxWaitSeconds"/> are given up
    /// (the patients are let out at the hospital instead).</summary>
    public sealed class AmbulanceLoads
    {
        sealed class Load { public readonly List<int> Patients = new List<int>(); public double Since; }
        readonly Dictionary<int, Load> _l = new Dictionary<int, Load>();
        public double MaxWaitSeconds = 120;
        public int Boarded, Late, GivenUp;

        public void Add(int item, IEnumerable<int> patients, double now)
        {
            Load l;
            if (!_l.TryGetValue(item, out l)) { l = new Load { Since = now }; _l[item] = l; }
            foreach (int p in patients) if (p > 0 && !l.Patients.Contains(p)) l.Patients.Add(p);
        }

        /// <summary>The patients waiting for this ambulance item (removed from the book).</summary>
        public List<int> Take(int item)
        {
            Load l;
            if (!_l.TryGetValue(item, out l)) return new List<int>();
            _l.Remove(item); Boarded += l.Patients.Count;
            return l.Patients;
        }

        public int Waiting(int item) { Load l; return _l.TryGetValue(item, out l) ? l.Patients.Count : 0; }

        /// <summary>Loads that waited too long: item -> patients (removed from the book).</summary>
        public Dictionary<int, List<int>> Expired(double now)
        {
            var r = new Dictionary<int, List<int>>();
            foreach (var kv in _l) if (now - kv.Value.Since > MaxWaitSeconds) r[kv.Key] = kv.Value.Patients;
            foreach (int k in r.Keys) { _l.Remove(k); GivenUp += r[k].Count; }
            return r;
        }

        public void Clear() { _l.Clear(); }
        public int Count { get { return _l.Count; } }
        public string Report() { return "ambulance loads: boarded " + Boarded + ", late " + Late + ", given up " + GivenUp + ", waiting " + _l.Count; }
    }

    /// <summary>Client: statistics the host sent for a period this copy has not reached yet (keyed "m|y|m|d" / "y|y|m|d"), applied when
    /// this copy's own month or year rolls over. Capped: the oldest goes first.</summary>
    public sealed class PendingStats
    {
        readonly List<KeyValuePair<string, string>> _p = new List<KeyValuePair<string, string>>();
        public int Cap = 8;
        public void Put(string key, string blob)
        {
            _p.RemoveAll(kv => kv.Key == key);
            _p.Add(new KeyValuePair<string, string>(key, blob));
            while (_p.Count > Cap) _p.RemoveAt(0);
        }
        /// <summary>Take the entries <paramref name="apply"/> accepts (returns true); the rest stay.</summary>
        public int Drain(Func<string, string, bool> apply)
        {
            int n = 0;
            for (int i = _p.Count - 1; i >= 0; i--) if (apply(_p[i].Key, _p[i].Value)) { _p.RemoveAt(i); n++; }
            return n;
        }
        public static string Key(string kind, int year, int month, int day)
        {
            return kind + "|" + year.ToString(CultureInfo.InvariantCulture) + "|" + month.ToString(CultureInfo.InvariantCulture) + "|" + day.ToString(CultureInfo.InvariantCulture);
        }
        public void Clear() { _p.Clear(); }
        public int Count { get { return _p.Count; } }
    }
}
