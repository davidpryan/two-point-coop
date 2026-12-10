# Two Point Co-op

A co-op multiplayer mod for **Two Point Hospital**: two players run one shared hospital online. Campus and Museum may follow once Hospital works.

Status: planning. No code yet.

Two Point Museum feasibility recon lives in [museum/](museum/README.md).

## Approach

- Unity Mod Manager + Harmony, patching `TH20` classes in `TPH_Data/Managed/Assembly-CSharp.dll`.
- Host authority: every copy runs the full game; the host's game is the truth. Player actions go to the host as requests and change nothing locally until the host accepts them.
- Host-only randomness (patients, illnesses, applicants, events) sent on one ordered decisions channel.
- Money, time, reputation and goals are host state mirrored to the client.
- Join by streaming the host's save. Steam lobby + P2P (Spacewar 480 for testing), TCP for tests and LAN.
- Networking, decisions, hashing and test harness modules come from the Kingmaker co-op project.

See [docs/PLAN.md](docs/PLAN.md).

Each player must own the game. This repo never contains game files.
