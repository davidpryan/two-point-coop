using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Net;

/// <summary>IFlatSteam in a FakeSteamNet: lobbies and packets go through the user's FakeSteam (same latency, buffers and
/// crashes); call handles, rich presence, friends and the game being played are simulated here. Steam can be "not up yet"
/// for a while (NotReadyUntil) as it is while the game starts.</summary>
sealed class FakeFlatSteam : IFlatSteam
{
    public static readonly Dictionary<ulong, Dictionary<string, string>> Presence = new Dictionary<ulong, Dictionary<string, string>>();
    public static readonly Dictionary<ulong, HashSet<ulong>> FriendsOf = new Dictionary<ulong, HashSet<ulong>>();
    public static readonly Dictionary<ulong, uint> Playing = new Dictionary<ulong, uint>();
    public static readonly List<string> SteamInvites = new List<string>();

    public readonly FakeSteam Steam;
    readonly FakeSteamNet _net;
    public double NotReadyUntil;
    public string LaunchLine = "";
    public int Inits;
    ulong _nextCall = 1, _call; bool _creating;

    public FakeFlatSteam(FakeSteamNet net, FakeSteam steam, uint app)
    {
        _net = net; Steam = steam; Playing[steam.MyId] = app;
        if (!Presence.ContainsKey(steam.MyId)) Presence[steam.MyId] = new Dictionary<string, string>();
    }

    public static void Reset() { Presence.Clear(); FriendsOf.Clear(); Playing.Clear(); SteamInvites.Clear(); }

    public static void MakeFriends(FakeSteam a, FakeSteam b)
    {
        HashSet<ulong> s;
        if (!FriendsOf.TryGetValue(a.MyId, out s)) FriendsOf[a.MyId] = s = new HashSet<ulong>(); s.Add(b.MyId);
        if (!FriendsOf.TryGetValue(b.MyId, out s)) FriendsOf[b.MyId] = s = new HashSet<ulong>(); s.Add(a.MyId);
    }

    public bool TryInit(out string why) { Inits++; why = _net.Now < NotReadyUntil ? "the game has not started Steam yet" : ""; return why == ""; }
    public ulong MySteamId() { return Steam.MyId; }
    public uint AppId() { return Playing[Steam.MyId]; }
    public string PersonaName() { return Steam.Name; }

    public ulong CreateLobby(bool friendsOnly, int maxMembers) { _creating = true; Steam.CreateLobby(maxMembers); return _call = _nextCall++; }
    public ulong JoinLobby(ulong lobby) { _creating = false; Steam.JoinLobby(lobby); return _call = _nextCall++; }
    public int CallState(ulong call)
    {
        if (call != _call) return 2;
        Steam.Pump();
        ulong r = Steam.LobbyResult;
        return r == 0 ? 0 : 1;
    }
    public ulong CreatedLobby(ulong call) { return _creating && Steam.LobbyResult > 1 ? Steam.LobbyResult : 0; }
    public ulong EnteredLobby(ulong call) { return !_creating && Steam.LobbyResult > 1 ? Steam.LobbyResult : 0; }
    public void LeaveLobby(ulong lobby) { Steam.LeaveLobby(lobby); }
    public ulong LobbyOwner(ulong lobby) { return Steam.LobbyOwner(lobby); }
    public int LobbyMemberCount(ulong lobby) { return Steam.LobbyMembers(lobby).Count; }
    public ulong LobbyMember(ulong lobby, int index) { var m = Steam.LobbyMembers(lobby); return index < m.Count ? m[index] : 0; }
    public string GetLobbyData(ulong lobby, string key) { return Steam.GetLobbyData(lobby, key); }
    public bool SetLobbyData(ulong lobby, string key, string value) { Steam.SetLobbyData(lobby, key, value); return true; }
    public bool InviteToLobby(ulong lobby, ulong friend) { SteamInvites.Add(Steam.MyId + ">" + friend); return true; }
    public bool SendP2P(ulong to, byte[] data, int channel) { return Steam.Send(to, data); }
    public bool ReadP2P(int channel, out ulong from, out byte[] data) { return Steam.TryRead(out from, out data); }
    public void AcceptP2P(ulong user) { Steam.Accept(user); }
    public void CloseP2P(ulong user) { Steam.Close(user); }
    public int BytesQueued(ulong to) { return Steam.BytesQueuedForSend(to); }

    public void SetRichPresence(string key, string value)
    {
        if (string.IsNullOrEmpty(value)) Presence[Steam.MyId].Remove(key); else Presence[Steam.MyId][key] = value;
    }
    public void RequestFriendRichPresence(ulong friend) { }
    public string FriendRichPresence(ulong friend, string key)
    {
        Dictionary<string, string> d; string v;
        return Presence.TryGetValue(friend, out d) && d.TryGetValue(key, out v) ? v : "";
    }
    List<ulong> MyFriends() { HashSet<ulong> s; return FriendsOf.TryGetValue(Steam.MyId, out s) ? s.OrderBy(x => x).ToList() : new List<ulong>(); }
    public int FriendCount() { return MyFriends().Count; }
    public ulong FriendAt(int index) { var f = MyFriends(); return index < f.Count ? f[index] : 0; }
    public string FriendName(ulong friend) { FakeSteam u; return _net.Users.TryGetValue(friend, out u) ? u.Name : "?"; }
    public bool FriendOnline(ulong friend) { FakeSteam u; return _net.Users.TryGetValue(friend, out u) && !u.Offline; }
    public bool FriendGame(ulong friend, out uint appId, out ulong lobby)
    {
        lobby = 0; appId = 0;
        if (!FriendOnline(friend) || !Playing.TryGetValue(friend, out appId)) return false;
        return appId != 0;
    }
    public void OpenInviteDialog(ulong lobby) { }
    public string LaunchCommandLine() { return LaunchLine; }
}
