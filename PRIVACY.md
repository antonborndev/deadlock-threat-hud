# Privacy and data flow

Threat HUD has no project-owned account system and no project-owned telemetry
endpoint. It does make the network requests required for its features.

## Network access

Bridge can communicate with:

- `api.deadlock-api.com` for public player statistics, ranks, hero data, lane
  matchup statistics, and the current match's delayed broadcast URL;
- Steam through Steamworks for local Steam context and player identity data;
- Valve relay hosts returned for the delayed broadcast stream.

Requests to Deadlock API can include Steam account IDs, hero IDs, and a match
ID. The broadcast parser receives the broadcast URL and processes player damage
events from that delayed stream.

Clicking a player's profile link opens Steam Community and Statlocker in the
default browser. The URLs contain the player's Steam ID and account ID,
respectively.

The Panorama mod communicates with Bridge through an unauthenticated local HTTP
service bound to `127.0.0.1:28741`. It is not bound to a LAN or public network
interface. Other software running as the same user can still access a loopback
service, so the API should not be treated as a secure storage boundary.

## Local files

Bridge stores local data in `%LOCALAPPDATA%\DeadlockThreatHud` by default.

- `player_reactions.db` stores user-created like/dislike notes.
- `match_history.db` stores match snapshots, including match IDs, player
  details, available stats and results.
- `module-settings.json` stores which HUD modules are enabled.
- `ThreatHudBridge.worker.log` stores diagnostic runtime messages.
- `steam_appid.txt` supplies the Deadlock application ID to Steamworks.
- `Runtime\BroadcastParser\` contains the hash-verified parser extracted from
  the single-file Bridge executable.

The worker log can contain account IDs, match IDs, local paths, API/relay
status, and a temporary broadcast URL. Do not publish it without reviewing and
redacting it first.

Bridge retains these local files after the VPK is uninstalled. You can delete
them manually while Bridge is closed.
