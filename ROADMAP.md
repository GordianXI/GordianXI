# GordianXI Project Roadmap & Milestone Tracker

## Current State Summary
- **Target Framework:** .NET 10 (C# 14) + Avalonia UI 12.1.3 + Dear ImGui (Hexa.NET.ImGui)
- **Test Status:** every PR must pass `dotnet test` on Windows and Ubuntu CI (counts are in each PR's test report).
- **Camera/controller:** direction, config propagation and party cycling implemented; Windows in-game acceptance pending.
- **Active Focus:** finishing Phase 5 (MVP): the remaining stock UI windows and menus (5E Tier 2), the rest of the Tier 3 overlays, and the open issues in the [MVP milestone](https://github.com/jimmy58663/GordianXI/milestones). The current wave clears long-standing issues: lighting and zone culling (#7 #516 #45, merged), entity effects (#82 #437 #590, merged), cutscenes (#459 #456 #233 #206 #217), player holds and UI (#540 #24 #376 #514, merged), dungeon lighting with NPC part models (#612 #592 #608), and movement, zoning and test stability (#588 #610 #595 #609 #611), and short walls under steep bevels (#632) with a position overlay for collision checks (`/coords`), and the Items lists, equipment with a Use and battle message fixes (#624 #625 #556; the rest of #556 in #633), and storage and profile chores: the profile master key in the OS key store, port-named server folders and camera zoom per character (#531 #683 #680). After it, the maintainer picks the next wave from the [`next-up`](https://github.com/jimmy58663/GordianXI/issues?q=is%3Aopen+label%3Anext-up) issues and the MVP milestone. Done alongside it: the launcher profile rework (#527) and direct retail (POL-bypass) login, built from the clean-room spec and working live (login, character select, map, zone changes, search, Auction House and member lists, Log Out and Shut Down; PlayOnline communication #534-#536 not built) ([docs/network/retail-login.md](docs/network/retail-login.md)). Stock UI details: [docs/ui/stock-ui.md](docs/ui/stock-ui.md).
- **Storage and app settings (#567 #693 #676):** one data root with the same layout whether portable or installed (settings included), `app_settings.json` with the Application tab (Linux windowing backend), DevTools moved off F12; in review.
- **Static light layers (#636):** Bastok Mines' misplaced stable building (empty-mesh link fallback) gone, light overlays take the fixed depth pull (West Ronfaure gates, the Auction House), and static zone layers honour their 0x48 distance band; in review.
- **Auto-translate (#388, partial):** English fixed-phrase chat implemented; Windows in-game acceptance pending.
- **Chat log styled runs (#633 #650):** log lines carry coloured runs (item names green, key items lavender, as retail), auto-translate phrases keep their identity and draw retail's green/red markers; in review. Code colours, level-line yellow and the audit's leftovers in #814-#818 #849.
- **North Star Goal:** High-performance, clean-room 64-bit cross-platform client replacement for Final Fantasy XI.

## How This Repo Tracks Work
- **This file:** phase status, MVP definition, active focus. Keep it short; do not grow it into a changelog. Active Focus stays a few sentences (the phase being finished and where to look); per-sub-phase status lives in the table, one short cell each, with details in issues and `docs/`. Update it in the same PR that changes a phase's status or the active focus.
- **What to work on next:** open issues labelled `next-up`, then the rest of the current milestone.
- **[`docs/`](docs/README.md):** how each subsystem works: formats, formulas, calibrations against Windower captures, verification commands. Read the matching doc before working in an area, and record new findings there.
- **[GitHub Issues](https://github.com/jimmy58663/GordianXI/issues):** open tasks, known gaps and bugs, grouped by [milestone](https://github.com/jimmy58663/GordianXI/milestones) and labelled by area: one milestone per open phase (MVP (Phase 5), Phase 5H: Audio, Phase 9: CI, packaging & releases), plus a Post-MVP backlog for enhancements no phase has scheduled yet. A later phase gets its milestone when it starts. Reference them from commits (`Closes #N`).
- **Git history:** what was done and when.

---

## 🏆 MVP Definition (Minimum Viable Product)
> **Goal:** A player can launch GordianXI, connect directly to a LandSandBoat private server, authenticate through a character lobby (create/select/delete a character), spawn into a zone with 3D world geometry and character models rendered, control movement and camera using customizable Keyboard/Mouse or Gamepad while being correctly blocked by walls/terrain/water instead of clipping through them, execute basic actions and slash commands via an interactive CLI console or hotkeys, view chat/vitals/inventory, and cross zonelines to new map servers without dropping session state.
>
> *MVP includes Phases 1 through 5, including sub-phases 5A-5G — World Collision & Navigation (5F) and the Character Lobby (5G) are MVP-blocking, since a client that lets players clip through geometry or cannot create/select a character without an external tool does not meet the MVP goal above. Phase 5H (Audio) and Phases 6 through 10 represent Post-MVP extensions.*

---

## 🗺️ Phases & Milestones

### ✅ Phase 1: Foundation & Client Infrastructure
Layered monorepo (five assemblies since #433: [docs/architecture.md](docs/architecture.md)), clean-room rules, Avalonia MVVM shell, encrypted account profiles, packet inspector. → [docs/app/desktop-shell.md](docs/app/desktop-shell.md)

### ✅ Phase 2: Direct Authentication
Native LSB login (`LsbLoginClient`, xiloader 3.0's TLS lobby since #656) and LSB account management (create, password, two-factor; #652); direct retail login since #537. The old bootloader proxy handoff was removed. → [docs/network/session-and-packets.md](docs/network/session-and-packets.md)

### ✅ Phase 3: Complete LSB Packet Engine & Zone Transitions
Blowfish, UDP framing, zero-allocation O(1) dispatcher, 86 S2C decoders / 77 C2S opcodes, zone transitions, datagram telemetry. → [docs/network/session-and-packets.md](docs/network/session-and-packets.md)
- Packet audit gaps closed (#1-#5); the UI that reads the new caches is tracked in #90-#95.
- Open: the [XiPackets coverage audit](docs/network/session-and-packets.md#xipackets-coverage-audit-2026-09-28) gaps still open: #117 (scheduler playback from 0x038 / 0x03A done).

### ✅ Phase 4: World State, DAT Resource Pipeline & Modular VFS
Spatial entity store, dead reckoning, state caches, DAT decoders, XIPivot-compatible VFS with hot reload. → [docs/world/world-state-and-resources.md](docs/world/world-state-and-resources.md)

### ⏳ Phase 5: Viewport Rendering, CLI Console & Input Subsystem (MVP Completion)
| Sub-phase | Status | Doc |
|---|---|---|
| Console, action service & input | ✅ Shared keyboard layouts and automatic migration; in-game validation pending | [input/console-and-input.md](docs/input/console-and-input.md) |
| 5A Graphics context & multi-box viewports | ✅ | [rendering/viewport-and-terrain.md](docs/rendering/viewport-and-terrain.md) |
| 5B Camera & zone terrain | ✅ (the zoom saved per account profile and a smooth engaged / locked-on follow (#550 #547), building interiors, the Mog House room with its exit to the city's areas, ship zones with their vessels, sea and routes (retail's ship runs from S2C 0x00A, the timetable when the server sends none), and zone visibility (culling tables, draw distances, LOD, fog scaled with the draw distance, #70, with an opt-in to draw the full zone, #500) done; open: vessel speed vs retail #457 (post-MVP)) | [rendering/viewport-and-terrain.md](docs/rendering/viewport-and-terrain.md) |
| 5C Entity models & equipment | ✅ (model-embedded idle effects done, e.g. Home Point crystal; routine playback from the network (0x038 / 0x03A), generators riding actors, door effects, time-of-day weather effects, and mounted players (chocobos and mounts, seated per race from the data, mount menu, dismount, chocobo digging), state-driven props such as campfires, crafters' work schedules (`@scd`), and the REMA / Prime weapon Afterglow from the weapon DATs (#8) done; open: actor status visuals) | [world/entities-and-animation.md](docs/world/entities-and-animation.md) |
| 5D Skeletal animation | ✅ | [world/entities-and-animation.md](docs/world/entities-and-animation.md) |
| 5D.1 Transient combat & action animation | ✅ (weapon skill, monster move, job ability and spell presentations with their cast and summon effects; melee swing pace and dual-wield packs with draw and sheathe; action freezes and actions over movement, #511; block, parry and guard from the weapon's whole-body waist-pack poses, battle skirts and robes, the hand-to-hand off-hand, #546) | [world/entities-and-animation.md](docs/world/entities-and-animation.md) |
| 5E Tier 1: sky, weather, lighting, particles | ✅ (character shadows with the Shadows setting, per-vertex terrain light with toned-down noon highlights, avatar blur aura, retail point-light rule and interior lamp glows (#428); xim ambient conversion and actor light cap checked against retail (#7 #516); dungeon and lamp-lit room lighting (#612); zone wind sway with retail's draw-distance presets (#606) and heat haze over flames (#603); open: sun direction on sloped terrain #607, Adoulin Waypoint #512, lighting and fog against vanilla retail #653, graphics presets #658) | [sky-and-weather](docs/rendering/sky-and-weather.md), [lighting](docs/rendering/lighting.md), [particles](docs/rendering/particles.md) |
| 5E Tier 2: stock DAT 2D UI | ⏳ HUD, chat and log, config pages, command menu, shop, name plates, event dialog (with guild recipe lists and Cancel where the script allows it), check window, treasure pool, magic / abilities, items / equipment (temporary items first #596), key items and equipment sets, macro palettes and editor windows, synthesis (menu, grid, History, crystal effect) and guild shop windows, the Auction House (browse, price history, bid, sell, Sales Status) and Blue Magic Set Spells windows, the Party menu (lists, flags, languages, distribution, alliance, level sync, Disband; Rearrange still to do), Search, Linkshell and Communication (friend list, emotes) and the engaged HP / MP / TP block, the Status window (profile, job and master levels, skills, currencies, merits, job points and alter ego points with spending, the Unity windows with the Unity chat setting, play time), the Map window (zone maps on the floor the character stands on, pan and zoom, Change Map, position dot, home point crystals and survival guides #481 #479), the event map (intro map tutorial, home point map), the compass above the log (radar, day, time, map square, weather icons #604), View House (storage beside the inventory), the Mog House (moogle menu, furniture in the home nation's room #591, Layout with its top-down camera, Open Mog, Remodel, mannequins; #93), the keyboard key assignment windows with retail's compact keys (A / D and Q / E as the sticks), the help bar over open menus, the sub-target cursor with its AoE range guide on the zone geometry (#356) and its range colour (#589), `/sea` with its filters, trade (player trade with both offers and NPC hand-over) and Missions, Quests and Region Info (mission and quest pages, Records of Eminence objectives taken and removed, the conquest map with its cursor and region labels; Besieged, Campaign, Colonization #492) done, with one shared text wrap for description boxes and button hints matching the controller (Xbox / PlayStation glyphs); remaining windows and menus in the MVP milestone | [ui/stock-ui.md](docs/ui/stock-ui.md) |
| 5E Tier 3: ImGui overlays, UI suppression API, perf overlay | ⏳ ImGui layer with mouse and keyboard input, performance overlay (Ctrl+F12 / `/perf`), position overlay (Ctrl+Shift+F10 / `/coords`) and the stock UI visibility API (`/stockui`) done, with GPU pass timings on D3D11 and Vulkan (#381) | [ui/stock-ui.md](docs/ui/stock-ui.md), [rendering/viewport-and-terrain.md](docs/rendering/viewport-and-terrain.md) |
| 5F World collision & ground physics (blocking) | ✅ | [world/collision-and-physics.md](docs/world/collision-and-physics.md) |
| 5G Character lobby, creation & deletion (blocking) | ✅ (the title fly-through and retail's select / create / delete stage, expansion banners, gamepad and Ctrl+Tab; open: lobby Config window #554, the rest of the lobby scenes #558) | [design/character-lobby.md](docs/design/character-lobby.md) |
| 5H Audio (non-blocking) | ✅ music (including the lobby title music), ambience, zone and event sound, footsteps on the dry and rain sets with footprints and foot effects (dry under a roof), and UI cues play through OpenAL Soft, with a clean-room ATRAC3 decoder; sound controls, combat / action sounds, shared hit routines, spell and ability sounds, dual-wield sounds, cast chant and release sounds, a bard's voice and instruments, and Trust appearance and departure sounds done | [design/audio.md](docs/design/audio.md) |

### 🚀 Post-MVP (Phases 6-10)
Design intent for each is in [docs/design/post-mvp.md](docs/design/post-mvp.md); issues are opened when a phase starts.
- **Phase 6:** Sandboxed Lua addon runtime, 3-tier addon action API, capability security, package manager.
- **Phase 7:** Gambit automation engine, multi-box swarm coordination, `FeatureRestrictions` kill-switch compliance.
- **Phase 8:** Multi-instance desktop shell, input broadcasting, background throttling.
- **Phase 9:** Self-updating client and cross-platform CI packaging.
- **Phase 10:** GordianXI MCP server and AI assistant tooling.
