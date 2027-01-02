# Changelog

Player-facing changes for both mods. Every player in a game must run the same version of the mod, so the host's
version is the one everyone installs.

Release steps: `tools/version.sh set hospital|museum X.Y.Z`, add an entry here (`## Hospital X.Y.Z (date)` or
`## Museum X.Y.Z (date)`), build, then `tools/package.sh hospital`. CI fails when the versions disagree or the entry is missing.

## Hospital 0.14.105

- Hospital: when the host moves to another hospital or loads a save from another career or sandbox while players are connected, a client's research no longer keeps projects the host's previous hospital had completed.

## Hospital 0.14.104

- Hospital: dropping an item back where it stood is no longer refused with "it can't go there" when the joined player's copy files that spot under another corridor area than the host's.

## Hospital 0.14.103

- Hospital: a player who presses the pause key twice quickly (before the host answers) now gets pause then resume, as with the pause button.
- Hospital: putting an item back down exactly where it stood is no longer refused because the room next to it is being edited by someone else.

## Hospital 0.14.102

- Tests (PR 470): hold-ready and join-pause-toggle steps exercise the host pausing during a real rejoin.

## Hospital 0.14.101

- Hospital: a host who resumes and pauses the game again by hand while a player is joining or reloading now stays paused when that player is in (the end of the join used to resume it).
- Hospital: a player who presses pause twice quickly (before the host answers) now gets pause then resume, instead of the second press being lost.

## Hospital 0.14.100

- Client: a staff member you (or the host) hire or promote now always gets the host's exact salary, so a $1 rounding difference no longer causes a resync.

## Hospital 0.14.99

- Client: after the host's auto-promotion, the staff member's salary is set to the host's exact value (PC run 383: a $1 rounding difference caused a people.salaries resync).

## Hospital 0.14.98

- Hospital: hiring (or rejecting) a job applicant as a client no longer fails with "that no longer exists" when the applicant's time in the hire list ran out on the host just as you clicked. The host now still honours the hire for a few seconds after the applicant left its list.

## Hospital 0.14.97

- Tests: run-scenarios.ps1 takes `-Copies` (default `A,B`) and skips scenarios that need other copies (coop-three, coop-four), so the plain batch command keeps to A and B even where C and D exist.
- Hospital: a client whose copy learned of the host's finished research from the career update before the research message itself now still gets the completion (notification and rewards) instead of skipping it.

## Hospital 0.14.96

- Tests (PR 457): train-staff hires fitting applicants or fails; random-long round cleanup trimmed; run-scenarios skips scenarios whose copies are missing.

## Hospital 0.14.95

- Tests: the whole PC batch now runs races, pairs, events, plots and systems as one coop-suite2 boot (two clean trials: 26.7 and 26.3 min vs 29.1 and 29.4). `-Separate` restores the five boots; single picks are unchanged.

## Hospital 0.14.94

- Tests (PR 450): 13 redundant host waits removed; opt-in coop-suite2 (run-scenarios.ps1 -Merged) runs five scenarios on one boot.

## Hospital 0.14.93
- Hospital: renaming a staff member who is already walking out after being fired is no longer sent to the host. If the host renames or dresses someone who has already left a client's game, that client now skips it instead of reloading the host's save.
- Hospital: after a hire goes through, the client no longer writes a false "hire request got no answer in time" line to its log 15 s later.

## Hospital 0.14.92

- Test bot only (PR 444): `research select` prefers a one-off project.

## Hospital 0.14.91

- Hospital: if a player's copy ever ends up with other hospital policy settings or staff work-life balance sliders than the host's, the game now notices within about 30 seconds and resyncs, instead of running on with the wrong settings.

## Hospital 0.14.90

- Test bot only (PR 441): finish-research fills the points as the game does and prefers a one-off project.

## Hospital 0.14.89

- Hospital: treatment and diagnosis prices (the prices menu) are now compared between players; if a player's prices ever differ from the host's, the usual automatic resync fixes them instead of leaving that player charging other prices unnoticed.
- Tests: coop-features also changes a price from the host and compares it; coop-joinedge rejoins 4 s sooner after each leave (the host has already dropped the player by then).
- Tests: coop-ux waits at a barrier after its expect-no-resync, so the host's scripted "Resync all players" cannot reach a client on a slow link before it checks (0.14.88 bad-link run).
- Hospital: in a joined hospital, completed research is now the host's. A player who had researched more (or less) in their own career used to have other cures, diagnoses and training courses available than the host; now everyone has exactly the host's research for the session. Your own career progress on disk is never changed.
- Tests: coop-gaps also compares the completed research of both players after the host finishes a project.

## Hospital 0.14.88

- Test bot only (PR 435): `set-money N hold` pins the balance for the forced build refusal; ready-promotion uses or hires a doctor below rank 4.

## Hospital 0.14.87

- Fixed a false resync when the host finished a patient's treatment before a client had started it: the client's treated-patients check now counts the host's result for that patient.
- Test bot: `train-staff` logs why it cannot find a trainer and pupil, and skips when no staff member can take any course instead of timing out.

## Hospital 0.14.86

- Test bot only (PR 431): `move-item <Item> same-spot [plan=neighbour]` forces a no-op move back onto the item's own spot; coop-contest uses it to exercise the host's same-spot accept.

## Hospital 0.14.85

- Hospital: picking up an item and dropping it back exactly where it stood is no longer refused by the host with "it can't go
  there" (this happened when the drop landed on a neighbouring room's floor plan); the item simply stays put on every copy.

## Hospital 0.14.84

- Tests: coop-marathon and coop-soak run at speed 4 (timeScale 8). PC run on 0.14.83: marathon 446 s to 255 s, soak 74 s to 58 s, both clean with 0 resyncs.

## Hospital 0.14.83

- Hospital: the game keeps running in the background while you host or play in a co-op game, so switching to another window can no longer stop your game and drops the other players after 30 s. Your own setting comes back when the session ends.
- Hospital: a client pressing quicksave or saving under a name now gets a message that saving is off in someone else's game (the save was already skipped, with no message).
- Hospital: a patient moved to the queue of a room that was closed meanwhile stays in its old queue instead of ending up in no queue (test bot's `patient-order requeue` now picks an open room and logs the host's move).

## Hospital 0.14.82

- Test bot only (PR 421): coop-events ends the electricity challenge and reopens rooms after ev-elec, so gp2 can queue patients at an open GP office.

## Hospital 0.14.81

- Fixed a false "out of sync" warning on a client when a patient it had set aside came back from the host a moment later.

## Hospital 0.14.80

- Test bot: the DiagnosisCertainty policy step now sends 60 (the game stores it as a percentage; 0.6 was clamped to the minimum), and coop-features checks the host sees 60.

- Changing a hospital policy no longer briefly sets it to the minimum for everyone (opening the policy menu on a client sent the queue warning length as 1 for a moment).
- Test bot: `queue-at` also picks patients who are wandering, sitting or walking to another room, so coop-events gets a queued patient for the queue move.

## Hospital 0.14.79

- Test bot only (PRs 413 and 414): coop-events queues patients at a GP office so the requeue path runs, and coop-features changes a policy through the real policy menu on the client.

## Hospital 0.14.78

- Hospital: a joined player who changes the salary or jobs of a staff member already walking out now sees "That staff member is already leaving." instead of nothing happening.
- Test bot: a request the client did not send because the staff member is already leaving counts as a refusal (coop-pairs set-salary after a fire). Also includes PR 408's bot fixes (racoon-raid, train-staff course pick).

## Hospital 0.14.77

- Hospital: a salary or job change on a staff member who is already walking out is no longer done or sent. The host's change used to reach a joined player whose copy had already removed that staff member, which forced a resync.

## Hospital 0.14.76

