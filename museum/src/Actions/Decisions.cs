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
        /// <summary>Host -> session. TODO(reconcile with worker C): worker C adds MuseumBridge.DecisionSink and wires it to
        /// CoopSession.Decide in Runner; until then this falls back to calling Runner.Session.Decide directly.</summary>
        public static Action<string, string, int, byte[]> Sink;

        public delegate void Handler(string subject, int occurrence, byte[] payload);
        static readonly Dictionary<string, Handler> _handlers = new Dictionary<string, Handler>(StringComparer.Ordinal);

        public static void On(string domain, Handler h) { _handlers[domain] = h; }

        /// <summary>True on the host while a session is live: generation runs here and is emitted.</summary>
        public static bool HostLive { get { return Runner.IsHost && Runner.Session != null; } }

        /// <summary>True on a client while a session is live: local generation must be blocked (unless we are applying the host's result).</summary>
        public static bool BlockLocal { get { return Runner.IsClient && !MuseumBridge.Applying; } }

        public static void Emit(string domain, string subject, byte[] payload)
        {
            if (!HostLive) return;
            try
            {
                var s = Sink;
                if (s != null) { s(domain, subject ?? "", -1, payload); return; }
                Runner.Session.Decide(domain, subject ?? "", -1, payload);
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
}
