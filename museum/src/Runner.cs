using System;
using System.Diagnostics;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

namespace TpmCoop
{
    /// <summary>Owns the co-op session: creates it from coop.cfg and pumps it once per frame from the GameApp.Update
    /// postfix (no MonoBehaviour: ClassInjector is broken on this Unity build). Host: listens once a museum is loaded.
    /// Client: connects and retries every few seconds. Solo: never created.
    /// Simplified from the Hospital CoopRunner (src/Mod/Net/CoopRunner.cs): no reconnect backoff or give-up yet.</summary>
    public sealed class Runner
    {
        public static Runner Instance { get; private set; }
        public static CoopSession Session { get; private set; }

        readonly CoopCfg _cfg;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        Transport _transport;
        double _nextTry;
        string _fatal;
        string _closeWhy;   // set from session events, acted on after Session.Update returns
        public string Status = "off";

        Runner(CoopCfg cfg) { _cfg = cfg; }

        public static bool IsClient { get { return Instance != null && Instance._cfg.Role == CfgRole.Client && Session != null; } }
        public static bool IsHost { get { return Instance != null && Instance._cfg.Role == CfgRole.Host && Session != null; } }

        public static void Create(CoopCfg cfg)
        {
            if (cfg.Role == CfgRole.Solo || Instance != null) return;
            Instance = new Runner(cfg);
        }

        double Now { get { return _clock.Elapsed.TotalSeconds; } }

        /// <summary>Called on the Unity main thread every frame.</summary>
        public void Tick()
        {
            try
            {
                var bridge = MuseumBridge.Instance;
                if (bridge == null) return;
                if (Session == null)
                {
                    if (_fatal != null || Now < _nextTry) return;
                    _nextTry = Now + 2;
                    bool host = _cfg.Role == CfgRole.Host;
                    if (host && !bridge.InLevel) { SetStatus("host: waiting for a museum"); return; }
                    Begin(bridge, host);
                }
                if (Session != null) Session.Update();
                if (_closeWhy != null) { string why = _closeWhy; _closeWhy = null; Stop(why); }
            }
            catch (Exception ex) { CoopPlugin.Error("coop tick", ex); Status = "error: " + ex.Message; }
        }

        void SetStatus(string s) { if (s != Status) { Status = s; CoopPlugin.Say("[coop] " + s); } }

        void Begin(MuseumBridge bridge, bool host)
        {
            var t = new Transport();
            if (host)
            {
                try { t.Listen(_cfg.Port); }
                catch (Exception ex)
                {
                    try { t.Dispose(); } catch (Exception) { }
                    _fatal = "cannot listen on " + _cfg.Port + ": " + ex.Message;
                    SetStatus("host: " + _fatal);
                    return;
                }
            }
            _transport = t;
            string name = string.IsNullOrEmpty(_cfg.Name) ? (host ? "Host" : "Player") : _cfg.Name;
            var opt = new SessionOptions { Name = name, ModVersion = CoopPlugin.Version, Log = CoopPlugin.Say, Os = "Windows" };
            var s = new CoopSession(bridge, t, host ? Role.Host : Role.Client, opt, () => Now);
            Session = s;
            bridge.LocalPlayer = host ? 0 : -1;
            s.Joined += () => { bridge.LocalPlayer = s.LocalIndex; SetStatus("client: joined as player " + s.LocalIndex); };
            s.Rejected += r => { _fatal = "host refused: " + r; _closeWhy = _fatal; };
            s.Closed += r => { if (_closeWhy == null) _closeWhy = "closed: " + r; };
            s.PlayerJoined += (i, n) => CoopPlugin.Say("[coop] player " + i + " joined: " + n);
            s.PlayerLeft += (i, n) => CoopPlugin.Say("[coop] player " + i + " left: " + n);
            s.ActionRefused += (a, r) => CoopPlugin.Say("[coop] action " + a.Kind + " refused: " + r);
            if (host) SetStatus("host: listening on " + _cfg.Port + " as " + name);
            else { t.Connect(_cfg.HostIp, _cfg.Port); SetStatus("client: connecting to " + _cfg.HostIp + ":" + _cfg.Port + " as " + name); }
        }

        void Stop(string why)
        {
            var s = Session;
            Session = null;
            try { if (s != null) s.Dispose(); } catch (Exception ex) { CoopPlugin.Error("session dispose", ex); }
            try { if (_transport != null) _transport.Dispose(); } catch (Exception) { }
            _transport = null;
            if (MuseumBridge.Instance != null) MuseumBridge.Instance.LocalPlayer = -1;
            _nextTry = Now + 3;
            SetStatus("stopped: " + why);
        }
    }
}
