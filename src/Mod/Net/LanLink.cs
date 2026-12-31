using System;
using System.Collections.Generic;
using System.Net;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using UnityEngine;

namespace TwoPointCoop.Mod.Net
{
    /// <summary>The game's side of "Games on your network" (Core LanDiscovery): the host's answers while hosting over TCP, the joining
    /// player's search while the join part of the window is open, and this computer's addresses for the Copy buttons. Off with lan=0
    /// in coop.cfg and in every automated test run. Everything is polled on the main thread; a failure is one log line.</summary>
    internal static class LanLink
    {
        const string GameId = "hospital";
        const int UsualPort = 7777;
        /// <summary>While the window is open the search repeats by itself this often.</summary>
        const double SearchEverySeconds = 10, SharesEverySeconds = 15;
        static LanResponder _host;
        static LanFinder _finder;
        static bool _finderFailed;
        static readonly LocalAddresses Local = new LocalAddresses();

        static double Now() { return Time.realtimeSinceStartup; }
        public static bool Enabled { get { return Settings.Lan && string.IsNullOrEmpty(Settings.AutoTest); } }

        public static void StartHost(int port, Func<LanGame> info)
        {
            StopHost();
            if (!Enabled) return;
            try
            {
                var r = new LanResponder(GameId, info, Now);
                string why;
                if (r.Start(port, out why)) { _host = r; Log.Write("[coop] host: answering \"games on your network\" on UDP " + port); }
                else Log.Write("[coop] host: not listed under \"games on your network\" (UDP " + port + ": " + why + "); joining by address works as usual");
            }
            catch (Exception ex) { Log.Error("lan host", ex); }
        }

        public static void PollHost() { if (_host != null) _host.Poll(); }

        public static void StopHost() { var r = _host; _host = null; if (r != null) r.Dispose(); }

        /// <summary>Once per frame while the join part of the window is shown.</summary>
        public static void PollSearch(int port)
        {
            if (!Enabled) { StopSearch(); return; }
            if (_finder == null) _finder = new LanFinder(GameId, Local, Now);
            if (_finder.SinceSearch > SearchEverySeconds) Search(port);
            _finder.Poll();
        }

        public static void Search(int port)
        {
            if (_finder == null) return;
            var also = new List<IPAddress>();
            foreach (string item in Settings.Recent.Items)
            {
                string h, err; int p; IPAddress a;
                if (AddressParser.TryParse(item, port, out h, out p, out err) && IPAddress.TryParse(h, out a)) also.Add(a);   // names are not looked up here: that can take seconds
            }
            _finder.Search(new[] { port, UsualPort }, also);
            if (_finder.Error != null && !_finderFailed) { _finderFailed = true; Log.Write("[coop] cannot look for games on the network: " + _finder.Error); }
        }

        public static void StopSearch() { var f = _finder; _finder = null; if (f != null) f.Dispose(); }

        public static bool Searching { get { return _finder != null && _finder.Searching; } }
        public static List<LanGame> Games() { return _finder == null ? new List<LanGame>() : _finder.Games(); }

        /// <summary>Host: what to give friends on the same network or VPN ("192.168.1.20:7777"), with a label.</summary>
        public static List<KeyValuePair<string, string>> Shares(int port)
        {
            Local.Refresh(Now(), SharesEverySeconds);
            var res = new List<KeyValuePair<string, string>>();
            foreach (var a in LocalAddresses.ToShare(Local.Current, 3)) res.Add(new KeyValuePair<string, string>(a.Label, ConnectHelp.Join(a.Address.ToString(), port)));
            return res;
        }
    }
}
