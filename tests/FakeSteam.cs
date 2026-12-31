using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Net;

/// <summary>A pretend Steam for P2PTransport on a simulated clock: friends-only lobbies (owner, members, data, ownership passing
/// on when the owner leaves) and reliable, ordered peer-to-peer messages per pair, with latency, an upload rate per user and
/// a send buffer that refuses ("not now") when full, as SendP2PPacket does. Step(dt) moves the bytes.</summary>
sealed class FakeSteamNet
{
    public double Now;
    public double Latency = 0.04;
    /// <summary>Upload per user in bytes per second (0 = unlimited), and how much Steam queues per peer before Send says "not now".</summary>
    public double BytesPerSecond = 0;
    public int SendBufferBytes = 1024 * 1024;
    /// <summary>Largest single message Steam takes (reliable P2P: about 1 MB).</summary>
    public int MaxMessageBytes = 1024 * 1024;
    public readonly Dictionary<ulong, FakeSteam> Users = new Dictionary<ulong, FakeSteam>();
    public sealed class Lobby { public ulong Id, Owner; public int Max; public readonly List<ulong> Members = new List<ulong>(); public readonly Dictionary<string, string> Data = new Dictionary<string, string>(); }
    public readonly Dictionary<ulong, Lobby> Lobbies = new Dictionary<ulong, Lobby>();
    ulong _nextLobby = 0x0186000000000100UL;
    ulong _nextUser = 76561198000000001UL;

    public FakeSteam NewUser(string name)
    {
        var u = new FakeSteam(this, _nextUser++, name);
        Users[u.MyId] = u;
        return u;
    }

    public ulong NewLobby(ulong owner, int max)
    {
        var l = new Lobby { Id = _nextLobby++, Owner = owner, Max = max };
        l.Members.Add(owner);
        Lobbies[l.Id] = l;
        return l.Id;
    }

    public void Leave(ulong lobby, ulong user)
    {
        Lobby l;
        if (!Lobbies.TryGetValue(lobby, out l) || !l.Members.Remove(user)) return;
        if (l.Members.Count == 0) { Lobbies.Remove(lobby); return; }
        if (l.Owner == user) l.Owner = l.Members[0];   // Steam hands the lobby to another member
    }

    /// <summary>Moves what each user's send queues may send by now to the receivers (after the latency), in order per pair.</summary>
    public void Step(double dt)
    {
        Now += dt;
        foreach (var u in Users.Values) u.Transfer(dt);
    }
}

sealed class FakeSteam : IP2PBackend, IP2PQueueInfo, IP2PSessionErrors
{
    readonly FakeSteamNet _net;
    public readonly string Name;
    public ulong MyId { get; private set; }
    /// <summary>The computer is off the network (crash, cable): nothing in or out, and Steam takes it out of its lobbies.</summary>
    public bool Offline;
    public int Sent, Refused, Delivered;

    sealed class Packet { public double Due; public ulong From; public byte[] Data; }
    readonly Dictionary<ulong, Queue<byte[]>> _out = new Dictionary<ulong, Queue<byte[]>>();
    readonly Dictionary<ulong, int> _outBytes = new Dictionary<ulong, int>();
    readonly Queue<Packet> _in = new Queue<Packet>();
    double _budget;
    readonly HashSet<ulong> _accepted = new HashSet<ulong>();
    ulong _lobbyResult; double _lobbyReadyAt = -1; ulong _pendingLobby; bool _pendingCreate; int _pendingMax;

    public FakeSteamNet Net { get { return _net; } }

    public FakeSteam(FakeSteamNet net, ulong id, string name) { _net = net; MyId = id; Name = name; }

    public void Pump()
    {
        if (_lobbyReadyAt >= 0 && _net.Now >= _lobbyReadyAt)
        {
            _lobbyReadyAt = -1;
            if (Offline) { _lobbyResult = 1; return; }
            if (_pendingCreate) _lobbyResult = _net.NewLobby(MyId, _pendingMax);
            else
            {
                FakeSteamNet.Lobby l;
                if (!_net.Lobbies.TryGetValue(_pendingLobby, out l) || l.Members.Count >= l.Max) _lobbyResult = 1;
                else { if (!l.Members.Contains(MyId)) l.Members.Add(MyId); _lobbyResult = l.Id; }
            }
        }
    }

