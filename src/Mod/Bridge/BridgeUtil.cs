using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using FullInspector;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    /// <summary>Reflection helpers for private game members (all failures throw with the member name).</summary>
    internal static class Refl
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        // Sweep 11 (performance): found fields are kept per (type, name); Get/Set run every second or more in several ticks (time tunnel,
        // the held new hire in each digest, challenge state). A missing field is looked up again and still throws.
        static readonly Dictionary<Type, Dictionary<string, FieldInfo>> FieldCache = new Dictionary<Type, Dictionary<string, FieldInfo>>();

        public static FieldInfo Field(Type t, string name)
        {
            Dictionary<string, FieldInfo> byName; FieldInfo f;
            lock (FieldCache)
            {
                if (!FieldCache.TryGetValue(t, out byName)) FieldCache[t] = byName = new Dictionary<string, FieldInfo>(StringComparer.Ordinal);
                if (byName.TryGetValue(name, out f)) return f;
            }
            for (Type c = t; c != null; c = c.BaseType)
            {
                f = c.GetField(name, All | BindingFlags.DeclaredOnly);
                if (f != null) { lock (FieldCache) byName[name] = f; return f; }
            }
            throw new MissingFieldException(t.FullName, name);
        }

        public static object Get(object o, string name) { return Field(o.GetType(), name).GetValue(o); }
        public static void Set(object o, string name, object v) { Field(o.GetType(), name).SetValue(o, v); }

        public static T TryGet<T>(object o, string name) where T : class
        {
            try { return Get(o, name) as T; } catch (Exception) { return null; }
        }

        public static PropertyInfo Prop(Type t, string name)
        {
            for (Type c = t; c != null; c = c.BaseType)
            {
                PropertyInfo p = c.GetProperty(name, All | BindingFlags.DeclaredOnly);
                if (p != null) return p;
            }
            throw new MissingMemberException(t.FullName, name);
        }

        public static void SetProp(object o, string name, object v) { Prop(o.GetType(), name).SetValue(o, v, null); }

        public static MethodInfo Method(Type t, string name, params Type[] args)
        {
            for (Type c = t; c != null; c = c.BaseType)
            {
                MethodInfo m = args == null || args.Length == 0 && false
                    ? c.GetMethod(name, All | BindingFlags.DeclaredOnly)
                    : c.GetMethod(name, All | BindingFlags.DeclaredOnly, null, args, null);
                if (m != null) return m;
            }
            throw new MissingMethodException(t.FullName, name);
        }

        public static object Call(object o, string name, params object[] args)
        {
            Type[] types = new Type[args.Length];
            for (int i = 0; i < args.Length; i++) types[i] = args[i] == null ? typeof(object) : args[i].GetType();
            for (Type c = o.GetType(); c != null; c = c.BaseType)
            {
                foreach (MethodInfo m in c.GetMethods(All | BindingFlags.DeclaredOnly))
                {
                    if (m.Name != name) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length != args.Length) continue;
                    bool ok = true;
                    for (int i = 0; i < ps.Length && ok; i++) ok = args[i] == null ? !ps[i].ParameterType.IsValueType : ps[i].ParameterType.IsAssignableFrom(types[i]);
                    if (ok) return m.Invoke(o, args);
                }
            }
            throw new MissingMethodException(o.GetType().FullName, name);
        }
    }

    /// <summary>Stable names for game definitions. Definitions are plain classes wrapped in SharedInstance&lt;T&gt;
    /// ScriptableObjects; the asset name of the wrapper is the cross-machine key (unique per type, "#id" appended on a clash).</summary>
    internal static class Defs
    {
        /// <summary>A room or item from a DLC this copy does not have installed (the game's own menus never offer it). Used to
        /// refuse such builds on the host: the save would then need that DLC, and a join or resync of it fails (PC run 0.14.35).</summary>
        internal static bool DlcMissing(TH20.RoomDefinition d) { try { return d != null && d.DlcPackRequired != null && d.DlcPackRequired.Instance != null && !TH20.DLCUtils.IsDLCInstalled(d.DlcPackRequired.Instance); } catch (System.Exception) { return false; } }
        internal static bool DlcMissing(TH20.RoomItemDefinition d) { try { return d != null && d.DlcPackRequired != null && d.DlcPackRequired.Instance != null && !TH20.DLCUtils.IsDLCInstalled(d.DlcPackRequired.Instance); } catch (System.Exception) { return false; } }
        /// <summary>A room or item this copy's level does not offer (WorldState.AvailableRooms / AvailableRoomItems: not unlocked,
        /// blacklisted, deprecated or not whitelisted here). The host refuses a client's new build or placement of one (S25-D3).
        /// False when the lists cannot be read.</summary>
        internal static bool Unavailable(TH20.RoomDefinition d) { try { var ws = Game.WorldState; return d != null && ws != null && ws.AvailableRooms != null && !ws.AvailableRooms.Contains(d); } catch (System.Exception) { return false; } }
        internal static bool Unavailable(TH20.RoomItemDefinition d) { try { var ws = Game.WorldState; return d != null && ws != null && ws.AvailableRoomItems != null && !ws.AvailableRoomItems.Contains(d); } catch (System.Exception) { return false; } }

        static readonly Dictionary<Type, Dictionary<string, object>> ByName = new Dictionary<Type, Dictionary<string, object>>();
        static readonly Dictionary<Type, Dictionary<object, string>> ByObj = new Dictionary<Type, Dictionary<object, string>>();
        static readonly Dictionary<Type, Dictionary<string, object>> Wrappers = new Dictionary<Type, Dictionary<string, object>>();

        public static void Reset() { ByName.Clear(); ByObj.Clear(); Wrappers.Clear(); Missed.Clear(); Assets.Clear(); AssetScan.Clear(); }

        // S33-3: a name that is not there even after a rebuild is remembered for MissMs, so a name asked for every tick (an old save's
        // definition, a DLC this copy lacks) does not run FindObjectsOfTypeAll each time. Any rebuild of the type, a new level and
        // Reset forget the misses; after MissMs the name is looked for again (assets can load later).
        const int MissMs = 10000;
        static readonly Dictionary<Type, Dictionary<string, int>> Missed = new Dictionary<Type, Dictionary<string, int>>();
        static object _level;

        /// <summary>A new level (or none): forget misses and the asset name cache (S33-3, S33-4).</summary>
        static void CheckLevel()
        {
            object lv = null;
            try { lv = Game.Level; } catch (Exception) { }
            if (ReferenceEquals(lv, _level)) return;
            _level = lv; Missed.Clear(); Assets.Clear(); AssetScan.Clear();
        }

        static bool RecentMiss(Type t, string name)
        {
            CheckLevel();
            Dictionary<string, int> m; int at;
            if (!Missed.TryGetValue(t, out m) || !m.TryGetValue(name, out at)) return false;
            if (unchecked(Environment.TickCount - at) < MissMs) return true;
            m.Remove(name);
            return false;
        }

        static void NoteMiss(Type t, string name)
        {
            Dictionary<string, int> m;
            if (!Missed.TryGetValue(t, out m)) Missed[t] = m = new Dictionary<string, int>(StringComparer.Ordinal);
            m[name] = Environment.TickCount;
        }

        /// <summary>The SharedInstance&lt;T&gt; wrapper object for a definition name (needed by APIs that take SharedInstance).</summary>
        public static object Wrapper(Type defType, string name)
        {
            Find(defType, name);
            object o;
            return Wrappers.ContainsKey(defType) && Wrappers[defType].TryGetValue(name, out o) ? o : null;
        }

        /// <summary>Wall/floor visual overrides are ScriptableObjects themselves (UGC ones have no name and sync as empty).</summary>
        public static string AssetName(object so) { var u = so as UnityEngine.Object; return u == null ? "" : u.name; }
        // S33-4: name -> asset per type, filled by one FindObjectsOfTypeAll scan; a miss (or a destroyed asset) scans again at most once
        // every AssetRescanMs per type (assets can load later); a destroyed one scans at once. Cleared on a new level and Reset. The first asset with a name wins,
        // as the old linear scan did.
        const int AssetRescanMs = 5000;
        static readonly Dictionary<Type, Dictionary<string, UnityEngine.Object>> Assets = new Dictionary<Type, Dictionary<string, UnityEngine.Object>>();
        static readonly Dictionary<Type, int> AssetScan = new Dictionary<Type, int>();

        public static T AssetByName<T>(string name) where T : UnityEngine.Object
        {
            if (string.IsNullOrEmpty(name)) return null;
            CheckLevel();
            Type ty = typeof(T);
            Dictionary<string, UnityEngine.Object> map; UnityEngine.Object o = null; int at;
            bool known = Assets.TryGetValue(ty, out map) && map.TryGetValue(name, out o);
            if (known && o != null) return o as T;
            if (!known && map != null && AssetScan.TryGetValue(ty, out at) && unchecked(Environment.TickCount - at) < AssetRescanMs) return null;
            map = new Dictionary<string, UnityEngine.Object>(StringComparer.Ordinal);
            foreach (T t in Resources.FindObjectsOfTypeAll<T>()) if (t != null && t.name != null && !map.ContainsKey(t.name)) map[t.name] = t;
            Assets[ty] = map; AssetScan[ty] = Environment.TickCount;
            return map.TryGetValue(name, out o) ? o as T : null;
        }

        static void Build(Type defType)
        {
            var names = new Dictionary<string, object>(StringComparer.Ordinal);
            var objs = new Dictionary<object, string>();
            var wr = new Dictionary<string, object>(StringComparer.Ordinal);
            try
            {
                Type si = typeof(SharedInstance<>).MakeGenericType(defType);
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(si))
                {
                    if (o == null) continue;
                    object inst = Refl.Prop(o.GetType(), "GetInstance").GetValue(o, null);
                    if (inst == null || objs.ContainsKey(inst)) continue;
                    string n = o.name ?? "";
                    if (names.ContainsKey(n))
                    {
                        object id = Refl.Prop(o.GetType(), "GetID").GetValue(o, null);
                        n = n + "#" + id;
                    }
                    names[n] = inst; objs[inst] = n; wr[n] = o;
                }
            }
            catch (Exception ex) { Log.Error("Defs.Build " + defType.Name, ex); }
            ByName[defType] = names; ByObj[defType] = objs; Wrappers[defType] = wr;
            Missed.Remove(defType);   // S33-3: the fresh list answers again
        }

        static void Ensure(Type t) { if (!ByName.ContainsKey(t)) Build(t); }

        /// <summary>Every loaded definition of a type, in name order (test bot fallbacks).</summary>
        public static List<object> All(Type t)
        {
            Ensure(t);
            var keys = new List<string>(ByName[t].Keys); keys.Sort(StringComparer.Ordinal);
            var r = new List<object>(); foreach (string k in keys) r.Add(ByName[t][k]); return r;
        }

        /// <summary>The key of a definition object ("" when it has none, e.g. a UGC definition).</summary>
        public static string Name(object def)
        {
            if (def == null) return "";
            Type t = def.GetType();
            Ensure(t);
            string n;
            if (ByObj[t].TryGetValue(def, out n)) return n;
            // the object may be a subclass of a registered base; try the base types once
            for (Type b = t.BaseType; b != null && b != typeof(object); b = b.BaseType)
            {
                Ensure(b);
                if (ByObj[b].TryGetValue(def, out n)) return n;
            }
            return "";
        }

        public static T Find<T>(string name) where T : class
        {
            if (string.IsNullOrEmpty(name)) return null;
            Ensure(typeof(T));
            object o;
            if (ByName[typeof(T)].TryGetValue(name, out o)) return o as T;
            return Rebuilt(typeof(T), name) as T;
        }

        public static object Find(Type t, string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            Ensure(t);
            object o;
            if (ByName[t].TryGetValue(name, out o)) return o;
            return Rebuilt(t, name);
        }

        /// <summary>A name not in the list: the list may predate a late-loaded asset, so rebuild once, unless the name was missing
        /// after a rebuild in the last MissMs (S33-3).</summary>
        static object Rebuilt(Type t, string name)
        {
            if (RecentMiss(t, name)) return null;
            Build(t);
            object o;
            if (ByName[t].TryGetValue(name, out o)) return o;
            NoteMiss(t, name);
            return null;
        }
    }

    /// <summary>Tiny typed binary encoding for blobs and decision payloads (little-endian, via BinaryWriter).</summary>
    internal sealed class W
    {
        public readonly MemoryStream Ms = new MemoryStream();
        readonly BinaryWriter _w;
        public W() { _w = new BinaryWriter(Ms); }
        public W I(int v) { _w.Write(v); return this; }
        public W F(float v) { _w.Write(v); return this; }
        public W B(bool v) { _w.Write(v); return this; }
        public W S(string v) { _w.Write(v ?? ""); return this; }
        public W Bytes(byte[] v) { _w.Write(v.Length); _w.Write(v); return this; }
        public W V3(Vector3 v) { _w.Write(v.x); _w.Write(v.y); _w.Write(v.z); return this; }
        public byte[] ToArray() { _w.Flush(); return Ms.ToArray(); }
    }

    internal sealed class R
    {
        readonly BinaryReader _r;
        public R(byte[] data) { _r = new BinaryReader(new MemoryStream(data)); }
        public int I() { return _r.ReadInt32(); }
        public float F() { return _r.ReadSingle(); }
        public bool B() { return _r.ReadBoolean(); }
        public string S() { return _r.ReadString(); }
        public byte[] Bytes() { int n = _r.ReadInt32(); return _r.ReadBytes(n); }
        public bool More { get { return _r.BaseStream.Position < _r.BaseStream.Length; } }
        public Vector3 V3() { return new Vector3(_r.ReadSingle(), _r.ReadSingle(), _r.ReadSingle()); }
    }

    /// <summary>UnityEngine.Random state as 16 bytes (the four private ints of Random.State). The host captures it just before a
    /// random creation (patient, applicant); the client sets it before running the same creation, so every UnityEngine.Random roll
    /// inside (sex, name terms, illness variant, modular look and materials) comes out the same.</summary>
    internal static class RandSeed
    {
        static System.Reflection.FieldInfo[] _f;
        static System.Reflection.FieldInfo[] Fields()
        {
            if (_f != null) return _f;
            var l = new List<System.Reflection.FieldInfo>(typeof(UnityEngine.Random.State).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public));
            l.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return _f = l.ToArray();
        }
        public static byte[] Capture()
        {
            try
            {
                object st = UnityEngine.Random.state; var w = new W();
                foreach (var f in Fields()) w.I((int)f.GetValue(st));
                return w.ToArray();
            }
            catch (Exception ex) { Log.Error("RandSeed.Capture", ex); return new byte[0]; }
        }
        /// <summary>Set the state from <paramref name="seed"/>; returns the previous state (pass to Restore) or null when not applied.</summary>
        public static object Set(byte[] seed)
        {
            try
            {
                var f = Fields();
                if (seed == null || seed.Length != 4 * f.Length) return null;
                object prev = UnityEngine.Random.state;
                var r = new R(seed); object box = new UnityEngine.Random.State();
                foreach (var fi in f) fi.SetValue(box, r.I());
                UnityEngine.Random.state = (UnityEngine.Random.State)box;
                return prev;
            }
            catch (Exception ex) { Log.Error("RandSeed.Set", ex); return null; }
        }
        public static void Restore(object prev) { if (prev != null) UnityEngine.Random.state = (UnityEngine.Random.State)prev; }
    }

    internal static class Inv
    {
        public static string S(int v) { return v.ToString(CultureInfo.InvariantCulture); }
        public static string S(long v) { return v.ToString(CultureInfo.InvariantCulture); }
        public static string S(float v) { return v.ToString("R", CultureInfo.InvariantCulture); }
        public static int I(string s, int d = 0) { int v; return int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v) ? v : d; }
        public static float F(string s, float d = 0f) { float v; return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : d; }
        public static string V(Vector3 v) { return S(v.x) + "," + S(v.y) + "," + S(v.z); }
        public static Vector3 V(string s)
        {
            string[] p = (s ?? "").Split(',');
            return p.Length == 3 ? new Vector3(F(p[0]), F(p[1]), F(p[2])) : Vector3.zero;
        }
    }
}
