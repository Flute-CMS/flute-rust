# FluteRustConnect

Plugin for Rust servers (Oxide/uMod and Carbon) that connects the server to a [Flute CMS](https://github.com/Flute-CMS) site over the GameLink v1 protocol. One file, no dependencies, no open ports: the server calls the site over HTTPS, the site never calls the server.

[Русская версия](README.ru.md)

## What it does

- Reports the server to the site: online players with their permission groups, map, seed, world size, wipe date, FPS, entity count, join queue.
- Runs what the site sends: console commands, kick, chat messages, toast notifications, permission groups, bans, chat blocks. Every command is answered and never runs twice, even after a restart.
- Tells the site what happens: joins, quits, deaths, wipes, bans and unbans made on the server, and what each player did besides killing players (see [Player statistics](#player-statistics)).
- `/link CODE` attaches the Steam account to a site account, `/login` gives a one-time sign-in link, `/balance` shows the site balance.
- `/report` (also `!report` once `!` is in `Commands.ChatPrefix` of `oxide.config.json`; `report` in the F1 console) files a report on another player: pick the player, then the reason. The list is shown even with one other player online; `/report name` jumps straight to the reasons when the part of the name matches one player. The site gets a `chat.report` event with the target, the reason, the map and the target's last chat lines (see [Player reports](#player-reports)).
- `/flute` opens the site's menu in the game (`/settings` opens its settings page directly): pages, buttons with prices, switches, confirmation, links. The menu itself is built on the site.
- Checks that every answer really came from the site (signed answers), because the framework does not check the site's certificate.

| Site action | On the server |
|---|---|
| `raw` | the console command as is (can be switched off; a blacklist applies) |
| `player.kick` | kick |
| `message.player`, `message.broadcast` | chat |
| `notify.player` | toast with the title, full text in chat |
| `group.add`, `group.remove` | Oxide/Carbon permission group; an `expires_at` date is kept and the group is removed then even if the site is down |
| `ban.apply`, `ban.lift` | the game's own ban list (`banid` / `unban` equivalents), with duration; the moderator's name goes into the ban note |
| `comms.gag`, `comms.unblock` | the game's own chat mute, with duration; the player must be online |
| `economy.deposit`, `economy.withdraw` | [Economics](https://umod.org/plugins/economics) or [Server Rewards](https://umod.org/plugins/server-rewards), whichever is loaded; the `currency` of the action picks the plugin (see Settings) |
| `menu.refresh` | drops the cached menu of one player or of everyone |
| `rust.item.give` | gives an item (any amount, split into stacks, optional skin and name) or teaches a blueprint. All or nothing: with no room the delivery waits and the player is asked to free slots, or, with `on_full: drop`, the rest is dropped at their feet. Waits while the player is offline, asleep, dead or wounded |

The plugin reports to the site exactly the actions it can run right now, so the site does not sell what the server cannot deliver.

## What it does not do yet

- The menu shows text only: no images, no QR codes, no text input. A link is shown in chat, in the F1 console and in a copyable field, because the game cannot open a browser.
- No voice mute: the game has none a plugin can set. `comms.mute` is answered `unsupported_action`.
- Chat blocks issued by an admin on the server are not reported to the site (the game has no notification for them). Bans are.
- No kits as a typed action: send several `rust.item.give`, or `raw` with your kit plugin's console command. One delivery is at most 100 stacks.
- The ban list has no "banned by" field, so a ban made on the server is reported without the admin.
- `Retry-After` is not readable through the framework's web requests; after a rate-limit answer the plugin waits at least a minute.

## Install

1. Copy `FluteRustConnect.cs` to `oxide/plugins/` (Oxide) or `carbon/plugins/` (Carbon).
2. On the site: Admin → Servers → your server → **GameLink** → copy the token.
3. In the server console (the command is refused in game chat, even for admins):

   ```
   flute.setup https://your-site.example flute_srv_xxxxxxxx
   ```

   The answer `Connected to … (server #N)` means it works. `flute.status` shows the state at any time.

The token is stored in `oxide/config/FluteRustConnect.json` (`carbon/configs/` on Carbon). It is never printed by the plugin, but the server console and RCON log the command you typed. If your console log is shared, put the token into the config file instead and reload the plugin.

To keep the token out of files altogether, set the environment variables `FLUTE_SERVER_TOKEN` and `FLUTE_SITE_URL` for the server process. They win over the config file, the token from the environment is sent only to the URL from the environment, and `flute.setup` is refused while they are set.

GameLink setup on the server page in the Flute admin (Servers → server → Plugins):

![GameLink setup in the Flute admin](../images/connect-en.webp)

Players link their game account in their profile: Settings → Linked accounts → Get code.

![Linking a game account in the profile](../images/profile-link-en.gif)

## Settings

`oxide/config/FluteRustConnect.json`:

| Key | Default | Meaning |
|---|---|---|
| `Site URL` | — | site address, without a trailing slash; `https://` only |
| `Allow an http:// site URL` | `false` | allow `http://`, for a site on the same machine or network only: everything, token included, travels readable |
| `Server token` | — | the server's token from the admin panel |
| `Allow raw console commands from the site` | `false` | when `false`, the site can only use the typed actions |
| `Console commands the site may never run` | `quit`, `restart`, `rcon.*`, `ownerid`, `moderatorid`, `removeowner`, `removemoderator` | matched against the start of every statement; a rule ending with a dot covers the whole group. Added to a built-in list the config cannot remove: these commands plus `exec`, `bind`, `alias` and loading, unloading or granting through Oxide and Carbon (`oxide.*`/`o.*`/`carbon.*`/`c.*` `load`, `reload`, `unload`, `grant`, `group`, `usergroup`) |
| `Groups the site may never grant` | `admin` | `group.add` refuses these groups, and any group holding an `oxide.*` or `*.admin` permission, so whoever controls the site cannot make themselves a server admin |
| `Link command`, `Login command`, `Menu command`, `Settings command`, `Balance command` | `link`, `login`, `flute`, `settings`, `balance` | rename when another plugin already owns the command |
| `Economy plugin by currency` | `""` and `economics` → `Economics`, `rp` → `ServerRewards` | which plugin takes `economy.*` for which `currency`; the empty key is used when the site names no currency. Server Rewards takes whole amounts only |
| `Report player deaths` | `true` | switch off on servers that do not use kill statistics |
| `Report player statistics` | `true` | send `player.stats` (below); when `false` the plugin does not listen to those hooks at all |
| `Player reports`, `Report command` | `true`, `report` | the `/report` command; when `false` the command is not registered and chat is not kept |
| `Report reasons (code → label by language)` | `cheat`, `aim`, `abuse`, `grief`, `other` with `en`, `ru`, `uk` labels | the code is what the site gets as `reason`; the label is shown in the player's language, English when there is none |
| `Seconds between two reports on the same player` | `300` | one report per reporter per target in this time |
| `Reports one player may send per window`, `Report window, seconds` | `3`, `600` | at most this many reports from one player in the window |
| `Chat lines of the reported player sent with a report (0-10)` | `10` | only lines from the last 5 minutes are sent; 10 is the most, so a report stays under the site's 16 KB limit |

Player messages are in `oxide/lang/en/FluteRustConnect.json`, `oxide/lang/ru/FluteRustConnect.json` and `oxide/lang/uk/FluteRustConnect.json`.

Groups must exist before the site grants them: `oxide.group add vip` (Oxide) or `c.group add vip` (Carbon). The plugin sends the list of groups to the site.

## Player statistics

Deaths of players go out as `player.death` with the killer, weapon and headshot. Everything else a player did is counted in memory and sent as `player.stats`: deltas since the player's previous `player.stats`, only the counters that moved. The plugin cuts them once a minute for every player with something new, when the player leaves, on a server save and on plugin unload; they go through the same event queue as every other event (at most 100 events per request). While the site is down the minute cut waits, so the deltas add up in memory instead of filling the queue. Events left unsent at unload are kept in the data file and sent after the next load with the same ids.

The `id` is `s-<run>-<steamid>-<n>`: `<run>` is the plugin's start time, `<n>` counts this player's events in this run. A batch sent twice is counted once.

| Counter | What it counts | Hook |
|---|---|---|
| `animals` | animals killed (the killing blow) | `OnEntityDeath` |
| `npcs` | scientists, tunnel dwellers, zombies and other NPCs killed | `OnEntityDeath` |
| `sleepers` | sleeping players killed | `OnEntityDeath` |
| `helis` | patrol helicopters shot down (the hit that sends it into its crash) | `OnPatrolHelicopterKill` |
| `apcs` | Bradley APCs destroyed | `OnEntityDeath` |
| `barrels` | loot and oil barrels broken | `OnEntityDeath` |
| `built` | building blocks and deployables placed | `OnEntityBuilt` |
| `crafted` | items crafted, in units (a craft of 3 rounds counts 3) | `OnItemCraftFinished` |
| `gathered` | resources gathered, in units, after gather-rate plugins: hits on trees, ore and bodies, the finishing bonus, pick-ups | `OnDispenserGathered`, `OnDispenserBonusReceived`, `OnCollectiblePickedup` |
| `shots` | projectiles fired from guns and bows (each shotgun pellet counts) | `OnWeaponFired` |
| `hits` | projectiles that hit a player, an NPC or an animal | `OnPlayerAttack` |
| `suicides` | the `kill` command and deaths by the player's own hand | `OnEntityDeath` |

Only Steam players are counted; NPCs and bots never get a `player.stats` and never count as killers. Kills of awake players are not repeated here: the site reads them from `player.death`. `player.death` carries no `tags`: none of the protocol's words (first blood, no-scope, through smoke, wallbang, flashed, domination, revenge) is something the game reports in Rust.

## Player reports

`/report` opens a window like the site menu's: the other Steam players online (bots left out), then the reasons from the settings. The limits are checked before the reasons are shown and again on sending; a player who is held back, or whose target has left, is told so in chat, and so is one whose report went out.

The plugin keeps the last chat lines of every online player in memory (`OnPlayerChat`, at most 10 per player, chat commands left out, dropped when the player leaves) and sends them only with a report on that player, oldest first, as `{at, text, team}`. The event goes through the same queue as every other one, with its own `id`, so a batch sent twice is counted once. Rust has no matches, so there is no `match_id`, `round` or `tick`; `map` is the server's map name (`Procedural Map` and the like). No `target_stats`: the plugin keeps only the deltas of `player.stats`, not totals per player.

## Security

The framework's web requests do not verify the site's TLS certificate (this is how Oxide and Carbon are built), so whoever can intercept the server's traffic could try to answer instead of the site. So the token itself is never sent: a request names the server by a key id derived from the token (it reveals neither the token nor the signing key) and is signed with HMAC-SHA256. Every request also carries a fresh random value, the site signs its answer with a key derived from the token, and the plugin runs nothing from an answer whose signature is missing or wrong: it treats it as a network failure, keeps its queue and tries again later. The only unsigned answer it believes is a bare "rejected", and it runs nothing from that either; it never falls back to sending the token.

The traffic is still readable by whoever intercepts it, so keep `Allow raw console commands` off if you do not need it. `flute.setup` works only in the server console, so an in-game admin cannot point the plugin at another site.

## Troubleshooting

| Message (`flute.status` or the console) | Cause and fix |
|---|---|
| `Not connected to a site yet` | Run `flute.setup <site url> <server token>` in the server console. |
| `The token must start with flute_srv_` | Copy the token again from Admin → Servers → server → GameLink. |
| `http:// is refused` | Use an `https://` address, or allow `http://` for a site on the same machine (`Allow an http:// site URL`). |
| `the site did not accept the key` | The token was reset or revoked. Reset the token in the admin panel and run `flute.setup` again. |
| `the signature was rejected` | The server clock is off by more than 60 s. Sync it (NTP). |
| `the site did not sign its answer` or `the answer's signature is wrong` | The answer did not come from the site (a proxy in the way), the token differs, or the site needs updating. Nothing from such an answer is run. |
| `FLUTE_SERVER_TOKEN is set but FLUTE_SITE_URL is not` | Set both environment variables, or neither. |
| `the group '…' does not exist` | Create the group first: `oxide.group add <group>` (Carbon: `c.group add <group>`). |

## Not yet tested

The plugin compiles against Oxide 2.0.7900 and Carbon 2.0.264 but has not yet been run on a live Rust server.

## Build from source

The plugin is one file, `connect/FluteRustConnect.cs`; Oxide and Carbon compile it when it is loaded. `connect/tests/run.sh` extracts the protocol logic from the plugin and runs its checks without a game. From `connect/`:

```
docker run --rm -v "$PWD":/src -w /src/tests mcr.microsoft.com/dotnet/sdk:8.0 sh run.sh
```

## License

GPL-3.0, see [LICENSE](../../LICENSE).
