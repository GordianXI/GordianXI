# Parity Inventory

> One row for every feature of the retail client a player can use: windows and menus, text commands, activities and the PlayOnline services. Each row has a GordianXI status and the issue behind any gap, so what is missing is found by listing retail rather than by running into it. Release rules: [release-targets.md](../release-targets.md). Packets and event opcodes have their own registries ([network/packets.md](../network/packets.md), [events/opcodes.md](../events/opcodes.md)); a row here points at them rather than repeating them.

**Status: seeded 2026-12-13.** Only the gaps already filed as issues are listed below. The full pass that lists retail from the sources under [How rows are found](#how-rows-are-found) has not been made yet.

## Conventions

- **Feature**: the retail name as the menu, help text or command shows it.
- **Status**:
  - `done`: works start to finish as retail does it; cosmetic differences may still have `impact:cosmetic` issues.
  - `partial`: exists, but part of it is missing or plays wrong; the issue says what.
  - `missing`: not built. Every `missing` row has an `impact:missing` issue.
  - `n/a`: retail has it but GordianXI will not (the notes say why), or LandSandBoat cannot serve it.
- **Release**: the milestone of the issue that closes the gap (Alpha, Beta, 1.0).
- **Issue**: the open issue, or the PR that finished it.

## How rows are found

Each source below can be listed in full, so a pass over it finds every gap, not only those someone has noticed.

| Source | What it gives | Pass made |
|---|---|---|
| The main menu and every sub-menu, from the menu UI DATs ([ui/stock-ui.md](../ui/stock-ui.md)) | Every window and menu entry | No |
| Retail's text command list (the `/` commands the client knows) | Every command | No |
| The packet registry: `dropped` S2C and `not built` C2S rows that LandSandBoat can send or accept ([network/packets.md](../network/packets.md)) | The features behind unhandled packets | No |
| The event opcode registry: unimplemented opcodes and sub-cases ([events/opcodes.md](../events/opcodes.md)) | Event and cutscene features | No |
| LandSandBoat's content systems (fishing, digging, battlefields, Mog Garden...) | Activities the server supports | No |
| The config pages ([ui/stock-ui.md](../ui/stock-ui.md)) | Every retail setting and whether it takes effect | No |

## Windows and menus

| Feature | Status | Release | Issue | Notes |
|---|---|---|---|---|
| Delivery Box | missing | Alpha | #1153 | Mog House menu says "not available yet" |
| Gardening (Mog House) | missing | Beta | #1153 | |
| Bazaar (set prices, browse, buy) | missing | Beta | #1232 | |
| Linkshell: New Linkshell | missing | Beta | #1164 | |
| Wide Scan list window, map dots, tracking arrow | partial | Beta | #1031 | Prints a text list |
| Map window: nearby NPCs and players | partial | Beta | #1056 | |
| Network window | missing | Beta | #1143 | |
| Chocobo Circuit racing windows | missing | Beta | #95 | |
| Chat Filters: battle, spam, lot and System rows | partial | Alpha | #1195 | Other players' chat rows work |
| Auto-translate: Items and Key Items categories | partial | Beta | #1197 | |

## Text commands

| Command | Status | Release | Issue | Notes |
|---|---|---|---|---|
| `/follow` | missing | Beta | #1061 | Also a Phase 8 multi-boxing essential |
| `/away` | missing | Beta | #1095 | |

## Activities

| Activity | Status | Release | Issue | Notes |
|---|---|---|---|---|
| Fishing | missing | Beta | #1028 | `/fish` never gets a bite; no cast, fight or catch |
| Chocobo armour on raised chocobos | missing | Beta | #602 | |
| Coloured chocobos in raising and racing scenes | missing | Beta | #1133, #1259 | Event opcode 0x7E subs 3 and 6 |
| Ships: the remaining docks, ferries and airships | partial | Beta | #974 | |
| Damage numbers over the target | missing | Beta | #1242 | |

## PlayOnline and the retail service

| Feature | Status | Release | Issue | Notes |
|---|---|---|---|---|
| Friend list and presence | missing | Beta | #534 | |
| Messages (mail) and the new-mail notice | missing | Beta | #535 | |
| JP and EU installs | missing | Beta | #545 | |
| POL and FFXI patch updater | missing | Beta | #538 | Only writer allowed in the game folder (AGENTS.md prohibition 5) |
| LandSandBoat `xi_profile` service | missing | Beta | #364 | |
| Auction House range and remote access | missing | Beta | #449 | Research first |

## Keeping it current

- Add or change a row in the same PR that builds or finishes a feature, and when an `impact:missing` issue is opened.
- When a pass over a source is made, tick it in [How rows are found](#how-rows-are-found) with the date, and add a row for everything it lists, `done` ones included.
