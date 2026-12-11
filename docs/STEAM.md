# Steam friends co-op (all games)

Players join through Steam friends instead of IP addresses: a friends-only lobby, invites, "Join Game" in the friends
list, and Steam's relay for the messages, so nobody forwards ports. TCP (LAN, VPN, forwarded port) stays as the fallback.

## Two backends, one transport

`P2PTransport` (src/Core/Net/P2PTransport.cs) runs the session over a lobby through `IP2PBackend`. Two backends exist:

| Backend | Used by | How it reaches Steam |
|---|---|---|
| `SteamBackend` (SteamTransport.cs) | Hospital | The game's managed Steamworks.NET (`com.rlabrecque.steamworks.net`). Two callbacks for invites, the rest polled. |
| `FlatSteamBackend` over `IFlatSteam` (FlatSteamBackend.cs, SteamFlat.cs) | Museum, Campus | `NativeFlatSteam` P/Invokes the game's `steam_api64.dll` C API. The games' Steamworks.NET is stripped of matchmaking and networking, the native DLL is not. **No callbacks at all.** |

`NativeFlatSteam` never calls SteamAPI_Init/Shutdown/RunCallbacks (the game owns Steam). It finds interfaces through the
versioned flat accessors (`SteamAPI_SteamMatchmaking_v009` ...), newest first, so the flat functions always match the DLL's
vtables. Lobby calls are polled with `ISteamUtils::IsAPICallCompleted/GetAPICallResult`. Messages use classic
`ISteamNetworking` P2P (reliable, channel 7, relay allowed).

`SteamCoopLink` (SteamCoopLink.cs) is the game-free piece the Museum and Campus runners and windows use: it waits for the
game to bring Steam up, reads `+connect_lobby` from the launch command line (an invite accepted while the game was closed),
scans friends every 10 s and builds host and join transports.

## Invites without callbacks

A mod may never see Steam's invite callbacks (the game's dispatcher eats them). So the host also publishes, in rich presence:

- `connect` = `+connect_lobby <id>`: Steam's own key, drives "Join Game" in the friends list.
- `tpcoop_lobby` = the lobby id.
- `tpcoop_inv` = comma list of invited Steam ids (max 13, 256-byte limit); a friend drops off once in the lobby or after 15 min.

A friend's mod scans online friends playing the same app id, lists the ones hosting ("Join Alice"), marks "(invited you)"
and shows a toast once per invite. The host also sends Steam's normal lobby invite. Stopping hosting clears the keys.

## Tests (cloud, no PC)

- `tests/SteamFlatTest.cs` (in `tools/test.sh`): presence parsing, native API failing softly without the DLL, link startup
  and launch invite, host/invite/join with a full session at 40 ms and at 200 ms + 400 KB/s, presence cleanup. Then every
  `P2PSessionTest` scenario (4 players, crashes, rejoin, slow upload, lost lobby, host restart, fuzz) again through
  `FlatSteamBackend` over `tests/FakeFlatSteam.cs`.
- `campus/tests/SteamTest.cs` (in `campus/tools/test.sh`): the Campus runner and window: Steam rows while Steam starts,
  Host via Steam, Invite button, friend's toast and "Join host (invited you)", join and play, host stops, game launched
  from an invite.

## Not verified (needs real Steam)

- Nothing here has run against a real steam_api64.dll. Struct layouts (LobbyCreated_t, LobbyEnter_t, FriendGameInfo_t,
  P2PSessionState_t; Windows pack 8) and accessor versions are from the SDK headers.
- Whether a mod can read call results while the game dispatches callbacks manually (Hospital relies on the same thing).
- Two copies on one PC share one Steam account: a lobby cannot be joined by its own owner, so a real test needs two
  accounts (two PCs, or one PC plus a second machine/VM). The simulated tests are the closest the cloud gets.
- Museum's window and runner wiring is not compiled in the cloud (needs game interop); Campus's is type-checked.