- Hospital: when a player started editing a room at the same moment another player placed, moved or sold an item in it, the
  editor was granted and then closed with "Another player changed the room you were editing". The host now refuses that
  edit straight away ("<name> just changed this room"); once a player holds a room, other players' item changes in it
  (the host's own clicks included) stay refused with "<name> is editing this room".

## Hospital 0.14.75

- Hospital: "Send home" (inspector, patient menu or a decision letter) on a patient the game would not send home on the host, because the patient is already dying, storming out, dead or being sent home, is now refused with a message instead of sending that patient home on the other players' games only. Vaccinating someone who is already vaccinated, or who cannot be vaccinated, is refused the same way.

## Hospital 0.14.74

- Hospital: a player who joins (or is resynced) while the host is changing the blueprint of a closed room now gets that room closed too, instead of open, which cost a resync and then stopped the room open/closed check for the session.
- Hospital: the hire menu's applicant lists are now compared between copies (`slow.applicants`): an applicant that stays on one player's list but not the host's is resynced after 30 s instead of lasting until a hire of it is refused. A mismatch logs both copies' lists ("diff detail ... applicants").

## Hospital 0.14.73

- Hospital: cancelling a room's blueprint edit no longer reopens a room the players had closed on the editor's copy only (the game reopens it on cancel; the other copies kept it closed). Rooms' open/closed state (`slow.roomopen`) and "who can use" settings (`world.roomsettings`) are now compared between copies, so a difference is resynced instead of lasting unseen.
- Hospital: the treatment catch-up for joined players now uses the host's result also when the player's treatment had restarted (for example after the
  doctor was interrupted), instead of the player's copy rolling its own result and correcting it afterwards.

## Hospital 0.14.72

- Hospital: when the host's doctor finishes a treatment before a joined player's copy does, the player's copy now finishes it
  at once with the host's result, instead of leaving the patient in the room until the host's patient walks out.
- Hospital: a frame that takes 100 ms or more now leaves a "[coop] slow frame" line in probe.log that says how long each part
  of the mod took in that frame and how much was the game itself, with the actions and host decisions applied in it (the
  first 10, then one a minute). The cost line every 5 minutes is followed by the slowest frame since the last one, and the
  test bot's TIMING lines give the slowest frame of the run. Two probes no longer make garbage every frame.
- Both mods (Steam): if Steam loses its connection to a player for a moment and throws away what it was sending, the
  player now reconnects and gets a fresh copy of the game, instead of carrying on with missing or garbled updates.
- Both mods (Steam): leaving or removing a player no longer cuts off the last message (the goodbye or the reason) before it is sent.
- Hospital (Steam): Steam in offline mode no longer shows "Steam ready", and a lobby Steam refuses at once is reported at once.
- Hospital (Steam): leaving a Steam game clears only the co-op "Join Game" entry, not the game's own Steam status text.
- Hospital: players who join a friend's hospital keep the achievements they earn there.
- Hospital (sandbox): sandbox settings the host changed in the menu but did not apply are no longer sent to players who join or resync.
- Hospital (sandbox): after the host applies new sandbox settings, a player who was loading or had just resynced now gets them as soon as the host can send them, instead of missing the update.
- Hospital (sandbox): a join whose sandbox settings will not load (most likely different game versions) now stops with a clear message instead of starting with default settings.
- Hospital (sandbox): a joined player's refused sandbox setting changes are undone at once, so they are not saved later by "Keep playing solo".

## Hospital 0.14.71

- Hospital: staff on a break, at a drinks machine or toilet, treating a patient or working inside a room are no longer pulled to the host's position on a joined player's screen.
- Hospital: staff breaks now start and end when the host's do, for every player (they used to follow each copy's own energy and break clock).
- Hospital: staff get hungry, thirsty and need the toilet at the same times for every player.
- Hospital: a VIP visit the host's VIP enjoyed now counts as satisfied for joined players too (VIP counter and "sub-goal complete").
- Hospital: the hygiene rating sub-goal now uses each player's own hygiene map, like attractiveness and warmth, instead of jumping between the host's value and the local one.

## Hospital 0.14.70

- Hospital: research progress now follows the host's for joined players (re-sent every 10 s), and a reward given while a joined player replays the host's objective can no longer complete a research project on their copy only. A marketing campaign now ends when the host's ends, and its days left follow the host's. Prices set through co-op stay within the prices menu's range.
- Hospital: a joined player's patients now get the host's treatment result before their treatment ends (the host decides it when the treatment starts; a treatment that ends first on the player's copy waits up to 20 game seconds for it), so cures, deaths and their side effects (health, traits, achievements, career cure streak) no longer happen once locally and then get corrected.
- Hospital: patients walking out, or inside a diagnosis or treatment room, are no longer pulled back to the host's position on a joined player's screen twice a second.
- Hospital: patients no longer leave on a joined player's copy for reasons only that copy saw (no diagnosis room left, a challenge patient's timer, an alien); they leave when the host's patient does.
- Hospital: a patient that a joined player's copy had hidden while the host still had it comes back where it was, instead of starting its visit over as a new patient.

## Hospital 0.14.69

- Both games: chat and the "who did what" list have a dark ground, so the players' colours are readable over a busy hospital or museum.
- Hospital: the chat and ping keys work again after the chat box was closed by a level change or a resync while you were typing (they stayed dead until the next click). The co-op window no longer flickers when the router answers while it is open. Long chat messages take several lines instead of being cut off.
- Museum: with the co-op window open, the chat box no longer lies on its bottom buttons.
- Hospital: a declined or dismissed epidemic no longer pays joined players the success reward (the host now sends the score its own reward used).
- Hospital: when the host answers a challenge debrief before a joined player's calendar reached it, that player's debrief is issued and closed with it instead of popping up later.
- Hospital: a VIP or inspector visit already under way when a player joins (or resyncs) now follows the host on that player's screen.
- Hospital: in a career join, a joined player's kudosh now always follows the host's, and the star popup no longer lists hospitals "unlocked" by the join-time catch-up.
- Hospital: machines that break down on the host now break down for joined players too (only machines that can explode stop short, for the host's explosion). Item condition and upgrade levels are re-sent about every minute, so an upgrade a joined player missed (the item wasn't there yet, or its room was being edited) completes and their handyman stops waiting on it. A machine turning into wreckage that hits an error no longer leaves its numbering out of step.
- Hospital: two players answering the same patient letter, or a joined player dropping staff or moving a queue into a room someone is editing, no longer forces a full resync. The host refuses a second course for staff already in training, too many trainees for a room, a guest trainer or research greenlight fee the hospital can't afford, and rejecting an applicant the host is placing. Joined players' month and year reports no longer double-count, and their medical reputation now follows the host's.
- Hospital: leaving or losing the link while the host's hospital is still loading no longer leaves it running unsaved: when it arrives it stays paused (with "Keep playing solo"), or goes back to the menu unsaved if you chose to leave. A join that can never load here (a missing level or map, a save the game can't restore) stops with the reason instead of retrying silently, and the first failure after the host let you in is shown. After a failed career join your own career is no longer treated as the host's. The host tells a player why it dropped them (load timeout, slow link, flooding, broken saves; broken saves stop the retries). A Steam invite accepted during a co-op game is dropped with a notice instead of being used later. Stopping hosting during a join resumes the game.

## Hospital 0.14.68

