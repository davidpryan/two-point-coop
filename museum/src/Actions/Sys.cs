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
                GameIds.HostStamp(a);   // the native run happens right after: replays that create objects Pin to this counter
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

        // ---- per-frame work: feature files register a tick (run from the GameApp.Update postfix at the end of this file)

        static readonly List<Action> _ticks = new List<Action>();
        static int _tickErrors;
        public static void OnTick(Action a) { if (a != null) _ticks.Add(a); }
        internal static void Tick()
        {
            for (int i = 0; i < _ticks.Count; i++)
            {
                try { _ticks[i](); }
                catch (Exception ex) { if (_tickErrors++ < 10) CoopPlugin.Error("sys tick", ex); }
            }
        }

        public static float Now { get { try { return unitycore::UnityEngine.Time.realtimeSinceStartup; } catch (Exception) { return 0f; } } }

        // ---- throttled capture for drag controls (sliders): at most one action per key every ThrottleSeconds; the last value
        // always goes out (flushed by the tick)

        public const float ThrottleSeconds = 0.25f;
        sealed class Pending { public ActionKind Kind; public string[] Kv; }
        static readonly Dictionary<string, Pending> _pending = new Dictionary<string, Pending>(StringComparer.Ordinal);
        static readonly Dictionary<string, float> _lastSent = new Dictionary<string, float>(StringComparer.Ordinal);
        static bool _throttleTick;

        /// <summary>Like <see cref="Capture"/>, rate-limited per <paramref name="key"/>. True = skip the game's code (client).</summary>
        public static bool Throttled(string key, ActionKind kind, params string[] kv)
        {
            if (!Active) return false;
            if (!_throttleTick) { _throttleTick = true; OnTick(FlushThrottled); }
            float now = Now, last;
            if (!_lastSent.TryGetValue(key, out last) || now - last >= ThrottleSeconds || now < last)
            {
                _lastSent[key] = now;
                _pending.Remove(key);
                return Capture(kind, kv) || Runner.IsClient;
            }
            _pending[key] = new Pending { Kind = kind, Kv = kv };
            return Runner.IsClient;
        }

        static void FlushThrottled()
        {
            if (_pending.Count == 0) return;
            float now = Now;
            List<string> due = null;
            foreach (var kv in _pending)
            {
                float last;
                if (!_lastSent.TryGetValue(kv.Key, out last) || now - last >= ThrottleSeconds || now < last) (due ?? (due = new List<string>())).Add(kv.Key);
            }
            if (due == null) return;
            foreach (var k in due)
            {
                var p = _pending[k];
                _pending.Remove(k);
                _lastSent[k] = now;
                if (Active) Capture(p.Kind, p.Kv);
            }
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

        // ---- lookups: forwarders to GameIds (src/Ids/GameIds.cs, the single id service). Ids in actions are the host's ids.

        /// <summary>Any level ManagedEntity (room, item, staff, floor area) by the host's id [IL: ManagedEntity.ID is the save id].</summary>
        public static T Ref<T>(long hostId) where T : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase { return GameIds.Get<T>(hostId); }

        /// <summary>The host's id of an entity on this copy (what an action carries).</summary>
        public static long IdOf(ManagedEntity e) { return GameIds.HostId(e); }

        /// <summary>Staff by the host's id.</summary>
        public static StaffInstance Staff(long hostId) { return GameIds.Staff(hostId); }

        public static T Def<T>(long id) where T : TPS.Core.Serialisation.ScriptableObjectWithID { return GameIds.Def<T>(id); }
        public static long DefId(TPS.Core.Serialisation.ScriptableObjectWithID d) { return GameIds.DefId(d); }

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

    /// <summary>A new level: worker-B per-level state starts over (the id map itself is reset by BuildNet's / GameIds' own hooks).</summary>
    [HarmonyLib.HarmonyPatch(typeof(BuildLogic), nameof(BuildLogic.OnLevelLoad))]
    static class Sys_LevelLoad
    {
        static void Postfix()
        {
            try { Research.ResetForeign(); StaffSync.ResetHires(); DigestCounts.Invalidate(); }
            catch (Exception ex) { CoopPlugin.Error("level load reset", ex); }
        }
    }

    /// <summary>Runs <see cref="Sys.Tick"/> once per frame (one more postfix on the per-frame method the session pump uses).</summary>
    [HarmonyLib.HarmonyPatch(typeof(GameApp), nameof(GameApp.Update))]
    static class Sys_TickPump
    {
        static void Postfix() { Sys.Tick(); }
    }
}
