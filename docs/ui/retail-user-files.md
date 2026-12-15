# Retail USER files

> What the retail client keeps per character in `FINAL FANTASY XI/USER/<id>/`, as far as GordianXI reads it. GordianXI never writes there (AGENTS.md: no permanent game-folder changes); importing is an explicit action ([#51](https://github.com/GordianXI/GordianXI/issues/51)). Status and open work: [ROADMAP.md](../../ROADMAP.md) and GitHub Issues.

**Beyond xi-tools / LandSandBoat:** none of the public references documents these files; everything here is our reading of the maintainer's retail install (2026-09 / 10), so each field says how sure it is.

## Import (`/importretail`, [#51](https://github.com/GordianXI/GordianXI/issues/51))

- Typed on the stock chat line (2026-10-04, awaiting the in-game test). `/importretail` lists the USER folders, newest first, with each `cnf.dat`'s last-modified time, marking the folder named after this character's id in hex ("<- this character?"; a guess, see below) and those without a `cnf.dat`. `/importretail <folder>` reads that folder's `cnf.dat` and overwrites the character's GordianXI settings with what it understands: every Font Colors row and the Log page's routing (`RetailUserSettings`, `RetailCnf`), the folder's equipment sets and its spell order (below), then prints what it imported. Nothing is imported automatically and nothing is ever written to the game folder (maintainer's decision, 2026-09-27); file and folder names are looked up in their exact case (`USER`, `cnf.dat`).
- The guess uses `CharacterSession.CharacterId` (the server's character id), which equals the content id on LSB; the lobby's content id (`LsbCharacterInfo.ContentId`) is not carried into the session yet, nor is whatever the xiloader / pol handoff passes.
- `/importretail <folder> macros` (#339) imports that folder's macros instead (the list marks folders with macro files "(macros)"); the files and the import are in [macros.md](macros.md#retail-macro-files-retailmacrofiles).
- `/importretail <folder> spells` (#24) imports only that folder's spell order, its [`mix.dat`](#spell-order-file-mixdat-24), replacing this character's; the plain import does it too. The list marks folders that hold one "(spell order)". A missing, unreadable or empty `mix.dat` leaves the order as it was and says so ("Spell order not imported: USER/14's mix.dat holds no spell order.").
- Not imported yet: the window settings (log lines, timestamps, multi-window), volumes and the other config fields (not decoded, below).

## Folders

- One folder per character, named like the character's content id in lowercase hex without leading zeros (`167dc34`, `c3cbbf`); the LSB characters 1-6 on the maintainer's install have folders `1`..`6`. To confirm with a known character (see [#51](https://github.com/GordianXI/GordianXI/issues/51)'s comment); GordianXI's import lists every folder with its last-modified time.
- `tig.dat` (24 bytes) sits beside the folders; not decoded.
- Evidence set: 15 `cnf.dat` files, all 744 bytes. `USER/3`, `4`, `5` and `6` are characters created in 2026-09 and never configured: their files are identical (md5 `04b8ae60...`), so they are the retail defaults.

## cnf.dat (744 bytes): client config

Little-endian. Values below are "fresh" (the four never-configured characters) unless noted.

### Font Colors ([#53](https://github.com/GordianXI/GordianXI/issues/53))

- **0x50: 23 colour entries of 4 bytes, then five more at 0x22C, 0x26C, 0x278, 0x2D8, 0x2DC.** Each entry is **B, G, R, 0x80** (a Direct3D colour in memory), in the client's 0x80 half scale: the log glyphs (`moji`) are white, so 0x80 draws white and a channel above 0x80 only brightens the glyphs' grey shading (the renderer's `min(texel x colour x 2, 1)`). `StockUiFontColors.ReadCnf` reads them.
- **Format: settled (2026-10-05).** The maintainer set Say to R 255, G 128 (the default), B 0 in retail and committed `cnf.dat` before and after (integration branch `test/integration-lanes-r2`, commits 9fae025 and 678568d): the only bytes that changed are 0x50 (0x80 → 0x00) and 0x52 (0x80 → 0xFF). So entry 0 at 0x50 is Say, each entry is **B, G, R, then a constant 0x80**, and the editor's sliders are the bytes themselves, 0-255, with 0x80 the default (white). (The first reading of the byte order, from Shout peach / Party cyan / Linkshell green, agrees.)
- **Which entry is which row: confirmed (retail check 2026-10-05).** The 23-entry table is the original rows in page groups, **0-7 chat** (Say, Shout, Tell, Party, Linkshell, Emotes, Messages, NPC conversations), **8-13 For Self** and **14-19 For Others** (each in list order), **20-22 System** (Standard battle, Calls for help, Basic system); the five later entries are the chat types added since: **Yell 0x22C, Unity 0x26C, Linkshell 2 0x278, Assist J 0x2D8, Assist E 0x2DC**. Evidence: the rows with a colour of their own match their entries in the maintainer's screenshots of retail's R/G/B editor (integration folder `image-9.png`..`image-27.png`); the rows whose defaults are not unique were settled by one diff: the maintainer set eight rows to unique colours in retail and committed `cnf.dat` before and after (integration commits 8dbf80e defaults, cea3e5c changed). The changed entries (B, G, R) were exactly the predicted ones: 0x6C `00 00 ff` NPC conversations (red), 0x78 `00 ff 00` Beneficial effects you are granted (green), 0x7C `ff 00 00` Detrimental effects you receive (blue), 0x84 `00 ff ff` Actions you evade (yellow), 0x90 `ff ff 00` Beneficial effects others are granted (cyan), 0x94 `ff 00 ff` Detrimental effects others receive (magenta), 0x22C `60 50 40` Yell (64, 80, 96), 0x2D8 `30 20 10` Assist J (16, 32, 48); Assist E is 0x2DC, the one left. All 28 entries are accounted for. (Two earlier readings from the config row table's order and the round-1 colours were wrong for most rows.)
- One older character (`167dc34` and three siblings) has entry 8 (0x70, HP/MP you recover) changed from `c0 90 60` to `38 c4 2c`.

| Entry | Offset | Default bytes (B G R) | Row | Drawn (R, G, B) | Evidence (2026-10-05) |
|---|---|---|---|---|---|
| 0 | 0x50 | 80 80 80 | Say | white | the Say diff (9fae025 / 678568d) |
| 1 | 0x54 | 40 50 a0 | Shout | (255, 160, 128) | (round 1: peach) |
| 2 | 0x58 | a0 40 a0 | Tell | (255, 128, 255) | (capture: pink) |
| 3 | 0x5C | a0 c0 20 | Party | (64, 255, 255) | (round 1: cyan) |
| 4 | 0x60 | 60 ff 50 | Linkshell | (160, 255, 192) | (round 1: green) |
| 5 | 0x64 | a0 50 60 | Emotes | (192, 160, 255) | purple, matches |
| 6 | 0x68 | d0 d0 a0 | Messages | white | white, matches (R a0, G/B d0) |
| 7 | 0x6C | 80 80 80 | NPC conversations | white | confirmed by the diff |
| 8 | 0x70 | c0 90 60 | HP/MP you recover | (192, 255, 255) light blue | light blue, matches |
| 9 | 0x74 | 40 40 a0 | HP/MP you lose | (255, 128, 128) | red, matches |
| 10 | 0x78 | 80 80 80 | Beneficial effects you are granted | white | confirmed by the diff |
| 11 | 0x7C | 80 80 80 | Detrimental effects you receive | white | confirmed by the diff |
| 12 | 0x80 | 50 80 80 | Effects you resist | (255, 255, 160) pale yellow | pale yellow, matches |
| 13 | 0x84 | 80 80 80 | Actions you evade | white | confirmed by the diff |
| 14 | 0x88 | f0 c0 90 | HP/MP others recover | (255, 255, 255), bluish shading | light blue / white, matches |
| 15 | 0x8C | 80 80 c0 | HP/MP others lose | (255, 255, 255), reddish shading | light red / pink, matches |
| 16 | 0x90 | 80 80 80 | Beneficial effects others are granted | white | confirmed by the diff |
| 17 | 0x94 | 80 80 80 | Detrimental effects others receive | white | confirmed by the diff |
| 18 | 0x98 | 40 80 a0 | Effects others resist | (255, 255, 128) yellow | yellow, matches |
| 19 | 0x9C | 70 70 70 | Actions others evade | (224, 224, 224) | white, matches (all three at 0x70) |
| 20 | 0xA0 | 10 80 80 | Standard battle messages | (255, 255, 32) yellow | (round 1: casting sample yellow) |
| 21 | 0xA4 | d0 60 c0 | Calls for help | (255, 192, 255) | purple / pink, matches |
| 22 | 0xA8 | 50 c0 c0 | Basic system messages | (255, 255, 160) | yellow, matches |
| - | 0x22C | 30 40 a0 | Yell | (255, 128, 96) | confirmed by the diff |
| - | 0x26C | 3f af ff | Unity | (255, 255, 126) pale yellow | pale yellow, matches (R ff, G af, B 3f) |
| - | 0x278 | 00 cc 00 | Linkshell 2 | (0, 255, 0) | bright green, matches (G cc) |
| - | 0x2D8 | ff 50 00 | Assist J | (0, 160, 255) | confirmed by the diff |
| - | 0x2DC | ff 70 00 | Assist E | (0, 224, 255) | by elimination |

### Log page routing ([#49](https://github.com/GordianXI/GordianXI/issues/49))

- **0x290-0x29C: four u32: Window 1's chat word (0x290) and other word (0x294), Window 2's chat word (0x298) and other word (0x29C).** A set bit is a row ON in that window's list. The two windows are independent: on the retail client (local LSB, 2026-12-12, [#1146](https://github.com/GordianXI/GordianXI/issues/1146)) switching Say ON in Window 1 set 0x290 bit 0 and left 0x298 bit 0 set, and both pages showed Say ON. Fresh `00000000, ffffffff, ffffffff, 00000000`: chat in Window 2, everything else in Window 1, which is what the retail client with no cnf.dat shows. Every configured character `00003fdf, ffffe001, ffffc020, 00001ffe`: chat in Window 1, For Self and For Others in Window 2, the System rows in Window 1.
- **Bit order** (`RetailCnf`, used by `/importretail`), read on the retail client by switching rows in Window 1 one at a time or in binary patterns and reading the file after each zone change (it is written then, not when the page closes): chat word bit 0 Say, 1 Tell, 2 Party, 3 Linkshell, 4 Linkshell 2, 5 not on the page (set in every file), 6 Unity, 7 Emotes, 8 Messages, 9 NPC conversations, 10 Shout, 11 Yell, 12 Assist J, 13 Assist E; other word bit 0 not on the page, 1-6 For Self (HP/MP you recover ... Actions you evade), 7-12 For Others, 13 Battle Messages, 14 Calls for help, 15 Basic system messages. Each chat bit was pinned; of the other word, bits 1, 6, 7, 14 and 15 were, the rest by the page's order. The earlier reading (#49: word A battle in Window 2, word B chat and system in Window 1) put a fresh file's battle types in Window 2.

### Other fields (seen, not decoded)

Differences between the fresh files and the configured ones, for the next diffing round:

- 0x00 u32 5 (version?); 0x14 / 0x18 u32 100 / 100 fresh, 3 / 3, 3 / 14 and 34 / 20 on configured characters (the Gameplay volumes?); 0x1C u32 60.
- 0x2C u32 10 fresh, 8 on the older characters.
- 0x290-0x29C: see [Log page routing](#log-page-routing-49) below.
- 0x100-0x1EF: a list of small numbers, the same in every file (key assignments?).
- 0x1F8 u32 1000-2000, different per character.
- 0x244 "stak", 0x24C "nihs" (four-character tags), the same everywhere.

### Macro files

`mcr*.dat`, `mcr.ttl` / `mcr_2.ttl` and `mcr.sys` are decoded (2026-10-12): [macros.md](macros.md#retail-macro-files-retailmacrofiles).

### Not read yet

The 4240-byte files (`b2`, `bs`, `ca`, `cl`, `is`, `mb`, `sb`, `sk`, `ti`, `wr`, `wr_2`..`wr_8`), `eix` / `moix` / `acq` / `pec.dat`, `gst`, `timestamp.dat`, `ffxiusr.msg`, `AUCSORT.DAT`, `M*.MRK`.

- `aix.dat` (6012 bytes) has the same 24-byte header as `mix.dat` below (u32 version, here 4; the same second u32 as the character's `mix.dat`; the MD5 of bytes 24 to the end at 0x08, checked on folder `2`, 2026-12-13). The rest is not decoded; by analogy it holds the ability order ([#1071](https://github.com/GordianXI/GordianXI/issues/1071)). A Manual move of a spell left it unchanged.

## Spell order file (`mix.dat`, [#24](https://github.com/GordianXI/GordianXI/issues/24))

Decoded 2026-12-13 from a retail Manual move on local LSB: Gemini (folder `2`), Magic > White Magic > Options > Manual, Cure picked and dropped on Cure III's row. The list then read Cure II, Cure III, Cure (a move: the rows between shift up, not a swap; GordianXI's Manual does the same). Retail wrote the file at the next zone change, not when the list closed. Before and after: Retail Captures `24-mix-dat-before-manual-move.dat`, `24-mix-dat-after-cure-to-row-3.dat`; the screens `24-white-magic-manual-before-move.png`, `24-white-magic-manual-cure-moved-to-row-3.png`.

- **0x00: header, 24 bytes.** u32 2 (version), a u32 that is the same in the character's `mix.dat` and `aix.dat` and differs between characters (not decoded; 0 in `es0.dat`'s header), then the **MD5 of bytes 24 to the end** (checked in both files of folder `2` and in folder `14`'s, and recomputed by the client after the move). The same header as `es<n>.dat`.
- **0x18: a 1024-bit set, 128 bytes,** bit n for spell id n. Folder `2` has 892 bits set: every id below 1024 but 0, 363, 364, 407 and 128 scattered ids from 512 up (among them 700-735). PROVISIONAL: the spells the order covers (likely the spell table's used ids), not the ones the character has learned (not checked against Gemini's spell list).
- **0x98: the order, u16 x 1024:** spell ids in list order, zero-padded. All magic kinds share the one list; each Magic category shows its own kind's spells in this order. Folder `2`: 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 93, 474, 475, 12, 13 ... (Cure to Cure VI, Curaga to Curaga V, Cura, Cura II, Cura III, Raise ...), 888 entries. The move changed only the first three entries, 1, 2, 3 to 2, 3, 1, and the MD5.
- **0x898: u32** 892 in folder `2`, the number of bits set at 0x18. PROVISIONAL: four ids (356-359) are in the set but not in the list.
- A file with no order yet (folder `14` and ten others of the install's 20) holds the header and zeros.

- **A type is in spell id order until it is Auto-sorted, then in menu index order** (`mgc_` +0x3E, `SpellCommandTables.SpellRecord.MenuIndex`). Evidence, against the install's spell table:
  - *Default:* folder `3`, an LSB character, holds all 892 spells in strictly rising id order, 1, 2, 3 ... across every type (2026-12-14), as [#836](https://github.com/GordianXI/GordianXI/issues/836) saw on screen.
  - *Auto:* Gemini (folder `2`) had White Magic and Songs in menu index order and every other type in id order; after Auto on Black Magic (with "Sort list?" answered Yes) Black Magic was in menu index order too, with the six black spells whose menu index is 0 dropped from the list. Retail Captures `1174-mix-dat-after-white-and-black-auto.dat`, `1174-black-magic-after-auto-sort.png`, `1174-white-magic-after-auto-sort.png`, `1174-magic-auto-sort-list-prompt.png` ([#1174](https://github.com/GordianXI/GordianXI/issues/1174)).
  - *PROVISIONAL: newly learned spells go at the end.* The seven files of retail-server characters with an order hold only 73-469 spells, most types in menu index order, with short runs out of it at the end of the list (folder `c3cbbf`: Addle (286), then spell 893 whose menu index is 15). Not captured ([#1343](https://github.com/GordianXI/GordianXI/issues/1343)).

GordianXI reads `mix.dat` only for `/importretail` and never writes it (the install is never written): `RetailSpellOrderFile` (Core) checks the version and the MD5 and decodes the set and the order, and `StockUiActionOrder.ImportRetail` replaces the character's spell order with it, saved in `spell_order.json` ([stock-ui.md](stock-ui.md#magic-and-abilities-windows-240-353)). A spell the file lacks takes its place in its type's order: by menu index when the type's run steps back in menu index less often than in id, else by id. **Beyond XiPackets:** `lobby/Notes.md` says only that the `USER` folder holds the sort orders.

## Equipment set files (`es<n>.dat`, [#92](https://github.com/GordianXI/GordianXI/issues/92))

`RetailEquipSets` reads them for `/importretail <folder>` (the sets the files hold replace the character's; see [stock-ui.md](stock-ui.md#key-items-and-equipment-sets-windows-91-92)). Evidence: seven `es0.dat` files of 1624 bytes in the maintainer's install (2026-10-12); no `es1.dat` or later.

- **0x00: header, 24 bytes.** u32 1 (a version?), u32 0, then the **MD5 of the rest of the file** (checked: it matches in all seven files). PROVISIONAL: what the second u32 is (0 in every file seen).
- **0x18: twenty sets of 80 bytes.** The name (16 bytes, ASCII, NUL-padded; sets never named hold "Set001" ... "Set020"), then sixteen u32 slots in `EquipSlotId` order: main, sub, range, ammo, head, body, hands, legs, feet, neck, waist, ear 1, ear 2, ring 1, ring 2, back. Confirmed: every item in every file fits its slot in the item DATs (`RetailEquipSets_MaintainersFiles_EveryItemFitsItsSlot`; the Bard set "BrdLock" holds item 17652 (Joyeuse) in main and 17367 in range).
- **Each slot is XiPackets' `equipsetrequestitem_t`** (the C2S 0x052 / S2C 0x116 slot): byte 0 bit 0 "has item", bit 1 "Remove piece", bits 2-7 the container (seen: 0 inventory, 8 Wardrobe, 10-12 Wardrobes 2-4); byte 1 the index in the container; u16 the item id. The "PLD", "WAR" and "NIN" sets of one character hold `02 00 00 00` (Remove piece) in one to three slots each.
- PROVISIONAL: `es<n>.dat` holds sets `20 n + 1` to `20 n + 20` (the `mcres20` window lists twenty a page); with ten files that is 200 sets.
