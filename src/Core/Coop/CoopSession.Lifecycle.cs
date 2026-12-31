using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Core.Coop
{
    // What a session does when the HOST's level goes away and comes back (loading another hospital or a save, level complete,
    // the world map, quitting to the menu), when the host stalls to save, and how the host's career progress reaches clients
    // (docs/LIFECYCLE.md). Game-free: the bridge side calls HostLevelChanging / HostLevelReady / HostBusy; clients raise
    // HostLifecycle for their bridge and UI.
    public sealed partial class CoopSession
    {
        // ---- host side

        bool _levelAway; string _awayWhy = ""; long _levelGen;
        double _nextAwaySay; const double AwaySaySeconds = 2;
        // stream messages made while away (ToStream), for a same-level return; past the cap the clients resync as before
        readonly List<byte[]> _awayStream = new List<byte[]>(); bool _awayStreamLost; const int MaxAwayStream = 5000;
        double _nextMeta, _nextMetaFresh; long _metaVer; byte[] _metaBytes;
        const double FreshMetaSeconds = 0.25;
        /// <summary>Host: how many times the metagame was read (tests: it must not be every frame).</summary>
        public int MetaReads { get; private set; }

        /// <summary>Host: the host's level is being replaced or left (loading, level complete, map, menu). Clients pause and wait;
        /// nothing of the old level is sent until <see cref="HostLevelReady"/>. Calling it again only updates the reason.</summary>
        public bool LevelAway { get { return _levelAway; } }
        public string LevelAwayWhy { get { return _awayWhy; } }
        public long LevelGeneration { get { return _levelGen; } }

        public void HostLevelChanging(string why)
        {
            if (_role != Role.Host || _disposed) return;
            why = why ?? "";
            if (_levelAway && why == _awayWhy) return;
            if (!_levelAway) { _levelGen++; _awayStream.Clear(); _awayStreamLost = false; }
            _levelAway = true; _awayWhy = why; _nextAwaySay = _now + AwaySaySeconds;
            Say("the host's level is away: " + why);
            SendLife("away", why);
        }

        /// <summary>Host: a level is up again. sameLevel = the level object never went away (only a screen opened over it): clients
        /// just resume. Otherwise every client gets a snapshot of the new level (one new epoch for all, the host pauses until
        /// they are in step, like a join); a client still loading the old level gets the new one when it reports ready.</summary>
        public void HostLevelReady(bool sameLevel)
        {
            if (_role != Role.Host || _disposed || !_levelAway) return;
            _levelAway = false;
            if (sameLevel)
            {
                _levelGen--;
                Say("the host is back in the same level");
                // not to a player whose copy is of a level before this one (it was still loading that when the host changed level): told
                // "back" it played the old level and took the new one's actions there. One still loading gets the new level when it
                // reports ready (OnReady); one that got ready while the host was away gets it now (CoopSoak seed 101573).
                var back = Wire.Encode(Wire.Life, new Dictionary<string, string> { { "k", "back" }, { "t", "" } });
                foreach (var p in _peers) if (!p.Dropped && (p.Loading || p.Active) && p.LevelGen == _levelGen) _t.Send(p.Conn, back);
                if (_awayStreamLost) Say("more than " + MaxAwayStream + " stream messages while away: clients will resync");
                foreach (var data in _awayStream) foreach (var p in _peers) if (!p.Dropped && (p.Loading || p.Active)) _t.Send(p.Conn, data);
                _awayStream.Clear(); _awayStreamLost = false;
                foreach (var p in _peers.Where(x => x.Active && !x.Dropped && x.LevelGen != _levelGen).ToList())
                {
                    Say("player " + p.Index + " (" + p.Name + ") is in a level the host has left; sending the new one");
                    if (!StartLoad(p, false, true, true)) WaitForSave(p);
                }
                return;
            }
            _awayStream.Clear(); _awayStreamLost = false;   // the new level's snapshot carries the stream number on
            _backlog.Clear();   // a snapshot captured in the old level must not be topped up with the new level's entries (batch 32b)
            _epoch++;
            _occ.Clear();   // S23-G5: occurrence counts belong to a level (informational on clients); the table grew all session
            Say("the host is in a new level (" + (_bridge.LevelId ?? "") + "): sending it to " + _peers.Count(p => p.Active && !p.Dropped) + " client(s)");
            // players still loading (or waiting for the save of) the level before this one: the new level came up unpaused, and
            // JoinPauseBegin skips a peer whose pause already counts, so the host played on alone while they loaded
            if (_peers.Any(p => p.PausedJoin && !p.Dropped)) PauseForJoin();
            foreach (var p in _peers.Where(x => (x.Active || x.SaveWait >= 0) && !x.Dropped).ToList())
            {
                if (StartLoad(p, false, true, true)) { p.SaveWait = -1; continue; }
                WaitForSave(p);
            }
        }

        /// <summary>Host: the host is about to stall (autosave, quicksave, save-as). Clients hold their clock until <c>HostBusy(false)</c>
        /// instead of simulating ahead and being pulled back.</summary>
        public void HostBusy(bool on, string why)
        {
            if (_role != Role.Host || _disposed || _levelAway) return;
            SendLife(on ? "busy" : "idle", why ?? "");
        }

        void SendLife(string kind, string text)
        {
            var data = Wire.Encode(Wire.Life, new Dictionary<string, string> { { "k", kind }, { "t", text ?? "" } });
            foreach (var p in _peers) if (!p.Dropped && (p.Loading || p.Active)) _t.Send(p.Conn, data);
        }

        /// <summary>Host: the metagame progress (career/sandbox) goes to each loaded client when it changes, and right after it loads.</summary>
        void MetaTick()
        {
            var lb = _bridge as ILifecycleBridge;
            if (lb == null) return;
            var active = _peers.Where(p => p.Active && !p.Dropped).ToList();
            if (active.Count == 0) return;
            // a client that has nothing yet is served at once, but at most every FreshMetaSeconds: a fresh client whose link is
            // congested (it just loaded) or a host with no metagame used to make ReadMeta (the whole career, encoded) run every frame
            bool fresh = active.Any(p => p.MetaVer < 0) && _now >= _nextMetaFresh;
            if (_now < _nextMeta && !fresh) return;
            _nextMeta = _now + _o.MetaSeconds; _nextMetaFresh = _now + FreshMetaSeconds;
            MetaReads++;
            byte[] b;
            try { b = lb.ReadMeta(); } catch (Exception ex) { Say("ReadMeta threw: " + ex.Message); return; }
            if (b == null) return;
            if (_metaBytes == null || !_metaBytes.SequenceEqual(b)) { _metaBytes = b; _metaVer++; }
            foreach (var p in active)
            {
                if (p.MetaVer == _metaVer || Congested(p)) continue;
                p.MetaVer = _metaVer;
                Send(p.Conn, Wire.Meta, new Dictionary<string, string> { { "v", Wire.S(_metaVer) }, { "b", Wire.B64(b) } });
            }
        }

        // ---- client side

        bool _hostAway, _hostBusy; string _hostAwayWhy = "";
        byte[] _lastMeta;

        /// <summary>Client: the host said it left its level (or it was quitting); waiting for the next snapshot.</summary>
        public bool HostAway { get { return _hostAway; } }
        public string HostAwayWhy { get { return _hostAwayWhy; } }
        /// <summary>Client: the host is saving (it may stall for a moment).</summary>
        public bool HostBusyNow { get { return _hostBusy; } }
        /// <summary>Client: the host closed the session on purpose (a Bye), as opposed to a lost link.</summary>
        public bool HostSaidBye { get; private set; }

        /// <summary>Client: kind is "away" (text = why), "back", "busy", "idle" or "reload" (a snapshot of the host's new level is coming).</summary>
        public event Action<string, string> HostLifecycle;

        void RaiseLife(string kind, string text) { var h = HostLifecycle; if (h != null) { try { h(kind, text); } catch (Exception) { } } }

        void OnLife(Dictionary<string, string> v)
        {
            string kind = Wire.Get(v, "k"), text = Wire.Get(v, "t");
            switch (kind)
            {
                case "away":
                    if (_hostAway && text == _hostAwayWhy) return;   // the host repeats it while away (a keepalive, Sweep 20 R1)
                    _hostAway = true; _hostAwayWhy = text; _hostBusy = false; Say("the host left its level: " + text); break;
                case "back": _hostAway = false; _hostAwayWhy = ""; Say("the host is back in the same level"); break;
                case "busy": _hostBusy = true; break;
                case "idle": _hostBusy = false; break;
                default: return;
            }
            RaiseLife(kind, text);
        }

        void OnMeta(Dictionary<string, string> v)
        {
            if (State != ClientState.Active) return;
            byte[] b = Wire.FromB64(Wire.Get(v, "b"));
            if (b == null) return;
            _lastMeta = b;
            var lb = _bridge as ILifecycleBridge;
            if (lb != null) Guard(() => lb.ApplyMeta(b), "apply metagame");
        }
    }
}
