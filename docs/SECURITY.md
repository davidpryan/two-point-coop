# Security of the co-op host

What a stranger who reaches the host's port can and cannot do, and the tests that hold it (`tests/SecurityTest.cs`,
suite `Security`, ~3 s). Players' side: `docs/players/HOSTING.md` ("Keep strangers out").

The host is the authority: clients are trusted only as far as the host's own checks of their requests go. A client
trusts its host (a friend whose game it joins); a hostile host is out of scope.

| Threat | Defence | Where |
|---|---|---|
| Joining someone else's game | Lobby password, challenge-response: host sends a one-time challenge per connection (`MsgType.Challenge`, protocol 3); the Hello answers with HMAC-SHA256(SHA-256("twopointcoop:" + password), challenge + "\|" + player key). The password never travels; a captured Hello is useless on another connection. | `SessionAuth`, `OnHello` |
| Guessing the password | After 5 wrong answers in 60 s every answer is refused until the window passes. | `AuthFailures` |
| Holding connections open | At most 8 connections may wait for their Hello; each is closed after 15 s without one, or after 12 messages without a valid one. | `HostConnected`, `DoorTick` |
| Join spam (each join saves the host's game and pauses it) | 6 joins a minute for new players, 12 a minute for each returning player (its own allowance); over: refused for now (the joiner retries). | `OnHello` |
| Flooding | Every message of a welcomed player costs a token (burst 600, 200 a second; play sends ~15): over, the player is dropped. Action requests have their own bucket (burst 60, 20 a second): over, refused "slow down", not applied. | `WithinFlood`, `OnRequest` |
| Malformed packets | Everything is decoded with `SafeReader`: a string or block longer than the rest of the message is refused before any allocation (the plain `BinaryReader` allocated from the length prefix: a 12-byte packet made the host try to allocate 4 GB). Every handler runs under a guard; an action kind must be a defined name (no "999"). | `Protocol.Decode`, `Wire.ReadAction` |
| Hostile fields | Names cut to 32 printable characters without rich-text tags, keys to 128; cursor numbers that are not finite (or beyond a million) become 0 before they are passed on. What a player is doing (`do`) and holds (`hd`) are cut to one short line of printable characters by the host and again by each player. The room a player edits (`er`) must be a plain positive number, else none; in Hospital the host ignores what the player says and sends its own edit locks. It is only drawn. | `PlayerNames`, `PresenceText`, `HeldText`, `Wire.GetRoom` |
| A player who will not behave | The host removes them (two clicks). They are told, dropped as on a normal leave, and refused for the rest of this hosting session until the host allows them back. | `CoopSession.RemovePlayer`, `RemovedPlayers` |

The host's player list also carries how far a loading player is (`lp`, 0 to 100, anything else counts as unknown) and whether the
pause is for them (`pj`). Only the host sends it; the text around it is made on each copy. Quick messages are ordinary chat:
the same cleaning and the same limit of 5 in 5 seconds.

## Games on your network (UDP)

While hosting over TCP the host also answers UDP questions on the same port number (`LanDiscovery.cs`, suite
`LanDiscovery`). It says its player name, TCP port, players and limit, whether there is a password, the mod version and
a random number for this session. No level name, no addresses, no account.

| Threat | Defence |
|---|---|
| Used to flood somebody else (amplification) | A question must be exactly 256 bytes, an answer is at most 163. |
| Asked from the internet | Only private (10/8, 172.16/12, 192.168/16), link-local, 100.64/10 and loopback addresses are answered. |
| Flooding | 2 answers a second for one address (6 at once), 20 a second for all (40 at once), at most 32 packets read a frame, at most 256 addresses remembered. |
| Junk | Anything but a whole question for this game is dropped before anything is looked up. |
| False answers to a joining player | Only answers from nearby addresses that repeat the round's random 64-bit number count; names are cleaned like every player name, numbers checked, at most 16 games listed. The list only fills in the address: the join itself runs the usual checks. |

The joining player's question goes out from a temporary port and only while the join part of the window is open. Nothing
is opened or sent with `lan=0` or in automated test runs. If the UDP port cannot be opened, hosting carries on without it.

Fuzzing in the suite: 3 runs of 5,000 packets each (random bytes, truncated and byte-flipped real messages, game
messages with hostile values, message types a client never sends with huge sizes), before and after a Hello, with the
attacker reconnecting whenever it is closed. Checks: the host's frame never throws, its memory grows by under 64 MB,
the honest player keeps playing and is answered, copies agree.

Suite `WireFuzz` (`tests/WireFuzzTest.cs`, Sweep 21) fuzzes the decoders on their own (mutated real traffic, length and varint
bombs, garbage Wire fields, zip bombs), a welcomed hostile player (broken blobs, replays, resync loops, huge texts), join churn and
a client fed broken host messages. A loading player may report at most 3 broken saves in a row before it is dropped.

## Removing a player: how they are recognised, and the limits

A joiner is refused when any of these matches a removed player:

- **Steam**: the account Steam itself vouches for. Changing the name, the mod or the computer does not help; another Steam account does.
- **TCP (LAN, VPN, open port)**: a random id of the mod installation (`player-id.txt` in the mod's folder, `BepInEx/coop-player-id.txt` in Museum, made on the first join; it says nothing about the computer or the person, and only the host receives it) and the id of the running game. A new name or a restart does not help. These are the joiner's own word: someone who deletes the file and restarts, or changes the mod, can come back.
- The **name** counts only for a joiner that sends no id at all, so a friend with the same name is not shut out.

The network address is not used: players in one house, on one VPN, or behind one provider can share it. To keep someone out for good over
TCP, stop hosting and host again with a new password. The list is not saved: it ends when the host stops hosting.

Not covered: encryption of the game traffic (TCP is plain; use a VPN such as Tailscale, or Steam, if that matters),
denial of service by raw bandwidth (an ISP-level problem), a malicious host.