    public void CreateLobby(int maxMembers) { _lobbyResult = 0; _pendingCreate = true; _pendingMax = maxMembers; _lobbyReadyAt = _net.Now + 0.2; }
    public void JoinLobby(ulong lobby) { _lobbyResult = 0; _pendingCreate = false; _pendingLobby = lobby; _lobbyReadyAt = _net.Now + 0.2; }
    public ulong LobbyResult { get { return _lobbyResult; } }
    public void LeaveLobby(ulong lobby) { _net.Leave(lobby, MyId); }
    public ulong LobbyOwner(ulong lobby) { FakeSteamNet.Lobby l; return _net.Lobbies.TryGetValue(lobby, out l) ? l.Owner : 0; }
    public List<ulong> LobbyMembers(ulong lobby)
    {
        FakeSteamNet.Lobby l;
        if (!_net.Lobbies.TryGetValue(lobby, out l) || !l.Members.Contains(MyId)) return new List<ulong>();   // only a member sees the list
        return l.Members.ToList();
    }
    public void SetLobbyData(ulong lobby, string key, string value) { FakeSteamNet.Lobby l; if (_net.Lobbies.TryGetValue(lobby, out l) && l.Owner == MyId) l.Data[key] = value; }
    public string GetLobbyData(ulong lobby, string key) { FakeSteamNet.Lobby l; string v; return _net.Lobbies.TryGetValue(lobby, out l) && l.Data.TryGetValue(key, out v) ? v : ""; }

    public bool Send(ulong to, byte[] data)
    {
        if (data == null || data.Length > _net.MaxMessageBytes) { Refused++; return false; }
        int queued; _outBytes.TryGetValue(to, out queued);
        if (queued + data.Length > _net.SendBufferBytes && queued > 0) { Refused++; return false; }
        Queue<byte[]> q;
        if (!_out.TryGetValue(to, out q)) _out[to] = q = new Queue<byte[]>();
        q.Enqueue(data); _outBytes[to] = queued + data.Length; Sent++;
        return true;
    }

    public int BytesQueuedForSend(ulong to) { int n; return _outBytes.TryGetValue(to, out n) ? n : 0; }

    internal void Transfer(double dt)
    {
        if (Offline) { _out.Clear(); _outBytes.Clear(); _in.Clear(); return; }
        _budget = _net.BytesPerSecond > 0 ? Math.Min(_budget + _net.BytesPerSecond * dt, _net.BytesPerSecond) : double.MaxValue;
        foreach (var kv in _out.ToList())
        {
            FakeSteam dest;
            _net.Users.TryGetValue(kv.Key, out dest);
            while (kv.Value.Count > 0)
            {
                var d = kv.Value.Peek();
                if (_net.BytesPerSecond > 0 && _budget < d.Length && _budget < _net.BytesPerSecond) break;
                kv.Value.Dequeue(); _outBytes[kv.Key] -= d.Length; _budget -= d.Length;
                if (dest != null && !dest.Offline) dest._in.Enqueue(new Packet { Due = _net.Now + _net.Latency, From = MyId, Data = d });
            }
        }
    }

    public bool TryRead(out ulong from, out byte[] data)
    {
        from = 0; data = null;
        if (Offline || _in.Count == 0 || _in.Peek().Due > _net.Now) return false;
        var p = _in.Dequeue(); from = p.From; data = p.Data; Delivered++;
        return true;
    }

    public void Accept(ulong user) { _accepted.Add(user); }
    /// <summary>As CloseP2PSessionWithUser: what Steam still holds for that user is thrown away (S34-N2).</summary>
    public void Close(ulong user) { _accepted.Remove(user); Closes++; Queue<byte[]> q; if (_out.TryGetValue(user, out q)) { Lost += q.Count; q.Clear(); _outBytes[user] = 0; } }
    public int Closes, Lost;

    /// <summary>
    /// S34-N1: Steam's session with a user fails (P2PSessionConnectFail): what it held for them is thrown away, and the next
    /// send opens a new session without a word. report: Steam's callback reaches the backend (IP2PSessionErrors).
    /// </summary>
    public void LoseSession(ulong user, bool report)
    {
        Queue<byte[]> q; if (_out.TryGetValue(user, out q)) { Lost += q.Count; q.Clear(); _outBytes[user] = 0; }
        if (report) _sessionErrors.Enqueue(user);
    }
    readonly Queue<ulong> _sessionErrors = new Queue<ulong>();
    public bool TryTakeSessionError(out ulong user, out int error)
    {
        error = 0; user = 0;
        if (_sessionErrors.Count == 0) return false;
        user = _sessionErrors.Dequeue(); error = 4;   // k_EP2PSessionErrorTimeout
        return true;
    }
    public void SetJoinable(ulong lobby) { }
    public void OpenInviteDialog(ulong lobby) { }
    public List<KeyValuePair<ulong, string>> OnlineFriends() { return new List<KeyValuePair<ulong, string>>(); }
    public bool Invite(ulong lobby, ulong friend) { return true; }

    /// <summary>A crash or a pulled cable: off the network and out of every lobby (Steam notices the member is gone).</summary>
    public void GoOffline()
    {
        Offline = true;
        foreach (var l in _net.Lobbies.Values.Where(x => x.Members.Contains(MyId)).ToList()) _net.Leave(l.Id, MyId);
    }
}
