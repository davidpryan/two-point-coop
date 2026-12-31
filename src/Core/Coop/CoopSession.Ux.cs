using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Core.Coop
{
    // W7 multiplayer UX on the session: who-did-what events, text chat relayed by the host, host-controlled permissions, sync status.
    public sealed partial class CoopSession
    {
        /// <summary>An action was applied on this copy (host: after its own game took it, local or from a client; client: replayed from the host's stream, own actions included).
        /// Arguments: player index, that player's name, the action. Bookkeeping actions made by the session itself (join pause) are not reported.</summary>
        public event Action<int, string, PlayerAction> ActionApplied;
        /// <summary>A chat line arrived (host: from a client or the host's own SendChat; client: relayed by the host). From = -1 is a notice from the host to this player only.</summary>
        public event Action<int, string, string> ChatReceived;

        /// <summary>Host: names of the connected players whose join Hello listed their content packs and did not list
        /// <paramref name="dlc"/> (a DLC id as the bridge's InstalledDlc gives it). Players whose Hello carried no list are left out
        /// (unknown). Empty on a client, or for a null/empty id.</summary>
        public List<string> PlayersLackingDlc(string dlc)
        {
            var res = new List<string>();
            if (_role != Role.Host || string.IsNullOrEmpty(dlc)) return res;
            foreach (var p in _peers)
                if (!p.Dropped && p.Dlcs != null && !p.Dlcs.Contains(dlc)) res.Add(p.Name);
            return res;
        }

        readonly PermissionTable _perms = new PermissionTable();
        readonly ChatLimiter _chatLimit = new ChatLimiter();

        void RaiseApplied(int player, string name, PlayerAction a)
        {
            var h = ActionApplied;
            if (h == null || a == null || a.Get("sys") == "1") return;
            try { h(player, name, a); } catch (Exception) { }
        }

        void RaiseChat(int from, string name, string text)
        {
            var h = ChatReceived;
            if (h != null) { try { h(from, name, text); } catch (Exception) { } }
        }

        /// <summary>The name shown for a player index (a player who has left keeps "Player N").</summary>
        public string NameOfPlayer(int index)
        {
            if (_role == Role.Host)
            {
                if (index == 0) return _o.Name;
                var p = _peers.LastOrDefault(x => x.Index == index);   // the newest holder of the index, not one who left before it (S21-F4)
                if (p != null && !string.IsNullOrEmpty(p.Name)) return p.Name;
            }
            else
            {
                var pl = _clientPlayers.FirstOrDefault(x => x.Index == index);
                if (pl != null && !string.IsNullOrEmpty(pl.Name)) return pl.Name;
                if (index == LocalIndex) return _o.Name;
            }
            return "Player " + (index + 1);
        }

        // ------------------------------------------------------------ permissions (host decides, everyone sees)

        /// <summary>What this player may do. The host is always everything; a client sees the host's list.</summary>
        public int PermissionsOf(int index)
        {
            if (index == 0) return (int)PermCategory.All;
            if (_role == Role.Host)
            {
                var p = _peers.FirstOrDefault(x => x.Index == index && !x.Dropped);
                return p == null ? (int)PermCategory.All : _perms.Get(p.Key);
            }
            var pl = _clientPlayers.FirstOrDefault(x => x.Index == index);
            return pl == null ? (int)PermCategory.All : pl.Perms;
        }

        /// <summary>Host: set a connected client's permissions (kept by player key across reconnects). False for the host's own index, a client, or an unknown player.</summary>
        public bool SetPermissions(int index, int mask)
        {
            if (_role != Role.Host || index == 0) return false;
            var p = _peers.FirstOrDefault(x => x.Index == index && !x.Dropped);
            if (p == null) return false;
            _perms.Set(p.Key, mask);
            Say("permissions of player " + index + " (" + p.Name + ") set to " + (_perms.Get(p.Key) == (int)PermCategory.All ? "all" : Permissions.Denied(_perms.Get(p.Key))));
            BroadcastPlayers();
            return true;
        }

        public bool TogglePermission(int index, PermCategory c)
        {
            return SetPermissions(index, Permissions.With(PermissionsOf(index), c, !Permissions.Has(PermissionsOf(index), c)));
        }

        // ------------------------------------------------------------ removing a player (host)

        /// <summary>What a removed player reads (a real refusal, so their copy does not try again by itself).</summary>
        public const string RemovedText = "The host removed you from the game. To join again, ask the host to allow you back.";
        public const string RemovedRejoinText = "The host removed you from this game earlier. Ask the host to allow you back, then join again.";
        readonly RemovedPlayers _removed = new RemovedPlayers();

        /// <summary>Host: players removed in this hosting session and not allowed back yet.</summary>
        public IList<RemovedPlayer> Removed { get { return _removed.All; } }

        /// <summary>Host: removes a connected player (loading or playing). They are told, leave as on a normal leave (edit locks, holds, join
        /// pause), and cannot join this hosting session again until <see cref="AllowBack"/>. False for the host itself or an unknown player.</summary>
        public bool RemovePlayer(int index)
        {
            if (_role != Role.Host || _disposed || index == 0) return false;
            var p = _peers.FirstOrDefault(x => x.Index == index && !x.Dropped);
            if (p == null) return false;
            _removed.Add(p.Name, p.Verified, p.Claimed, p.Install, p.Run);
            Send(p.Conn, new Message { Type = MsgType.Reject, Text = RemovedText });
            _closeAt.Add(new KeyValuePair<int, double>(p.Conn, _now + 2));   // time for the message to leave; nothing more is read from it
            DropPeer(p, "removed by the host", false);
            HostChat(-1, "", p.Name + " was removed by the host");
            return true;
        }

        /// <summary>Host: a removed player may join again.</summary>
        public bool AllowBack(int id)
        {
            if (_role != Role.Host || !_removed.Allow(id)) return false;
            Say("removed player #" + id + " may join again");
            return true;
        }

        // ------------------------------------------------------------ chat

        /// <summary>Send a chat line as the local player. Host: relayed to everyone (and raised here); client: sent to the host, which relays it back to everyone including the sender. False when the text is empty or there is no link.</summary>
        public bool SendChat(string text)
        {
            text = ChatText.Clean(text);
            if (text.Length == 0 || _disposed) return false;
            if (_role == Role.Host) { HostChat(0, _o.Name, text); return true; }
            if (State != ClientState.Active || _hostConn < 0) return false;
            Send(_hostConn, Wire.Chat, new Dictionary<string, string> { { "t", text } });
            return true;
        }

        void HostChat(int from, string name, string text)
        {
            var v = new Dictionary<string, string> { { "f", Wire.S(from) }, { "n", name ?? "" }, { "t", text } };
            var data = Wire.Encode(Wire.Chat, v);
            foreach (var p in _peers) if (p.Active && !p.Dropped) _t.Send(p.Conn, data);
            RaiseChat(from, name, text);
        }

        void HostOnChat(Peer p, Dictionary<string, string> v)
        {
            if (!p.Active) return;
            string text = ChatText.Clean(Wire.Get(v, "t"));
            if (text.Length == 0) return;
            if (!_chatLimit.Allow(p.Key, _now))
            {
                Send(p.Conn, Wire.Chat, new Dictionary<string, string> { { "f", "-1" }, { "n", "" }, { "t", "Slow down: too many chat messages." } });
                return;
            }
            Say("chat " + p.Name + ": " + text);
            HostChat(p.Index, p.Name, text);
        }

        void ClientOnChat(Dictionary<string, string> v)
        {
            string text = ChatText.Clean(Wire.Get(v, "t"));
            if (text.Length == 0) return;
            RaiseChat((int)Wire.GetLong(v, "f", -1), Wire.Get(v, "n"), text);
        }

        // ------------------------------------------------------------ manual resync (the Resync buttons)

        /// <summary>Text of the Resync message a player's button sends (the host announces it and rate-limits it per player).</summary>
        public const string ManualResyncText = "manual";
        readonly ResyncGate _manualGate = new ResyncGate();

        /// <summary>Seconds until the Resync button works again for this copy (0 = now). Host: the "Resync all" cooldown.</summary>
        public double ManualResyncWait { get { return _manualGate.Remaining(_role == Role.Host ? "host" : "me", _now); } }

        /// <summary>Host: seconds until the Resync button next to this player works again (0 = now).</summary>
        public double ResyncWaitOf(int index)
        {
            var p = _peers.FirstOrDefault(x => x.Index == index && !x.Dropped);
            return p == null ? 0 : _manualGate.Remaining("p:" + p.Key, _now);
        }

        /// <summary>The button may be pressed: connected and not already loading a save (a second request would only be refused).</summary>
        public bool CanManualResync
        {
            get
            {
                if (_disposed || ManualResyncWait > 0) return false;
                if (_role == Role.Host) return _peers.Any(p => p.Active && !p.Dropped) && !_levelAway;
                return State == ClientState.Active && _hostConn >= 0 && !_hostAway;
            }
        }

        /// <summary>Client: the Resync button. Asks the host for a fresh snapshot (the same path as the automatic resync); the host tells everybody.</summary>
        public bool RequestManualResync()
        {
            if (_role != Role.Client || !CanManualResync) return false;
            _manualGate.Allow("me", _now);
            Say("asking for a resync: manual");
            Send(_hostConn, new Message { Type = MsgType.Resync, Text = ManualResyncText });
            return true;
        }

        /// <summary>Host: the Resync button next to a player (index 0 or an unknown player: false). Same cooldown rules as a client's own button, kept per player.</summary>
        public bool ResyncPlayer(int index)
        {
            if (_role != Role.Host || _disposed || _levelAway) return false;
            var p = _peers.FirstOrDefault(x => x.Index == index && !x.Dropped && x.Active);
            if (p == null || !_manualGate.Allow("p:" + p.Key, _now)) return false;
            HostChat(-1, "", NameOfPlayer(0) + " is resyncing " + p.Name);
            return StartLoad(p, false, true);
        }

        /// <summary>Host: "Resync all" - every active client gets a fresh snapshot. Returns how many were started.</summary>
        public int ResyncAll()
        {
            if (_role != Role.Host || !CanManualResync) return 0;
            _manualGate.Allow("host", _now);
            int n = 0;
            foreach (var p in _peers.Where(x => x.Active && !x.Dropped).ToList()) if (StartLoad(p, false, true)) n++;
            if (n > 0) HostChat(-1, "", _o.Name + " resynced everybody");
            return n;
        }

        void HostManualResync(Peer p)
        {
            if (!p.Active || _levelAway) return;
            if (!_manualGate.Allow("p:" + p.Key, _now))
            {
                Send(p.Conn, Wire.Chat, new Dictionary<string, string> { { "f", "-1" }, { "n", "" }, { "t", "Resync: wait " + (int)Math.Ceiling(_manualGate.Remaining("p:" + p.Key, _now)) + " s before asking again." } });
                return;
            }
            Say(p.Name + " asked for a resync (button)");
            HostChat(-1, "", p.Name + " asked for a resync");
            StartLoad(p, false, true);
        }

        // ------------------------------------------------------------ ping markers

        /// <summary>A ping marker arrived (host: from a client or the host's own SendPing; client: relayed by the host, our own included).
        /// Arguments: player index, name, world x, y, z.</summary>
        public event Action<int, string, float, float, float> PingReceived;
        readonly ChatLimiter _pingLimit = new ChatLimiter { Count = PingBoard.MaxPerWindow, Window = PingBoard.Window };

        /// <summary>Drop a ping marker at a world point as the local player. Host: relayed to everyone; client: sent to the host, which relays
        /// it back to everyone including the sender. False when the point is not valid or there is no link.</summary>
        public bool SendPing(float x, float y, float z)
        {
            if (_disposed || !PingBoard.Valid(x, y, z)) return false;
            if (_role == Role.Host) { HostPing(0, _o.Name, x, y, z); return true; }
            if (State != ClientState.Active || _hostConn < 0) return false;
            Send(_hostConn, Wire.Ping, new Dictionary<string, string> { { "x", Wire.S(x) }, { "y", Wire.S(y) }, { "z", Wire.S(z) } });
            return true;
        }

        void HostPing(int from, string name, float x, float y, float z)
        {
            var v = new Dictionary<string, string> { { "f", Wire.S(from) }, { "n", name ?? "" }, { "x", Wire.S(x) }, { "y", Wire.S(y) }, { "z", Wire.S(z) } };
            var data = Wire.Encode(Wire.Ping, v);
            foreach (var p in _peers) if (p.Active && !p.Dropped) _t.Send(p.Conn, data);
            RaisePing(from, name, x, y, z);
        }

        void RaisePing(int from, string name, float x, float y, float z)
        {
            var h = PingReceived;
            if (h != null) { try { h(from, name, x, y, z); } catch (Exception) { } }
        }

        void HostOnPing(Peer p, Dictionary<string, string> v)
        {
            if (!p.Active) return;
            float x = Wire.GetFloat(v, "x"), y = Wire.GetFloat(v, "y"), z = Wire.GetFloat(v, "z");
            if (!PingBoard.Valid(x, y, z) || !_pingLimit.Allow(p.Key, _now)) return;   // over the limit: dropped silently
            HostPing(p.Index, p.Name, x, y, z);
        }

        void ClientOnPing(Dictionary<string, string> v)
        {
            float x = Wire.GetFloat(v, "x"), y = Wire.GetFloat(v, "y"), z = Wire.GetFloat(v, "z");
            if (!PingBoard.Valid(x, y, z)) return;
            RaisePing((int)Wire.GetLong(v, "f", -1), Wire.Get(v, "n"), x, y, z);
        }

        // ------------------------------------------------------------ sync status

        int PeerStatus(Peer p) { return p.Loading ? 1 : p.Mismatch > 0 ? 2 : 0; }

        /// <summary>How well this copy is in step. Client: its own link and digest checks; host: the worst of its clients.</summary>
        public SyncLevel Sync
        {
            get
            {
                if (_role == Role.Host)
                {
                    int worst = 0;
                    foreach (var p in _peers) if (!p.Dropped) worst = Math.Max(worst, PeerStatus(p));
                    return worst == 2 ? SyncLevel.Bad : worst == 1 ? SyncLevel.Busy : SyncLevel.Ok;
                }
                switch (State)
                {
                    case ClientState.Closed: return SyncLevel.Bad;
                    case ClientState.Active: break;
                    default: return SyncLevel.Busy;
                }
                if (LastDigestStatus == "diff") return SyncLevel.Bad;
                if (_hostAway || _hostBusy || _buffer.Count > 0) return SyncLevel.Busy;
                return SyncLevel.Ok;
            }
        }

        /// <summary>One line the window and overlay show next to the sync level ("Resyncing with the host", "Out of sync with the host: checking", "In sync").</summary>
        public string SyncDetail
        {
            get
            {
                if (_role == Role.Host)
                {
                    var bad = _peers.Where(p => !p.Dropped && PeerStatus(p) == 2).Select(p => p.Name).ToList();
                    if (bad.Count > 0) return "Out of sync: " + string.Join(", ", bad.ToArray());
                    var load = _peers.Where(p => !p.Dropped && p.Loading).Select(p => p.Name).ToList();
                    if (load.Count > 0) return "Loading: " + string.Join(", ", load.ToArray());
                    return "All players in sync";
                }
                switch (State)
                {
                    case ClientState.Closed: return "Disconnected from the host";
                    case ClientState.Connecting: return "Connecting to the host";
                    case ClientState.Handshake: return "Joining";
                    case ClientState.Loading: return _joinFlag ? "Loading the host's game" : "Resyncing with the host";
                    case ClientState.Idle: return "Idle";
                }
                if (_hostAway) return "The host is away: " + _hostAwayWhy;
                if (_hostBusy) return "The host is busy (saving)";
                if (LastDigestStatus == "diff") return "Out of sync with the host: checking, a resync may follow";
                if (_buffer.Count > 0) return "Catching up with the host";
                return "In sync";
            }
        }
    }
}
