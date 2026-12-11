using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>Steam friends co-op through the flat API (Museum, Campus): SteamPresence parsing, SteamCoopLink waiting for the
/// game's Steam, starting from an accepted invite, hosting, a polled invite reaching a friend and only that friend, the friend
/// joining a whole session, presence cleanup, and the same over a slow far-away link. The native side is only checked to
/// fail softly without steam_api64.dll.</summary>
static class SteamFlatTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[steamflat] " + what); if (!ok) failed++; }

    const uint App = 2185060;

    public static int Run()
    {
        failed = 0;
        try { Presence(); Native(); LinkStartup(); InviteAndJoin(0.04, 0); InviteAndJoin(0.2, 400 * 1024); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        finally { FakeFlatSteam.Reset(); }
        Console.WriteLine(failed == 0 ? "STEAMFLAT PASSED" : "STEAMFLAT: " + failed + " FAILED");
        // The P2P session scenarios again, through FlatSteamBackend.
        return failed + P2PSessionTest.RunFlat();
    }

    static void Presence()
    {
        Check(SteamPresence.ParseConnect("TPM.exe -foo +connect_lobby 109775241234567890 -bar") == 109775241234567890UL, "a lobby is read from a launch command line");
        Check(SteamPresence.ParseConnect("+connect_lobby") == 0 && SteamPresence.ParseConnect("+connect_lobby -1") == 0 && SteamPresence.ParseConnect(null) == 0, "a broken or missing connect string gives no lobby");
        var ids = Enumerable.Range(1, 20).Select(i => 76561198000000000UL + (ulong)i).ToList();
        string enc = SteamPresence.EncodeInvites(ids);
        Check(enc.Length <= 256 && SteamPresence.InvitesContain(enc, ids[0]) && SteamPresence.InvitesContain(enc, ids[12]) && !SteamPresence.InvitesContain(enc, ids[13]), "an invite list fits Steam's 256-byte rich presence (" + enc.Length + " bytes, 13 ids)");
        Check(!SteamPresence.InvitesContain("12,x,34", 3) && SteamPresence.InvitesContain("12, 34", 34) && !SteamPresence.InvitesContain("", 0), "invite lists are matched by whole id");
    }

    static void Native()
    {
        // In the test build there is no steam_api64: TryInit must say so, not throw, and the link must give up quietly.
        string why = "";
        bool ok = true;
        try { ok = new NativeFlatSteam().TryInit(out why); } catch (Exception ex) { why = "threw " + ex.GetType().Name; }
        Check(!ok && why.Contains("steam_api64"), "the native API without steam_api64.dll reports it (" + why + ")");
        var link = new SteamCoopLink(() => new NativeFlatSteam(), "t", "1");
        link.Tick(0); link.Tick(10);
        Check(!link.Ready && link.Why != "", "the link stays off without Steam and keeps TCP usable: " + link.Why);
    }

    static void LinkStartup()
    {
        FakeFlatSteam.Reset();
        var net = new FakeSteamNet();
        var u = net.NewUser("solo");
        var flat = new FakeFlatSteam(net, u, App) { NotReadyUntil = 5, LaunchLine = "+connect_lobby 109775241234567890" };
        var link = new SteamCoopLink(() => flat, "TwoPointMuseumCoop", "0.1.0", null, () => net.Now);
        for (int i = 0; i < 40; i++) { link.Tick(net.Now); net.Step(0.25); }
        Check(link.Ready && flat.Inits >= 2 && flat.Inits <= 4, "the link waits for the game's Steam and retries every few seconds (" + flat.Inits + " tries)");
        Check(link.TakePendingLobby() == 109775241234567890UL && link.TakePendingLobby() == 0, "a game started from an accepted invite joins that lobby once");
        Check(link.MyKey() == u.MyId.ToString() && link.PersonaName() == "solo", "the player's key is their Steam id");
    }

    sealed class P { public FakeSteam Steam; public FakeFlatSteam Flat; public SteamCoopLink Link; public FakeHospital Game; public CoopSession Session; public P2PTransport T; }

    static void InviteAndJoin(double latency, double upload)
    {
        FakeFlatSteam.Reset();
        string tag = " (latency " + (int)(latency * 1000) + " ms" + (upload > 0 ? ", upload " + (int)(upload / 1024) + " KB/s" : "") + ")";
        var net = new FakeSteamNet { Latency = latency, BytesPerSecond = upload };
        Func<double> clock = () => net.Now;
        Func<string, uint, P> make = (name, app) =>
        {
            var p = new P { Steam = net.NewUser(name) };
            p.Flat = new FakeFlatSteam(net, p.Steam, app);
            p.Link = new SteamCoopLink(() => p.Flat, "TwoPointMuseumCoop", "0.1.0", null, clock) { ScanSeconds = 1 };
            return p;
        };
        var host = make("host", App); var friend = make("friend", App); var other = make("other", App); var elsewhere = make("elsewhere", 999);
        FakeFlatSteam.MakeFriends(host.Steam, friend.Steam);
        FakeFlatSteam.MakeFriends(host.Steam, elsewhere.Steam);
        var all = new[] { host, friend, other, elsewhere };
        var invites = new List<string>();
        friend.Link.InviteSeen = c => invites.Add(c.Name);
        other.Link.InviteSeen = c => invites.Add("other:" + c.Name);
        Action step = () =>
        {
            net.Step(0.05);
            foreach (var p in all) { p.Link.Tick(net.Now); if (p.Game != null) p.Game.Tick(0.05); if (p.Session != null) p.Session.Update(); }
        };
        Func<Func<bool>, double, bool> until = (c, max) => { double end = net.Now + max; while (net.Now < end) { if (c()) return true; step(); } return c(); };
        until(() => all.All(p => p.Link.Ready), 5);

        host.Game = new FakeHospital("host", 7) { PadBytes = 512 * 1024 };
        host.Game.Rooms[1] = "gp"; host.Game.NextId = 2;
        host.T = host.Link.CreateHost();
        host.Session = new CoopSession(host.Game, host.T, Role.Host, new SessionOptions { Name = "host", ModVersion = "0.1.0", Os = "windows" }, clock);
        host.Game.Session = host.Session;
        bool lobby = until(() => host.T.LobbyReady, 10);
        string mine = FakeFlatSteam.Presence[host.Steam.MyId].ContainsKey(SteamPresence.ConnectKey) ? FakeFlatSteam.Presence[host.Steam.MyId][SteamPresence.ConnectKey] : "";
        Check(lobby && SteamPresence.ParseConnect(mine) == host.T.LobbyId, "hosting opens a lobby and sets \"Join Game\" rich presence" + tag);

        until(() => friend.Link.Friends.Any(f => f.Lobby == host.T.LobbyId), 5);
        Check(friend.Link.Friends.Count == 1 && friend.Link.FriendLobby(host.Steam.MyId) == host.T.LobbyId && !friend.Link.Friends[0].InvitedMe, "a friend sees the host's game in the co-op window before any invite" + tag);
        Check(elsewhere.Link.Friends.Count == 0, "a friend playing another game is not listed");

        Check(host.T.Invite(friend.Steam.MyId) && FakeFlatSteam.SteamInvites.Contains(host.Steam.MyId + ">" + friend.Steam.MyId), "the host invites the friend (Steam's own lobby invite is sent too)");
        until(() => invites.Count > 0, 5);
        step(); step(); until(() => false, 3);
        Check(invites.SequenceEqual(new[] { "host" }), "the friend's mod finds the invite by polling, once, and nobody else gets it (" + string.Join(",", invites.ToArray()) + ")" + tag);
        var seen = friend.Link.Friends.FirstOrDefault();
        Check(seen != null && seen.InvitedMe && seen.Lobby == host.T.LobbyId, "the invite carries the host's lobby");

        friend.Game = new FakeHospital("friend", 8) { InLevelFlag = false };
        friend.T = friend.Link.CreateJoin(seen.Lobby);
        friend.Session = new CoopSession(friend.Game, friend.T, Role.Client, new SessionOptions { Name = "friend", ModVersion = "0.1.0", Os = "windows", PlayerKey = friend.Link.MyKey() }, clock);
        friend.Game.Session = friend.Session;
        bool joined = until(() => friend.Session.State == ClientState.Active, 120);
        Check(joined && friend.Game.Loads == 1 && friend.Game.Rooms.Count == 1, "the invited friend joins through Steam and loads the host's save" + tag + " in " + net.Now.ToString("0.0") + " s");
        host.Game.Frozen = true; host.Game.SpawnPatients = false;
        until(() => friend.Game.DigestText() == host.Game.DigestText(), 20);
        Check(friend.Game.DigestText() == host.Game.DigestText(), "host and friend agree");
        until(() => false, 35);
        Check(!FakeFlatSteam.Presence[host.Steam.MyId].ContainsKey(SteamPresence.InvitesKey), "a friend who joined is taken off the invite list");

        host.Session.Dispose(); host.T.Dispose();
        Check(FakeFlatSteam.Presence[host.Steam.MyId].Count == 0, "when the host stops, its co-op rich presence is cleared (no stale Join Game)");
    }
}
