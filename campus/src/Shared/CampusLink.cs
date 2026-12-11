using System;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using TwoPointCoop.Shared;

namespace TpcCoop
{
    /// <summary>One co-op session wired to the bridge: sets the bridge's role and player index, routes host-only outcomes to
    /// the session's decision stream, and puts the bridge back to Solo when it ends. Game-free, so the whole host/client
    /// path is tested in the cloud; the plugin's runner (src/Game/Runner.cs) adds connect, retry and UI around it.</summary>
    public sealed class CampusLink : IGameLink
    {
        public readonly CampusBridge Bridge;
        public CoopSession Session { get; private set; }
        public readonly bool IsHost;
        bool _disposed;

        CampusLink(CampusBridge bridge, ITransport transport, bool host, SessionOptions options, Func<double> clock)
        {
            Bridge = bridge;
            IsHost = host;
            if (options != null && options.Log == null) options.Log = CampusLog.Say;
            Session = new CoopSession(bridge, transport, host ? Role.Host : Role.Client, options, clock);
            bridge.Role = host ? CampusRole.Host : CampusRole.Client;
            bridge.LocalPlayer = host ? 0 : -1;
            var session = Session;
            bridge.ClientInStep = host ? (Func<bool>)null : () => session.State == ClientState.Loading || session.State == ClientState.Active;
            if (host) bridge.DecisionSink = (d, subj, occ, p) => { if (!_disposed) Session.Decide(d, subj, occ, p); };
        }

        public static CampusLink Host(CampusBridge bridge, ITransport transport, SessionOptions options = null, Func<double> clock = null)
        {
            return new CampusLink(bridge, transport, true, options ?? new SessionOptions(), clock);
        }

        public static CampusLink Client(CampusBridge bridge, ITransport transport, SessionOptions options = null, Func<double> clock = null)
        {
            return new CampusLink(bridge, transport, false, options ?? new SessionOptions(), clock);
        }

        /// <summary>Once per frame on the main thread.</summary>
        public void Update()
        {
            if (_disposed) return;
            Session.Update();
            if (!IsHost && Session.LocalIndex >= 0) Bridge.LocalPlayer = Session.LocalIndex;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { Session.Dispose(); } catch (Exception ex) { CampusLog.Error("session dispose", ex); }
            Bridge.Role = CampusRole.Solo;
            Bridge.DecisionSink = null;
            Bridge.ClientInStep = null;
            Bridge.Ids.Reset();
            Bridge.LocalPlayer = 0;
        }
    }
}