- Hospital: a joined player who removes a bought item while editing a room (deleting it in the blueprint, or shrinking the room over it) now gets the refund, as the host does. Moving an item out of a room someone is editing, or editing a room while another player moves one of its items or an item the edit sells, is refused instead of duplicating or losing the item. An edit of a room without its edit lock is refused, items in a room edit count as already paid for only when they really continue an existing item, and a joined player's blueprint is cancelled when another player changes that room first.
- Hospital: a join also checks the DLC of the level's illnesses and of every patient. The host refuses a client's room or item from a DLC another player lacks, one not unlocked in the host's hospital, and research projects that aren't available. A second player joining after someone took over the join pause pauses the game again. A refused slider drag no longer undoes another player's change. A player who loaded after the host closed a story message is no longer stuck behind it, and an older close no longer closes a newer showing.
- Both games: a note after the password in `coop.cfg` (`password=abc  # note`) is no longer read as part of the password. When the host moves on to another level while someone is still loading, the new level waits for them too. A removed player's game no longer starts loading the host's save.
- Hospital: declining one of two challenges of the same kind no longer ends the other on joined players' copies. After "Keep playing solo", a staff member who had threatened to resign no longer gets stuck in that state.
- Museum: a refused staff move no longer reloads your whole museum. You can't sell a perk while the host has building turned off for you (the perk was lost without the money).
- Hospital tests: faster runs: a client's hire or applicant reject in random-actions skips at once when the pool is empty, a wait=1 step skips on its first poll when nothing is in flight, coop-events and coop-career wait less (new `slow-key-seconds` step).
- Hospital: a client whose join or resync load fails no longer loses or overwrites its own save of the host's level (the game's "corrupt save" box is skipped and the join fails cleanly); several copies on one PC no longer share one scratch save file, and the scratch files are deleted after use.
- Hospital: long sessions use less memory and a smaller log; a client no longer stays frozen when the host quits or loads from its pause menu; a repeated level message or a second visit of the same challenge no longer gets closed or ended by mistake on a client.
- Museum: a player who joins or resyncs while the host is busy no longer misses what happened during the few seconds the host's save takes to write (that left the copies out of step and could resync over and over).
- Hospital: players on PCs set to some languages (Swedish, Norwegian, Finnish and others) no longer resync over and over once a room is built.
- All games (direct/TCP play): an unexpected network error on one connection now drops that player instead of closing the game; a host whose game falls behind a big save transfer no longer piles it up in memory (the sender is slowed instead); stopping hosting while the router was renewing the port forward no longer leaves the port open for up to an hour.
- Hospital: a joined player on a slow connection no longer runs ahead while the host sits in a menu and then has its date set back, which could pay salaries, close the month or give the yearly awards twice on that copy. A joined player can no longer set the host's game to the hidden developer speeds.
- Both games: the Windows zips have "Install Two Point Co-op", which you double-click to install or update. It finds your game through Steam and helps you get the mod loader. "Uninstall Two Point Co-op" removes the mod and keeps your saves and settings.
- Hospital: joining is easier. The co-op window lists games on your network (`lan=0` turns this off) and the last 5 hosts you joined. Paste takes the whole line a friend sent, and the host has Copy buttons for each address.
- Hospital: when a connection fails, the message says what is probably wrong and what to try. Joining shows progress, speed and time left. Long notices wrap instead of being cut off.
- Hospital: see what each player is doing ("editing the GP's Office", "away"). Go to moves your camera to a player, H to the latest ping, and arrows point to players and pings out of view.
- Hospital: the host can remove a player and allow them back. You can hide other players' cursors, and the display choices are remembered.
- Museum: the co-op window now has what Hospital's has: password, games on your network, recent hosts, Copy and Paste, a download bar, chat, who did what, pings, other players' pointers, the Tab list, host permissions, Remove and Allow back, resync buttons and desync reports.
- Museum: joining checks that you have every DLC pack the host has, and names a missing one.
- Museum: clicks on the co-op window no longer reach the museum behind it.
- Both games: a Settings section in the co-op window, so there is no file to edit. New players see a short "How co-op works" once, and Help brings it back. Six quick messages can be sent with one click.
- Both games: on slow connections, a marker shows what is waiting for the host and where something was refused. A room someone is editing shows their name, and other players' cursors move smoothly.
- Both games: the player list says "slow" or "very slow" beside a high ping. The installers' optional firewall rule also covers "Games on your network" (UDP).
- Hospital: the co-op window scrolls when it is taller than the screen (a full lobby at 1280x720). Names, pings and signs on the hospital grow with the screen, so they are readable at 4K. The "paused by the host" banner no longer covers the chat box. Holding F8 or the ping key acts once.
- Both games: a name, password or port typed in the co-op window is kept when you close it without pressing Host or Join. Two refused changes in a row reload the host's game once, not twice. The open co-op window costs less time per frame.
- Museum: joining a second Steam friend no longer lands you back at the first one. The Esc that closes the chat should no longer open the game's menu too, nor the click on Close reach the museum (not yet seen in the game).
- Both games: the log says what co-op costs per frame (session and interface, average and worst, every 5 minutes) and how long the host's save for a joiner held the game.
- Both games' test bots: `expect-ui` and `ui-ping` check the co-op window, chat, pings and signs in the running game (in smoke-solo, coop-ux and Museum's coop-two).
- Both games: while the game is paused for someone who is joining, everyone sees who it is and how far along they are.
- Hospital: when a session ends, a player who keeps playing alone no longer has the level's script stuck on a popup they had closed, invisible frozen patients left behind, or the old hospital kept in memory.
- Hospital: two VIP visits (or other events) of the same kind at once no longer get mixed up on a joined player's copy, where the wrong visit ended, one VIP was left behind and a resync followed. Staff threatening to resign now do so on the host's timing on every copy, instead of each copy picking and starting its own threat (which caused a resync when one copy ran ahead).
- Hospital: a room the host refused to build no longer stays behind half-made on the host, where it could break later machine fires. A player's staff drop, item placement or hire on a plot still being built on their copy no longer fails and forces a resync. A level popup that shows a second time closes for everyone again when a player closes it. A check muted in one hospital counts again in the next.
- All games: a lost connection is noticed in more places. A player gives up on a host that died while changing level or at the menu (after 5 minutes), that never answered the join, or that went silent during the save transfer; the host drops a player whose link died while it was changing level, so the new level no longer stays paused 2 minutes for them. A host action during a screen over the same level no longer causes a resync, a resync asked while loading no longer makes the host resend the save at once, and the host no longer pauses and resumes repeatedly while its new level's save is not ready.
- Mac: the installer stops, deleting nothing, when the game already has another BepInEx (such as BepInEx 6 in Hospital) instead of replacing it; works with game folders whose path holds brackets or +; the launcher waits up to 3 minutes on Apple silicon (first start under Rosetta) and no longer blames Steam's Launch Options when BepInEx ran; the join message tells Mac players to run "Install Two Point Co-op.command" again (unzipping alone installs nothing); scripts keep Unix line endings when the Mac zip is packed on Windows.
- Mac: the installer also sets up Two Point Museum, with a repaired build of the mod loader (BepInEx 6), which did not start or hook the game on Macs. Experimental: tested on macOS with a stand-in game, not yet with the real one. Joining is by address; Steam invites do not work in Museum on a Mac.
- All games: a broken or modded player can no longer make the host save its game over and over by reporting every save as broken (it is dropped after 3 in a row); a player whose game fails on a broken save now leaves with a clear message instead of waiting 2 minutes; a request with a broken attachment is refused with an answer instead of being ignored.
- Museum: a player whose expeditions, level objectives or science materials end up different from the host's is now resynced automatically, once the difference has lasted 30 seconds. Before, nothing noticed.
- Hospital tests: faster PC runs. The bot answers a dialogue or closes a menu that holds the clock after about 2.5 s instead of 20 s (a user pause is still lifted only after 20 s); random actions wait 1 s instead of 3 s for something to act on and give up after 12 s, with applicants filled before each random block; shorter fixed waits before digest compares that already poll. `run-scenarios.ps1` with no arguments now runs the whole batch (events, pairs, random, plots, races, gaps, DLC, career with career-prep first, random-long, then the marathon).
- Museum: staff experience and level-ups now come only from the host, so a staff member can no longer level up sooner (or earn a different rank) on a joined player's screen.
- Museum: expedition outcomes left over from an earlier level or a resync no longer carry into the next expedition to the same place.

- Test bot: `place-item racoon-bin` falls back to the plain Bin when no raccoon-attack config names its bins, so coop-events' raccoon steps have bins to raid (PC run 260: "unknown item 'racoon-bin'").
- All games: a joined player no longer reloads the host's game for no reason after the host was in a menu or on the map for a while, or when following the host's level objectives a few seconds behind on a slow connection.
- All games: a player still loading when the host starts another level no longer plays the old level for a moment, with the new one's changes applied to it, if the host also opens a menu.
- All games: when someone types wrong passwords and the host locks the door for a minute, a friend whose connection drops in that minute keeps trying instead of being sent to the menu. A player the host removes no longer keeps "waiting for the host" marks.

## Hospital 0.14.67

- Hospital: first Mac package, `TwoPointCoop-<version>-Mac.zip`, with a double-click installer that brings its own mod loader. Experimental: not yet run on a real Mac.
- Hospital: at join, each player's system is sent, so a Mac player with the wrong version is told to get the Mac package. On a Mac, desync reports are written to the game folder, not inside the game app.
- Hospital test bot: coop-races also races ward use-type settings (both players at once, and a change in flight while the host sells the ward).
- Hospital test bot: `patient-order requeue` moves a queued patient to another room of the same type's queue, the last patient order with no test. It runs in coop-events after a second GP's office is built.
- Hospital: workshop (user-created) items can no longer be placed or moved during a co-op game, and you get a message saying so. The other players' games can't build them, so such an item used to exist on one screen only and caused resyncs. Solo play is unchanged.
- Hospital: dropping a staff member who has just resigned into a room is refused, as it already was for fired staff. It used to interrupt their walk out.

## Hospital 0.14.66

- Hospital: a player whose game ends up with different level objectives from the host's, or different finished staff courses, is now resynced automatically. Before, nothing noticed (seen in a test run on a career level, where the second player stayed an objective behind). Each player's game creates objectives in its own time, so a difference counts only once it has lasted 30 seconds. If a resync doesn't clear it, the game says so once and doesn't keep resyncing.

## Hospital 0.14.65

- Test bot fixes for coop-dlc (PC run 253):
  - build-room skips a DLC room, or a room whose required items aren't unlocked on this copy, instead of failing.
  - alien-flash skips when no alien arrives within its wait, and gets a timeout longer than that wait.
  - The new `place-item generator` places the cheapest electricity-generating item, so the electricity steps have spare units to assign.

## Hospital 0.14.64

- Test build: raccoon attacks in the events test now get bins to raid, and a new coop-dlc test covers the electricity panel
  and, on copies that have the DLC, time tunnels, era rooms, aliens and ambulance emergencies. coop-gaps also covers a
  trainee dropped when a desk is sold and a random research-points reward. No change to how a co-op game plays.

