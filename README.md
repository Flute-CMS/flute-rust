<a href="https://flute-cms.com">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset=".github/banner-dark.png">
    <img alt="flute-rust, plugin for Flute CMS" src=".github/banner-light.png">
  </picture>
</a>

<p align="center">
  Connects a Rust server (Oxide/uMod or Carbon) to a Flute CMS site. One file, no dependencies, no open ports.
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: GPL-3.0" src="https://img.shields.io/badge/license-GPL--3.0-blue"></a>
  <a href="https://umod.org"><img alt="Oxide/uMod" src="https://img.shields.io/badge/Oxide%2FuMod-2.0.7900-555"></a>
  <a href="https://carbonmod.gg"><img alt="Carbon" src="https://img.shields.io/badge/Carbon-2.0.264-555"></a>
</p>

<p align="center"><b>English</b> · <a href="README.ru.md">Русский</a></p>

<p align="center">
  <img src=".github/demo.gif" width="720" alt="Linking a game account in the profile of a Flute CMS site">
</p>

## Features

- <img src=".github/icons/server-square.svg" width="18" height="18" align="top"> Sends the site the online players with their permission groups, the map, seed, world size, wipe date, FPS and join queue.
- <img src=".github/icons/programming.svg" width="18" height="18" align="top"> Runs site commands: console commands, kick, chat messages, toasts, permission groups, bans, chat blocks. Each one is answered and never runs twice, even after a restart.
- <img src=".github/icons/bell.svg" width="18" height="18" align="top"> Reports joins, quits, deaths, wipes, bans made on the server, and `player.stats`.
- <img src=".github/icons/link-round.svg" width="18" height="18" align="top"> `/link CODE` links the Steam account to the site, `/login` gives a one-time sign-in link, `/balance` shows the site balance.
- <img src=".github/icons/flag.svg" width="18" height="18" align="top"> `/report` sends a report on a player with their last chat lines.
- <img src=".github/icons/widget.svg" width="18" height="18" align="top"> `/flute` opens the site menu in game.

## What the site needs

| Plugin feature | Site module | Price |
|---|---|---|
| Account linking, sign-in link, site balance, site menu, online players | Flute core | free |
| Bans and chat blocks | [Sentinel](https://flute-cms.com) | paid |
| Player statistics | [Stats](https://flute-cms.com) | free |
| Player reports | [Reports](https://flute-cms.com) | paid |
| Granting groups and privileges | [GiveCore](https://flute-cms.com) | free |
| Wipe events | [Wipes](https://flute-cms.com) | paid |

## Requirements

- Oxide/uMod or Carbon. The plugin compiles against Oxide 2.0.7900 and Carbon 2.0.264.
- Optional: [Economics](https://umod.org/plugins/economics) or [Server Rewards](https://umod.org/plugins/server-rewards) for site currency (`economy.*`).

## Install

1. Download `flute-rust-oxide-1.0.0.zip` from [Releases](https://github.com/Flute-CMS/flute-rust/releases) and put `FluteRustConnect.cs` into `oxide/plugins/` (Oxide) or `carbon/plugins/` (Carbon).
2. On the site: Admin → Servers → your server → **GameLink** → copy the token.
3. In the server console:

   ```
   flute.setup https://your-site.example flute_srv_xxxxxxxx
   ```

4. `Connected to … (server #N)` means it works. `flute.status` shows the state at any time.

To keep the token out of files and the console log, set `FLUTE_SERVER_TOKEN` for the server process instead.

## Settings

`oxide/config/FluteRustConnect.json` (`carbon/configs/` on Carbon). The keys you change first:

| Key | Default | Meaning |
|---|---|---|
| `Site URL` | | site address, no trailing slash |
| `Server token` | | the server's token from the admin panel |
| `Allow raw console commands from the site` | `false` | run console commands from the site; off leaves only typed actions |
| `Allow an http:// site URL` | `false` | allow an `http://` site address (only for a site on this machine) |
| `Groups the site may never grant` | `["admin"]` | groups the site never grants |
| `Economy plugin by currency` | `Economics`, `ServerRewards` | which plugin handles `economy.*` for which currency |

The token never leaves the server: every request carries the key id and a signature, and the plugin runs nothing from an unsigned answer. `flute.setup` works only in the server console.

Groups must exist before the site grants them: `oxide.group add vip` (Oxide) or `c.group add vip` (Carbon).

Every key, player statistics, reports and security: [docs/connect](docs/connect/README.md).

## Links

[Flute CMS](https://flute-cms.com) · [All plugins](https://github.com/Flute-CMS) · [Full documentation](docs/connect/README.md) · License: [GPL-3.0](LICENSE)
