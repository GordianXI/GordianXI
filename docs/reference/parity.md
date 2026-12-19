# Parity Inventory

> One row for every feature of the retail client a player can use: windows and menus, config settings, text commands, activities, events and the PlayOnline services. Each row has a GordianXI status and the issue behind any gap, so what is missing is found by listing retail rather than by running into it. Release rules: [release-targets.md](../release-targets.md). Packets and event opcodes have their own registries ([network/packets.md](../network/packets.md), [events/opcodes.md](../events/opcodes.md)); a row here names the ids and points at them rather than repeating them.

**Status: first full pass 2026-12-13.** 306 rows: 158 done, 62 partial, 75 missing, 11 n/a (recounted 2026-12-17; Porter Moogle and Gobbie Mystery Box moved to done 2026-12-19). Many `partial` activities run through the event VM with no doc, test or capture behind them; those say "unverified" and are listed under [Needs an in-game check](#needs-an-in-game-check).

## Conventions

- **Feature**: the retail name as the menu, help text or command shows it.
- **Status**:
  - `done`: works start to finish as retail does it; cosmetic differences may still have `impact:cosmetic` issues.
  - `partial`: exists, but part of it is missing, plays wrong or is unverified; the notes say which.
  - `missing`: not built. Every `missing` row has an `impact:missing` issue.
  - `n/a`: retail has it but GordianXI will not (the notes say why), or LandSandBoat cannot serve it.
- **Release**: the milestone of the issue that closes the gap (Alpha, Beta, 1.0).
- **Issue**: the open issue, or the issues and PRs that finished it.
- **Evidence**: where the status was read: a source file (under `src/Gordian.Engine/Ui/` unless the path says otherwise), a doc section, a registry row or a capture. `CCR` is `src/Gordian.Core/Network/ChatCommandRouter.cs`, `PAS` is `src/Gordian.Engine/Actions/PlayerActionService.cs`.

## How rows are found

Each source below can be listed in full, so a pass over it finds every gap, not only those someone has noticed.

| Source | What it gives | Pass made |
|---|---|---|
| The main menu and every sub-menu, from the menu DAT (ROM/119/51) buttons as `StockUiMenuEntries.cs` maps them ([ui/stock-ui.md](../ui/stock-ui.md)) | Every window and menu entry | 2026-12-13 |
| The client's own command help, `ROM/119/65.DAT` (133 entries with aliases), plus BG-Wiki's Macro and Emotes pages and the retail checks in [input/console-and-input.md](../input/console-and-input.md) for commands newer than the DAT | Every text command | 2026-12-13 (newer commands not confirmed on retail) |
| The packet registry: `dropped` / `decoded, unused` S2C and `not built` / `built, unused` C2S rows that LandSandBoat sends or accepts ([network/packets.md](../network/packets.md)) | The features behind unhandled packets | 2026-12-13 |
| The event opcode registry: opcodes and sub-cases that are not `runs`, with event counts ([events/opcodes.md](../events/opcodes.md), [events/opcode-usage.md](../events/opcode-usage.md)) | Event and cutscene features | 2026-12-13 |
| LandSandBoat's content systems (`src/map`, `scripts/`, `settings/default`) | Activities the server supports | 2026-12-13 |
| The config pages ([ui/stock-ui.md](../ui/stock-ui.md)) and who reads each `StockUiSettingKey` | Every retail setting and whether it takes effect | 2026-12-13 |

## Windows and menus

| Feature | Status | Release | Issue | Notes | Evidence |
|---|---|---|---|---|---|
| Main menu (Commands, two pages, page turn) | done | | | | `StockUiMenuEntries.cs` (`menuwind`, `socialme`); stock-ui.md "Menu input" |
| Status > Profile | partial | Beta | #1296 | Rank Points fill not drawn (points per rank not known) | stock-ui.md "Status window" Not done |
| Status > Job Levels / Master Levels | done | | | | `StockUiStatusPages.cs`; #487 |
| Status > Combat Skl. / Magic Skl. / Craft Skl. | done | | | | `StockUiMenuController.Status.cs`; #23 |
| Status > Currencies / Currencies 2 | done | | | | `StockUiStatusPages.cs`; #487, #1149 |
| Status > Unity (Unity Info, Ranking Info, Unity Lists) | done | | | | `StockUiProgression.cs`; #491, #94 |
| Status > Play Time | done | | | | `StockUiStatusPages.cs`; #487 |
| Status > Merit Points (Categories, Raise / Lower, Mode Switch) | done | | | | `StockUiProgression.cs`, `StockUiMenuEntries.cs` merit1/merit2/merit3; #491 |
| Status > Job Points (view, spend gifts) | done | | | | `StockUiProgression.cs`; #491 |
| Status > Alter Ego Points | done | | | | `StockUiStatusPages.cs`; #491 |
| Status window: level box / Merit box see-through | partial | 1.0 | #1214 | Cosmetic | issue |
| Equipment window | done | | | Slot / capsule colours open | `StockUiItems.cs`, `StockUiMenuController.Items.cs`; #352; #1171 (Beta, wrong) |
| Magic > White, Black, Songs, Ninjutsu, Summoning, Blue, Geomancy (incl. Options Auto / Manual sort) | done | | | Auto skips the "Sort list?" prompt; a newly learned spell's place is not checked (#1343, Beta) | `StockUiActionMenu.cs` CategoryKinds, `StockUiActionOrder.cs`; #240, #1174 |
| Magic > Trust (incl. Options Auto / Manual sort) | done | | | | `StockUiActionMenu.cs` TrustKind; #240, #476 |
| Magic > Blue Magic > Set Spells | done | | | Set spells' stat bonuses not shown | stock-ui.md "Blue Magic Set Spells window"; #363 |
| Magic / Abilities: AoE range guide, Magic Skills (`mgcskill`) window | missing | Beta | #1297 | Listed as not done. Ability charges (Ready, Quick Draw's shots, Stratagems) are done (#365), and so are the abilities with a list of their own (Quick Draw, Phantom Roll, Stratagems, dances, runes; #1340) | stock-ui.md "Magic and Abilities windows" Not done |
| Items window (use, drop, sort, item info, temporary items) | done | | | Temp items listed wrongly (#1212, Beta) | `StockUiMenuController.Items.cs`; #351, #1090 |
| Synthesis > Crystal Synthesis / History | done | | | Retail look gaps #1255 (1.0) | `StockUiSynthesis.cs`; #330 |
| Synthesis / Party / Gamepad greyed main-menu labels | done | Alpha | #24 | Never seen greyed in retail: no crystals, party leader / member / alliance / invited, mounted, resting, Mog House, engaged, in a battlefield; GordianXI greys none | stock-ui.md config section; #24 |
| Abilities > Job Abil. / Weapon Skl. / Ranged Atk. / Job Traits / Pet Command | done | | | | `StockUiActionMenu.cs`, `StockUiMenuEntries.cs` abimenu; #353 |
| Abilities > Mount | partial | Beta | #1249 | Mount list stays open; own log lines | `StockUiMenuController.Mounts.cs`; #87 |
| Party (not in party: Seek Party, Find Member, Request, View Request, Autogroup, Languages) | done | | | LSB ignores party requests (C2S 0x11C) | stock-ui.md "Party menu entries"; #489 |
| Party > Alarm Type | partial | Beta | #1291 | Stored and marked; no sound plays on invite | stock-ui.md "Party menu entries" Alarm Type |
| Party (member / leader: Member List, Distribution, Chg. Leader, Rmv. Member, Disband, Level Sync, Alliance Form / Dissolve) | done | | | Seek/Autogroup print extra lines (#1233, 1.0) | `StockUiMenuController.Party.cs`; #489, #397, #1077 |
| Party > Focus | partial | Beta | #1291 | Only toggles and prints; what focus targeting does is not built | stock-ui.md "Party menu entries" Focus (PROVISIONAL) |
| Party > Rearrange | missing | Beta | #1291 | "not available yet"; party keeps server order | `StockUiMenuEntries.cs` (Rearrange NotAvailable) |
| Trade (main menu) and trade windows | done | | | | stock-ui.md "Trade windows"; #486 |
| Search > Area / Name / Job / Allegiance / Race / Level / Rank / Linkshell / Linkshell 2 / Comment / Edit Comment | done | | | Area list retail diffs #1260 (1.0) | `StockUiMenuController.Search.cs`; #490, #1147 |
| Search > Friend | partial | Beta | #534 | Always greyed: no friend list | stock-ui.md "Search" (greyed) |
| Search > Ballista | partial | Beta | — | Always greyed; Ballista areas not tracked. LSB does not run Ballista, so greyed is right there; check on retail only | `StockUiMenuController.Search.cs` greyed set |
| Search > Master Level / Requesting / Monipulators / Unity | missing | Beta | #1292 | "not available yet"; LSB has no Unity filter | `StockUiMenuEntries.cs` NotAvailable; `StockUiMenuController.Search.cs:321` |
| Search results window, `/sea` | done | | | | stock-ui.md "Search"; #495, #643 |
| Linkshell > item list, Set as No. 1 / 2, Drop, Unequip, Create Pearl, Link List, To Sack / To Pearl, Kick | done | | | | stock-ui.md "Linkshell"; #490, #803, #1148 |
| Linkshell > New Linkshell (name a new shell) | missing | Alpha | #1164 | `link1` / `link11` | stock-ui.md "Linkshell" Not done |
| Linkshell > Dispose (`link14`) | missing | Beta | #1293 | Window in DAT, not wired | stock-ui.md "Linkshell" Not done |
| Region Info > Conquest | partial | Beta | #1295 | Another region's Regional Influence words empty | stock-ui.md "Missions, Quests and Region Info" Not done |
| Region Info > Besieged / Campaign / Colonization | done | | | | `StockUiRegionInfo.cs`; #492 |
| Map (zone map, Change Map) | done | | | | `StockUiMenuController.Map.cs`; #23 |
| Map > Markers | done | | | | `StockUiMapMarkers.cs`; #1029 |
| Map > Wide Scan (list window, map dots, tracking arrow) | partial | Beta | #1031 | Prints a text list | issue |
| Map: nearby NPCs and players on town maps | partial | Beta | #1056 | | stock-ui.md "Map window" Not done |
| Map in Mog House reads "Mog House" (opens moogle menu) | done | | | | stock-ui.md "Mog House menus"; #93 |
| Missions (Nations, Zilart, Promathia, Aht Urhgan, Altana, Adoulin, Add-ons) | done | | | | `StockUiQuestLog.cs`; #488 |
| Quests (Current / Completed by area) | done | | | | `StockUiQuestLog.cs`; #488 |
| Quests > Records of Eminence (Current, Objective List, accept / remove) | done | | | | `StockUiRecordsOfEminence.cs`; #493 |
| Quests > Vana'Bout | n/a | | | Greyed in retail too; no packet known | `StockUiRecordsOfEminence.cs` summary |
| Key Items | done | | | | `StockUiKeyItems.cs`; #91 |
| View House (Mog Safe 1/2, Storage, Locker, Satchel, Sack, Case, Wardrobe 1-8; move items) | done | | | Locker area rule unverified; #1200 (1.0) | stock-ui.md "View House window"; #23, #1150 |
| Bazaar (main menu; set prices, browse, buy; Check > View Wares) | missing | Beta | #1232 | "not available yet" | `StockUiMenuEntries.cs` (Bazaar NotAvailable); `StockUiMenuController.Check.cs:71` |
| Macros > Edit Macro (books, palette, editor) | done | | | Label colours #1188, #1189 (1.0) | stock-ui.md "Macro windows"; #339 |
| Macros > Edit Equip. Set | done | | | | `StockUiEquipSets.cs`; #92 |
| Config (list of pages) | done | | | See Config settings table | `StockUiConfigPages.cs`; stock-ui.md chunk 4c |
| Help Desk | missing | Beta | #1290 | "this window is not available yet" | `StockUiMenuEntries.cs` (Help Desk NotAvailable) |
| Communication > Friend List > To List / Online Stat. | partial | Beta | #534 | Empty states only; Online Stat. sends nothing | stock-ui.md "Communication" |
| Communication > Friend List > Messages; person's Send Message | missing | Beta | #535 | Empty list; Send Message not available | stock-ui.md "Communication", "Party menu entries" scoption |
| Communication > Emote List | partial | Beta | #1294 | No item / unlock emotes (/aim, /bell, /dance1-4, job emote), icons or help lines | stock-ui.md "Communication" Not done |
| Current Time | done | | | | `StockUiMenuEntries.cs` (CurrentTime) |
| Shut Down | done | | | | `StockUiMenuEntries.cs`; #270 |
| Log Out | done | | | | `StockUiMenuEntries.cs` (LogOut) |
| Help bar "Help" caption; Network window (top right) | missing | Beta | #1143 | | issue |
| Mog House moogle > Storage | done | | | | `StockUiMenuController.MogHouse.cs`; #93 |
| Mog House moogle > Delivery Box | done | | | Receive and Send, and Send from a town's delivery NPCs | `StockUiMenuController.Delivery.cs`; stock-ui.md "Delivery Box"; #1153 |
| Mog House moogle > Change Jobs | done | | | | `StockUiMenuController.JobChange.cs`; stock-ui.md "Change Jobs"; #1284 |
| Mog House moogle > Gardening | missing | Beta | #1289 | To split from #1153 (Alpha keeps the Delivery Box); planting packets C2S 0x0FC-0x0FF | `StockUiMenuController.MogHouse.cs:231` |
| Mog House moogle > Layout (place, rearrange, remove, mannequin Equip) | partial | Beta | #1151 | Ceiling beams and a lantern cover the view in the Bastok room; your name plate stays up | stock-ui.md "Mog House menus"; #93, #509 |
| Mog House moogle > Open Mog House / Remodel | done | | | | `StockUiMenuController.MogHouse.cs` (OpenHouse, Remodel) |
| Mog House exit menu, incl. Change floors and Mog Garden | done | | | Mog Garden content itself is not this pass. Retail's menu without the exit quest, outside the home nation and on a visit not checked: #1345 | `MogHouseExitMenu.cs`; #354, #509 |
| Away-from-home moogle (`mogext`: Storage, Delivery Box, Change Jobs) | done | | | | `StockUiMenuEntries.cs` AwayMoogleMenu; #1153, #1284 |
| Chat mode list (Say, Tell, Party, Linkshell, Linkshell 2, Unity, Shout) | done | | | Tab name beside input #1267 (1.0) | `StockUiMenuEntries.cs` chatctrl |

## Config settings

"Missing" here means the page shows and saves the setting, but nothing in the client reads it.

| Feature | Status | Release | Issue | Notes | Evidence |
|---|---|---|---|---|---|
| Gameplay: Auto-target during battle | done | | | C2S 0x0DC AutoTargetOff | `PlayerActionService.cs` (AutoTarget) |
| Gameplay: Sound Effects Volume / Music Volume | done | | | | `src/Gordian.App/Audio/GameAudioService.cs`, `VolumeMix.cs` |
| Gameplay: Gamma Adjustment R / G / B | missing | Beta | #1288 | Stored only, nothing reads it | `StockUiSettings.cs` only |
| Gameplay: Inventory Sort / Inventory Type | done | | | | `StockUiMenuController.Items.cs:644,663` |
| Windows (Shared): Log Window Multi-window | partial | Beta | #1257 | Vertical anchoring wrong | `src/Gordian.App/Graphics/StockUiHud.cs` |
| Windows (Shared): Timestamp | done | | | | `StockUiHud.cs` |
| Windows (Shared): Window Type | done | | | | `StockUiMenuController.cs`, `StockUiLayout` |
| Windows (Shared): Window Effect | done | | | | `StockUiWindowEffect.cs`; #698 |
| Windows (Window 1 / 2): Reactive sizing, Max / Min lines, Width, Resize Time | done | | | Log a line taller #1207 (1.0) | `StockUiHud.cs`; #48 |
| Chat Filters: Say, Shout, Yell, Emotes, Assist, Tell (note), Party, LS, LS2, Unity | done | | | Hold stored, no effect, as in retail (idle, busy and scrolled-back log, #24) | stock-ui.md chunk 4c; #24, #1145 |
| Chat Filters: battle rows | partial | Beta | #1366 | Every battle message up to 695 sorted into its row as read on retail; pets and claims too. Messages from 696 up, and eight below, not read: they always print | stock-ui.md chunk 4c; `StockUiBattleFilter.cs` |
| Chat Filters: lot, campaign, job emote, alter ego and System Lv. rows | partial | Beta | #1366 | Alter ego and System Lv. 1 match retail; lot and job emote do nothing in the retail client either. Campaign data and the Lv. 3 countdowns not captured, no effect; GordianXI doesn't print Lv. 2's bazaar visitor lines | stock-ui.md chunk 4c |
| Chat Filters: "deemed spam" rows | partial | Beta | #1364 | Sent to server, hide nothing: retail's rule is unknown | stock-ui.md chunk 4c |
| Font Colors (Chat, For Self, For Others, System, Default, R/G/B editor) | done | | | | stock-ui.md "Font Colors"; #53, #20 |
| Log (Window 1 / 2 routing, Default) | done | | | | stock-ui.md "Log and Effects pages"; #49 |
| Effects (18 battle-effect filters, screen shaking) | missing | Beta | #1288 | Stored only, nothing reads it | stock-ui.md "Log and Effects pages" ("Stored only"); `StockUiMenuController.cs:2243` |
| Misc.: On-screen damage display (Log / Both / Screen) | partial | Beta | #1242 | Log works; no on-screen numbers | `StockUiSettings.cs` only |
| Misc.: Character Information Show / Hide | done | | | /anon flag | `PlayerActionService.cs` (CharacterInfoHidden) |
| Misc.: Shadows | done | | | | `src/Gordian.App/Graphics/EntityRenderer.Shadow.cs` |
| Misc.: Weather Effects | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Misc.: Character Models Displayed | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Misc.: Icon Type | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Misc.: PC Armor Display (Normal / Static) | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Misc. 2: Clipping Plane | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Misc. 2: Footstep Effects | done | | | | `src/Gordian.App/Graphics/VeldridViewportControl.cs:1284` |
| Misc. 2: Animation Frame Rate | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Misc. 2: Keyboard Size | done | | | | `StockUiMenuController.Keyboard.cs` |
| Misc. 2: Background Aspect Ratio | missing | Beta | #1288 | Stored only; range unknown | `StockUiSettings.cs` only |
| Misc. 2: Key Assignment (Movement, Commands, Default) | done | | | | stock-ui.md "Keyboard key assignment"; #337 |
| Misc. 2: Macro Palette Size / Position | done | | | | `StockUiHud.cs:871-873` |
| Misc. 3: Weapon Effect | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Misc. 3: Style Lock (Normal / Static) | done | | | | `PlayerActionService.cs`; #386 |
| Misc. 3: Area Display | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Misc. 3: Target Expressions | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Misc. 3: Status Icons: Party Icon Display | done | | | | `StockUiMenuController.cs` (PartyIconDisplay) |
| Misc. 3: Status Icons: Timer Display | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Misc. 3: Furniture Camera Collision | done | | | | `src/Gordian.Engine/Sessions/CharacterSession.MogHouse.cs` |
| Misc. 4: Software Keyboard | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Misc. 4: Term Filter | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Mouse/Cam.: Mouse Control (Type 1 / 2) | done | | | Retail (the maintainer, 2026-12-17): the held left button moves the character in Full and Compact 1 and turns the camera in Compact 2; a click opens the command menu with no target. The hold time, the dead zone and when a click counts match retail in the maintainer's side-by-side check, 2026-12-17 (the numbers by feel, not measured). The point each type measures from is PROVISIONAL | `MouseCameraOptions.cs`, `PlayerLocomotionController.cs`; console-and-input.md; #1285, #1375 |
| Mouse/Cam.: Screen Edge Panning | done | | | Built from retail's help line and manual; edge width and speed are PROVISIONAL (passed an in-game round of GordianXI, 2026-12-16, never compared with retail) | `MouseCameraOptions.cs`; console-and-input.md; #1285 |
| Mouse/Cam.: Camera View (Normal / Chase Cam) | done | | | Measured on retail; its slow swing when running straight back is not reproduced | `PlayerLocomotionController.cs`; console-and-input.md; #1285 |
| Mouse/Cam.: Third- / First-Person Camera X / Y Axis | done | | | | `CameraInversion.cs`; #672, #1146 |
| Global: Chat Language Filter | missing | Beta | #1288 | Stored only; what it hides not captured | stock-ui.md chunk 4c; `StockUiSettings.cs` |
| Global: Idle time until auto-disconnect | missing | Beta | #1288 | Stored only | `StockUiSettings.cs` only |
| Gamepad (key assignment) | done | | | Retail starts an external program; GordianXI has its own list | stock-ui.md "Gamepad key assignment"; #21 |
| Retail config defaults | done | Alpha | #24 | Checked against captures (#1146) | issue; stock-ui.md chunk 4c |

## Text commands

A verb the command router does not know prints nothing, as retail does for an unknown command, so a missing command is silently ignored today. GordianXI-only commands (`/cancel`, `/screenshot`, `/lot`, `/pass`, `/homepoint`, `/importretail`, the debug commands and others) are not listed.

| Command | Status | Release | Issue | Notes | Evidence |
|---|---|---|---|---|---|
| `/say`, `/s` | done | | | | CCR:269 |
| `/shout`, `/sh` | done | | | | CCR:271 |
| `/yell`, `/y` | done | | | | CCR:272 |
| `/tell`, `/t` | done | | | GordianXI also takes `/w` | CCR:268 `ParseTell` |
| `/party`, `/p` | done | | | | CCR:270 |
| `/linkshell`, `/l` (`/l1`) | done | | | | CCR:273 |
| `/linkshell2`, `/l2` | done | | | | CCR:274 |
| `/unity`, `/u` | done | | | | CCR:275 |
| `/assistj`, `/assiste` | done | | | | CCR:276-277 |
| `/emote`, `/em` (free text) | done | | #1018, #1019 (closed) | | CCR:318 `ParseEmote`; docs/network/session-and-packets.md |
| `/echo` | done | | | | CCR:278 |
| `/chatmode`, `/cm` | done | | | | StockUiChat.cs `TryChatModeCommand` |
| `/servmes`, `/smes` | done | | #1286 | | CCR:414; PAS `ServerMessage` |
| `/search`, `/sea` | done | | #495, #578 (closed) | Opens the results window and prints retail's count lines | CCR:354; docs/ui/stock-ui.md (`/sea`) |
| `/blacklist`, `/blist` | partial | | #1335 | add / delete work and print retail's result line from the S2C 0x042 answer (#1349); with no subcommand or `list` retail opens a Blacklist window, GordianXI prints a line | CCR:365; PAS `BlacklistAsync` |
| `/itemsearch` | done | | | C2S 0x02C, answer 0x049 | CCR:355; PAS `ItemSearchAsync` |
| `/seacom`, `/sc`; `/seacomup`, `/scu` | missing | Beta | #1305 | Search comment saved from the macro palette and written to the search comment | not in CCR |
| `/friendlist`, `/flist` | missing | Beta | #1302 | Main menu Friend List exists (`flistmai`); no command | not in CCR; docs/ui/stock-ui.md (Communication) |
| `/befriend` | missing | Beta | #534 | PlayOnline friend request; needs the friend list service | not in CCR |
| `/away` | missing | Beta | #1095 | | not in CCR |
| `/online`, `/hide` (`/invisible`) | missing | Beta | #1095 | Same Friend List online status as `/away`; extend #1095 | not in CCR (Online Stat. menu only keeps the pick, docs/ui/stock-ui.md) |
| `/anon` | done | | | C2S 0x0DC `AnonymityFlg` | CCR:362; docs/reference/entity-flags.md |
| `/mentor` | done | | #557 | | CCR:359 |
| `/invite on\|off`, `/inv` (Seek Party) | done | | #1286 | `/invite Name` does nothing, as retail | CCR:292; docs/input/console-and-input.md |
| `/autogroup`, `/ag` | missing | Beta | #1302 | Party menu's Autogroup exists (#1233 for its lines); no command | not in CCR |
| `/join` | done | | | GordianXI also `/accept` | CCR:281 |
| `/decline` | done | | | GordianXI also `/refuse` | CCR:282 |
| `/partycmd`, `/pcmd` `add\|leave\|kick\|breakup\|leader` | done | | #1286 | GordianXI also takes `/leave`, `/kick`, `/disband` | CCR:296 `ParsePartyCmd` |
| `/alliancecmd`, `/acmd` `add\|leave\|kick\|breakup\|leader` | done | | #1286 | Prints GordianXI's own confirmation lines ("Invited X's party to the alliance.", "Left the alliance."...); retail's lines not compared | CCR:386; PAS.Macros.cs:272-295 |
| `/nominate`, `/propose` | done | | | | CCR:349 |
| `/vote` | done | | | | CCR:350 |
| `/random` | done | | #1065 (closed) | | CCR:348 |
| `/clock` | done | | #1062, #1173 (closed) | Moon range names partly PROVISIONAL | CCR:368; docs/input/console-and-input.md |
| `/playtime`, `/playlog` | missing | Beta | #1303 | | not in CCR |
| `/ver` | missing | Beta | #1303 | | not in CCR |
| `/?` (command help) | partial | 1.0 | #1303 | GordianXI's `/?` lists its own commands (`/commands`); retail's prints the help text from ROM/119/65 | CCR:416 |
| `/logout` | done | | | on/off/toggle | CCR:345 |
| `/shutdown` | done | | | | CCR:346 |
| `/attack`, `/a` | done | | #1306 | `on` / `off` subcommands; no argument toggles | CCR `ParseAttack`; docs/input/console-and-input.md |
| `/attackoff` | done | | | GordianXI also `/aoff`, `/disengage` | CCR:293 |
| `/target`, `/ta` | done | | | | CCR:332 |
| `/targetnpc` | done | | | | CCR:374 |
| `/targetbnpc` | done | | | | CCR:375 |
| `/targetpc` | missing | Beta | #1301 | Nearest PC | not in CCR |
| `/lockon` | done | | #1015 (closed), #1086 | GordianXI adds `/lockon auto` | CCR:295; PAS `ToggleLockOn` |
| `/assist`, `/as` | done | | | | CCR:302 |
| `/follow` | missing | Beta | #1061 | | not in CCR |
| `/automove` | missing | Beta | #1301 | Keeps running in the current direction | not in CCR |
| `/magic`, `/ma` | done | | | GordianXI also `/cast` | CCR:296 |
| `/ninjutsu`, `/nin` | done | | #1286 | As `/magic`, ninjutsu only | CCR:304 |
| `/song`, `/so` | done | | #1286 | As `/magic`, songs only | CCR:305 |
| `/weaponskill`, `/ws` | done | | | | CCR:297 |
| `/jobability`, `/ja` | done | | | | CCR:298 |
| `/pet` | done | | | Pet commands, blood pacts, Ready by name | CCR:300 |
| `/bstpet` | missing | Beta | #1304 | BST Ready / pet command by slot number | not in CCR |
| `/monsterskill`, `/ms` | done | | | Monstrosity | CCR:313 |
| `/range`, `/ra`, `/shoot`, `/throw` | done | | #1286 | | CCR:310 |
| `/check`, `/c` | done | | #1177 (closed), #1286, #1348 | Prints retail's rating ("seems tough"), never the level (#1348) | CCR:301; `CombatLogFormatter.FormatCheck` |
| `/item` | done | | #1089 (closed) | | CCR:401 |
| `/equip` | done | | | GordianXI also `/eq` | CCR:402 |
| `/equipset` | done | | | | CCR:398 |
| `/lockstyle` | done | | | | CCR:396 |
| `/lockstyleset` | done | | | | CCR:397 |
| `/displayhead` | missing | Beta | #1304 | Show or hide headgear | not in CCR |
| `/heal` | done | | | | CCR:342 |
| `/sit` | done | | | | CCR:343 |
| `/sitchair [n]` | done | | | Plain and numbered chairs | CCR:344; PAS `SitChairAsync` |
| `/help`, `/h` | done | | #1064 (closed), #1286 | Call for help, as retail; GordianXI also `/callforhelp`, `/cfh` | CCR:321 |
| `/fish` | partial | Beta | #1028 | Casts (0x01A); never gets a bite, no mini-game | CCR:305; PAS `FishAsync` |
| `/dig` | partial | Beta | #1249 | Works; prints GordianXI's own lines | CCR:307 |
| `/mount`, `/dismount` | partial | Beta | #1249 | Works; prints GordianXI's own lines | CCR:308-309 |
| `/refa`, `/returnfaith` | done | | | GordianXI also `/retr`, `/returntrust` | CCR:317 |
| `/emotefaith` | missing | Beta | #1304 | Trust emote ids are decoded, not used | not in CCR; docs/network/session-and-packets.md |
| `/ignorepet` | missing | Beta | #1304 | Retail takes it (even while KO'd, #843 notes) | not in CCR |
| `/jobmasterdisp` | done | | | | CCR:358 |
| `/blockaid` | done | | | | CCR:310 |
| `/autotarget` | done | | #1062 (closed) | | CCR:365 |
| `/recast` | done | | | | CCR:373 |
| `/macro book\|set` | done | | | | CCR:371; PAS.Macros.cs |
| `/wait` | done | | #1082 (closed) | No 0.42 s tick (docs/ui/macros.md) | CCR:372; MacroRunner.cs |
| `/lastsynth` | done | | #1157 (closed) | | CCR:376 |
| `/sprint` | done | | | Sent (0x01A); LSB does nothing with it | CCR:306 |
| `/quarry`, `/scout`, `/targetopp` | n/a | | | Ballista / Brenner only; LandSandBoat does not run Ballista | not in CCR |
| `/volunteer`, `/vol` | n/a | | | Volunteer staff only | not in CCR |
| `/makelinkshell`, `/breaklinkshell` | missing | Beta | #1299 | | not in CCR |
| `/lsmes`, `/linkshellmes` | missing | Beta | #1299 | View / set / clear the linkshell message (C2S 0x0E2, fixed in #97) | not in CCR |
| `/keyitem`, `/quest`, `/mission`, `/map`, `/regionmap` (`/rmap`), `/besiegemap` (`/bmap`), `/supportdesk` (`/sd`, `/helpdesk`) | missing | Beta | #1302 | Menu-opening commands; the windows exist from the main menu (#23) except Help Desk | not in CCR |
| `/bank`, `/storage`, `/locker`, `/layout`, `/garden`, `/mailbox` (`/deliverybox`) | missing | Beta | #1302 | Mog House menu commands; their windows exist but for Gardening (#1289) | not in CCR |
| `/names` | missing | Beta | #1303 | Name display on/off | not in CCR (`names` appears only in comments) |
| `/localsettings shadows\|charanum\|distance\|footeffect` | missing | Beta | #1303 | | not in CCR |
| Emotes with text / motion subcommands: `/point`, `/bow`, `/salute`, `/kneel`, `/laugh`, `/cry`, `/no`, `/yes`, `/wave`, `/goodbye` (`/farewell`), `/welcome`, `/joy`, `/cheer`, `/clap`, `/praise`, `/smile`, `/poke`, `/slap`, `/stagger`, `/sigh`, `/comfort`, `/surprised`, `/amazed`, `/stare`, `/blush`, `/angry`, `/disgusted`, `/muted`, `/doze`, `/panic`, `/grin`, `/dance`, `/think`, `/fume`, `/doubt`, `/sulk`, `/psych`, `/huh`, `/shocked`, `/hurray`, `/toss` | done | | #178 (closed) | `[target] [motion\|text\|both]`; seated variants not checked | CCR `TryGetEmote` (~983); docs/network/session-and-packets.md |
| `/dance1`-`/dance4`, `/jobemote <job>`, `/bell [note]` | done | | | | CCR `TryGetEmote`, `ParseJobEmote`, `ParseBell` |
| `/jump` (emote) | done | | | Sends C2S 0x11D; prints "Jumped." (retail's line not compared) | CCR:304; PAS `JumpAsync` |
| `/nod` (alias of `/yes`), `/upset` (alias of `/disgusted`) | done | | #1286 | | CCR `TryGetEmote` |
| `/aim` | missing | Beta | #1304 | `EmoteId.Aim` exists, not routed | docs/reference/enums.md; CCR comment ~978 |
| `/bellsw` | missing | Beta | #1304 | BG-Wiki lists it as the bell's mute switch (not in ROM/119/65) | not in CCR |

## Activities

"LSB:" in Notes says how far LandSandBoat implements the system.

| Activity | Status | Release | Issue | Notes | Evidence |
|---|---|---|---|---|---|
| Job change (Mog House moogle, Nomad Moogle) | done | | | Main and support job from either moogle, only to a job the server accepts | `StockUiMenuController.JobChange.cs`; `ProgressionPacketModule.SendMyRoomJobChangeAsync`; packets.md C2S 0x100; stock-ui.md "Change Jobs"; #1284 |
| Mog House layout, remodel, Open Mog, visiting | partial | Beta | #1151 | Layout view in the Bastok room (above) | stock-ui.md Layout flow, "Second-floor wall slots", "Statues"; event opcode 0xC2 runs; #93, #509 |
| Mog Garden | partial | Beta | - | Entry from the Mog House exit menu (mode 127) is built; the garden's NPCs run on the event VM. Unverified. LSB: minimal (zone with Green Thumb Moogle, Mog Dinghy, Porter Moogle; `mog_garden.lua` 36 lines with TODOs) | `MogHouseExitMenu.AreaOptions`, `MogHouseRooms.OffersMogGarden` |
| Porter Moogle (storage slips) | done | | #1427 | Verified on LSB 2026-12-18: storing, retrieving and Confirm storable items work. Event opcode 0x7A is stepped with no visible effect. LSB: implemented (`porter_moogle.lua`) | NPC trade window #486 (packets.md C2S 0x036); in-game check #1427 |
| Auction House | done | | #90 | Range and remote access are their own parity row (#449, Beta) | #90, #944-#948, #464 closed; packets.md S2C 0x04C / C2S 0x04E |
| Synthesis and desynthesis | done | | #330 | Cosmetic left: #1255, #1258, #1159, #1179 | #112, #315, #330, #1156-#1158, #1160 closed; packets.md C2S 0x096, S2C 0x06F / 0x070 / 0x030 |
| Guild shops, recipe lists, guild points | done | | #405 | Guild points turn-in runs on the event VM; contract and turn-in verified on LSB 2026-12-18 | #330, #405, #1010 closed; packets.md C2S 0x058 / 0x0AA-0x0AD; in-game check #1427 |
| HELM gathering (logging, mining, harvesting, excavation) | partial | Beta | #1308 | Trade, event and item verified on LSB 2026-12-18 (generic path); the gathering motion LSB sends as a player emote (S2C 0x05A ids 40-42: `xi.emote.LOGGING` / `EXCAVATION` / `HARVESTING`) plays nothing: `EmoteMotion.PlayerMotion` falls to the event slot, which has no clip. LSB: implemented (`hobbies/helm`) | schedulers-and-motions.md emote table row "39-45 ... nothing plays" and "Not done"; enums.md 40-42; #475 closed (name plates) |
| Fishing | missing | Beta | #1028 | No cast, bite check (C2S 0x110 never sent), fight or catch. LSB: implemented but off by default (`FISHING_ENABLE = false`) | packets.md S2C 0x115 `decoded, unused`, C2S 0x110 `built, unused` |
| Fishing contests and ranking boards | missing | Beta | #1311 | Event opcode 0xB3 stepped (14 events); S2C 0x04D kind 2 decoded and logged only. LSB: implemented (`fishingcontest.cpp`, `AUTO_FISHING_CONTEST = true`) | opcodes.md 0xB3; packets.md S2C 0x04D |
| Clamming (Bibiki Bay) | partial | Beta | - | Event menus only; unverified. LSB: implemented (`hobbies/clamming`) | none in GordianXI |
| Chocobo rental and riding | done | | #1034 | Retail capture of the rental scene and arrival | #1034 closed; captures `pr1131-rental-chocobo-*`; opcode 0x7E subs 0-2, 5, 7, 8 run |
| Chocobo digging | done | | #437 | Cosmetic: #1246 (splash); flaky test #1264 | packets.md S2C 0x02F, C2S 0x063; #437 closed |
| Chocobo raising | partial | Beta | #1133, #1259, #1132 | Coloured chocobo (0x7E subs 3 / 6) not drawn, stable scenes film from under the floor (#1132, wrong). LSB: implemented (`hobbies/chocobo_raising`) | #1009, #1042 closed (Zopago name / sex) |
| Chocobo Circuit racing | missing | Beta | #95 | S2C 0x069 / 0x074 dropped, 0x073 unused, C2S 0x09B unused, opcode 0xBF stepped. LSB: implemented (`hobbies/chocobo_racing`, Chocobo_Circuit NPCs) | packets.md rows; opcodes.md 0xBF |
| Chocobo riding game (quest "Full Speed Ahead") | partial | Beta | #1309 | LSB puts a countdown up with `player:countdown()` (S2C 0x075), which is dropped; unverified otherwise | LSB `quests/full_speed_ahead.lua` |
| Mounts | partial | Beta | #1249 | Mount commands print our own log lines and the list stays open (#1249, wrong); cosmetic #1247, #1248, #1250 | #87, #499, #768 closed; packets.md S2C 0x0AE |
| Trusts | done | | #476 | Cosmetic #1253 | #240, #373, #476, #757, #793, #1067 closed; session-and-packets.md Trust release |
| Level Sync and level restrictions | done | | - | Party menu Level Sync, name plate and party marks; restrictions are server-side (status and level from S2C 0x061 / 0x067) | `StockUiPartyWindow` LevelSyncTarget, `StockUiNamePlates` LevelSyncNameFlag; stock-ui.md Party menu |
| Merit points | done | | #491 | | #487, #491 closed; captures `Merits_*.png`; packets.md S2C 0x08C, C2S 0x0BE |
| Job points | done | | #491 | | packets.md S2C 0x08D, C2S 0x0BF / 0x0C0 |
| Master Levels | partial | Beta | #654 | Status window shows them; EP at the cap and on death is a research spike | #487 closed; #654 |
| Alter Ego points (Trust upgrades) | done | | #491 | LSB accepts C2S 0x0C1 but applies no upgrade | packets.md S2C 0x08E, C2S 0x0C1 |
| Records of Eminence | done | | #493 | | #493, #817 closed; captures `RoE_*.png`; packets.md S2C 0x111 / 0x112, C2S 0x10C / 0x10D |
| Unity (menus, chat, ranking, Unity warp) | done | | #94 | Cosmetic #1267; the warp and Unity NMs run on the event VM | #65, #94, #491 closed; packets.md S2C 0x110, C2S 0x116-0x118 |
| Sparks, Unity accolade and similar exchange shops | partial | Beta | #1316 | Event menus; the item information window they open is event opcode 0xCC (stepped). A Sparks exchange verified on LSB 2026-12-18, same as retail: the item window shows and the event ends cleanly. Unity accolade exchanges unverified. LSB: implemented (`sparkshop.lua`) | opcodes.md 0xCC; in-game check #1427 |
| Gobbie Mystery Box | done | | #1427 | Event and trade driven; a dial draw verified on LSB 2026-12-18, same menus as retail. LSB: implemented (`gobbie_mystery_box.lua`, daily tally on; needs a character older than 45 days) | in-game check #1427 |
| Magian trials | partial | Beta | - | Event menus with item windows (0xCC); unverified. LSB: implemented (`magian.lua`) | augment text for Magian items in stock-ui.md |
| Home Points | done | | #103 | Cosmetic #1240 | #103, #533, #709, #750 closed; capture `Home point teleport fade ...mp4`; `HomePoints` table, opcode 0xD4 |
| Survival Guides | done | | #479 | | #479 closed; `SurvivalGuides` table, `EventMap`; capture `Survival guide teleport fade ...mp4` |
| Waypoints (Adoulin) | partial | Beta | #512 | Model look differs (#512, cosmetic); the travel list and warp are unverified (`EventMap` lists home point and survival guide kinds only). LSB: implemented (`waypoint.lua`) | `ProgressionState.HasWaypoint`; captures `Waypoint_Retail_*` |
| Geomagnetic Fonts, Eschan Portals, Ethereal Ingresses | partial | Beta | - | Event driven; unverified. LSB: `geomagnetic_fount.lua`, portal NPCs only (no Geas Fete content) | `ProgressionState` teleport masks (Eschan portal bit) |
| Outpost warps, Maws, Proto-Waypoints, teleport NPCs | partial | Beta | - | Event driven. Outpost warps verified on LSB 2026-12-18 (paying gil, same menus and landing spot as retail); Maws, Proto-Waypoints and teleport NPCs unverified. LSB: implemented (`teleports.lua`, `maws.lua`) | S2C 0x063 type 0x06 masks decoded (session-and-packets.md); in-game check #1427 |
| Ships and ferries (Selbina, Mhaura, Norg, Whitegate / Nashmau, Silver Sea) | partial | Beta | #974 | Ship zones and routes play; the other docks' vessels are not drawn and have no paths; Bibiki gangway open outside boarding (#1193, wrong) | #434, #457, #587 closed; captures `457-*`, `587-*` |
| Airships | partial | Beta | #974 | Ship 0, 1, 2, 5, 6 and the field airships have no model mapped | #256, #338 closed; #974 |
| Manaclipper and Phanauet barge | done | | #974 | Paths fitted to video for part of the routes only (PROVISIONAL per #974) | #587 closed; captures `Manaclipper_Retail_*`, `Phanauet_Channel_*` |
| Field Manuals and Grounds Tomes | partial | Beta | #1092 | Regimes and field support play (#953); the Field Manual's name is missing from the target box (#1092, wrong) | #953 closed; capture `814-field-manual-elite-list-key-items.png`; opcodes 0x73 / 0xAD sub 0 |
| Treasure caskets | done | | #707 | | #582, #707 closed; entities-and-animation.md "Treasure caskets and the state bits" (passed in game) |
| Treasure chests and coffers (keys, lockpicks) | partial | Beta | #1421 | Opening with a key and with thief's tools verified on LSB 2026-12-18 (kneel, open glow, gil paid); the gil line has no player name (#1421). LSB: implemented (`treasure.lua`) | name plate rule in `NamePlateStyle`; in-game check #1427 |
| Conquest (Region Info, `/cq`, signets, overseers) | partial | Alpha | - | Region Info Conquest page and `/cq` done; overseer menus run on the event VM. Signet, the conquest point shop and outpost warps verified on LSB 2026-12-18; supply runs unverified (no nation owns a region on local LSB, so none is offered) | #99, #488 closed; packets.md S2C 0x05E, C2S 0x05A; in-game check #1427 |
| Besieged | partial | Beta | - | Region Info Besieged map done (#492); Imperial Standing shop and Runic Portal unverified. LSB: no Besieged battles ("Read this from the Besieged state once it exists"); shops and maps only | #492 closed |
| Campaign | partial | Beta | - | Region Info Campaign map done (#492); LSB never sends S2C 0x071 mode 2 and has no Campaign battles (TODOs in `campaign.lua`) | #492 closed; capture `Campaign page with Allied Notes, no 0x071.png` |
| Colonization Reives | partial | Beta | - | Colonization map done (#492); reive obstacles and progress unverified. LSB: implemented (`colonization_reives.lua`) | packets.md S2C 0x071 mode 3 |
| Domain Invasion | partial | Beta | #1309 | LSB fences the area with `objectiveUtility` (S2C 0x075), dropped. LSB: minimal (20 lines) | LSB `domain_invasion.lua` |
| Garrison | partial | Beta | - | Unverified. LSB: implemented (`garrison.lua`, `ENABLE_GARRISON = true`) | garrison flag in entity-flags.md |
| Battlefields (BCNM, KSNM, mission and avatar fights, ENM) | partial | Beta | #1309, #1310 | Entry and exit scenes play (warp packages 5013 / 5014, Cloister of Gales cs 32003 captured); the time-remaining display (S2C 0x075) is dropped. A BCNM entry and Run away verified on LSB 2026-12-18 (Waughroon Shrine) with no 0xA7 stall; the win scene is unverified | opcodes.md 0x62 warps; capture `206-cloister-of-gales-cs32003-*`; `SchedulerPlaybackTests.BattlefieldWarps_CarryTheirColourCommands`; in-game check #1427 |
| Dynamis | partial | Beta | #1309, #1310 | LSB runs Dynamis as a battlefield (timer packet) and XiEvents names 0xA7 for its entry NPCs. Unverified. LSB: implemented (`dynamis.lua`) | Dynamis-Jeuno lighting checks in lighting.md (rendering only) |
| Limbus (Apollyon, Temenos) | partial | Beta | #1309 | LSB battlefields; unverified | currencies 2 reads Temenos / Apollyon units (packets.md S2C 0x118) |
| Assault | partial | Beta | #1310 | Entry sends S2C 0x0BF (`instanceEntry`), dropped; temporary items listed first (#596). Unverified | `StockUiItems` temporary items; packets.md S2C 0x0BF |
| Salvage, Nyzul Isle | partial | Beta | #1310 | Same entry path as Assault. LSB: Nyzul off by default (`NYZUL_ENABLED = false`) | #239 closed (staging point doors) |
| Einherjar | partial | Beta | #1310 | Hazhalm entry uses `instanceEntry`. Unverified | LSB `zones/Hazhalm_Testing_Grounds/npcs/_260.lua` |
| Ambuscade | partial | Beta | #1309 | LSB instance with `player:countdown()`; unverified | LSB `Maquette_Abdhaljs-Legion_B/instances/ambuscade.lua` |
| Abyssea (visitant time, lights, conflux) | partial | Beta | - | Unverified. LSB: implemented (`abyssea.lua`) | none in GordianXI beyond names |
| Trade-to-pop NM systems (ZNM, Voidwalker, KSNM orbs) | partial | Beta | - | NPC trade and event menus; unverified. LSB: implemented (`znm.lua`, `voidwalker.lua`) | NPC trade #486 |
| Monstrosity | missing | Beta | #1312 | No Monipulator / Feretory menus, S2C 0x063 types 0x03 (beyond the Gladiator rank) and 0x04 not decoded, no drawing of a player as a monster (0x00D `MonstrosityFlags` read, unused), `/monsterskill` only. LSB: implemented and on (`monstrosity.cpp` 1,766 lines, `ENABLE_MONSTROSITY = 1`) | session-and-packets.md "0x03, 0x04 not decoded"; `S2C_0x044` species / instincts decoded |
| World Pass | missing | Beta | #1313 | Event opcodes 0x87 / 0x88 stepped; C2S 0x01B built unused; S2C 0x059 decoded unused. LSB: implemented (`world_pass.lua`, C2S 0x01B handler) | opcodes.md 0x87 / 0x88; packets.md 0x01B / 0x059 |
| Linkshell Concierge | missing | Beta | #1314 | Event opcode 0x71 subs 0x40 / 0x41 stepped; S2C 0x048 decoded unused. LSB: implemented (`linkshell_concierge.lua`) | opcodes.md 0x71 sub table; packets.md S2C 0x048 |
| Moblin Maze Mongers | n/a | - | - | LSB: off by default (`ENABLE_MMM = 0`) and its C2S 0x0D8 handler is "Not implemented"; the client decodes S2C 0x0AD only, 0x71 subs 0x20 / 0x21 stepped | packets.md S2C 0x0AD, C2S 0x0D8 |
| Voidwatch | n/a | - | - | LSB: "Not Implemented" (settings comment) | LSB `settings/default/main.lua` |
| Pankration | n/a | - | - | LSB: a family table only (`pankration.lua`, 93 lines) | |
| Ballista | n/a | - | - | LSB: S2C 0x0E6 header only, never sent | packets.md S2C 0x0E6 `dropped` |
| Brenner | n/a | - | - | LSB: nothing | |
| Crystal Warriors | n/a | - | - | LSB: nothing | |
| Adventuring fellows | n/a | - | - | LSB: `fellowutils.cpp` is a 29-line stub; `<call>`-style fellow tokens print "not supported" | `PlayerActionService.Actions.cs:392` |
| Odyssey, Sortie, Geas Fete | n/a | - | - | LSB: zones without content scripts | |

## Server features behind unhandled packets

Features found from the packet registry that no other table covers.

| Feature | Status | Release | Issue | Notes (ids) | Evidence |
|---|---|---|---|---|---|
| Battlefield time limit and objective display (countdown, progress bars, fence) | missing | Beta | #1309 | S2C 0x075 `BATTLEFIELD` dropped | LSB sends it on every battlefield entry and clear (`battlefield.cpp` -> `charutils::SendTimerPacket` / `SendClearTimerPacket`), and from `player:countdown()` / objective helpers (`lua_base_entity.cpp` ~13018, 13079; Domain Invasion, Ambuscade, Full Speed Ahead). Nothing in `src/` draws a battlefield timer. |
| Instance entry (Assault, Nyzul Isle and other instanced content) | missing | Beta | #1310 | S2C 0x0BF `REGISTRATION` dropped; event 0xA7 subs 0/1 (54 events) stepped; C2S 0x112 `BATTLEFIELD_REQ` not built (LSB handler only logs "Not implemented") | LSB `player:instanceEntry()` sends 0x0BF (`scripts/globals/instance.lua`, `globals/assault/container.lua`). 0xA7 waits for that answer and stores its result; stepped, the script reads no result. Not checked in-game whether entry fails. |
| Map window: party and alliance members' positions | missing | Beta | #1298 | C2S 0x0D2 `MAP_GROUP` built, unused; S2C 0x0A0 decoded, unused (`SocialState.SnapshotMapGroup` no reader) | LSB `c2s/0x0d2_map_group.cpp` answers one 0x0A0 per member in the zone. #1056 is nearby NPCs / players only, not party members. |
| Linkshell message: read and set (`/lsmes`), write level | partial | Beta | #1299 | C2S 0x0E1 (request), 0x0E2 `SET_LSMSG` and 0x0E4 `GET_LSPRIV` built, unused | `ChatPacketModule.RequestLinkshellMessageAsync` / `SetLinkshellMessageAsync` / `SetLinkshellWriteLevelAsync` / `RequestLinkshellPrivilegesAsync` have no caller; no `lsmes` in `ChatCommandRouter`. The message received at login (S2C 0x0CC) is shown. LSB handles 0x0E2 and 0x0E4. #97 (closed) fixed only the sizes. |
| Help Desk: call a GM, report stuck | missing | Beta | #1290 | C2S 0x0D3 `FAQ_GMCALL`, 0x0D4 `FAQ_GMPARAM`, 0x0D5 `ACK_GMMSG`, 0x0F0 `RESCUE` not built; S2C 0x0B5 `FAQ_GMPARAM`, 0x0B6 `SET_GMMSG` dropped | Main menu "Help Desk" is `NotAvailable` (`StockUiMenuEntries.cs:292`). LSB stores GM calls (`gmcall_container.cpp`, sends 0x0B6), answers 0x0D4 with 0x0B5, and `c2s/0x0f0_rescue.cpp` warps to the home point when `map.SELF_UNSTUCK_ENABLED`. Listed in #117 ("GM and help desk") but not split out. |
| `/translate` | missing | Beta | #1307 | C2S 0x02B `TRANSLATE` built, unused (S2C 0x047 answer decoded and wired to the chat view) | XiPackets client/0x002B: sent by `/translate`. No `translate` in `ChatCommandRouter`. LSB `c2s/0x02b_translate.cpp` answers 0x047. |
| Assist channel mentor actions (thumbs up, warning, mute, unmute) | missing | Beta | #1300 | C2S 0x0B7 `ASSIST_CHANNEL` built, unused | Assist J/E chat itself works (`/assistj`, `/assiste`, log tabs). XiPackets client/0x00B7; LSB `c2s/0x0b7_assist_channel.cpp` handles thumbs-up and warning with cooldown messages. |
| `/jump` animation (own and other players') | missing | Beta | #1315 | S2C 0x11E `JUMP` decoded, unused (only `WorldEntity.JumpCount`) | `PlayerActionService.JumpAsync` sends C2S 0x11D and returns "Jumped."; nothing plays a jump motion for the local player or others. LSB `c2s/0x11d_jump.cpp` relays 0x11E. |
| Emote List: unlocked job emotes and chairs | partial | Beta | #1294 | C2S 0x119 `EMOTE_LIST` built, unused; S2C 0x11A decoded, unused (`EmoteListState`) | Communication > Emote List exists but lists a fixed table (`StockUiSearch.Emotes`); `/jobemote` and `/sitchair` work as commands. LSB `c2s/0x119_emote_list.cpp`. |
| Quest/mission NPCs shown to one player only | done | | #1287 | Full Speed Ahead!'s beams (model 2472) do not draw and show the server's name on a plate ([#1373](https://github.com/GordianXI/GordianXI/issues/1373)) | S2C 0x077 `ENTITY_VIS` (`WorldState.SetShownEntities`, `WorldEntity.IsHiddenByServer`). LSB `player:enableEntities()`: CoP 1-1 The Rites of Life (Lower Delkfutt's Tower), RotZ 1 The New Frontier (Norg), Full Speed Ahead! (Batallia Downs); without it those NPCs stayed hidden (0x00E AutoPartyFlag). |
| Records of Eminence: claim a completed objective | partial | Beta | n/a on LSB | C2S 0x10E `ROE_CLAIM` built, unused | XiPackets client/0x010E: claims a completed objective's reward. Accept / remove work (#493). LSB's handler only resends currencies (`c2s/0x10e_roe_claim.cpp`), so LSB grants nothing through it; no issue proposed. |
| Party join requests | done | - | - | S2C 0x11D | Registry row is stale: `StockUiSocialActions.JoinRequests()` reads `SnapshotJoinRequests`. Fix the row to `decoded`. |
| Search: party group id | done | - | - | S2C 0x0E1 | Registry row is stale: `SocialState.GroupId` is read by `SearchService` / `StockUiSearch`. Fix the row to `decoded`. |

## Events and cutscenes

Features behind event opcodes that are stepped or ignored. Counts are retail events using the opcode ([events/opcode-usage.md](../events/opcode-usage.md)).

| Feature | Status | Release | Issue | Notes (ids) | Evidence |
|---|---|---|---|---|---|
| Item information windows opened by events | partial | Beta | #1316 | 0xCC stepped, 2,708 events: subs 0x00 / 0x01 / 0x03 item info (sub 0x01 alone 2,666), 0x02 (an item described from work values), 0x20 event item window (13), 0x10 / 0x11 zone search menu (2 / 2). 0xB4 subs 0x0D / 0x0E target window (2 / 2) and cast bar 0x07-0x09 (0) stepped | XiEvents 0x00CC: `CTkItemInfo::OpenSetChase`. 0x93 (5,479 events) already shows item info (`IEventVmHost.ShowItemInfo`), so the window exists; 0xCC has no case in `EventVm`. No issue found. |
| Map windows and NPC map markers in events (town guides, guards) | missing | Beta | #1317 | 0x8D open map without markers (85 events), 0xB8 add a named marker (36), 0xB9 rename a marker (9), 0xA8 reset a marker (56), 0xB4 subs 0x14 / 0x15 map window update / test (87 / 83) stepped; 0xD4 subs 0x03-0x05 travel-menu markers recorded, not shown (163 / 6 / 19) | XiEvents 0x008D (Luthiaque's San d'Oria map), 0x00B8 / 0x00B9 / 0x00A8. The Map window and player Markers exist (#1029); `EventVm` has no case for these. |
| Event NPC renames and name colours | missing | Beta | #1318 | 0xB5 renames the event entity from a work string (1,339 events); 0xB7 sub 0x01 names another actor (19); 0xAE subs 0x01 / 0x02 name colour (17) | XiEvents 0x00B5 / 0x00B7 / 0x00AE. Stepped, the name plate and speaker name keep the server's name. Distinct from #1144 (`<%0>` in lines). |
| Event script values: date, clock, distances, actor queries | missing | Beta | #1319 | 0xAA Vana'diel date split (190 events), 0xA9 stop clock (6), 0xC9 restart clock (16), 0x64 2D distance (176), 0x65 3D actor distance (13), 0xB7 subs 0x00 / 0x02 actor VM write / server id (8 incl. table data), 0xB1 client flag (28), 0xAF camera position (0); 0x82 zone-rectangle branch partial (9) | Stepped, the work values these write stay unchanged and the scripts branch on stale values (dialog by day or moon phase, distance checks). Effect per event not checked. |
| NPCs keep running their own scripts during another event | missing | Beta | #1320 | 0x7A request-stack control on another entity stepped, 594 events (sub 0x00 clear an actor's whole VM: 533 events, 3,149 uses; 0x02 / 0x03 borrow / return event data 22 / 4; 0x04 / 0x05 copy / undo a request 23 / 13) | opcodes.md 0x7A: "would map onto freeing stacks of another VM in the scene; not done". |
| Event password and text entry | missing | Alpha | #1321 | 0x71 subs 0x00-0x03 text window, send (C2S 0x060 `PASSWARDS`, not built), wait, vulgar filter (21 / 23 / 17 / 5 events); 0x30-0x32 text windows (3 / 11 / 8); 0x50-0x55 unknown menu (1 each); 0x9D string subs 0x01 / 0x08 compare (6 / 10) | LSB `c2s/0x060_passwards.cpp` passes the string to `onEventUpdate` (comment: `!cs 199` in zone 245). The number subs 0x10-0x13 (treasure caskets, counts) run (#582). |
| Cutscene spell casts and scheduler actions | partial | 1.0 | #1322 | 0xC4 (0x73's casting task with three more kinds, 206-225 events) stepped; 0xAD subs other than 0 (of 420 events) stepped | 0x73 and 0xAD sub 0 run (#953). impact:cosmetic; could be Beta if a story scene shows a large missing effect. |
| Cutscene motion, waits and control timing | partial | 1.0 | #1323 | 0x9B wait while acting (130 events), 0xD3 clear queued motions (89), 0xC1 end action / release resources (1), 0x63 emote and wait (0), 0x91 base walk speed (7), 0x59 subs 0x07 / 0x08 movement flag (0 / 1), 0x98 wait for a room load (15), 0x9E region report on room load (21), 0x30 clear "continue after control release" (848); 0x80 `CodeLOADWAIT` ignored (7,553); 0x5E / 0x6B idle return partial (3,008 / 1,145); 0x4A / 0x4B turn timing partial | Each is stepped or passed at once, so scenes move on early or actors keep motions. Related open timing issues #997, #1229 are frame-level and do not name these opcodes. |
| Cutscene environment: weather, wind, areas, sound limit | missing | 1.0 | #1324 | 0xAE sub 0x00 weather change (31 events), subs 0x03 / 0x04 mouth clip set (11 / 11), 0x05 / 0x06 actor links (54 / 50), 0x07 / 0x08 environment area (1 / 1); 0x97 zone wind (165); 0xD9 sound-effect limit (24) | XiEvents 0x00AE, 0x0097, 0x00D9 (12 to 20 sounds at once). impact:cosmetic. |
| Event render flags and event status with unknown effect | partial | Beta | #217 | In #217: 0x94, 0xC0, 0x7C (1,576, ignored), 0xAB client-wide subs (0x09 396, 0x0A 635, 0x11 1,082 events). Not yet in #217: 0x2F `Render.Flags0` bit 19 (10,668, ignored), 0x5F (15 / 18), 0x60 subs 0 / 1 (0), 0x61 (327), 0x74 (12), 0x84 (134), 0x86 (194), 0xA4 (442), 0xA5 (406), 0xAC subs 0x02 / 0x03 render flags 6 / 7 (38 / 38); event status setters 0x4F (77), 0x8E / 0x8F (27 / 23), 0xAC subs 0x00 / 0x01 (644), 0x95 / 0x96 event NPC state (378 / 167); 0x38 mode-mask bits other than NO_PCS / NO_NPCS (5,425 partial); 0xB6 subs 0x0C, 0x10-0x15 (0x11: 76) | Suggest adding the second list to #217 rather than a new issue. |

## PlayOnline and the retail service

| Feature | Status | Release | Issue | Notes | Evidence |
|---|---|---|---|---|---|
| Friend list and presence | missing | Beta | #534 | | |
| Messages (mail) and the new-mail notice | missing | Beta | #535 | | |
| JP and EU installs | missing | Beta | #545 | | |
| POL and FFXI patch updater | missing | Beta | #538 | Only writer allowed in the game folder (AGENTS.md prohibition 5) | |
| LandSandBoat `xi_profile` service | missing | Beta | #364 | | |
| Auction House range and remote access | missing | Beta | #449 | Research first | |

## Needs an in-game check

Rows whose status cannot be told from code, docs or captures; each needs a run on local LSB beside the retail client.

- Mog Garden: entering from the Mog House and talking to its moogles.
- Clamming in Bibiki Bay.
- Unity accolade exchanges (does stepping 0xCC's item window leave the event stuck).
- Magian trials.
- Waypoints (Adoulin) travel list and warp; Geomagnetic Fonts; Eschan Portals; Maws.
- Conquest supply runs (needs a nation to own a region); Besieged Imperial Standing shop and Runic Portal; Garrison; Colonization Reives.
- A BCNM win and its victory scene, and Dynamis entry.
- Assault, Salvage or Einherjar entry (S2C 0x0BF answer to the registration).
- Abyssea entry, visitant time and lights; ZNM and Voidwalker pops.

## Keeping it current

- Add or change a row in the same PR that builds or finishes a feature, and when an `impact:missing` issue is opened.
- When a pass over a source is made again, update its date in [How rows are found](#how-rows-are-found) and add a row for everything it lists, `done` ones included.
