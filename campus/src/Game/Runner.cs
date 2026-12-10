using System;
using System.Diagnostics;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

namespace TpcCoop.Game
{
    /// <summary>First-cut runner: starts the session coop.cfg asks for (role=host waits for a level, then listens; role=client
    /// connects and retries with backoff) and ticks it once per frame. The co-op window, hotkeys and runtime host/join/leave
    /// (Museum's Runner + CoopController) come in plan step 2.</summary>
    public sealed class Runner
    {
        readonly CoopCfg _cfg;
        readonly CampusBridge _bridge;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        CampusLink _link;
        int _attempt;
        double _nextTry;
        bool _gaveUp;
        bool _fromTick;

        public Runner(CoopCfg cfg, CampusBridge bridge) { _cfg = cfg; _bridge = bridge; }

        public CampusLink Link { get { return _link; } }
        double Now { get { return _clock.Elapsed.TotalSeconds; } }

        SessionOptions Options()
        {
            return new SessionOptions
            {
                Name = string.IsNullOrEmpty(_cfg.Name) ? (_cfg.Role == CfgRole.Host ? "host" : "player") : _cfg.Name,
                ModVersion = CampusPlugin.Version, Os = "Windows", Log = CampusLog.Say,
            };
        }

        public void Tick()
        {
            try
            {
                if (_link != null) { _link.Update(); return; }
                if (_gaveUp || _cfg.Role == CfgRole.Solo || Now < _nextTry) return;
                if (_cfg.Role == CfgRole.Host)
                {
                    if (!_bridge.InLevel) return;
                    var t = new Transport();
                    t.Listen(_cfg.Port);
                    Start(CampusLink.Host(_bridge, t, Options()));
                    CampusLog.Say("[coop] hosting on port " + _cfg.Port);
                }
                else
                {
                    var t = new Transport();
                    t.Connect(_cfg.HostIp, _cfg.Port);
                    Start(CampusLink.Client(_bridge, t, Options()));
                    CampusLog.Say("[coop] connecting to " + _cfg.HostIp + ":" + _cfg.Port);
                }
            }
            catch (Exception ex)
            {
                CampusLog.Error("coop tick", ex);
                _fromTick = true;
                try { Stop("error: " + ex.Message, _cfg.Role == CfgRole.Host); } finally { _fromTick = false; }
            }
        }

        void Start(CampusLink l)
        {
            _link = l;
            l.Session.Closed += why => Stop("closed: " + why, false);
            l.Session.Rejected += why => Stop("refused by the host: " + why, true);
            l.Session.ActionRefused += (a, r) => CampusLog.Say("[coop] the host refused " + a.Kind + ": " + r);
            l.Session.PlayerJoined += (i, n) => CampusLog.Say("[coop] player " + i + " joined: " + n);
            l.Session.PlayerLeft += (i, n) => CampusLog.Say("[coop] player " + i + " left: " + n);
        }

        void Stop(string why, bool fatal)
        {
            var l = _link; _link = null;
            // Dispose can raise Closed again: the second call finds no link and is ignored (a failed connect has none either,
            // but comes from Tick's catch with fromTick = true and still schedules a retry)
            if (l == null && !_fromTick) return;
            CampusLog.Say("[coop] session ended (" + why + ")");
            if (l != null) l.Dispose();
            if (fatal || _cfg.Role != CfgRole.Client) { _gaveUp = fatal; return; }
            _attempt++;
            if (_attempt > _cfg.Retries) { _gaveUp = true; CampusLog.Say("[coop] giving up after " + _cfg.Retries + " retries"); return; }
            _nextTry = Now + _cfg.RetryDelay(_attempt);
        }

        public void Shutdown() { Stop("plugin unloading", true); }
    }
}
