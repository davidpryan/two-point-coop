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
    ///
    /// Nesting counters (<see cref="SimDepth"/>, HostOnly's depth, SellGate's depth, Items.InRoomOp...) are raised in a prefix and
    /// lowered in a Harmony <c>Finalizer</c>, never a postfix: a finalizer also runs when the original throws, so a counter cannot
    /// stay raised (which would silently stop all capture). <see cref="ResetCounters"/> clears them all on every level load and when a
    /// session starts or stops.</summary>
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
                if (s == null || !b.InLevel) return false;   // same rule as MuseumBridge.Gate: no host capture while a level loads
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

        /// <summary>Finalizer body for <see cref="Run"/>/<see cref="RunOp"/> prefixes (a finalizer runs even when the original throws).</summary>
        public static void Unnest(bool nest) { if (nest && SimDepth > 0) SimDepth--; }

        /// <summary>Every capture nesting counter back to zero, and pending echo tokens dropped (level load, session start/stop).</summary>
        public static void ResetCounters()
        {
            SimDepth = 0;
            HostOnly.ResetDepth();
            SellGate.ResetDepth();
            Economy.ResetSponsorState();
            Items.InRoomOp = 0;
            Rides.Depth = 0;
            Decor.Depth = 0;
            Echo.Clear();
            _pending.Clear();   // a throttled slider value from the old level must not go out after the load (it names old ids)
            _lastSent.Clear();   // batch 33a: one key per slider and entity id, never pruned otherwise (grew over long sessions)
            MuseumSystems.ObjectiveDispatch = false;
        }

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
        static float _lastTickAt;

        internal static void Tick()
        {
            // A frame gap this long is a stall of the main thread (live 2026-12-14: a client went silent for about 3 minutes with
            // nothing in its logs). The line goes to coop-autotest.log, which is flushed at once, with what ran just before.
            float now = Now;
            if (_lastTickAt > 0 && now - _lastTickAt > 5f)
            {
                string line = "STALL main thread did not tick for " + (now - _lastTickAt).ToString("0.0") + " s";
                CoopPlugin.Say("[coop] " + line);
                try { if (Testing.Bot.Running) Testing.Bot.Out(line); } catch (Exception) { }
            }
            _lastTickAt = now;
            for (int i = 0; i < _ticks.Count; i++)
            {
                try { _ticks[i](); }
                catch (Exception ex) { if (_tickErrors++ < 10) CoopPlugin.Error("sys tick", ex); }
            }
        }

        /// <summary>A level is loaded and not being torn down or reloaded (LevelManager: Level set, LoadingLevel false). Deferred work
        /// (BuildNet.Later, held events, deferred hire drops) that names objects of a level must only run while this holds.</summary>
        public static bool LevelUp
        {
            get
            {
                try { var lm = LevelManager.Instance; return lm != null && lm.Level != null && !lm.LoadingLevel; }
                catch (Exception) { return false; }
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
        // Batch 29a: "NaN" and "Infinity" parse as floats; from a peer they are never a real value, so they read as the default
        public static float F(string s, float d = 0) { float v; return float.TryParse(s, NumberStyles.Float, Inv, out v) && Finite(v) ? v : d; }
        public static double D(string s, double d = 0) { double v; return double.TryParse(s, NumberStyles.Float, Inv, out v) && !double.IsNaN(v) && !double.IsInfinity(v) ? v : d; }

        // ---- peer input checks (batch 29a): a buggy or mismatched peer, a truncated message or a version skew must never crash or
        // wedge a copy. Readers refuse with a logged line; nothing out of range reaches game code.

        public static bool Finite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }

        /// <summary>A world position or offset a peer sent: finite and within <see cref="MaxCoord"/> of the origin.</summary>
        public static bool Pos(float x, float y, float z) { return Finite(x) && Finite(y) && Finite(z) && Math.Abs(x) <= MaxCoord && Math.Abs(y) <= MaxCoord && Math.Abs(z) <= MaxCoord; }
        public const float MaxCoord = 1000000f;   // batch 29c: loosened from 100000 (a sentinel or parked position must not read as the origin); still far from int overflow in a grid cast

        /// <summary>True when <paramref name="v"/> is a named value of enum <typeparamref name="T"/> (any underlying type).</summary>
        public static bool Ok<T>(int v) where T : struct, Enum
        {
            try { return Enum.IsDefined(typeof(T), Convert.ChangeType(v, Enum.GetUnderlyingType(typeof(T)), Inv)); }
            catch (Exception) { return false; }   // out of the underlying type's range
        }

        static int _badInput;
        /// <summary>Logs a refused piece of peer input (first 30, then every 100th).</summary>
        public static void Bad(string what)
        {
            int n = ++_badInput;
            if (n <= 30 || n % 100 == 0) CoopPlugin.Say("[coop] refused bad peer data (" + n + " so far): " + what);
        }

        /// <summary>Thrown by <see cref="R"/> for a count or length that cannot be right; the decision/host-state catch logs it.</summary>
        public sealed class BadData : Exception { public BadData(string m) : base(m) { } }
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
            public W Raw(byte[] v) { if (v != null) _w.Write(v); return this; }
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
            /// <summary>Bytes not read yet.</summary>
            public long Left { get { return _r.BaseStream.Length - _r.BaseStream.Position; } }

            /// <summary>Reads an element count and checks it before it sizes a loop or an array: 0..<paramref name="max"/>, and
            /// <paramref name="minBytes"/> per element must still be there. Throws <see cref="BadData"/> otherwise.</summary>
            public int Count(int minBytes, int max, string what)
            {
                int n = _r.ReadInt32();
                if (n < 0 || n > max || (long)n * Math.Max(1, minBytes) > Left)
                    throw new BadData(what + ": count " + n + " with " + Left + " byte(s) left (max " + max + ")");
                return n;
            }

            /// <summary>A float that must be finite (positions, points, stats). Throws <see cref="BadData"/> otherwise.</summary>
            public float Fin(string what)
            {
                float v = _r.ReadSingle();
                if (!Finite(v)) throw new BadData(what + ": " + v);
                return v;
            }
        }
    }

    /// <summary>Expected echoes of game events our own Apply raised.
    ///
    /// TPS.Core.GameEvents.Raise is deferred: the event is queued (_raisedEvents) and its listeners run later in ProcessEvents, after
    /// MuseumBridge.Applying is false again. A handler that replays an action by raising the game's event would otherwise have its own
    /// event re-captured by the listener intercept (client: a new request; host: a new report) and loop forever. The handler calls
    /// <see cref="Expect"/> right before Raise; the listener intercept calls <see cref="Take"/> first and, when it gets a token, lets the
    /// game's code run without capturing. Tokens expire after <see cref="Seconds"/> (an event that was never processed must not swallow
    /// a later real player action for long).</summary>
    public static class Echo
    {
        public const float Seconds = 3f;
        sealed class Tok { public int N; public float At; }
        static readonly Dictionary<string, Tok> _tok = new Dictionary<string, Tok>(StringComparer.Ordinal);

        public static void Expect(string key)
        {
            Tok t;
            if (!_tok.TryGetValue(key, out t) || Expired(t)) { t = new Tok(); _tok[key] = t; }
            t.N++; t.At = Sys.Now;
        }

        /// <summary>True (and the token is used up) when this event is the echo of our own replay.</summary>
        public static bool Take(string key)
        {
            Tok t;
            if (!_tok.TryGetValue(key, out t)) return false;
            if (Expired(t) || t.N <= 0) { _tok.Remove(key); return false; }
            if (--t.N == 0) _tok.Remove(key);
            return true;
        }

        static bool Expired(Tok t) { float now = Sys.Now; return now - t.At > Seconds || now < t.At; }

        public static void Clear() { _tok.Clear(); }
    }

    /// <summary>A new level: worker-B per-level state starts over (the id map itself is reset by BuildNet's / GameIds' own hooks).</summary>
    [HarmonyLib.HarmonyPatch(typeof(BuildLogic), nameof(BuildLogic.OnLevelLoad))]
    static class Sys_LevelLoad
    {
        static void Postfix()
        {
            try { Sys.ResetCounters(); Research.ResetForeign(); StaffSync.ResetHires(); Expeditions.Reset(); Rides.Reset(); DigestCounts.Invalidate(); Building.ResetLevel(); ItemsExtra.ResetLevel(); }
            catch (Exception ex) { CoopPlugin.Error("level load reset", ex); }
            // Batch 26b: per-level state that pointed at the old level's objects or ids
            try { GuestSync.OnLevelLoad(); } catch (Exception ex) { CoopPlugin.Error("level load reset (guests)", ex); }
            try { RaidScope.Reset(); Awards.Reset(); InventoryPlace.Reset(); UiActions.ClosedAt.Clear(); MuseumSystems.ResetCache(); Ui.GameToast.Messages = null; }
            catch (Exception ex) { CoopPlugin.Error("level load reset (caches)", ex); }
        }
    }

    /// <summary>Runs <see cref="Sys.Tick"/> once per frame (one more postfix on the per-frame method the session pump uses).</summary>
    [HarmonyLib.HarmonyPatch(typeof(GameApp), nameof(GameApp.Update))]
    static class Sys_TickPump
    {
        static void Postfix() { Sys.Tick(); }
    }
}
