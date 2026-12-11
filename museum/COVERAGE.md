# Museum in-game test coverage (two copies, A = host, B = client)

What the bot drives today, and what has no in-game test. "act" = the generic step that submits a synced action like a
player's request (tests the handler and the replay on the other copy, not the button's intercept).

## Covered by a scenario

| System | Scenario | How |
|---|---|---|
| Join, snapshot, digest agreement | join-only, coop-two | `join`, `wait-session`, `expect-same-digest` |
| Speed, pause, ticket price (both sides, competing) | coop-two, client-actions, conflicts | button paths |
| Hiring (both sides, same applicant at once) | staff-actions, conflicts | `hire` (CV menu path) |
| Selling an item (both sides, same item at once) | conflicts | `sell-item` (BuildLogic.SellItem) |
| Loans: take, repay, both at once | economy | `act TakeLoan/RepayLoan` |
| Staff: salary, pay rise, breaks, fire, both fire at once | staff-ops | `act` |
| Items: place, move, competing move, move vs sell | items | `act PlaceItem/MoveItem/SellItem` (copies of the first placed item) |
| Plots: buy from the client, both buy one at once; rooms: open/close, both close at once | plots-rooms | `act plot.start`, `act room.open` |
| Window, leave, rejoin, dead-port join, host leaves | session-life | `window`, `leave`, `join`, `status`, TOAST log |
| Focus loss, quicksave while hosting | host-idle, soak | `focus`, `quicksave` |

Suites: `coop-suite` (coop-two, client-actions, staff-actions, conflicts), `coop-systems` (economy, staff-ops, items, plots-rooms).
`session-life` runs alone (it ends the session).

## Not tested in-game yet

Needs placement steps first (the sandbox starts nearly empty):
- Rooms: build, edit, move, delete (needs a room plan step); renovations and construction progress.
- Items: the cursor commit path (act tests the handler), upgrades, procedural items, decor (tiles, wallpaper, tint, landscape), queues.
- Rides and tracks.

Need ids or definitions the bot does not pick yet:
- Staff: training (qualification id), job and zone assignment, zones, rename, fantasy stats.
- Economy: marketing campaigns (room + definition), sponsors, auctions, shop and item prices (pricing config id).
- Research and workshop projects, expeditions (start, dilemma, claim), adoption and animals, vet.
- Perks, inbox choices, temples, stages, lectures, tours.

Host-generated (DecisionHub): VIPs, inspectors, events, raids and crime, applicant pools, level ups. They are only
checked indirectly by `expect-no-resync` and the digest counts during long runs (soak).

Player experience not checked: what the client sees during a long join (progress text), version mismatch on join,
a client joining a museum much larger than the sandbox, save and load while a client is connected, two clients.