## Hospital 0.14.63

- Test build: new bot steps and the coop-gaps scenario for the paths no test run had covered (yearly review and awards,
  bankruptcy, machine explosions, course and research completion, patient deaths, auto-promotion, stars). The unused
  "qualify" decision was removed. No change to how a co-op game plays.

## Hospital 0.14.62

- Rebuilt on the shared Core from PR 255 (the host retries a client's resync while its save is not ready). No Hospital code changes.

## Hospital 0.14.61

- Test harness: expect-same-digest accepts a client one day ahead while that client is holding its calendar for the host (the designed wait after it crosses a midnight first). Before, a host that paused just short of midnight left the two copies showing different days for as long as the pause lasted, and coop-lifecycle timed out (PC run 241).

## Hospital 0.14.60

- A client's bench put back where it stood is no longer refused when the same facing arrives as a negative angle (for example -90 for 270). Positions within 5 cm count as the same spot.
- When a move isn't treated as putting the item back, the host logs why (the floor plan, the distance moved and the angle turned).

## Hospital 0.14.59

- With two staff members threatening to quit at once, a client no longer lets the wrong one resign. Resignation threats were identified by their type alone, so the host's "failed" for one threat ended the other on the client (PC run: a doctor resigned on the client only, then a resync).
- An item put back exactly where it stood is always accepted. On a slow link the host still refused some of these as "it can't go there", even with 0.14.58's recheck. Failed rechecks are now logged with their reason.

## Hospital 0.14.58

- The "it can't go there" refusal for an item put back on a valid spot is fixed properly. 0.14.57's retries didn't help, because the cause isn't random: the host's check after placing uses the game's runtime navmesh, which lags behind an item lifted and dropped in the same frame. The game itself ignores that check when you place an item. The host now rechecks such a refusal the way the placement cursor does.
- Test tooling: a host sell-item that another player's hold blocked is reported as a skip, not as sold.

## Hospital 0.14.57

- Putting an item back where it was, or anywhere the cursor shows as valid, is no longer sometimes refused with "it can't go there" ("Invalid start location(s)"). The game checks that the spot can be reached from one door picked at random, so the host's check could disagree with the player's cursor. The host now tries a few more doors before refusing.
- Test tooling: a refusal only reads "lost the race" when another player got there first.

## Hospital 0.14.56

- Test tooling: move-item on a client waits for the host's verdict, so a refused move is reported as refused instead of "moved". move-item, sell-item, room-who and delete-room accept pick=lowest, which targets the item or room with the lowest id, the same one on every copy. coop-races uses it so both sides race for the same bench and room.

## Hospital 0.14.55

- Test tooling: random-actions counts host refusals as "refused" instead of "pass", in each RANDOM line and in the summary.

## Hospital 0.14.54

- An item the host sells while a client is moving it no longer forces a resync. The client used to keep counting the sold item where it had picked it up.
- A client whose change to a room, item or person the host refuses because it is already gone, or already leaving, no longer reloads the whole game. The removal reaches the client anyway (PC run: a full reload for "RoomWhoCanUse: unknown room 326").

## Hospital 0.14.53

- Fired staff can no longer be put on a training course, sent on a break or fired again. This applies to the host's own clicks too; before, only client requests were checked. A fired janitor put on a course went from Fired to Trained when the course began, counted as staff again, and did so at a different moment on each copy (PC runs: "people.staff: host=36 here=37", up to 24 resyncs).

## Hospital 0.14.52

- Diagnostics: when a compare fails on a staff key, each copy logs its staff roster (id, type, mode, pending mode change, leaving, held, salary), so the two logs show which staff member differs. A PC run resynced on "people.staff: host=43 here=42" and the logs couldn't say who.
- Test tooling: build-room plot=last skips instead of failing when the new plot has no valid spot yet.

## Hospital 0.14.51

- Test tooling: build-room plot=last builds inside the plot the bot just bought. coop-plots now has the client buy plots back in some cycles, followed by host item moves, and builds on the newly bought plot in the others. Its first run hit neither bug it targets.

## Hospital 0.14.50

- A room the host builds right after buying a plot no longer forces a resync. Each copy builds a bought plot on its own clock, and a client could receive the build before its own plot had finished (PC run, coop-random-long: "no built hospital plot under the footprint"). The client now finishes building its bought plots and replays the room. The refusal message also names the room's real first tile now.
- New test scenario coop-plots: plot sell and rebuy cycles with builds and item moves right after each, compared each cycle.

## Hospital 0.14.49

- The host now announces each room the moment it numbers one, with the room type and a cell inside the room, and clients bind their own copy of that room. Rebuilt hospital areas used to stay unnumbered on clients until an action named them, which caused resyncs or an extra room in the host's compare lists (PC run, coop-random-long: whocanuse host 66 rooms, client 65).

## Hospital 0.14.48

- A moved item no longer forces a resync when the host has renumbered the hospital area it sits in while the client still knows that area by its old number. The client now finds the room by the item's position and type and takes the host's number for it. Before, it refused because the room already had a number. Each failed lookup now logs why.

## Hospital 0.14.47

- Placing or moving an item in a room that one copy has no id for no longer forces a resync. Buying and selling plots rebuilds hospital areas on every copy, and the host only numbers the new room when it is first used (PC run, coop-random-long: "replay of MoveItem failed: unknown room 583"). Item actions now carry the item's world position and room type. A client finds the matching room by position and adopts the host's id. A client request without a room id gets its room located by the host.
- Bot: seed-objective picks a message with a plain dialog. A star-award dialog threw InvalidCastException.
- Bot: accept-objective also looks in the popups and the open message, where a fresh offer sits. seed-objective no longer picks a fail-state message. coop-career waits for the client's answer before the host's wait-days can accept the offer itself.
- coop-career on a slow link: in the kudosh race (expect=either), finding nothing affordable now counts as Skip, because the other player bought first. A final barrier stops the host quitting before the client's last digest compare.
- New host bot step seed-objective makes an optional objective offer the way the level script does. coop-career now seeds one and the client accepts it, because level 906 never offered one in 180 s and ObjectiveAccept had never run in the game.
- New coop-career-hostfirst scenario: the host closes the level's welcome popup first (0.14.46 was only proven with the client closing first). coop-random-long gets a second training room and two more promotion readies, because train-staff and promote succeeded only once each.

## Hospital 0.14.46

- Level popups are now really shared. 0.14.45 keyed a popup by its message asset name and node name, and the welcome popup on level 906 has neither, so its key was empty and nothing was sent either way (PC run). The key now falls back to the title's localisation term, then to the level script task id, and a popup with no key at all is logged.
- A level-script popup (the welcome message and other story popups that hold the level's script) closed by a second player first now closes for everyone. Before, that player's level script ran ahead of the host's until the host closed their own copy, so their next objectives appeared early, and never matched if the host left the popup open. The client's close is now a request: the host's copy closes, and both scripts go on together.

## Hospital 0.14.45

- Level-script popups that hold the level's story (the welcome message and other "show immediately" messages) now close on every copy when the host closes them. Every copy runs its own level script, and the next objectives only appear after that popup is closed. So a second player who hadn't closed their own copy stayed an objective behind the host for good, with no resync (PC run, coop-career on level 906). If the host closes first, the client's copy closes as soon as its script reaches it.
- coop-career's last digest compare includes objectives.

## Hospital 0.14.44

- A refused order on a patient or staff member who is leaving no longer reloads the client's whole game. They walk out on every copy anyway. Before, a slow link turned "the patient is leaving" into a full resync (twice in one PC run, -Net bad-link).
- Bot: hiring into a training room closes the training menu it opens, and wait-days closes one if the clock is stuck on a menu pause. Before, the host's clock stood still for 10 minutes. random-actions waits through a reload instead of failing with "not in a level". coop-random-long has a barrier before the host quits.
- coop-career runs on level 906 (7 plots, 1 owned) and both players buy a plot. The PC scan found no plot challenges on 906, 910, 915 or 920. New career-scan-1901/1902 scenarios check the Pebberley Island levels.

## Hospital 0.14.43

- coop-random-long now builds research, training and marketing rooms with staff, gets a doctor ready for promotion and awards kudosh before the random blocks. In the 0.14.41 PC run, research, marketing, train-staff and promote never succeeded once.
- The bot's staff-outfit step no longer picks staff who are walking out. It was the commonest host refusal in that run ("that staff member is leaving", 9 times).

## Hospital 0.14.42

- coop-career, from the PC run on level 901: plot-challenge skips on a level whose plots have no challenge, and both it and accept-objective report Skip instead of FAIL when nothing is on offer. The objective wait is 180 s, down from 600 s. The kudosh race now really has only enough for one item (new award-kudosh option to=cheapest).
- load-level's PASS line reports the level's plots and how many have a challenge. New career-scan-906/910/915/920 scenarios (one copy, about 2 minutes each) look for a level that can test PlotChallenge.
- random-actions: sell-plot now gets its argument (it failed with a usage error before).

## Hospital 0.14.41

- New bot step sandbox-apply: the client applies a changed patient arrival rate through the town map's sandbox menu (SandboxMenu.ApplyAndSaveSettings). It passes when the PR 199 guard refuses it, the arrival rate stays the same and no resync follows. coop-lifecycle (and so coop-suite) now runs it, so the PR 199 check runs unattended.

## Hospital 0.14.40

- Joining a career host without a career save of your own now says why and what to do ("Can't join: the host is playing a career and you haven't started one on this computer yet. Start a career once (any level), then join again."), and stops instead of retrying five times. Before, the player only saw "could not load the host's save" (PC run, coop-career). A missing DLC goes through the same no-retry path.
- New career-prep scenario gives a client copy a career save. coop-career now stops as soon as the client's join fails, instead of waiting another 5 minutes.

## Hospital 0.14.39

- Smoother network: the mod now packs its small messages into fewer, fuller network packets (it used to send two packets per message, one of them holding only 4 bytes) and reads them in bigger pieces. The data and its order are unchanged; this mostly helps over the internet, a VPN or wifi, with more players. The player-cursor overlay is drawn once per frame instead of two or more times.
- Test bot: scenarios `coop-career` (a career level: kudosh purchases, plot challenges, optional objective offers) and `coop-random-long` (12 x 50 random actions); steps `plot-challenge`, `accept-objective wait=`, `load-level first|<index>` (lists the career level ids).
- Fix: a client can no longer change the host's sandbox settings from the town map. It saved them into the player's own sandbox saves and changed illnesses, arrival rate, income and unlocks on that copy only. The client now gets a message; only the host changes them, and the host's change reaches everyone.

## Hospital 0.14.38

- Refusal toasts and feed lines name DLC requests by feature, e.g. "(shoot pest)", never "(dlc action)".

- Test bot: `start-challenge type=` skips a config from another level that this level cannot run (a time-portal arrival without time portals asserted "Empty list"); `ready-promotion` is host-only (readiness is a host decision) and `promote ... wait=` waits for it to reach the client.

## Hospital 0.14.37

- Test bot: when the item asked for isn't allowed in the room, `place-item ... in=<Room>` now picks a substitute from floor items only. It skips doors, windows, serving hatches and wall-mounted items (PC run: a Door).

## Hospital 0.14.36

- Fixed (0.14.35 regression): the client's replay of a host outfit change on a staff member who is leaving was refused, which forced a resync. A replay is now never refused. It only skips a model that is gone.
- Fixed: the host can no longer build a room or place an item from a DLC it doesn't have installed. The game's menus never offer these, but requests and the test bot could. Such content made the save need that DLC, so the next resync failed on every retry and the session ended. If a join does fail on a missing DLC, the client now says so in plain words ("the host's hospital uses a DLC that isn't installed here") and stops retrying.
- Test bot (0.14.35 regression): a missing pair of braces made every client request count as refused.

## Hospital 0.14.35

- Fixed: a client changing the outfit of a staff member who was walking out (just fired) threw a NullReferenceException in the host's apply. The host refused the request, but the player saw raw exception text. The request is now refused as "that staff member is leaving". A change for every staff member of one type skips anyone whose model is gone. Found in every coop-random run since 0.14.29.
- Fixed: one character being torn down could end a client's entity apply with a NullReferenceException in set_Position. That character is now skipped and the rest are still applied.
- Refusal toasts use the same plain words as the feed: "it can't go there" and "there is no upgrade in progress to cancel". A host-side exception reads "something went wrong on the host's side". Test bot: a refusal that carries an exception now fails the step and is never counted as a lost race.

## Hospital 0.14.34

- Refusals in plain words: "couldn't place a Bench there", "couldn't cancel that upgrade: there is none in progress", and "can't afford $12,500". About 15 common internal reasons were reworded. Tile coordinates no longer appear in player text. The log keeps the raw reason.

## Hospital 0.14.33

- Feed: "moved the Bench" now names the item. "an edit lock request" gets the right article. An invalid placement reads "couldn't move the Bench there", and the game's raw reason goes to the log only. Repeated policy toggles fold into one line, like pause.

## Hospital 0.14.32

- Feed: a burst of pause, resume or speed changes now shows one line with the final state, after 3 s of quiet, and nothing if the burst ends where it started. Opening, closing or selling a room and selling an item now name the room or item.
- Test bot: the host's `quit` waits up to 20 s (`wait-acks=`) for every client to confirm the last barrier release. This fixes the slow-link end race in every scenario. A resync is no longer logged twice.

## Hospital 0.14.31

- Feed wording: "an X-Ray". "the GP's Office" is used when editing or deleting an existing room. Room names now show as display names, e.g. "Training Room". "B put Dr_Coop to work in the GP's Office".
- A refusal that came during a catch-up now reads "your game was catching up with the host; try again".
- Fixed the doubled "Host: the host" text.
- The desync report toast shows only the file name.
- A repeated identical toast is shown once.
- Missing-translation text in names is replaced with a readable name.
- Test bot: `expect-same-digest` fails at once when the session has closed. coop-random ends with a barrier before the host quits, which fixes a slow-link end race.
- Test bot (coop-events rerun): a lost race with expect=either now skips (it waited for a request that was never sent); `patient-order queue` also moves a patient in a reception queue; new `seed-letter` (host: the game's own no-diagnosis-room path makes a diagnosis letter on demand; the client answers it) and `ready-promotion` (every copy) so `promote` has someone to promote.


## Hospital 0.14.30

- When the host's game is held by an open message, such as an epidemic notice, the client's banner now says "Paused until the host answers "<title>"." For a menu or the map it says "Paused while the host has a menu or the map open." It shows after 2 s.
- Clearer feed lines. DLC actions, staff jobs, outfits, room settings and redecorating now name what was done and to whom. Price lines use the illness's display name and policy lines use readable names. "built Toilets" no longer gets an article. Pause and resume lines appear at most once per player every 10 s.
- A client no longer sends a fire request for staff who are already leaving. The host's "already leaving" refusal is silent.
- Test bot: the host's `place-item ... in=<Room>` respects a client's edit lock, as the host's cursor already did. `expect=refused` and `expect=either` are supported. coop-pairs adds pair 3b, the host placing into a room the client already holds. coop-systems checks the freeze banner, and the host answers the epidemic notice while the client's vaccinate polls.

- Test bot (first PC runs of coop-events/pairs/random): `shoot-pest`, `challenge-answer` and `patient-order` wait (wait=, default 20 s) for a pest, notice, letter or patient, and with expect=either a race lost to the other player passes; `start-challenge type=` prefers this level's configs and skips an ambulance emergency on a level without ambulance departments (another level's config threw in NotifyDepartments); `place-item ... in=<Room>` swaps in an item the room takes (a Bench is invalid in toilets); `random-actions` sub-steps wait at most 3 s; coverage map lists actions the PC logs never saw applied.

## Hospital 0.14.29

- When the host quits or ends the session for good, the second player can now **Keep playing solo**. The banner button saves the host's hospital as their own game. A sandbox hospital becomes a new sandbox save. A career hospital goes to an empty career slot, so the player's own career saves are never touched. Co-op then turns off and the game runs on. The `keep-solo` bot step was added and coop-systems ends with it.
- A client no longer gets a "<host> joined" toast when the player list arrives after a rejoin.
- Faster PC test loop: `tools/pick-scenarios.sh` and `tools/windows/run-scenarios.ps1` run the scenarios a change affects first and the marathon last, and stop at the first failing scenario. Long waits use top game speed. New simulator tests cover the goodbye sent over a lagged link and a refused join toasting only once.
- Test bot: coverage map of every synced action (`tools/coverage-map.py`, `docs/COVERAGE-MAP.md`; the host logs `COVER` lines for it). New scenarios `coop-events` (every challenge type on demand, pests, challenge answers, a resignation, kudosh, patient letters), `coop-pairs` (two different actions on one object at once) and `coop-random` (random two-player blocks with digest checks); steps `random-actions`, `spawn-pest`, `shoot-pest`, `challenge-answer`, `resign`, `award-kudosh`, `kudosh-unlock`, `start-challenge type=`, `place-item ... in=<Room>`, `patient-order diag|treatdec`.

## Hospital 0.14.28

- Fix (test copies with a simulated network only): leaving disposed the real transport under the simulated one, so the delayed goodbye never left and the client saw "connection lost". The runner now disposes the transport the session sends through.
- Test bot: `vaccinate` and `train-staff` wait (up to 90 s by default) for an infected character or a ready trainer and trainee instead of failing at once.

## Hospital 0.14.27

- Fix: when the host quits, its connections now close gracefully (send the goodbye, then wait briefly for the other side to close). A plain close could reset the link and throw away the goodbye on the client's side, so a client on a slow link saw "connection lost" and retried a host that had quit.
- A client whose reconnects are refused twice in a row (nobody is hosting any more) stops with one message instead of retrying five times.
- Messages: hires name the role ("B hired a Doctor"); the host's feed says "B isn't allowed to build ..." instead of "the host has not allowed you to ..."; "The host ended the co-op session." and "Gave up after ..." start with a capital letter.

## Hospital 0.14.26

- Fix: the host's goodbye reaches clients on a slow link too, so a client sees "the host left" instead of a lost connection followed by retries. A failed reconnect to a host that has quit now says "nobody is hosting there now" instead of the raw Windows socket error.
- Messages: a refused join shows its reason once (it was doubled and shown in two toasts); refusals for a reason other than permissions no longer say "Not allowed" and name rooms by their player-facing names; feed lines use the game's room and item names ("B built a Ward") and name the role hired; "The host lets you do everything" is good news, not a warning; toasts start with a capital letter; the host's feed notes when a player's request was refused.
- Test bot: `expect` keeps checking a copy's own game after the host ends the session (it failed with "co-op session stopped"); `room-who` on a room without icon groups (GPOffice) names the built rooms that have them, and `coop-systems` toggles a staff room's icons instead.

## Hospital 0.14.25

- Test bot: new scenario `coop-systems` (join/leave and permission messages, chat, refusal and feed messages, who-can-use, send home, challenges on demand with vaccination, wrong lobby password, host quitting) and steps `messages-mark`, `expect-message`, `set-perms`, `chat`, `set-password`, `send-home`, `vaccinate`, `room-who`, `start-challenge`; every message a copy shows is logged as `UI <kind>: ...` for review.

## Hospital 0.14.24

- Test bot: `set-price` falls back to any illness the game defines when none has been diagnosed yet (it skipped in a fresh sandbox), and a new bot digest key `prices` (every price modifier) checks that the client's price change reached the host.

## Hospital 0.14.23

- Test bot: new steps `set-price`, `set-salary`, `delete-room`, `buy-plot` and `sell-plot` drive the game's own price, salary, room-delete and plot calls (on a client through the mod's requests). coop-features now has a client economy section using them plus `patient-order treat`.
- Test bot: `build-room ... auto` and `place-item ... auto` start their search where that room size or item last went (each took 7-9 s in one frame in coop-suite).

## Hospital 0.14.22

- Fix: an item a client moves is counted where it was picked up while the move request is on its way to the host. On a slow link the client's digest missed it for the round trip and showed a brief "out of sync" notice.

## Hospital 0.14.21

- PC tests: two sets of copies can run at once (each run has its own pid file and results folder; stop-two takes -PidFile). Test runs set COOP_LISTEN_LOOPBACK=1 so a test host listens on 127.0.0.1 only and a copy that never hosted raises no firewall prompt. Players are unaffected (the variable is unset in the game).
- Test bot: coop-client-actions fills the applicant pools before the client's hires.

## Hospital 0.14.20

- Fix: an applicant a client rejected in the hire menu now leaves that client's pool too. The host removed it but sent no removal while applying the request, so the client's next hire named the rejected applicant and the host refused it.
- Test bot: new digest key `applicants` (each pool's applicant keys); coop-features compares it after the client's reject. coop-client-actions waits for a balance of 4,900,000 after setting 5,000,000 (wages come off at once).

## Hospital 0.14.19

- Test bot: coop-suite also runs the coop-client-actions, coop-two and coop-ux bodies on the same boot (each was a separate 61 s run, about 45 s of it boot and join). Their absolute room counts became lower bounds, with exact checks left to expect-same-digest.
- Test bot: coop-features waits for a patient before the client renames one (the faster hires moved that step ahead of the first patient).

## Hospital 0.14.18

- Test bot: new host step `fill-applicants [StaffType] [n]` waits until a pool holds n applicants, pulling the game's next-applicant timer in each tick; coop-features uses it before the client's reject-applicant (was a 17 s wait). hire-hold pulls the timer in too.

## Hospital 0.14.17

- Test bot: on the host, hire and reject-applicant bring the applicant pool's next-applicant timer to its end, so the game adds an applicant on its next tick instead of the bot waiting about 20 s per hire (fast=0 opts out).

## Hospital 0.14.16

- Fix: staff who were fired or resigned no longer count in the staff digests (staff count, salaries, staff jobs) while they walk out, so a fire no longer causes false desync notices.
- Test bot: lifecycle pauses between quicksave and quickload so a month-end autosave can't replace the quicksave.

## Hospital 0.14.15 (2026-12-11)

- Test bot: coop-suite also runs coop-contest's body (after features, before joinedge), so competing commands share the suite's one game start and join.
- Test bot: `reject-applicant` on the host runs the clock at top speed while the pool is empty (as `hire` does), and coop-features runs speed 3 around the client's reject.

## Hospital 0.14.14 (2026-12-11)

- Fix: joining while the host has a room in blueprint edit no longer reports a missing vomit item and resyncs twice. Transient clutter (vomit, litter) is local sim and no longer gets a NetId, on the host or the client, so the join lists stay the same.

## Hospital 0.14.13 (2026-12-11)

- Fix: when the host refuses a client's room setting (high priority, extra staff, diagnosis/treatment use) because someone is editing that room, the client no longer resyncs. The setting was never changed on the client, so there is nothing to restore.
- Test bot: `build-room` on a client also answers a message popup that holds the build (as the host already did).

## Hospital 0.14.12 (2026-12-11)

- Test bot: coop-joinedge waits on barriers (edited1, held3) before the client leaves, so the client never rejoins in the middle of the host's held hire.
- Test bot: `hire` on the host runs the clock at top speed while the applicant pool is empty and puts the speed back afterwards (`fast=0` opts out); hires waited 38-44 s each.

## Hospital 0.14.11 (2026-12-11)

- Test bot: `move-item` puts down the item a `pick-up-item` step left on the cursor; coop-contest waits for each refused try before the editor is released.

## Hospital 0.14.10 (2026-12-11)

- Test bot: new `include`/`section` steps so several scenarios run on one boot and join (`coop-suite` = features, joinedge, lifecycle); every result line ends with its duration and a `TIMING` line precedes `AUTOTEST DONE`.

## Hospital 0.14.9 (2026-12-11)

- Raccoon raids now follow the host on every client: the same bins are raided at the same moments (before, each copy picked its own bins and times).
- An alien's flash appearance now happens on the host's day for every player, so everyone gets the same chance to spot it.
- Low-hygiene status effects now come from the host: the same character gets the same effect on every copy, and loses it when the host's does.
- Test bot: new `pick-up-item` and `move-item` steps; coop-joinedge now checks that the host can move an item a client was holding when it resynced. New `racoons`, `aliens` and `hygiene` digest keys, compared in coop-features.
- Test bot: new `names`, `training`, `marketing` and `policy` digest keys; coop-features now checks that renames, promotion, training, marketing and policy changes match on host and client.
- Test bot: new two-copy scenario `coop-contest`: host and client act on the same thing at the same moment (sell, room setting, speed/pause, moving an item, room edits, firing, building on one spot).
- Test tools: `tools/scenario-lint.py` checks the bot scenarios for unknown steps and misspelt options before a PC run (part of `tools/test.sh` and CI).
- Test scripts: `run-autotest.ps1` stops the other copies 20 s after one copy crashes or finishes with failures (`-FailFastSeconds`), and starts copies 10 s apart instead of 25.
- Test scripts: `run-autotest.ps1` also warns before the run when the free commit (RAM + page file) is too small for the copies, warns during the run when it is nearly exhausted, and `-DryRun` works in PowerShell on Linux.

## Hospital 0.14.8 (2026-12-11)

- Test bot: new `objectives` digest key (each live objective's sub-goal progress); coop-features compares it between host and client.
- Fix: when a client resynced while moving an item, nobody else (the host included) could move that item or edit its room for up to three minutes. The client now releases the item as soon as its game is back.
- Fix: an objective's progress bar on a client now follows the host from the start, even when the client's copy adds the objective a moment after the host.

## Hospital 0.14.7 (2026-12-11)

- Fix: objective and staff challenge progress bars on a client now show the host's progress (money earned, cures, item uses, jobs done and other counters), so a goal no longer reads "Done" on a client while the host still needs more, or the reverse.

## Hospital 0.14.6 (2026-12-11)

- Fix: while a player has a room open in blueprint edit, that room is no longer missed by the joiner DLC list, the item condition and time tunnel era mirrors, the training pupil lookup, the room style and the who-can-use lookups.
## Hospital 0.14.5 (2026-12-11)

Test bot only (no gameplay change):
- The bot's `rooms` and `items` digest keys count a room in blueprint edit on the editor's copy too (as `world.rooms` and `world.items` already did). A client's expect-same-digest timed out while the host edited GP's Office (host 1 room, 2 items; client 2 rooms, 6 items).

## Hospital 0.14.4 (2026-12-11)

Test bot only (no gameplay change):
- build-room answers the "Sell Invalid Items?" prompt with its sell choice; the default choice declined and the prompt returned at once.
- coop-joinedge picks up any staff member that is free (doctors were busy for the whole minute) and waits on a `held` barrier so the client leaves only once the host holds someone.

## Hospital 0.14.3 (2026-12-11)

- Testing only: join and lifecycle tests build a full-size Pharmacy and wait for a free doctor to pick up. No change for players.

## Hospital 0.14.2 (2026-12-11)

- Two Point Hospital: a player who joins while the host is rebuilding a room in blueprint mode no longer gets "out of step"
  notices and a reload a few seconds later (found by the new join test on the PC).
- Testing: the test bot answers a message that pops up as it accepts a room, and the bot's staff count leaves out the host's
  new hire still on its cursor.

## Hospital 0.14.1 (2026-12-11)

- Hospital: a player who joins or resyncs while the host is rebuilding a room in blueprint mode, or carrying a staff member
  or a new hire, no longer gets a floating staff member, a duplicate hire or an extra resync afterwards.
- Hospital: level scripts that repeat something after a random number of days now use the same random wait on every copy,
  so those events no longer drift apart between the host and the other players.
- Two Point Hospital: answers to staff challenges (intro and outro messages) now reach every player; before, a player's
  message stayed open until it timed out. A late answer to a challenge a player no longer has no longer reloads their game.
- Two Point Hospital: on a slow connection, changing a staff member's jobs no longer shows a brief "out of step" notice.
- Testing: scripted in-game tests for the Report a desync and Resync buttons, leaving and rejoining, a lost connection, the
  host loading a save and a player's refused load (0.12.4 to 0.12.7 were test builds of these changes).

## Hospital 0.14.0 (2026-12-11)

- Lobby password: type a password in the co-op window (or `password=` in `coop.cfg`) before hosting; players need the
  same one to join. It never goes over the network. A wrong or missing one is refused with a clear message, and after
  5 wrong tries in a minute the host stops answering guesses for that minute.
- The host protects itself from strangers who reach its port: silent connections are closed, at most 6 new players can
  join a minute, a player flooding the host is dropped, and broken packets are ignored (before, a single 12-byte packet
  could make the host's game try to allocate gigabytes of memory). Names are limited to 32 characters.
- Every player must update: this version does not connect to 0.13.x.

## Hospital 0.13.1 (2026-12-11)

- Joining a big late-game hospital: when two players join at the same moment the host's game now pauses for the
  compression once instead of twice, and the host no longer keeps the last join's save (up to hundreds of MB) in memory
  afterwards. Players already in the game are no longer dropped if compressing a very large save takes a while.
- Museum shares these fixes (same session code).

## Hospital 0.13.0 (2026-12-11)

- Internet play: when you host over TCP, the mod asks your router to open the port by itself (UPnP) and the co-op window
  shows the address to give your friends, or says your line is behind your provider's shared address (CGNAT) or a second
  router and what to use instead. `upnp=0` in `coop.cfg` turns it off. New guide for hosts: `docs/players/HOSTING.md`.
- A connection that dies without notice (router reboot, a laptop going to sleep) is noticed after 30 seconds: the host
  drops that player and their game reconnects by itself into the same slot. Before, both sides could wait for ever.
- Players joining a big hospital over a slow internet upload are no longer dropped while the download is still running;
  the host's wait limit (`load_timeout`) counts from the end of the download.
- Players can join a host over IPv6 (`[2001:db8::5]:7777`); the host listens on IPv4 and IPv6 at once.
- Museum shares the dead-link and download fixes (same session code).

## Hospital 0.12.3 (2026-12-11)

- Testing only: unattended test runs ignore stray keyboard and gamepad input and recover from menus that pause time. No change for players.

## Hospital 0.12.2 (2026-12-11)

- Two Point Hospital: a "Report a desync" button in the co-op window. One press makes every player's copy save its mod log, game state and a summary into a `CoopReports` folder next to the game; zip those folders from each PC and send them.

## Hospital 0.12.1 (2026-12-11)

- Two Point Hospital: fewer false "out of step" reloads (litter and other items the game makes itself are left out of the
  item check), random research rewards from challenges go to the same project for everyone, and a yearly review held for
  the host's awards survives a reload. After a co-op game ends, a player still in the host's hospital cannot restart it.

## Hospital 0.12.0 (2026-12-11)

- Two Point Hospital: if a player's game fails to repeat another player's action, it now reloads the host's game by
  itself (at most once every 30 seconds), instead of staying different from the host's without anyone noticing.
- Two Point Hospital: players (not the host) can no longer load a save, quick-load, restart the level or start another
  hospital while connected ("Leave the co-op game first"). Online challenges are off during co-op.
- Two Point Hospital: a player's yearly review waits briefly for the host's awards, so everyone gets the same awards.
- Two Point Hospital: challenge patients (special patients, earthquakes, hordes), aliens, time-period and time-portal
  patients now behave on every player's game as on the host's. Horde waves, countdown, construction and income bonus,
  time tunnel eras and random research-point rewards follow the host.
- Two Point Hospital: "Cancel course" on a training room works for every player; pupils dropped from a shrunk training
  room, staff promotion readiness and machine upgrade levels follow the host.
- Two Point Hospital: a hired applicant leaves your hire list at once; "apply to all" room styles also set the default for
  new rooms of that type.
- Two Point Hospital: pests are the same for everyone (the host's game decides where they appear and when they go), and a
  player's shot counts toward the hospital's objectives.
- Two Point Hospital: the out-of-step check also compares where items stand, research desk projects, plots, active loans
  and staff salaries, and no longer reports a difference while someone is moving an item or editing a room.

## Hospital 0.11.2 (2026-12-11)

- Test harness only: PC test copies start muted (`mute=1`, `-Sound` keeps the sound). No change for players.

## Hospital 0.11.1 (2026-12-11)

- Two Point Hospital: long co-op games no longer keep resyncing after a few months. Items the game spawns by itself (props characters use in
  their animations, debris and the like) could be counted when the copies compared their hospitals, so they looked different every few seconds. Only items players buy are counted now. The test bot's patient-outcome totals also survive a resync.

## Hospital 0.11.0 (2026-12-11)

- Co-op: a Resync button in the co-op window fixes a game that looks different from the host's. A client's button reloads the host's
  hospital for them; the host has "Resync all players" and a Resync button next to each player. Everyone sees who asked. Ten seconds between presses.
- Two Point Hospital: a player (not the host) who buys something with kudosh (a room, item or look) now asks the host: the host spends its
  kudosh and unlocks it, so it is no longer free on that player's copy only. It is refused when the host cannot afford it.
- Two Point Hospital: a player (not the host) no longer gets their own bankruptcy letter and map; they follow the host.
- Two Point Hospital: when the host changes the sandbox settings during a game, every player is resynced so they play with the same settings.
- Co-op: the label on another player's cursor now shows what they are holding (staff member, patient, item or room), for example `Ann [Doctor Who]`.
- Co-op: ping marker. Press G (or use the Ping button in the co-op window) to drop a marker with your name at your cursor; everyone sees it for 5 seconds. `pingkey=` in `coop.cfg` changes the key.
- Docs: moving a queued patient to another room's queue was already synced (the feature list was out of date).

## Hospital 0.10.9 (2026-12-11)

- Two Point Hospital: a player whose game paused a moment before the host's midnight no longer shows the previous day
  for as long as the pause lasts.

## Hospital 0.10.8 (2026-12-11)

- Two Point Hospital: a player's calendar no longer drifts a day or two ahead of the host's. When it gets ahead across a
  midnight it now waits for the host, instead of staying ahead.

## Hospital 0.10.7 (2026-12-11)

- Two Point Hospital: a player (not the host) can call a repair on a machine that no janitor has serviced yet; the host
  used to refuse it as "item cannot be repaired".

## Hospital 0.10.6 (2026-12-11)

- Test bot only: item repair steps pick an item the game can repair, and the final day comparison allows the client's
  deliberate lead of up to one day. No change for players.

## Hospital 0.10.5 (2026-12-11)

- Test bot only: item maintenance steps pick a machine, the final day comparison pauses first, and promotion is skipped
  when nobody is ready. No change for players.

## Hospital 0.10.4 (2026-12-11)

- Two Point Hospital: the host no longer logs an error while sending the running total statistics (left over from 0.10.3).

## Hospital 0.10.3 (2026-12-11)

- Two Point Hospital: a player who joined no longer gets reloaded over and over. Their game counted litter and the
  level's own items differently from the host's after loading the host's save, so the two never looked in step.
- Two Point Hospital: the host no longer logs an error every 15 seconds while sending the month's statistics.
- Two Point Hospital: a VIP or time-travelling patient arriving by car no longer throws an error on the other players' games.
- Two Point Hospital: a player (not the host) can start a marketing campaign again; the host used to refuse every one.

## Hospital 0.10.2 (2026-12-10)

- Co-op core (all three mods): every action a player takes shows in the activity feed. A modified client could hide
  its actions by marking them as the host's own bookkeeping.
- Two Point Hospital: the game's keyboard can no longer get stuck after chat was open during a resync, level change or
  leave. Enter and T no longer open co-op chat while you type a name in the game's own text fields.
- Two Point Hospital: clicks and mouse-wheel zoom over the co-op window no longer reach the hospital, and a drag let go
  over the window now ends properly.
- Two Point Hospital: the join save is only compressed when the joiner's game can unpack it, so a join can no longer
  loop forever asking for a resync.
- Two Point Hospital: the "Return to the main menu" banner button no longer clicks through to the hospital.

## Hospital 0.10.1 (2026-12-10)

- Two Point Hospital: a player who joins or resyncs while the host is moving an item no longer loses that item (the
  joining copy used to sell it on load), and the host's drop of it no longer confuses the others.
- Two Point Hospital: dismissing an objective or a challenge as a player (not the host) now works; it used to do nothing.
- Two Point Hospital: two players can no longer pick up the same item at once; the second one is told who is moving it.
  Cancelling a move as a player puts the item back and lets the host sell it, so a refused sell no longer loses it.
- Two Point Hospital: a policy or work-life slider drag the host refuses goes back to where the drag began (it used to
  stop one step short), and refused staff outfit changes are put back.
- Two Point Hospital: cancelling a room edit that sells corridor items standing on the room now sells them for everyone.
- Two Point Hospital: two ambulance emergencies of the same kind at once no longer mix up their endings; a dispatch the
  host makes while a player's copy of that ambulance is still on its way back now waits for it instead of rerouting it.
- Two Point Hospital: a patient a player's copy hid for a long time while the host still had it comes back with the
  same look and name.

## Hospital 0.10.0 (2026-12-10)

- Co-op core (all three mods): if a player pauses during someone's join, the game stays paused when the join ends.
  Before, the end of the join resumed it.
- Four players: the join, resync and reconnect paths are tested with four copies at once; a resync no longer misfires
  while a player is away.
- Late-game bandwidth: a more compact update stream, a compressed join snapshot and less idle traffic, so big
  hospitals stay smooth and join faster.
- A refusal that is only for now (the host is loading, saving or on the menu) lets the player try again instead of giving up.
- A change the host refuses and that the client had already shown is put back by the host without a full resync.
- Co-op core: when the host loads another level, or several players join at the same moment, the host
  saves its game once for all of them instead of once per player (each save of a big hospital is a visible hitch).
- Co-op core: a player whose reconnect reaches the host while the host is loading or saving a level, or
  is still on the main menu, now tries again a moment later. Before, that answer counted as a final refusal and the
  player gave up for good.
- Co-op core: two players with the same name (for example both left as "Player") no longer throw each
  other out of the game in turn; both join, and the player list tells them apart ("Player", "Player 3").
- Co-op core: when the host presses Stop hosting or quits, players now see "the host left" and stop,
  instead of "connection lost" and a string of reconnect attempts; a player who leaves shows as leaving rather than
  lost. Over TCP the goodbye was cut off by the connection closing almost every time; over Steam it was thrown away
  with the send queue.
- Co-op UX: a "who did what" feed (top right: "B built GP Office"), text chat (Enter or T; everyone sees it), a
  host-controlled permission per player (build, staff, money, speed; shown next to each player, refusals say why),
  a clear sync status (loading, resyncing, out of sync, host away) and a players overlay with ping (hold Tab). Typing in
  co-op fields no longer triggers game hotkeys and clicks on the co-op windows no longer reach the game. A refused
  optimistic change (policy, cosmetics, queue moves, staff jobs) is put back from the host. Same mod version on every copy.
- Co-op core: a player whose connection dropped while their game was still loading the host's save no longer
  shows as joined once the load finishes; they rejoin normally. Money, loans and the calendar on a joined player can no
  longer be counted twice or wound back when updates arrive late. Found by a new long-run session simulator
  (`tools/soak.sh`), no game needed.
- Player guides ([Hospital](docs/players/HOSPITAL.md), [Museum](docs/players/MUSEUM.md),
  [Troubleshooting](docs/players/TROUBLESHOOTING.md)), release zips (`tools/package.sh`), version stamping
  (`tools/version.sh`) and CI. No change to either mod.

## Campus 0.1.0 (2026-12-11)

Preview only: not run in a real campus yet, and joining is refused until the game's save and load names are confirmed.
Pause and speed sharing, the co-op window (F8), TCP and Steam hosting, host-assigned object ids, seeded host-only
outcomes and automatic resync are in place and tested without the game. Release zip: `tools/package.sh campus`.

## Museum 0.1.0 (2026-12-10)

First pass, built but not yet played in a real museum.

- BepInEx 6 IL2CPP plugin with a preloader fix that lets BepInEx finish loading on this game.
- Co-op window (F8) and hotkeys: host, join by IP, leave; up to 4 players; TCP port 7787.
- Join streams the host's museum; nothing is saved on a joining player's copy while they are in it.
- Synced player actions: time and prices, items and exhibits, rooms and plots, decor, staff, loans and marketing,
  research and workshop, expeditions, animal adoption and tours. Host decides applicants, events, auctions, VIPs.
- Not synced yet: visitor and staff movement (each copy runs its own), queues, rides, item customisation, perks.

## Hospital 0.9.0 (2026-12-10)

- Patients follow the host's route to diagnosis and treatment rooms on every copy.
- Scheduled challenges, epidemics (infection decided by the host), emergencies and ambulances, and VIP and inspector
  visits now match the host.
- Monthly and yearly statistics are mirrored, so finance reports agree.
- While the host edits a room, other players cannot queue patients into it, sell its items or drop staff in it.

## Hospital 0.8.0 (2026-12-10)

- Room settings, inspector, queue reorder and electricity allocation go through the host.
- Staff management: job exclusions, work-life balance, rejecting applicants, breaks, outfits, training completion;
  the host decides automatic promotions.
- Patient orders (send for treatment, diagnosis and missing-room letters, queue moves), optional objectives and
  qualifications synced.
- Machine fires, explosions and wreckage decided by the host; item condition mirrored.

## Hospital 0.7.0 (2026-12-10)

- The host decides patient, staff, research, objective and challenge outcomes.
- Host level changes and saves carry everyone along; the career map is mirrored; a banner shows when the host leaves.
- Room editing keeps item state; one player edits a room at a time; item repair and upgrade, renames,
  staff resignation, robo-janitor and guest trainers synced.

## Hospital 0.6.0 (2026-12-10)

- Co-op window (F8, or "Co-op" on the main menu): host, join and leave at any time without restarting.
- Notices for refused requests, joins, leaves and resyncs; other players' cursors with names; ping.
- Steam lobbies and invites (experimental: not yet tried between two real accounts).

## Hospital 0.5.1 and 0.5.0

- 0.5.1: builds by a joined player no longer fail because the local check refused them.
- 0.5.0: scripted multi-copy tests (three players) drive the same paths as real clicks; no player-visible change.

## Hospital 0.4.x

- 0.4.1: identity of patients is the same on every copy, a clean quit, the host's Kudosh is mirrored.
- 0.4.0: a joined player's room builds and hires are no longer refused after the join (plot lookup, applicant data).

## Hospital 0.3.x and earlier (2026-12-09 to 2026-12-10)

- 0.3.1: fixed a crash while joining.
- 0.3.0: the first working co-op session: join by streaming the host's save over TCP (up to 4 players), host-owned
  money, time and goals, shared building, hiring and research, reconnects; host and join from a config file.
- 0.1 to 0.2: the Unity Mod Manager + Harmony probe build: loads in the game, logs, changes nothing.
