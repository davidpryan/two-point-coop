extern alias unitycore;
using System;
using System.Collections.Generic;

namespace TpmCoop
{
    /// <summary>Host-only outcomes (applicants, offers, events, VIPs, expedition results...) on the session's ordered decision stream.
    /// Host: a postfix observes the native outcome and calls <see cref="Emit"/>. Client: the same generation is blocked
    /// (prefix false unless MuseumBridge.Applying), and <see cref="Dispatch"/> (called from MuseumBridge.ApplyDecision with
    /// Applying=true) re-creates the host's result through the game's own methods.
    ///
    /// Domains are registered by the feature files with <see cref="On"/>; the payload is a Sys.W/Sys.R binary record.</summary>
    public static class DecisionHub
    {
        /// <summary>Host -> session: MuseumBridge.DecisionSink, wired to CoopSession.Decide by the Runner.</summary>
        public static Action<string, string, int, byte[]> Sink { get { return MuseumBridge.DecisionSink; } }

        public delegate void Handler(string subject, int occurrence, byte[] payload);
        static readonly Dictionary<string, Handler> _handlers = new Dictionary<string, Handler>(StringComparer.Ordinal);

        public static void On(string domain, Handler h) { _handlers[domain] = h; }

        /// <summary>True on the host while a session is live: generation runs here and is emitted.</summary>
        public static bool HostLive { get { return Runner.IsHost && Runner.Session != null; } }

        /// <summary>True on a client while a session is live: local generation must be blocked (unless we are applying the host's result).</summary>
        public static bool BlockLocal
        {
            get
            {
                if (!Runner.IsClient || MuseumBridge.Applying) return false;
                var b = MuseumBridge.Instance;
                return b != null && b.InLevel;   // never while a level loads: load paths must restore the save as is
            }
        }

        /// <summary>True on a client in a live level, whether or not we are applying the host's result (replays included).</summary>
        public static bool ClientLive
        {
            get
            {
                if (!Runner.IsClient) return false;
                var b = MuseumBridge.Instance;
                return b != null && b.InLevel;
            }
        }

        public static void Emit(string domain, string subject, byte[] payload)
        {
            if (!HostLive) return;
            try
            {
                var s = Sink;
                if (s != null) s(domain, subject ?? "", -1, payload);
            }
            catch (Exception ex) { CoopPlugin.Error("decision emit " + domain, ex); }
        }

        /// <summary>Client side of MuseumBridge.ApplyDecision. Returns false when the domain is not one of ours.</summary>
        public static bool Dispatch(string domain, string subject, int occurrence, byte[] payload)
        {
            Handler h;
            if (!_handlers.TryGetValue(domain ?? "", out h)) return false;
            try { h(subject, occurrence, payload); }
            catch (Exception ex) { CoopPlugin.Error("decision " + domain + "/" + subject + "#" + occurrence, ex); }
            return true;
        }
    }

    /// <summary>Seeded replay for host-only generation (offers, VIPs, events, auctions...). Host: the prefix captures
    /// UnityEngine.Random's state before the outermost generator call and the postfix emits it with the call's arguments.
    /// Client: its own call is skipped; the decision handler sets the host's Random state, calls the same method (Applying=true,
    /// so it runs) and restores the client's state. Same seed and the same inputs give the same result [guess: these managed
    /// generators use UnityEngine.Random and the definition lists every copy has; inputs that depend on visitors may differ].
    ///
    /// The seed record also carries the host's level id counter (GameIds.Next) from before the call: the client replays inside
    /// GameIds.PinCounter, so whatever the generator creates (VIPs, inspectors, guest groups, events, adoptions) gets the host's ids
    /// and not client-range ones. Record: int s0..s3, long nid, then the domain's own fields.
    ///
    /// Patch classes: Prefix = <see cref="Pre"/>, Postfix = <see cref="Post"/> (emits), Finalizer = <see cref="End"/> (lowers the depth;
    /// a finalizer also runs when the generator throws, so the depth cannot stay raised and silence every later decision).</summary>
    public static class HostOnly
    {
        static int _depth;

        public struct St { public bool Counted, Emit; public byte[] Seed; }

        /// <summary>Prefix body. False = skip the call (client).</summary>
        public static bool Pre(out St st)
        {
            st = default(St);
            if (DecisionHub.BlockLocal) return false;
            if (!DecisionHub.HostLive) return true;
            st.Counted = true;
            if (_depth++ == 0) { st.Emit = true; st.Seed = SeedWithCounter(); }
            return true;
        }

        /// <summary>Finalizer body: ends what <see cref="Pre"/> counted.</summary>
        public static void End(St st) { if (st.Counted && _depth > 0) _depth--; }

        public static void ResetDepth() { _depth = 0; }

        /// <summary>Postfix body: emits domain/subject with the seed followed by <paramref name="extra"/>.</summary>
        public static void Post(St st, string domain, string subject, Sys.W extra = null)
        {
            if (!st.Counted || !st.Emit || st.Seed == null) return;
            byte[] tail = extra != null ? extra.ToArray() : new byte[0];
            var all = new byte[st.Seed.Length + tail.Length];
            Buffer.BlockCopy(st.Seed, 0, all, 0, st.Seed.Length);
            Buffer.BlockCopy(tail, 0, all, st.Seed.Length, tail.Length);
            DecisionHub.Emit(domain, subject, all);
        }

        public static byte[] Seed()
        {
            var s = unitycore::UnityEngine.Random.state;
            var w = new Sys.W().I(s.s0).I(s.s1).I(s.s2).I(s.s3);
            return w.ToArray();
        }

        /// <summary>Random state followed by the level id counter (the record <see cref="Replay"/> reads).</summary>
        static byte[] SeedWithCounter()
        {
            var s = unitycore::UnityEngine.Random.state;
            return new Sys.W().I(s.s0).I(s.s1).I(s.s2).I(s.s3).L(GameIds.Next).ToArray();
        }

        /// <summary>Sets UnityEngine.Random's state from a <see cref="Seed"/> record (no restore).</summary>
        public static void SetSeed(byte[] seed)
        {
            var r = new Sys.R(seed);
            unitycore::UnityEngine.Random.state = new unitycore::UnityEngine.Random.State { s0 = r.I(), s1 = r.I(), s2 = r.I(), s3 = r.I() };
        }

        /// <summary>Client: run <paramref name="call"/> under the host's Random state and id counter. The reader is positioned after
        /// the seed record.</summary>
        public static void Replay(byte[] payload, Action<Sys.R> call)
        {
            var r = new Sys.R(payload);
            var host = new unitycore::UnityEngine.Random.State { s0 = r.I(), s1 = r.I(), s2 = r.I(), s3 = r.I() };
            long nid = r.L();
            var mine = unitycore::UnityEngine.Random.state;
            unitycore::UnityEngine.Random.state = host;
            try { using (GameIds.PinCounter(nid)) call(r); }
            finally { unitycore::UnityEngine.Random.state = mine; }
        }

        /// <summary>Registers a decision domain whose handler is a seeded replay.</summary>
        public static void On(string domain, Action<string, Sys.R> call)
        {
            DecisionHub.On(domain, (subject, occ, payload) => Replay(payload, r => call(subject, r)));
        }
    }
}
