# Plan

Full write-ups: "Two Point co-op feasibility" and "Two Point Hospital co-op: modding plan" (Claude Docs in the project).

## Player count

Target: up to **four players** (host + up to three clients). Design everything N-player from the start: per-peer request ids and ack baselines, cursors and names per player, pause/speed requests from any peer, join and rejoin for each client. Lobby size is 4 (the P2P transport's current `MaxPlayers` of 8 is an upper bound). Early tests use two copies; three- and four-player tests come later.

## Build order

1. Recon (1 to 3 days): decompile; find chokepoints for build/place/sell, hire/fire, money, time/speed, patient spawn, save/load. Check single-instance behaviour and whether Steamworks.NET ships in Managed.
2. Skeleton (about 1 week): UMM mod with hot reload, transport, lobby join, version/DLC check, shared cursor.
3. Shared building and money (1 to 2 weeks): build/place/sell requests, host-owned balance, shared pause and speed, save handoff on join.
4. Staff and patients (3 to 6 weeks): host-only spawns and rolls, id pairing, snapshots, desync digest.
5. Events and campaign: epidemics, VIPs, emergencies, research, level changes, Kudosh, DLC.

## Known hook points (from open-source TPH mods)

`TH20.Level` (`WorldState`, `ResearchManager`, `FinanceManager.Balance`, `Metagame`, `HUD`), `Patient.GotoRoom`, `CharacterManager`, `JobApplicantPool.AddApplicant`, `JobApplicant.AssignRandomQualifications`, `CharacterTraitsManager.GenerateRandomTraits`, `ResearchManager.CompleteResearchProject`, `GameAlgorithms.CalculateRoomScore`, `WorldState.GetItemsForRoom`.

## Rules carried over from Kingmaker co-op

- Request first, change nothing locally.
- Pair random results by (epoch, domain, subject, occurrence) + sequence number.
- Tag who issued each command.
- Never seed the global UnityEngine.Random.
- Pair runtime-spawned entities by host id.
- Never work in the real install or real saves; test copies only.
- Tag claims [run], [IL] or [guess]; never write "works" without a game run.
- At most three parallel agents, in separate files.
