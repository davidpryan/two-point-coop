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
| Hostile fields | Names cut to 32 printable characters without rich-text tags, keys to 128; cursor numbers that are not finite (or beyond a million) become 0 before they are passed on. | `PlayerNames` |

Fuzzing in the suite: 3 runs of 5,000 packets each (random bytes, truncated and byte-flipped real messages, game
messages with hostile values, message types a client never sends with huge sizes), before and after a Hello, with the
attacker reconnecting whenever it is closed. Checks: the host's frame never throws, its memory grows by under 64 MB,
the honest player keeps playing and is answered, copies agree.

Suite `WireFuzz` (`tests/WireFuzzTest.cs`, Sweep 21) fuzzes the decoders on their own (mutated real traffic, length and varint
bombs, garbage Wire fields, zip bombs), a welcomed hostile player (broken blobs, replays, resync loops, huge texts), join churn and
a client fed broken host messages. A loading player may report at most 3 broken saves in a row before it is dropped.

Not covered: encryption of the game traffic (TCP is plain; use a VPN such as Tailscale, or Steam, if that matters),
denial of service by raw bandwidth (an ISP-level problem), a malicious host.
