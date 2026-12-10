extern alias unitycore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Il2CppInterop.Runtime;
using TPS.Core.Entities;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Shared helpers for the staff / economy / research / expedition / museum-system feature files (worker B).
    ///
    /// Capture model (same as Hospital's GameBridge.Gate):
    ///  * Solo, or our own Apply/decision calls (MuseumBridge.Applying), or a sim-driven call inside a <see cref="Scope"/>: pass.
    ///  * Client: the intercept raises a request (MuseumBridge.Gate) and skips the game's code.
    ///  * Host: the game runs natively; the action is submitted flagged done=1, so the host's Apply is a no-op
    ///    (<see cref="Done"/>) and the session only broadcasts it to the clients, who replay it.
    /// TODO(reconcile with worker C): if MuseumBridge.Gate gains host-side capture, route <see cref="Capture"/> through it.</summary>
    public static class Sys
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Nesting depth of sim-driven paths (month end, project completion...) in which a gated method is not a player action.</summary>
        public static int SimDepth;

        public sealed class SimScope : IDisposable
        {
            public SimScope() { SimDepth++; }
            public void Dispose() { if (SimDepth > 0) SimDepth--; }
        }
        public static SimScope Scope() { return new SimScope(); }

        public static bool Active { get { return !MuseumBridge.Applying && SimDepth == 0 && (Runner.IsClient || Runner.IsHost); } }

        /// <summary>The one gate every worker-B intercept uses. True = skip the game's own code (client request raised).</summary>
        public static bool Capture(ActionKind kind, params string[] kv)
        {
            if (!Active) return false;
            try
            {
                var b = MuseumBridge.Instance;
                if (b == null) return false;
                if (Runner.IsClient) return b.Gate(kind, kv);
                var s = Runner.Session;
                if (s == null) return false;
                var a = new PlayerAction { Kind = kind, Player = 0 };
                for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
                a.Args["done"] = "1";
                CoopPlugin.Say("[coop] host action " + kind + " " + string.Join(",", kv));
                s.Submit(a);
                return false;
            }
            catch (Exception ex) { CoopPlugin.Error("capture " + kind, ex); return false; }
        }

        /// <summary>GameSpecific capture: op first.</summary>
        public static bool Op(string op, params string[] kv)
        {
            var all = new string[kv.Length + 2];
            all[0] = "op"; all[1] = op;
            Array.Copy(kv, 0, all, 2, kv.Length);
            return Capture(ActionKind.GameSpecific, all);
        }

        /// <summary>Prefix helper for methods that may call other gated methods: returns true when the game may run. On the host,
        /// a captured native call raises <see cref="SimDepth"/> until <see cref="Unnest"/> (postfix) so nested gated calls are
        /// not broadcast a second time.</summary>
        public static bool Run(out bool nest, ActionKind kind, params string[] kv)
        {
            nest = false;
            bool live = Active;
            if (Capture(kind, kv)) return false;
            if (live && Runner.IsHost) { SimDepth++; nest = true; }
            return true;
        }

        public static bool RunOp(out bool nest, string op, params string[] kv)
        {
            var all = new string[kv.Length + 2];
            all[0] = "op"; all[1] = op;
            Array.Copy(kv, 0, all, 2, kv.Length);
            return Run(out nest, ActionKind.GameSpecific, all);
        }

        public static void Unnest(bool nest) { if (nest && SimDepth > 0) SimDepth--; }

        /// <summary>Host: the action came from the host's own UI and already ran natively.</summary>
        public static bool Done(PlayerAction a, bool replay) { return !replay && Runner.IsHost && a.Get("done") == "1"; }

        /// <summary>Wraps a handler with the done=1 no-op and error logging.</summary>
        public static ActionHandler H(ActionHandler inner)
        {
            return (PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                if (Done(a, replay)) return true;
                return inner(a, replay, out refuse);
            };
        }

        // ---- formatting

        public static string S(long v) { return v.ToString(Inv); }
        public static string S(int v) { return v.ToString(Inv); }
        public static string S(float v) { return v.ToString("R", Inv); }
        public static string S(double v) { return v.ToString("R", Inv); }
        public static string S(bool v) { return v ? "1" : "0"; }
        public static long L(string s, long d = 0) { long v; return long.TryParse(s, NumberStyles.Integer, Inv, out v) ? v : d; }
        public static int I(string s, int d = 0) { int v; return int.TryParse(s, NumberStyles.Integer, Inv, out v) ? v : d; }
        public static float F(string s, float d = 0) { float v; return float.TryParse(s, NumberStyles.Float, Inv, out v) ? v : d; }
        public static double D(string s, double d = 0) { double v; return double.TryParse(s, NumberStyles.Float, Inv, out v) ? v : d; }
        public static bool B(string s) { return s == "1"; }

        // ---- lookups

        /// <summary>Any level ManagedEntity (room, item, staff, floor area) by its game long id [IL: ManagedEntity.ID is the save id].</summary>
        public static T Ref<T>(long id) where T : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
        {
            if (id == 0) return null;
            try
            {
                ManagedEntity me;
                if (!ManagedEntityDirectory.TryGetReference(id, out me, false) || me == null) return null;
                return me.TryCast<T>();
            }
            catch (Exception) { return null; }
        }

        public static long IdOf(ManagedEntity e) { try { return e != null ? e.ID : 0; } catch (Exception) { return 0; } }

        /// <summary>Staff by the host's id (see <see cref="StaffIds"/>).</summary>
        public static StaffInstance Staff(long hostId)
        {
            var sm = StaffManager.Instance;
            if (sm == null || hostId == 0) return null;
            StaffInstance s;
            return sm.TryGetStaff(StaffIds.Local(hostId), out s) ? s : null;
        }

        static readonly Dictionary<IntPtr, Dictionary<long, unitycore::UnityEngine.Object>> _defs = new Dictionary<IntPtr, Dictionary<long, unitycore::UnityEngine.Object>>();

        /// <summary>A definition asset (ScriptableObjectWithID) by its save-stable long ID [IL: *DefinitionID.ID / ScriptableObjectWithID.ID].
        /// Searches the loaded objects of that type once per type, then caches; a miss rescans (an asset loaded later).</summary>
        public static T Def<T>(long id) where T : TPS.Core.Serialisation.ScriptableObjectWithID
        {
            if (id == 0) return null;
            try
            {
                var t = Il2CppType.Of<T>();
                IntPtr key = IL2CPP.il2cpp_class_from_type(t.TypeHandle.value);
                Dictionary<long, unitycore::UnityEngine.Object> map;
                unitycore::UnityEngine.Object o;
                if (_defs.TryGetValue(key, out map) && map.TryGetValue(id, out o) && o != null) return o.TryCast<T>();
                map = new Dictionary<long, unitycore::UnityEngine.Object>();
                foreach (var x in unitycore::UnityEngine.Resources.FindObjectsOfTypeAll(t))
                {
                    var d = x.TryCast<T>();
                    if (d != null) map[d.ID] = x;
                }
                _defs[key] = map;
                return map.TryGetValue(id, out o) ? o.TryCast<T>() : null;
            }
            catch (Exception ex) { CoopPlugin.Error("Def " + typeof(T).Name + " " + id, ex); return null; }
        }

        public static long DefId(TPS.Core.Serialisation.ScriptableObjectWithID d) { try { return d != null ? d.ID : 0; } catch (Exception) { return 0; } }

        // ---- GameEvents tap: drop the events a blocked UI call raised on a client

        /// <summary>Count of deferred + immediate events queued in TPS.Core.GameEvents. [guess] Raise appends to _raisedEvents and
        /// the listeners run later in ProcessEvents (OnPostUpdate), so removing what a UI call queued cancels it.</summary>
        public struct Tap
        {
            public int Deferred, Immediate;
            public bool Valid;
        }

        public static Tap Mark()
        {
            var t = new Tap();
            try
            {
                var ge = TPS.Core.GameEvents.Instance;
                if (ge == null) return t;
                t.Deferred = ge._raisedEvents != null ? ge._raisedEvents.Count : 0;
                t.Immediate = ge._raisedImmediateEvents != null ? ge._raisedImmediateEvents.Count : 0;
                t.Valid = true;
            }
            catch (Exception) { }
            return t;
        }

        /// <summary>Removes what was queued since <paramref name="t"/>; returns how many events that was.</summary>
        public static int DropSince(Tap t)
        {
            if (!t.Valid) return 0;
            int n = 0;
            try
            {
                var ge = TPS.Core.GameEvents.Instance;
                if (ge == null) return 0;
                var l = ge._raisedEvents;
                if (l != null && l.Count > t.Deferred) { n += l.Count - t.Deferred; l.RemoveRange(t.Deferred, l.Count - t.Deferred); }
                l = ge._raisedImmediateEvents;
                if (l != null && l.Count > t.Immediate) { n += l.Count - t.Immediate; l.RemoveRange(t.Immediate, l.Count - t.Immediate); }
            }
            catch (Exception ex) { CoopPlugin.Error("GameEvents drop", ex); }
            return n;
        }

        // ---- small binary payloads for decisions

        public sealed class W
        {
            readonly MemoryStream _m = new MemoryStream();
            readonly BinaryWriter _w;
            public W() { _w = new BinaryWriter(_m); }
            public W L(long v) { _w.Write(v); return this; }
            public W I(int v) { _w.Write(v); return this; }
            public W F(float v) { _w.Write(v); return this; }
            public W D(double v) { _w.Write(v); return this; }
            public W B(bool v) { _w.Write(v); return this; }
            public W S(string v) { _w.Write(v ?? ""); return this; }
            public byte[] ToArray() { _w.Flush(); return _m.ToArray(); }
        }

        public sealed class R
        {
            readonly BinaryReader _r;
            public R(byte[] b) { _r = new BinaryReader(new MemoryStream(b ?? new byte[0])); }
            public long L() { return _r.ReadInt64(); }
            public int I() { return _r.ReadInt32(); }
            public float F() { return _r.ReadSingle(); }
            public double D() { return _r.ReadDouble(); }
            public bool B() { return _r.ReadBoolean(); }
            public string S() { return _r.ReadString(); }
            public bool More { get { return _r.BaseStream.Position < _r.BaseStream.Length; } }
        }
    }

    /// <summary>Host staff id -> this copy's staff id. Staff loaded from the shared save have the same id on every copy (identity).
    /// A staff member hired during the session is created by each copy's own hire code, which takes the next ManagedEntity id of
    /// that copy; visitors diverge (README option B), so those ids differ. The hire replay records the pair (see Staff.cs).
    /// TODO(reconcile with worker C's id service): fold into the shared host-id map when it lands.</summary>
    public static class StaffIds
    {
        static readonly Dictionary<long, long> _toLocal = new Dictionary<long, long>();
        static readonly Dictionary<long, long> _toHost = new Dictionary<long, long>();

        public static long Local(long hostId) { long v; return _toLocal.TryGetValue(hostId, out v) ? v : hostId; }
        public static long Host(long localId) { long v; return _toHost.TryGetValue(localId, out v) ? v : localId; }
        public static long HostOf(StaffInstance s) { return s == null ? 0 : Host(Sys.IdOf(s)); }

        public static void Map(long hostId, long localId)
        {
            if (hostId == 0 || localId == 0) return;
            _toLocal[hostId] = localId; _toHost[localId] = hostId;
            if (hostId != localId) CoopPlugin.Say("[coop] staff id host " + hostId + " = local " + localId);
        }

        public static void Clear() { _toLocal.Clear(); _toHost.Clear(); }
    }
}
