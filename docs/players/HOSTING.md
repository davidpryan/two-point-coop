# Hosting a co-op game over the internet

This guide is for the player who hosts. It covers how your friends reach your computer, what your internet line can handle, and what to do when someone cannot connect. Install and basic play are in [HOSPITAL.md](HOSPITAL.md) and [MUSEUM.md](MUSEUM.md); error messages are in [TROUBLESHOOTING.md](TROUBLESHOOTING.md).

## Same house or same VPN: nothing to type

Friends on your network open the co-op window (F8) and see your game under **Games on your network**, with your name, how many players are in and whether it needs a password. They press **Join**. To stay off that list, switch it off under **Settings** in the co-op window.

If your game is not listed, it can still be joined by address. While you host, the window shows your addresses with a **Copy** button each: "Same network" for friends in the house, "VPN address" for Tailscale or ZeroTier, and "Internet" when your router opened the port by itself. Send one to your friends; they press **Paste**, then **Join**. The list uses UDP on the same port number as the game (7777). When you allowed the game itself in Windows Firewall, that is covered; if you only opened TCP 7777, add UDP 7777 too.

## Pick how your friends connect

Your friends' games connect to yours. On the internet, something has to let them through your router. Pick the first option that works for you:

| Option | Setup | Works behind CGNAT / mobile internet | Notes |
|---|---|---|---|
| **1. Automatic (TCP)** | Nothing: press **Host** | No | The mod asks your router to open the port (UPnP). The window tells you the address to give out, or why it could not. |
| **2. Tailscale or ZeroTier** | Everyone installs it once | Yes | The most reliable choice. No router changes. Friends join with your VPN address (`100.x.y.z`). |
| **3. Steam friends (experimental)** | Nothing | Yes | Steam relays the game when a direct link fails. Not yet tested between two real Steam accounts. |
| **4. Forward the port by hand** | Router settings | No | When your router has UPnP turned off. |

Museum uses TCP port **7787**; Hospital uses **7777**. Every player must use the same port.

### 1. Automatic port forwarding

When you press **Host this game** (Museum: **Host this museum**), the mod asks your router to forward the port to your computer while you host, and closes it again when you stop. The co-op window then shows one of these lines:

- **"Router port 7777 opened automatically. Players can join at 203.0.113.7:7777."** Press **Copy** next to "Internet" and send your friends that address. Done.
- **"Your internet line is behind your provider's shared address (100.x.y.z)"**. Your provider shares one public address between many customers (CGNAT, common on mobile, fibre and some cable lines). Nobody can reach you directly, whatever you set on your router. Use Tailscale/ZeroTier (option 2) or Steam (option 3).
- **"...there is a second router in front of it"**. You have two routers in a row (for example the provider's box and your own wifi router). Forward the port on the provider's box too (option 4), put it in bridge mode, or use option 2.
- **"No router answered..." / "The router refused..."**. UPnP is off on your router. Turn it on in the router's settings, forward the port by hand (option 4), or use option 2.

To turn automatic forwarding off, switch **Open the port automatically** off under **Settings** in the co-op window. The mod never opens a port during automated test runs.

### 2. Tailscale or ZeroTier

1. Everyone installs [Tailscale](https://tailscale.com/download) (or ZeroTier) and signs in.
2. The host invites the others to their tailnet, or shares their machine with them (Tailscale admin console > Machines > Share).
3. The host copies their "VPN address" (`100.x.y.z`) from the co-op window, or reads it in the Tailscale menu. Friends paste it in their co-op window and press **Join**. After the first time it is one click under "Joined before".

In the Tailscale menu or `tailscale status`, a friend's connection should say **direct**. **relay** works but adds lag; it usually means one side's router is very strict. Allowing UDP 41641 on the host's router often turns it into direct.

### 3. Steam friends (experimental)

Hospital: choose "Steam (experimental)" in the window, press **Host via Steam**, then **Invite friends** or send them the lobby code.
Museum: press **Host via Steam** in the co-op window; friends press **Join <host>** in theirs (or use **Join Game** in the Steam
friends list, or the lobby code), and the host can press **Invite <friend>** to put a "(invited you)" join button on their screen. Steam tries a direct link and relays through Valve's servers when that fails, so it works behind CGNAT. If it does not connect, use option 2.

### 4. Forward the port by hand

1. Find your computer's local address: `ipconfig` in a command prompt, the "IPv4 Address" line (usually `192.168.x.x`).
2. Open your router's page (often `192.168.1.1` or `192.168.0.1`; the address is printed on the router) and find "Port forwarding", "Virtual server" or "NAT".
3. Add a rule: **TCP**, external port **7777** (Museum 7787), internal port the same, to your computer's local address.
4. Give your friends your public address (search "what is my IP" in a browser) with the port: `203.0.113.7:7777`.

If your router's own internet ("WAN") address differs from what "what is my IP" shows, or starts with `100.64` to `100.127`, you are behind CGNAT: forwarding cannot work, use option 2 or 3.

**IPv6.** If your line has IPv6, friends who also have it can join with your IPv6 address in brackets, `[2001:db8::5]:7777`, without any forwarding on many routers (some routers block incoming IPv6 until you allow the port in their firewall). The host listens on IPv4 and IPv6 at once.

### Windows Firewall (every option)

The first time you host, Windows asks whether to allow the game on networks. Tick **Private**, and **Public** if your network or VPN is marked Public, then **Allow**. If you clicked Cancel, see [Troubleshooting](TROUBLESHOOTING.md#could-not-connect-or-the-join-times-out), step 4.

### Check it works

A friend runs this in PowerShell on their computer (use your address and port):

```powershell
Test-NetConnection 203.0.113.7 -Port 7777
```

`TcpTestSucceeded : True` means the network is fine. `False` means the address, the forward, CGNAT or a firewall is in the way.

## Keep strangers out: set a password

Anyone who can reach your port can try to join, and an open port forward is reachable from the whole internet. Type a
**Password** in the co-op window before you press **Host** (or set `password=` in `coop.cfg`) and give it to your
friends with the address. They type the same password before pressing **Join**.

- The password itself never goes over the network (the host sends a one-time question that only the password answers),
  so someone watching the traffic cannot learn it or reuse what they saw.
- A wrong or missing password is refused with a clear message, and the game does not keep retrying.
- After 5 wrong passwords within a minute the host refuses every attempt until that minute has passed, which makes
  guessing very slow.

The host also protects itself whatever the password: connections that never introduce themselves are closed after 15 s
(and at most 8 may wait at once), at most 6 new players can join a minute (a player coming back has their own
allowance), a player sending far more than a game ever does is dropped, and broken or hostile packets are thrown away
without effect.

## What your internet line can handle

The host's **upload** is what matters. Your whole hospital or museum is sent to each player when they join, and again when someone's game gets out of step (a resync). While playing, co-op needs very little: about 5 to 20 KB/s per player.

Join times measured in the simulator, three players joining at once, for a save that does not compress (real saves compress to roughly a third, so real joins are faster):

| Host upload | 1 MB save | 6 MB save |
|---|---|---|
| ~0.4 Mbit/s (old DSL) | about 1 minute | about 6 minutes |
| ~4 Mbit/s | about 6 s | about 40 s |
| ~8 Mbit/s and up | a few seconds | about 20 s |

- Players join one after another or together; the upload is shared, so three players at once take about three times as long as one.
- A player's join is no longer dropped while the download is still running, however slow the line: the limit (5 minutes, **Wait for a slow loader** under **Settings** in the co-op window) counts only from the end of the download. Raise it only for a slow computer that takes long to load the save itself.
- Ping: up to about 150 ms one way feels normal (a request takes a few tenths of a second to come back). Players on another continent (300 ms round trip) and on phone hotspots were tested in the simulator and play fine; requests feel slightly slower.

## When the connection drops

- **Short hiccups** (wifi roaming, a mobile hand-over, a few seconds of nothing) are ridden out: everything sent meanwhile arrives when the line is back. Stalls of up to 25 s cost nobody their place in the simulator.
- **A dead link** (router rebooted, laptop asleep, the line cut without notice): after **30 seconds** of silence the host drops that player and their game reconnects by itself (5 attempts by default, **Reconnect by itself** under **Settings**) into the same player slot.
- **The host's line dies**: every player's game notices within 30 seconds and keeps trying to reconnect until the host is back or the attempts run out.
- **The connection drops while you are loading**: you end up in the host's hospital, paused, with **Keep playing solo**. Choosing **Leave** returns you to the main menu without saving. A failed join never touches your saves.
- Waiting on the host's loading screen, a paused game or a slow player loading the save never counts as silence.

## Tips for a smooth game

- Host on the computer with the best upload, wired rather than wifi if you can.
- Avoid large uploads on the host's line while playing (cloud backups, streaming your screen).
- Everyone runs the same mod version and the same DLC as the host.
- If a friend's game keeps resyncing, see [Troubleshooting](TROUBLESHOOTING.md#the-game-resyncs-often).
