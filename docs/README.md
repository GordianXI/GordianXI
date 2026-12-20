# GordianXI Technical Documentation

How each subsystem works, what the retail data looks like, and how our behaviour was calibrated against the legacy client (Windower captures). Project status lives in [ROADMAP.md](../ROADMAP.md); open tasks live in [GitHub Issues](https://github.com/GordianXI/GordianXI/issues).

All formats described here were researched clean-room from public sources (LandSandBoat, XiPackets, xi-tools, xi-model-viewer) and retail data; see `AGENTS.md` for the attribution rules.

| Area | Doc | Covers |
|---|---|---|
| Architecture | [architecture.md](architecture.md) | Assembly layers (Core, Engine, Addons, Automation, App), where new code goes, how the split is enforced |
| App | [app/desktop-shell.md](app/desktop-shell.md) | Avalonia shell, account profiles, packet inspector, data folder per OS, app_settings.json and the Application tab |
| App | [app/logging.md](app/logging.md) | Log folders (system, network, status, chat), levels and categories, the `logging` section of `app_settings.json`, character scope, retention |
| Network | [network/session-and-packets.md](network/session-and-packets.md) | LSB login, Blowfish, UDP framing, packet registry, 0x015 timing, packet audit gaps |
| Network | [network/retail-login-research.md](network/retail-login-research.md) | Clean-room policy for a direct, POL-bypassing retail login: repo split, off-limits research repo, spec handoff, ToS/legal caveats, guardrails |
| Network | [network/retail-login-spec-format.md](network/retail-login-spec-format.md) | Required shape of a derived retail-login spec before GordianXI implements from it |
| Network | [network/retail-login-spec.md](network/retail-login-spec.md) | The derived retail login spec (research side): endpoints, frames, crypto, test vectors |
| Network | [network/retail-login.md](network/retail-login.md) | Direct retail login implementation: classes per stage, verification, open spec questions |
| World | [world/world-state-and-resources.md](world/world-state-and-resources.md) | Entity store, state caches, DAT decoders, VFS & asset overrides |
| World | [world/entities-and-animation.md](world/entities-and-animation.md) | Character assembly, NPC/monster models, skeletal animation, combat animation plan, knockback |
| World | [world/collision-and-physics.md](world/collision-and-physics.md) | Collision soup, ground following, falling, walls, elevators, camera collision, WPOS authority |
| Input | [input/console-and-input.md](input/console-and-input.md) | Command console, `PlayerActionService`, keyboard/mouse/gamepad |
| Rendering | [rendering/viewport-and-terrain.md](rendering/viewport-and-terrain.md) | NeoVeldrid context, viewport windows, camera, terrain, back-face culling, frame tiers, render scale (SSAA) |
| Rendering | [rendering/sky-and-weather.md](rendering/sky-and-weather.md) | Sky dome, stars, moon, clouds, sun, lens flares, live weather |
| Rendering | [rendering/lighting.md](rendering/lighting.md) | 0x2F light conversion, point lights, sub-environments, actor lighting |
| Rendering | [rendering/particles.md](rendering/particles.md) | Zone particle runtime, water surfaces, emitters, weather routines |
| UI | [ui/stock-ui.md](ui/stock-ui.md) | Stock DAT 2D UI: decoders, renderer, HUD, menus, config pages, dump tooling |
| UI | [ui/macros.md](ui/macros.md) | Macro books, sets and palettes, storage, the retail macro files and their import, running macros, the macro windows, macro commands and chat placeholders |
| UI | [ui/retail-user-files.md](ui/retail-user-files.md) | The retail client's per-character `USER` files (cnf.dat colours and settings) and the retail import |
| Events | [events/vm.md](events/vm.md) | Event files, the event VM, request stacks, cutscene staging and schedulers, the event session |
| Events | [events/capture-mode.md](events/capture-mode.md) | Cutscene capture mode (`--capture`): 30 fps on a 60 Hz game clock, the per-frame timeline, the advance gate and self-press, the stamp, recording through ffmpeg |
| Design | [design/character-lobby.md](design/character-lobby.md) | Phase 5G plan (MVP-blocking) |
| Design | [design/audio.md](design/audio.md) | Phase 5H: backend recommendation, `.bgw` / `.spw` formats, music slots, ambience, footsteps, zone sound generators, event music |
| Audio | [audio/atrac3.md](audio/atrac3.md) | ATRAC3 decoding spec (clean-room): FFXI's frame obfuscation and loop points, bitstream, tables, IMDCT, gain control, QMF, reference harness |
| Design | [design/post-mvp.md](design/post-mvp.md) | Phases 6-10 |
| Project | [release-targets.md](release-targets.md) | Alpha, Beta, 1.0: what each release takes, impact labels, triage |
| Design | [design/distribution.md](design/distribution.md) | Making a release (workflow, trial builds, the macOS bundle); plans for the docs site, client updater, addon registry and patch diffs |
| Perf | [PERFORMANCE_TELEMETRY.md](PERFORMANCE_TELEMETRY.md) | Runtime performance counters |

## Reference registries

Lookup tables of the ids, codes and values the subsystems share: what each one is, what GordianXI does with it, and the source. Where our findings go beyond or disagree with the public references (XiEvents, XiPackets, LandSandBoat, xi-tools) the entry says so, so they can be shared back.

| Registry | Covers |
|---|---|
| [events/opcodes.md](events/opcodes.md) | Every event VM opcode and sub-case: layout, meaning, GordianXI status |
| [events/opcode-usage.md](events/opcode-usage.md) | How many retail events use each opcode and sub-case (generated by `EventOpcodeCensusTests`) |
| [events/schedulers-and-motions.md](events/schedulers-and-motions.md) | Scene tasks, camera and fade names, motion packages, clip and emote names |
| [events/message-codes.md](events/message-codes.md) | Control codes inside event dialog strings |
| [network/packets.md](network/packets.md) | Every world packet id, both directions: size, GordianXI decoder or builder, status |
| [world/dat-files.md](world/dat-files.md) | DAT file ids and paths, section types, encodings, decoders |
| [reference/entity-flags.md](reference/entity-flags.md) | Entity update flags, status values, retail render flag bits |
| [reference/enums.md](reference/enums.md) | Wire enums shared across subsystems (emotes, action kinds, cutscene flags...) |
| [reference/conventions.md](reference/conventions.md) | Axes, headings, units, clocks, offsets |
| [reference/calibrations.md](reference/calibrations.md) | Tuned and guessed constants, and whether retail has confirmed them |
| [reference/parity.md](reference/parity.md) | Parity inventory: every retail feature, window and text command, with its GordianXI status and issue |
| [reference/dependencies.md](reference/dependencies.md) | Every third-party package: version, latest stable, licence, maintenance, decision; the ImGui and HUD UI choice; security scanning and the licence allowlist |

## Keeping these docs useful
- One doc per subsystem. When a finding changes how something works (a new calibration, a decoded field, a corrected assumption), update the doc in the same commit as the code.
- Record the evidence with the value: which capture, zone, time of day, or reference source it came from.
- Open work belongs in GitHub Issues; a doc may keep a short "planned" section when the design notes are needed to do the work.
- When a change implements or decodes something a registry lists (an opcode, packet, file, flag or constant), update its row in the same PR. Mark what goes beyond or contradicts a public reference with **Beyond <source>:** or **Differs from <source>:**.
