using System;
using System.Collections.Generic;
using System.Net;
using TwoPointCoop.Core.Coop;

namespace TwoPointCoop.Core.Net
{
    /// <summary>"Games on your network" for one game's window and runner (LanDiscovery underneath): the host's answers while hosting over
    /// TCP, the joining player's search while the join part of the window is open, and this computer's addresses for the Copy
    /// buttons. Off with lan=0 in coop.cfg and in every automated test run (<c>enabled</c>). Everything is polled on the main thread;
    /// a failure is one log line.</summary>
    public sealed class LanGames : IDisposable
    {
        /// <summary>While the window is open the search repeats by itself this often.</summary>
        const double SearchEverySeconds = 10, SharesEverySeconds = 15;
        readonly string _game; readonly int _usualPort; readonly Func<bool> _enabled; readonly Func<IList<string>> _recent; readonly Action<string> _log; readonly Func<double> _now;
        readonly LocalAddresses _local = new LocalAddresses();
        LanResponder _host;
        LanFinder _finder;
        bool _finderFailed;

        /// <param name="game">the game's id on the wire: copies of another game never answer</param>
        /// <param name="usualPort">the game's standard port, asked besides the player's own</param>
        /// <param name="recent">hosts joined before: they are asked directly too</param>
        public LanGames(string game, int usualPort, Func<bool> enabled, Func<IList<string>> recent, Action<string> log, Func<double> now)
        {
            _game = game; _usualPort = usualPort; _enabled = enabled; _recent = recent; _log = log ?? (s => { }); _now = now;
        }

        public bool Enabled { get { return _enabled(); } }

        public void StartHost(int port, Func<LanGame> info)
        {
            StopHost();
            if (!Enabled) return;
            try
            {
                var r = new LanResponder(_game, info, _now);
                string why;
                if (r.Start(port, out why)) { _host = r; _log("[coop] host: answering \"games on your network\" on UDP " + port); }
                else _log("[coop] host: not listed under \"games on your network\" (UDP " + port + ": " + why + "); joining by address works as usual");
            }
            catch (Exception ex) { _log("[coop] lan host: " + ex); }
        }

        public void PollHost() { if (_host != null) _host.Poll(); }

        public void StopHost() { var r = _host; _host = null; if (r != null) r.Dispose(); }

        /// <summary>Once per frame while the join part of the window is shown.</summary>
        public void PollSearch(int port)
        {
            if (!Enabled) { StopSearch(); return; }
            if (_finder == null) _finder = new LanFinder(_game, _local, _now);
            if (_finder.SinceSearch > SearchEverySeconds) Search(port);
            _finder.Poll();
        }

        public void Search(int port)
        {
            if (_finder == null) return;
            var also = new List<IPAddress>();
            foreach (string item in _recent())
            {
                string h, err; int p; IPAddress a;
                if (AddressParser.TryParse(item, port, out h, out p, out err) && IPAddress.TryParse(h, out a)) also.Add(a);   // names are not looked up here: that can take seconds
            }
            _finder.Search(new[] { port, _usualPort }, also);
            if (_finder.Error != null && !_finderFailed) { _finderFailed = true; _log("[coop] cannot look for games on the network: " + _finder.Error); }
        }

        public void StopSearch() { var f = _finder; _finder = null; if (f != null) f.Dispose(); }

        public bool Searching { get { return _finder != null && _finder.Searching; } }
        public List<LanGame> Games() { return _finder == null ? new List<LanGame>() : _finder.Games(); }

        /// <summary>Host: what to give friends on the same network or VPN ("192.168.1.20:7777"), with a label.</summary>
        public List<KeyValuePair<string, string>> Shares(int port)
        {
            _local.Refresh(_now(), SharesEverySeconds);
            var res = new List<KeyValuePair<string, string>>();
            foreach (var a in LocalAddresses.ToShare(_local.Current, 3)) res.Add(new KeyValuePair<string, string>(a.Label, ConnectHelp.Join(a.Address.ToString(), port)));
            return res;
        }

        public void Dispose() { StopHost(); StopSearch(); }
    }
}
