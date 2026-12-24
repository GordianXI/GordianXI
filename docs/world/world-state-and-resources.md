# World State, DAT Resources & VFS

> Entity store, game state caches, DAT decoders and the modular virtual file system (Phase 4). Runtime counters are described in [PERFORMANCE_TELEMETRY.md](../PERFORMANCE_TELEMETRY.md). Status and open work: [ROADMAP.md](../../ROADMAP.md) and GitHub Issues.

## Entity store and state caches

- **Thread-Safe Spatial Entity Store (`Gordian.Core/World`):**
  - Tracking for LocalPlayer, other PCs, NPCs, Monsters, Pets, and Trusts
  - Indexing by Server ID (`uint32`) and Zone Target Index (`uint16`)
  - Fast 3D spatial partitioning (Uniform Grid / BVH) for distance, cone, and line-of-sight queries
  - Dead-reckoning & position interpolation between network position updates
- **Game State Caches:**
  - Multi-container inventory cache (Inventory, Wardrobes 1-8, Satchel, Sack, Case, Safe, Storage). The network thread
    writes the items while the UI and render threads read them, so `InventoryState` keeps them private and every read takes
    its lock: `TryGetItem(container, slot, out item)`, `ItemCount(container)` and the copy `SnapshotItems(container)`.
    `GetContainer` gives only a container's sizes and `Locked`; trade, shop and bazaar lists are read through their
    `Snapshot*` copies too ([#824](https://github.com/GordianXI/GordianXI/issues/824)).
  - Active player vitals (HP/MP/TP), base attributes, equipment loadout, buff/debuff timers
  - Server answers the UI will read later ([#5](https://github.com/GordianXI/GordianXI/issues/5)); each raises its state's change event:

    | Packet | Cache |
    |---|---|
    | `0x030` crafting animation | `CombatState.TryGetCraftEffect(serverId)`, per entity |
    | `0x04C` Auction House | `InventoryState.LastAuctionResponse`; `SnapshotAuctionSlots()` keeps the latest answer per sale slot (work index ≥ 0) |
    | `0x082` / `0x084` guild buy / sell | `InventoryState.LastGuildTransaction` (`ItemId` 0 = failed, `Trade` gives the reason) |
    | `0x085` guild sell list | `InventoryState.SnapshotGuildSellList()`; packet 0 (`Stat & 0x3F`) starts a new list |
    | `0x106` bazaar purchase | `InventoryState.LastBazaarPurchase` |
    | `0x108` bazaar visitors | `InventoryState.SnapshotBazaarVisitors()`: Enter adds, anything else removes |
    | `0x109` / `0x10A` bazaar sales | `InventoryState.LastBazaarSlotSold`; `SnapshotBazaarSales()` keeps the last 50 |
    | `0x116` / `0x117` equipment sets | `InventoryState.SnapshotEquipsetValidation()` (17 entries); `LastEquipsetResult.FailedItems` are changed pieces not now worn |
    | `0x0E0` linkshell comlink | `PartyState.GetLinkshellItem(slot)`: the item's container and index |
    | `0x11D` party join requests | `PartyState.SnapshotJoinRequests()`: Status 0 adds, 1 removes |
    | `0x036` / `0x02A` zone dialog | `ProgressionState.LastDialogMessage` |
    | `0x0FA` Mog House operation | `ProgressionState.LastMyRoomOperation` |
    | `0x0AE` / `0x0AD` / `0x08E` mounts, Maze Mongers, Trust points | `ProgressionState.HasMount`, `HasMazeVoucher` / `HasMazeRune`, `AlterEgoPoints` ([#115](https://github.com/GordianXI/GordianXI/issues/115)) |
    | `0x044` extended job (BLU, PUP, Monstrosity) | `LocalPlayerState.MainJobData` / `SubJobData` ([#115](https://github.com/GordianXI/GordianXI/issues/115)) |

## Vana'diel clock

Each session keeps its own server clock ([#290](https://github.com/GordianXI/GordianXI/issues/290)), so several sessions in one process (multi-boxing) on servers whose clocks differ each show their own time.

- **`WorldState.Clock`** (`VanaClock`, one per session) holds the offset in Earth seconds from the local clock to that session's server clock. `LifecyclePacketModule` raises `ServerGameTimeReceived` with the non-zero `GameTime` of S2C 0x00A, and `PacketParser` calls `Clock.SynchronizeServerTime` on its own world: offset = game time minus the local Earth seconds since the epoch at arrival. The offset is one atomic 64-bit value (written by the network thread, read by render, audio and input); reads allocate nothing.
- **Readers take the clock of the session they serve:** `WorldState.GetTimeOfDayHours` (sky, lighting, audio day/night; the event-stopped hour wins), `EntityPacketModule` (transport leg arrival times), `PlayerLocomotionController` (moving platform clock), `StockUiMenuController.Clock` (the "Current Time" entry, set by `PlayerActionService`), `ZoneTerrainRenderer` (day of week and moon phase of the displayed `World`, platform evaluation) and `VeldridViewportControl` (time of day, riding platform).
- **No session** (lobby, title screen, previews): the renderer and viewport fall back to the shown world's clock, else to the static `VanaTime` helpers, which read the local clock with offset 0.
- **`VanaTime`** is pure and has no state: epoch and multiplier constants, `ComputeServerClockOffset`, the calendar maths (`GetVanadielSeconds`, `GetTimeOfDayHours`, `GetDayOfWeekIndex`, `GetMoonPhase`, `GetMoonPhaseIndex`, `GetMoonDirection`, `GetEarthSecondsSinceEpoch`, each with an overload taking the offset), `GetSunDirection` and the weather-id mapping. Tests build their own `VanaClock` or `WorldState`, so they need no shared test collection.

## DAT decoders

File ids, paths, section types and encodings in one registry: [dat-files.md](dat-files.md).

- **FFXI DAT Binary Decoders (`Gordian.Core/Resources`):**
  - Clean-room decoders for ROM directory DAT files (string tables, item tables, spell/ability tables)
  - Zone collision meshes, terrain geometry, entity models, and animation tables
- **Container & Chunk Architecture (`DatSectionHeader`):**
  - Standard 16-byte chunk header (`DatSectionHeader`): 4-character identifier tag (`DatId`), 7-bit section type (`DatSectionType`), 19-bit size in 16-byte units (`SizeBytes = ((dword >> 7) & 0x7FFFF) * 16`), 6-bit flags.
  - Common section types: `0x00 End`, `0x01 Directory`, `0x04 Table`, `0x05 ParticleGenerator`, `0x07 EffectRoutine`, `0x19 ParticleKeyFrameData`, `0x1C ZoneDef`, `0x1F ParticleMesh`, `0x20 Texture`, `0x21 SpriteSheetMesh`, `0x25 WeightedMesh`, `0x29 Skeleton`, `0x2A SkeletonMesh`, `0x2B SkeletonAnimation`, `0x2E ZoneMesh`, `0x2F Environment`, `0x30 UiMenu`, `0x31 UiElementGroup`, `0x36 ZoneInteractions`, `0x3D SoundEffectPointer`.
- **File Table Resolution (`FileTableResolver`):**
  - Maps numeric client File IDs to physical paths using `FTABLE` (ushort per file ID) and `VTABLE` (byte per file ID indicating ROM root: 0 = unmapped, 1 = `ROM`, >1 = `ROM{rom}`).
  - Bit-packed fields: `subDir = ftVal >> 7`, `fileNum = ftVal & 0x7F`, resolving to canonical path `ROM{rom}/{subDir}/{fileNum}.DAT`.
- **Item Tables (`ItemTableDecoder`, `ItemNameResolver`):**
  - Circular bit-rotation decryption: circular left-shift by 3 bits `(b << 3) | (b >> 5)` across all record bytes.
  - Auto-detected record strides: `0xC00` (3,072 bytes, legacy private server / pre-Sept 2026) vs `0x1400` (5,120 bytes, modern retail). Icon image offset at `+0x280`, record terminator byte `0xFF`.
  - Item ID to DAT mapping: one table, `ItemTables`, shared by `ResourceManager.TryGetItem` and `ItemNameResolver` (#203); the rows are in [dat-files.md](dat-files.md#item-tables). Both read names with the same string-block reader (`ItemTableDecoder.DecodeName`). `TryGetItem` reads each table once, also when the asked id is an empty slot.
- **String Tables (`DMsgStringTable`):**
  - Container signature `d_msg` at byte 0. Decryption via XOR `0xFF` when the header byte at `+0x0A` is non-zero (otherwise plain). Fixed and variable stride indexing, text decoding (CP932 plus the client's own characters, `ClientText`), elemental glyph translation (Fire, Ice, Wind, Earth, Lightning, Water, Light, Dark).
  - Each record is a sub-entry count, then (offset, kind) u32 pairs. Kind 0 is text (a u32 `1`, 0x18 bytes of metadata, the NUL-terminated string); kind 1 is a number (the u32 at the offset, 4 bytes). Reading "value 1 means text" instead turns a numeric 1 into an empty string (key item 1, quest 1). Settled on the retail EN key-item, quest, mission, title, status, spell, ability, job and zone-name tables (2026-09-28, #89): every kind-1 entry is 4 bytes, every kind-0 entry starts with `1`. `DMsgRecord.TryGetNumber` reads numeric sub-entries.
  - Key items (`ROM/175/35`, EN, fixed stride 700, 3,244 rows) are sparse and stored in category order, so the row is not the id: sub 0 holds the key item id, sub 1 the article event text prints before the name (1 "the", 2 "a", 3 "an", 4 "some"; `TryGetKeyItemArticle`, [message-codes.md](../events/message-codes.md#0x01-tags), [#1531](https://github.com/GordianXI/GordianXI/issues/1531)), subs 2-3 empty, sub 4 name, 5 plural, 6 description. Categories are the runs of rows between id-0 separator rows named `-Category` (xi-tools `docs/keyitems/categories.md`). `ResourceManager.TryGetKeyItemName` looks names up through `DMsgStringTable.TryGetById` (checked: 1 Zeruhn report, 8 airship pass, 512 Moghancement: Fire, 1271 traverser stone, 3072 Chocobo companion; mount key items carry a leading `♪`).
- **Zone dialog tables and event scripts (`ZoneDialogTable`, `EventMessageDecoder`, `ZoneEventScript`, `Resources/Tables` and `Resources/Events`):** the per-zone text NPC events print (file id 6420 + zone, XOR 0x80 body, dword offset table, control-coded strings) and the per-zone compiled event byte code (file id 5820 + zone, one block per actor). Formats and the VM that runs them are in [events/vm.md](../events/vm.md), the codes in [events/message-codes.md](../events/message-codes.md). The client's own message tables use the same container (`ClientMessageTables`: system 7031, emotes 7025, battle messages 7027 for S2C 0x029).
- **Spell and command tables (`SpellCommandTables`):** file id 81 (`ROM/118/114`), sections 0x49 `mgc_` (1024 spells: kind, element, skill, MP, cast / recast, level per job, menu index) and 0x53 `comm` (2816 commands), each record scrambled on its own. Layout and evidence: [dat-files.md](dat-files.md#spell-and-command-tables).

## Virtual file system and asset overrides

- **Modular Virtual File System (VFS) & Asset Overrides (XIPivot Architecture):**
  - Tiered VFS search paths (portable local root + `%LOCALAPPDATA%` user storage)
  - XIPivot-compatible legacy DAT overlay scanner (`resources/dats/`) with uppercase invariant indexing
  - Modern asset pack scanner (`resources/assets/`) with `manifest.json` parsing and DAT aliasing (`.glb` replacing `.DAT`)
  - Master `vfs.json` load order, priority stacking, and pack auto-discovery
  - Safe debounced runtime hot-reloading with master toggle
  - **Hot reload ([#374](https://github.com/GordianXI/GordianXI/issues/374)).** With `hotReload` on in `vfs.json` (the default), `VfsHotReloadWatcher` watches `resources/dats`, `resources/assets` (with subfolders) and `resources/vfs.json`. Every settled burst of changes (350 ms without a new event) re-mounts the packs with `Reload`: a pack folder copied in or removed, a file added to, replaced in or deleted from a mounted pack, or `vfs.json` saved. Before #374 a file change only cleared the resolution cache, so a file added to a mounted pack was not found (each pack indexes its files when mounted), a deleted one was still resolved, and `vfs.json` was not watched at all. A file still being written (a large copy) is looked at again after the next quiet period. A watcher error (an overflowed event queue, a folder whose watch could not be added) counts as a structural change, so the packs are re-mounted, and a change that arrives while a burst is being handled waits for the next one rather than being dropped ([#1263](https://github.com/GordianXI/GordianXI/issues/1263)). The VFS ignores its own save of `vfs.json` (pack discovery): it compares the file with the text it wrote, which it keeps rather than reading back, so a save by the player right after it still counts, and it forgets that text at the next other change, so putting the file back to it counts too ([#1382](https://github.com/GordianXI/GordianXI/issues/1382)). Checked by `VfsHotReloadTests` with real watchers on a temp folder.
  - **`vfs.json` in use or broken ([#1621](https://github.com/GordianXI/GordianXI/issues/1621)).** On Windows a save fails while another program reads the file, and a read fails while one has it locked. The VFS then tries again every 500 ms for 30 s, so a pack copied in still gets its entry; after that the next reload tries again. A failed save is only saved again, so the failed tries do not re-mount the packs (with hot reload on, the watcher then re-mounts them once for the save that works); a file that could not be read is reloaded once it can be. A file that cannot be read or parsed (a slip in a hand edit) keeps the settings last read from it, so the mounted packs stay, and pack discovery never saves over it; Reload DATs and `/reloaddats` say so in their report. The Mods page's Save fails with a message while the file cannot be read, and replaces a file that does not parse, after copying it to `vfs.json.bad`. Checked by `VfsHotReloadTests` and `VfsModSettingsTests`.
  - **New packs start switched off.** A pack folder copied in is added to `vfs.json` with `"enabled": false`. Switch it on in the Mods page (below), or set it to `true` (and its `priority`) in `vfs.json` and save, and the hot reload mounts it.
  - **The `hotReload` switch takes effect without a restart ([#382](https://github.com/GordianXI/GordianXI/issues/382)).** Every `Reload` ends with `UpdateHotReload`, which starts the watcher when `hotReload` is on and none runs, and stops it when the switch is off. Switching it off in `vfs.json` by hand works at once (the running watcher sees that save and reloads); switching it on by hand needs Reload DATs or `/reloaddats`, since no watcher runs to see the edit. The Mods page's Save applies the switch either way: it starts or stops the watcher. Checked by `VfsModSettingsTests`.
  - **Mods page ([#382](https://github.com/GordianXI/GordianXI/issues/382)).** The Mods tab of the desktop shell (`ModsSettingsViewModel`) lists every pack `vfs.json` holds, DAT packs and asset packs apart, each highest priority first, from `IVirtualFileSystem.GetPacks`: its switch, its place in the order (▲ / ▼), its file count (from the mounted index, or counted on disk for a pack not mounted; hidden files and `desktop.ini` left out), and whether it is in use, not in use or its folder is missing. The VFS switch (`enabled`) and `hotReload` are on the page too. Edits stay on the page until Save, which calls `IVirtualFileSystem.SaveSettings` (through `DatReload.Save`): it reads `vfs.json` as it is on disk, adds any pack folder found since, applies the switches and the order with `VfsConfig.ApplySettings`, which renumbers each list from the top in steps of 10 (three packs: 30, 20, 10; a pack the page did not list goes below the listed ones), writes the file, and reloads only when the saved `hotReload` is on. With hot reload off the Save does what a hand edit of `vfs.json` would: the packs stay mounted as they are until Reload DATs, `/reloaddats` or the next start (maintainer's round 1 test: switching packs on and off with hot reload off must not apply them at once). Only the watcher is stopped. When the saved file would mount something different (the VFS switch, or the switched-on packs or their order), the VFS keeps it as the saved config and `IsReloadPending` is true: `GetPacks` and `SavedEnabled` show what `vfs.json` holds, each pack's state still says what is mounted, and the page shows that the saved changes wait for Reload DATs. Every reload clears it. The watcher ignores Save's write, as it does pack discovery's. When a Save fails, the page shows the error and keeps its edits, so Save can be pressed again ([#1631](https://github.com/GordianXI/GordianXI/issues/1631)). Discard reads the file again; Reload DATs runs `DatReload.Reload` as the Graphics & Viewport page does. The page reads the packs when it is first shown (so opening the shell does not load an install) and after every VFS reload unless it holds unsaved edits. Checked by `VfsModSettingsTests` (Core) and `ModsSettingsViewModelTests` (App).
  - **User-triggered reload.** `/reloaddats` (`/reloaddat`) in the chat or console, or Reload DATs on the Graphics & Viewport or Mods page (`DatReload.Reload`), runs the same `Reload` by hand: for a DAT replaced in the game install itself (not watched), with hot reload off, or to be sure.
  - **What a reload refreshes.** Every VFS reload (a hot reload, `/reloaddats`, a pack toggled, the VFS switched on or off) raises `OnReloaded`, and `ResourceManager` answers with `ClearCache`:
    - It first rebuilds the file table, if one was loaded. The new table is built off to the side and swapped in, and the old one stays if the rebuild fails.
    - It then drops the zone, collision, entity model, actor effect, item and DMSG caches, the shared effects DAT, the zone NPC names and the model bodies the bump reads (`ModelBodyCache`, #713). Last, it bumps `CacheGeneration`.
    - Holders of built data watch `CacheGeneration`: `EntityRenderer` frees its GPU entity models and the entity textures (`GpuSharedResources.ReloadEntityResources`), the viewport reloads the zone on screen (keeping it if the reload fails), and the stock UI reloads its library, fonts and status icons (the renderer re-uploads textures for a new library), the item icons included. The action catalog (spell, ability and weapon skill names) and the footstep material table are read again too.
    - GPU textures are shared by DAT source (file and section), which a reread DAT keeps. Before #374 the reread zone and models therefore drew the old uploads, so a replaced texture never showed. Now the zone cache calls `GpuTextureCache.ForgetSources` when the first zone of a new generation is acquired: the reread textures upload anew (lazily, as they are drawn or as their zone is built; no mipmaps are generated), and the stale zone's uploads are freed when it leaves the cache (`Evict` keeps the uploads still drawn by a resident zone, compared by upload, not by source).
    - Tables read through `ZoneDatLoader` follow `ZoneDatLoader.Generation`, which `ClearCache` advances: the client message tables (system, emote and battle messages), and the event data (the zone's event scripts and dialog, the Unity messages) are read again on next use.
    - Sessions whose zone is not on screen keep their collision mesh until they change zone.
  - Modder documentation and reference manifests distributed in `resources/`

## State and memory telemetry

- **State & Memory Health Telemetry:**
  - Managed heap & GC pressure counters (.NET 10 Gen 0/1/2 collection tracking, heap allocation velocity)
  - Spatial partition & uniform grid query duration tracking with entity dead-reckoning cycle time benchmarking
