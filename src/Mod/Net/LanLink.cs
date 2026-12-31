using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Net;
using UnityEngine;

namespace TwoPointCoop.Mod.Net
{
    /// <summary>Hospital's "Games on your network" (Core LanGames). Off with lan=0 in coop.cfg and in every automated test run.</summary>
    internal static class LanLink
    {
        static readonly LanGames Lan = new LanGames("hospital", 7777, () => Settings.Lan && string.IsNullOrEmpty(Settings.AutoTest), () => Settings.Recent.Items, Log.Write, () => Time.realtimeSinceStartup);

        public static bool Enabled { get { return Lan.Enabled; } }
        public static void StartHost(int port, Func<LanGame> info) { Lan.StartHost(port, info); }
        public static void PollHost() { Lan.PollHost(); }
        public static void StopHost() { Lan.StopHost(); }
        public static void PollSearch(int port) { Lan.PollSearch(port); }
        public static void Search(int port) { Lan.Search(port); }
        public static void StopSearch() { Lan.StopSearch(); }
        public static bool Searching { get { return Lan.Searching; } }
        public static List<LanGame> Games() { return Lan.Games(); }
        public static List<KeyValuePair<string, string>> Shares(int port) { return Lan.Shares(port); }
    }
}
