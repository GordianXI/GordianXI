# Event schedulers and motions

The named resources an event script refers to: the scheduler tasks (camera shots, fades, effects) that 0x45 and its family start, the scene resource DATs they live in, the motion banks and packages of 0x5B / 0x66, the emote slots of 0x6E and the clip names a script or the client plays. How the VM runs these opcodes is in [vm.md](vm.md#cutscene-schedulers); each opcode's length and status is in [opcodes.md](opcodes.md); the models and clips themselves are in [world/entities-and-animation.md](../world/entities-and-animation.md).

Column key for every table: **name / id** | **what it is** | **where it lives** (file id; ROM path where it helps) | **used by** (opcode) | **GordianXI** (type, status) | **source**.

**Corpus counts** ("uses") come from a one-off scan of the retail install on 2026-10-01: the event DATs of 299 zones (209,144 entries, the same corpus as `EventOpcodeCorpusTests`), each entry stepped with `EventOpcodeTable`'s lengths. Only operands that read the block's immediate data are counted; a resource number held in a work value is listed as "from a work value". File ids map to paths through the root and `ROMn` VTABLE / FTABLE pairs.

## Scheduler opcodes and their file bands

Every member reads the same operands: `op p:work actor:u32 target:u32 routine:FourCC` (+ `value:work` on the start opcode). The start opcode is 17 bytes, wait and stop 15. The task's file is a fixed base plus `p`; only the 0x45 family remaps `p` (see the next table).

| name / id | what it is | where it lives | used by | GordianXI | source |
|---|---|---|---|---|---|
| main scene tasks | camera shots, fades, overlays of a cutscene | `30704 + remap(p)` | 0x45 start, 0x55 wait, 0x52 stop (also 0xA1, never used in retail) | run: `EventVm.ExecStartTask` / `ExecWaitTask` / `ExecEndTask`, `EventSceneResource.GetFileId`; 161,392 uses, 782 files, 290 zones | XiEvents OpCodes/0x0045, 0x0052, 0x0055, 0x00A1 |
| 5012 band | effect packages, one per file (below): mostly `main` (warp files 5013, 5014), `kone` / `kon1` (5034) | `5012 + p` (5013-5109 used) | 0x62 start, 0xA0 wait; no stop of its own (0xA1 stops 0x45 tasks) | run (`EventSceneResource.GetBandFileId`, #192, [#199](https://github.com/GordianXI/GordianXI/issues/199)); 4,597 uses, 91 files, 245 zones | XiEvents OpCodes/0x0062, 0x00A0 |
| 51183 band | effect tasks: `main`, `kill`, `str0`, `stop`; the eyelid opening `bl00` / `open` / `clos` / `kill` (51402) and the sky flash `mai1` / `mai2` / `stop` (51327) of Port Jeuno event 324 | `51183 + p` | 0x9F start, 0xA2 wait, 0xA3 stop | run: `EventSceneResource.GetSecondFileId`, effects by `SceneEffectPlayer` ([#192](https://github.com/GordianXI/GordianXI/issues/192)); 5,348 uses, 245 files, 222 zones | XiEvents OpCodes/0x009F, 0x00A2, 0x00A3 |
| 56685 band | effect tasks (`in00`, `mai1`, `stp1`...) | `56685 + p` | 0xBB, 0xBC wait, 0xBD stop | run (`EventSceneResource.GetBandFileId`, #192, [#199](https://github.com/GordianXI/GordianXI/issues/199)); 4,115 uses | XiEvents OpCodes/0x00BB-0x00BD |
| 67355 band | effect tasks (`s000`, `kil0`, `b000`...) | `67355 + p` | 0xC5, 0xC6 wait, 0xC7 stop | run (`EventSceneResource.GetBandFileId`, #192, [#199](https://github.com/GordianXI/GordianXI/issues/199)); 2,597 uses | XiEvents OpCodes/0x00C5-0x00C7 |
| 70435 band | effect tasks (`main`...) | `70435 + p` | 0xCD, 0xCE wait, 0xCF stop | run (`EventSceneResource.GetBandFileId`, #192, [#199](https://github.com/GordianXI/GordianXI/issues/199)); 3,789 uses | XiEvents OpCodes/0x00CD-0x00CF |
| 70691 band | effect tasks (`s000`, `gnh1`, `star`...) | `70691 + p` | 0xD0, 0xD1 wait, 0xD2 stop | run (`EventSceneResource.GetBandFileId`, #192, [#199](https://github.com/GordianXI/GordianXI/issues/199)); 2,523 uses | XiEvents OpCodes/0x00D0-0x00D2 |
| 102449 band | effect tasks (`s001`, `kl01`, `tama`...) | `102449 + p` | 0xD5, 0xD6 wait, 0xD7 stop | run (`EventSceneResource.GetBandFileId`, #192, [#199](https://github.com/GordianXI/GordianXI/issues/199)); 269 uses | XiEvents OpCodes/0x00D5-0x00D7 |
| zone schedulers | the zone DAT's own Section 0x07 routines (set pieces, doors, lamps: Alzadaal's portals `1pa1` / `1pa2` / `1pak`, Lower Jeuno's `sc00`, the `i0on`-`i3on` lamps), what an S2C 0x039 map scheduler names | the zone's model DAT (`ZoneGeometry.MapRoutines`, by directory path) | 0x2D start, 0x54 wait, 0x51 stop (`op actor:u32 target:u32 routine:FourCC`, 13 bytes); 0x60 sub 2 start with no actors (6 bytes) | run ([#226](https://github.com/GordianXI/GordianXI/issues/226)): `EventVm.ExecZoneScheduler` → `IEventVmHost.StartZoneScheduler` → `ZoneRoutinePlayer`, the wait on the routine's length from the zone DAT; 1,500 / 96 / 79 / 173 uses (many of 0x2D's and most of 0x51's are table data); actors carried but the routine plays without them | XiEvents OpCodes/0x002D, 0x0051, 0x0054, 0x0060; [particles.md](../rendering/particles.md#how-zone-routines-start-210) |
| server schedulers | actor, map and magic animation scripts sent by the server | 0x039: the zone DAT's own routines; 0x038: the caster's own routines, then `ROM/0/0`'s (`syst/acti/kesu`, `hitl`); 0x03A: the action presentation files (types 0 / 2 / 6 / 9) | S2C 0x038 / 0x039 / 0x03A | 0x039 plays the named zone routine (`ZoneRoutinePlayer`, [#210](https://github.com/GordianXI/GordianXI/issues/210), [particles.md](../rendering/particles.md#how-zone-routines-start-210)), the same player the zone scheduler opcodes above use, on the actors it names (#232); 0x038 / 0x03A play through `SchedulerPlayback` ([#311](https://github.com/GordianXI/GordianXI/issues/311), [entities-and-animation.md](../world/entities-and-animation.md#models-and-equipment-phase-5c)) | XiPackets, LandSandBoat |

**Beyond XiEvents:** the use counts, and that 0xD5-0xD7 (base 102449) belong to the family; the task names per band were read from the retail scripts.

### 0x45 remap of `p`

| name / id | what it is | where it lives | used by | GordianXI | source |
|---|---|---|---|---|---|
| `p` 0-299 | retail scene resources | 30704-31003 | 0x45 / 0x52 / 0x55 / 0xA1 | `EventSceneResource.GetFileId`; 86,565 uses | XiEvents OpCodes/0x0045 (`FUNC_DatIdHelper`), xi-tools docs/events/camera_scene_ids.md |
| `p` 300-599 | scene resources | `56641 + p` = 56941-57240 | same | same; 39,059 uses | same |
| `p` 600 and up | scene resources | `70347 + p` = 70947 and up | same | same; 35,660 uses | same |
| `p` from a work value | resolved at run time | - | same | resolved by `GetWork`; 108 uses | - |

**Differs from xi-tools:** camera_scene_ids.md marks the 600+ band as crashing the client. That is about custom files registered there: retail scripts use the band 35,660 times.

### The 5012 band (0x62 / 0xA0)

Each file 5013-5109 is one self-contained effect package, not a cutscene's scene file: a single folder (Section 0x01) named for the effect, holding one to five routines (0x07), the generators they spawn (0x05), keyframes (0x19), particle meshes (0x1F / 0x21), textures (0x20), sound pointers (0x3D) and sometimes point lists (0x3E), clips (0x2B) or a weighted mesh (0x25). None has camera Routes (0x06). Files 5013-5061 are ROM/16/75 onward (ROM/92/124-126, ROM/95/83-86 and ROM/98/11-26 for later ids), 5066-5109 ROM2/23/90-ROM2/24/5. Read from the retail install on 2026-10-03 for [#199](https://github.com/GordianXI/GordianXI/issues/199); uses are 0x62 / 0xA0 operands with a literal `p` (83 more come from a work value).

| name / id | what it is | where it lives | used by | GordianXI | source |
|---|---|---|---|---|---|
| `wp00` / `wp01` | the warp effect: `main` spawns seven generators over 150 / 170 frames; its 0x29 / 0x2E fade the actor (`wp00` white, then out over 90-150; `wp01` from nothing to white over 20-60, then as drawn over 60-120) | 5013 / 5014 (`p` 1 / 2; ROM/16/75-76); 5055 (`wp03`, `p` 43) is a copy | 0x62 (1,127 / 1,059 uses, plus 79 0xA0 waits): battlefield entry and exit (events 32000-32004) and events in many other zones | played (generators; the actor fades 0x29 / 0x2E since [#206](https://github.com/GordianXI/GordianXI/issues/206), alpha only; 0x0A is the sound) | retail DATs; LandSandBoat scripts/globals/battlefield.lua for the event ids |
| `kira` | three generators at once, 60 frames | 5015 (`p` 3) | 0x62 (252) | played | retail DAT |
| `kone` | `kone` / `kon2` spawn nine generators over 600 frames; `kon1` / `kon3` kill `g0s1` and spawn `g008` | 5034 (`p` 22) | 0x62 (`kone` 462, `kon1` 342), in Southern San d'Oria 689, Bastok Mines 205, Windurst Walls 456, Ru'Lude Gardens 10016 and Tavnazian Safehold | played: tested in-game on Southern San d'Oria `!cs 689` (2026-10-03). All four copies place the actors where only Ru'Lude Gardens has ground (height 9.0); in the other cities the camera ends up under the map, and retail shows the same view there | retail DAT; collision probe; the maintainer's retail check |
| `jobc` | `main`: eleven generators over 313 frames with Moogle meshes (`mog1`-`mog5`) | 5038 (`p` 26) | 0x62 (174), same events as `kone` | played | retail DAT |
| `kb01`-`kb07`, `kb0f` | one package per file, `main` | 5047-5054 (`p` 35-42) | 0x62 (about 50 each) in zones 100-107 | played | retail DAT |
| `cry1`-`cry3` | a routine and a sound only, no generators | 5095-5097 (`p` 83-85) | 0x62 (1 each, zone 179) | nothing drawn; the sound waits for [#167](https://github.com/GordianXI/GordianXI/issues/167) | retail DAT |
| other packages | single effects named by folder (`mbar`, `uran`, `kaka`, `sdra`, `zaid`, `kerb`, `k_wa`, `sibi`, `gene`, `cris`, `sins`, `ring`...) | the rest of 5016-5109 | 0x62 (1-158 uses each) | played | retail DATs |

**Beyond XiEvents:** what the files hold (XiEvents names only the base, 5012). Scene commands these packages use besides 0x02 / 0x03 / 0x1E: 0x01 at frame 0 of every routine read, 0x07, 0x0A, 0x0B, 0x1F, 0x29, 0x2A, 0x2D, 0x2E. 0x29 (actor colour) and 0x2E (hold) are read since #206 (*inference*, [vm.md](vm.md#cutscene-schedulers)), 0x0A / 0x0B are sounds and 0x2D stops a generator; 0x07, 0x1F and 0x2A are stepped (`SceneCommandKind.Other`).

## Shared scene resources

Two files hold the tasks most scripts share. Frame counts are 60 Hz frames (routine header +0x1C); colours are B, G, R, A bytes, 0x80 = unchanged. Command meanings: [vm.md](vm.md#cutscene-schedulers).

**30904** (`p` 200, ROM/62/110.DAT): 56 routines, 28 Routes.

| name / id | what it is | where it lives | used by | GordianXI | source |
|---|---|---|---|---|---|
| `fdo0` / `fdo1` / `fdo2` | 3D scene fade to black over 30 / 60 / 120 frames (op 0x0F to 00 00 00) | 30904 | 0x45 (1,680 / 11,672 / 745 uses) | played: `SceneCommandKind.SceneFade`, `EventPresentation` | retail DAT, 2026-09-30 / 10-01 |
| `fdi0` / `fdi1` / `fdi2` | 3D scene fade back to as drawn (0x0F to 80 80 80), 30 / 60 / 120 frames | 30904 | 0x45 (1,733 / 9,669 / 5,058) | played | same |
| `fao1` / `fao2` | 2D interface fade out (op 0x51 to 00 00 00), 60 / 120 frames | 30904 | 0x45 (9 / 0) | played: `SceneCommandKind.InterfaceFade` scales `StockUiRenderer.Opacity` | same |
| `fai1` / `fai2` | 2D interface fade back (0x51 to 80 80 80), 60 / 120 frames | 30904 | 0x45 (9 / 0) | played | same |
| `fdos` / `fdis` | despite the `fd` prefix, interface fades (0x51) out and back over 60 frames | 30904 | 0x45 (654 each) | played as interface fades | same |
| `fdol` / `fdil` | interface fade to black / to white (FF FF FF) over 300 frames | 30904 | not used by any script | would play as interface fades | same |
| `fdof` / `fdif` / `fdop` / `fdip` | named by 654 script uses each (with `fdos` / `fdis`), but not in the file | none | 0x45 | task lasts 0 frames ("no such routine" debug line) | retail DAT and scripts, 2026-10-01 |
| `ovl1` / `ovl2` | cross-dissolve between shots (op 0x10), 60 / 120 frames | 30904 (30812 has `olp1` / `olp2`, 60 / 90) | 0x45 (2,255 / 317) | played: the frame before is held and fades out (`ScenePostProcess`, #205) | same |
| `blon` / `blof` | blur on / off (op 0x0E: A0 A0 A0 30 / 0.98, then 80 80 80 00 / 1.0), 15 frames | 30904 (also 30812, 30905, 57139, 70973) | 0x45 (2,308 / 1,304) | played as the feedback motion blur (*inferred*, #205) | same |
| `c00i`-`c0bi` | twelve-direction orbit shots, 60 frames; Routes `c00i`-`c0bi` and `c00c`-`c0bc` with flag bit 0 (placed at the task's first actor). `c05i` plays Route `c05c` | 30904 | 0x45 (`c00i` 59, `c05i` 9) | played (`CameraRoute.IsActorRelative`) | same |
| `ati0` / `ati1` / `ato0` / `ato1` | short camera moves on Routes of the same names, with a blur | 30904 | 0x45 (1-2 uses) | played | same |
| `0dkn` / `1dkn` | blur pulse (0x0E to 2D / 0.92 at once, back over 40-50 frames) and two other commands (0x02, 0x1E) | 30904 | 0x45 (23 for `0dkn`) | played (0x02 / 0x1E when the file has the generator) | same |
| `fan1`-`fan5`, `hrp1` / `hrp2`, `s021`-`s038`, `6109` / `6121` / `8160` | single op 0x60 command, 0 frames (meaning not known) | 30904 | 0x45 (`fan1` 22, `hrp1` 1) | not played; task ends at once | same |

**30905** (`p` 201, ROM/62/111.DAT): 9 routines, no Routes.

| name / id | what it is | where it lives | used by | GordianXI | source |
|---|---|---|---|---|---|
| `who0`-`who3` | fade to white (op 0x72 to FF FF FF), 15 / 60 / 120 / 180 frames; `who0` / `who1` also name a sound (op 0x60 `8159` / `8158`) | 30905 (`who1` also 57004, 57163) | 0x45 (`who#` 3,786) | played: `SceneCommandKind.ScreenFlash`, white added over the scene (`EventPresentation.SceneFlash`), and the sound ([#167](https://github.com/GordianXI/GordianXI/issues/167)) | retail DAT, 2026-10-01; #192 |
| `whi0` / `whi1` | back from white (0x72 to 00 00 00), 15 / 60 frames | 30905 | 0x45 (`whi#` 2,987) | played | same |
| `qstc` | single op 0x60 command, 0 frames: sound `0008` (sound 8, `se000008.spw`), the quest-complete jingle; xi-tools reads it as the cue that closes a quest scene. The trust NPCs' cipher events start it on their last tick (Southern San d'Oria 3503, Port Bastok 437) | 30905 | 0x45 (1,656) | played: the jingle plays to its end after the event ([#757](https://github.com/GordianXI/GordianXI/issues/757)) | xi-tools docs/events/maat_93_study.md; retail DAT; retail on local LSB, 2026-12-03 (about 4 s from the event's end) |
| `chco` | op 0x60 `8225` (sound 8225), 40 frames | 30905 | 0x45 (68) | played (the sound, [#167](https://github.com/GordianXI/GordianXI/issues/167)) | retail DAT |
| `blon` | op 0x60 `8160` only (unlike the 30904 `blon`) | 30905 | 0x45 | played (the sound, [#167](https://github.com/GordianXI/GordianXI/issues/167)) | retail DAT |

**Port Jeuno event 324** (Abyssea "A Journey Begins"; read 2026-10-02 for [#192](https://github.com/GordianXI/GordianXI/issues/192), timings from the maintainer's retail recording of 2026-10-02). Generators named in the routines live in the same file.

| name / id | what it is | where it lives | used by | GordianXI | source |
|---|---|---|---|---|---|
| `bl00` | spawn the black card `bk00` (never expires): the eyes closed, from the scene's start | 51402 (`p` 219) | 0x9F on the player | played: the screen goes black | retail DAT |
| `open` | 0x3F `bk00` -> `bk01` (black, 150 frames, fades out), spawn `md00` and the eye-shaped mask `mb00`: the eyes opening on Joachim's legs (recording about 1:48-1:50) | 51402 | 0x9F | played: the eye opens (weighted mesh `mb`, #204); the black cards' alpha fixed to retail's 2 x colour alpha, tested in-game ([#208](https://github.com/GordianXI/GordianXI/issues/208)) | retail DAT; recording |
| `clos` | spawn `bk02` (fades to black over 160 frames), 0x3F `mb00` -> `mb02` (the eye closing), then `bk00` again at 152 | 51402 | 0x9F | played | retail DAT |
| `kill` | 0x1E `bk00`: the black card goes | 51402 | 0x9F | played | retail DAT |
| `mai1` | at 242 starts `strt`, at 322 starts `loop` repeating (0x73): the magenta cloud swelling in the sky (recording about 1:13-1:28) | 51327 (`p` 144) | 0x9F on the invisible marker 0x010F608F, which 0x59 sub 5 keeps about 50 yalms up | played at the marker (it was drawn on the street, under the floor, until 0x59 sub 5 ran) | retail DAT; recording |
| `mai2` | starts `cas1` (scene colours, not played) and `kie0`, stops `loop` at 370, starts `edxx`, then `tama` repeating: the white burst, the rings and the beam (about 1:28-1:38) | 51327 | 0x9F | played except `cas1`'s colours | retail DAT; recording |
| `stop` | 0x05 plays clip `ban2` on the actor, 0x5F stops `loop`, and `tama` after 160 frames | 51327 | 0x9F | routine stops played; the clip is not | retail DAT |
| `fall` | dozens of generators about 229 above the director (light glows, a falling beam), the black card `bl00` in front of the camera, two blur commands (0x0E) and a 0x72 flash (44 30 3A, 6 frames, back over 20) | 51328 (`p` 145) | 0x9F on the director, twice | played (the blur since #205, `wa01`'s weighted mesh `uw` since #204) | retail DAT |
| `s002` / `kil2` | spawn the sparkles `tub5` / `tub6` (auto-running, in front of the camera, 0.5 out) / kill them: they float through the scene from 15.6 s to 48.4 s | 70443 (0xCD `p` 8) | 0xCD on the player | played: an auto-running generator of a scene file emits from its spawn until it is killed | retail DAT; script trace |
| `se00`, `0pro`, `kpro`, `0rak`, `krak`, `ke00`, `0dkn` | spawn and kill the file's seven generators, all sounds (link type 0x3D: `1080`, `8238`, `4053`, `2088`, `6041`, `7124`, `7a24`) on the player and the marker | 57129 (0x45 `p` 488) | 0x45 | nothing to draw; the sounds wait for [#167](https://github.com/GordianXI/GordianXI/issues/167) | retail DAT |

## Task names

The routine FourCC is a literal in the opcode (not a work reference). Shapes over all 0x45 uses:

| name / id | what it is | where it lives | used by | GordianXI | source |
|---|---|---|---|---|---|
| `sNNN` (`s000`, `s001`, ... `s00s`, `s01n`, `sscb`) | a camera shot: its op 0x04 plays Route `cNNN` of the same file (e.g. `s002` -> `c002`, 1080 frames in 30840) | the cutscene's own scene DAT (Port Bastok intro: 30840 = `p` 136, ROM/62/88) | 0x45 (58,596) | played: `CameraRoute`, `ViewportCamera.SetEventView` | retail DATs, 2026-09-30; xi-tools docs/events/scene_dat_writer.md |
| `wNNN`, `xNNN`, `yNNN`, `zNNN`, `qNNN`, `rNNN` | other shot series (Maat's test uses `w005`-`w014`) | the scene's DAT | 0x45 (`z###` 1,621, `y###` 1,434, `r###` 1,264, `x###` 963, `w###` 895) | played when the routine has op 0x04 | xi-tools docs/events/maat_93_study.md |
| `fdo?` / `fdi?` / `fao?` / `fai?` / `ovl?` / `blon` / `blof` / `who?` / `whi?` / `qstc` | the shared fades and cues | 30904, 30905 | 0x45 | see the tables above | - |
| `main`, `kill`, `stop`, `str0`, `star`, `mai1` / `mai2`, `kil0`... | effect tasks (generator spawns, op 0x02, and others) | the 5012 / 51183 / 56685 / 67355 / 70435 / 70691 / 102449 bands, and some 0x45 files | 0x62, 0x9F, 0xBB, 0xC5, 0xCD, 0xD0, 0xD5 (and 0x45) | played for every band (`SceneEffectPlayer`, [#192](https://github.com/GordianXI/GordianXI/issues/192)) | retail DATs; #192 |
| `xxxx`, 0 | "no routine": the motion opcodes start nothing | - | 0x2C / 0x5B / 0x66 | skipped (`ExecEntityMotion`) | XiEvents OpCodes/0x005B |

The scene DAT layout (`evte`, Route sections 0x06, routine sections 0x07, generators, `end`) and the Route fields are in [vm.md](vm.md#cutscene-schedulers) (`EventSceneResource`, `CameraRoute`, `SceneRoutine`).

## Motion resources

| name / id | what it is | where it lives | used by | GordianXI | source |
|---|---|---|---|---|---|
| own routines | a routine of the actor's loaded model (`dead` 675 uses, `corp` 594, `tlk0` 469, `clp0` 405, `bind` 353, `tlk1` 332, `hap0` 260, `cabk` 222...) | the model's DATs | 0x2C (8,340) | `EventMotionSource.Own`, `ActionMotion.EventMotion`; its effects as S2C 0x038's (`ActorEffectRequest.FromEvent`, #750): the model's generators of that name (`bind`), the shared `ROM/0/0` routine of that name (`kesu` 100 uses, `deru` 5) | XiEvents OpCodes/0x002C; xi-tools docs/cutscene_authoring.md |
| event motion bank `n` (`mot_`) | gesture routines and their clips loaded onto the actor first | `32104 + n` (n < 512), `49135 + n` (< 1024), `56345 + n` (< 2048), `59739 + n` (< 3072), `66339 + n` | 0x5B (57,189 uses of 2,505 banks: 20,522 / 7,327 / 9,509 / 12,194 / 7,557 per band; 80 from a work value) | `EventVm.MotionBankFileId`, `EventMotionBank`, `EventMotionSource.Bank` | XiEvents OpCodes/0x005B (ReadEventMotionRes) |
| bank 0 | `tlk0` / `tlk1`, `thk1` / `thk2`, `pas0` | 32104 (ROM/68/76) | 0x5B | as above | retail DAT, 2026-10-01 |
| bank 70 | `tlk0` / `tlk1`, `tla0-1`, `tlb0-1`, `tlc0-1`, `thk0-2`, `oti0-1`, `oro0-1`, `pas0`, `std0` | 32174 (ROM/69/18) | 0x5B | as above | retail DAT |
| motion package `n` | the player-model gesture set of 0x66: with the waist part | `32360 + 2n` (twin `32361 + 2n`, presumably for robe bodies) | 0x66 (35,801 uses of 194 numbers; 1,960 from a work value) | `EventMotionBank.PackageFileIds` (packages 0-69; 70-139 below), `EventDialogController.LoadMotionPackage`, `EventMotionSource.Package` | XiEvents OpCodes/0x005B (ReadTpcEventMotionRes); file ids found in the retail DATs, 2026-10-01 |
| motion package `n`, no waist | the same set without part 2; used when the first file has no routines (package 29: 32418 empty, 32741 holds it) | `32712 + n` | 0x66 | fallback in `LoadMotionPackage` | retail DATs |
| package 0 | the default humanoid talk set: `tlk0` (848 uses), `ten0` (523), `tlk1`, `thk1`, `thk2`, `ten1`, `dis0`, `pas0`, `tlk2`, `ten2` | 32360 (ROM/70/73), 32712 | 0x66 (2,648) | loaded | xi-tools docs/cutscene_authoring.md; retail DAT |
| packages 20, 21, 29 | San d'Oria talk, salute and thought sets, Elvaan skeleton | `32360 + 2n` / `32712 + n` | 0x66 (1,743 / 252 / 3,329) | loaded | [vm.md](vm.md#cutscene-schedulers), #176 |
| package 12 | Cornelia's `kka0` | `32384` / `32724` | 0x66 (101) | loaded | xi-tools docs/cutscene_authoring.md |
| packages 70-139 | the race sets table, ten packages per player race: 70-79 Hume male, 80-89 Hume female, 90-99 Elvaan male, 100-109 Elvaan female, 110-119 Tarutaru, 120-129 Mithra, 130-139 Galka, the same kinds at the same place in each ten (n0 `atp0` / `atp1` / `ec00` / `eca0`, n1 `pas0` / `llz0`, n2 `kak0` / `esu0`, n3 `dak0`-`dak3`, n4 `pia0`-`pia2` / `pos0`, n5-n6 `han0`-`han7`, n7 `boo0`; n8 and n9 vary) | `61171 + n` (61241-61310); the two tables above hold other gestures there (32500, package 70 by the first table, has `afr0` / `ure0`) | 0x66 (1,264 uses with a literal package: 1,220 name a routine of this file, none one of the other tables; the other 44 name routines found in none) | `EventMotionBank.PackageFiles` ([#209](https://github.com/GordianXI/GordianXI/issues/209)) | corpus scan and retail DATs, 2026-10-03 |
| package `slot · 10 + 70`, `atp0` | Port Jeuno 324's look up: one clip (`pcd`) held until the next motion, the face tilted about 28 degrees up (head joint against the bind pose, same on every race) | 61241 + 10 · slot | 0x66 from a work value: the player's block reads its race (fact 0x7F07), takes 1 off (2 above 5), multiplies by 10 and adds 70 (subroutine at 23851) right after the 0x7B that ends its look at the flash marker | loaded ([#209](https://github.com/GordianXI/GordianXI/issues/209)); before, the first table was read and nothing played, so the head fell level at the cut | Port Jeuno 324 script, retail DATs and the maintainer's retail recording (front shot about 1:17.3-1:21, the face up throughout) |
| packages 140-209 | the second race sets table, the same ten-per-race layout (140-149 Hume male ... 200-209 Galka): n0 `mab0` / `mab1` / `mab2` / `mal0`-`mal2` / `orz0` / `itm0` / `ama0` / `aru0` / `mot0`-`mot2`, n1 `kiz0`-`kiz3` / `kizl` / `kizm` / `oou0`-`oou2`, n2 `kru0`-`kru2` / `slo0` / `slo1` / `mou0` / `dai0`, n3 `hnd0` / `wnd0` / `itm0` / `ded0`, n4 `uku0` / `bun0` / `bunl` / `mag0`, n5 `tri0` / `syo0` / `syo1` / `bun1`, n6 `fyu0` / `met0`, n9 the race's talk set `tlk0` / `tlk1` (149 adds `thk0` / `thk1` / `sas0` / `sas1` / `ude0` / `uyes`, 169 `kya0`, 189 `lk00`); n7 and n8 vary by race (148 `bed0`-`bed2` / `ita0`-`ita1`, 157 `sad0`-`sad1` / `cry0`-`cry1`, 158 `tla0`-`tla2` / `tlk0`-`tlk2`, 197 `goh0`-`goh2`, 198 `tob0`-`tob2` / `toa1`-`toa2`; empty for the other races) | `87685 + n` (87825 = ROM/293/99 to 87894 = ROM/294/40). The waist parts (clips `...2`, no routines) are 70 files on, `87755 + n` (87895-87964), and again at `87825 + n` (87965-88034), presumably for robe bodies; neither is read, as for 70-139 (whose waist parts are at `61241 + n`, 61311-61380) | 0x66 (2,236 uses with a literal package in the linear count of the row above, 1,310 reachable from an event: all but 3 name a routine of this file (158's `pnt0` / `pnt1`, 169's `thk2` are in no file of the table). Upper Jeuno 10221, Northern San d'Oria 898, Bastok Markets 591, Windurst Walls 532 and Port Bastok 465 branch per race with a literal package) | `EventMotionBank.SecondRaceSetFileBase`, `RaceSetFileId` ([#228](https://github.com/GordianXI/GordianXI/issues/228)) | corpus scan of zones 0-299 matched against the routine names of every DAT in the file table (109,443 ids), 2026-10-03 |
| packages 210-279 | the third race sets table: n0 `uku0`-`uku2` / `ukul` / `gek0`, n1 `ihe0` / `tob0`, n2 `wlk0` / `wlk1` / `run0` / `run1` / `fra0` / `fra1`, n3 `fyu0`-`fyu3`, n4 `mae0` / `mae1` / `hav0` / `ed01` / `ed02`, n5 `jyo0`; n6-n9 are 48-byte placeholders | `102029 + n` (102239 = ROM/339/41 to 102308 = ROM/339/110); waist parts from 102309, not read | 0x66 (104 uses: 102 name a routine of this file; the other 2, Selbina 1112 / 1113, ask package 238 (an empty placeholder) for `tlk0`). Users: Empyreal Paradox (36), Desuetia - Empyreal Paradox (290), Reisenjima Sanctorium (293), Jade Sepulcher (67), West Sarutabaruta (115), Castle Zvahl Keep (162) | `EventMotionBank.ThirdRaceSetFileBase` ([#228](https://github.com/GordianXI/GordianXI/issues/228)) | same scan |
| packages 280 and up | nine numbers in zones 0-299 (337, 483, 627, 1310, 1443, 2134, 2158, 2161, 2404; 25 uses), each naming routines that the 0x5B bank file of that number holds: 1443's `tla0` / `tla1` / `tlb0` / `tlb1` at 57788 (`56345 + n`), 2158's `sai1` at 61897 and 2161's `tlk0` / `sai1` at 61900 (`59739 + n`; Windurst Waters 991, Southern San d'Oria 3521, Bastok Mines 604, Windurst Walls 541), 2134's `tha0` / `tha1` at 61873, 627's `won2` / `wof2` at 49762 (`49135 + n`; routines over clips the file lacks), 1310's `tlk0` at 57655, 337's and 2404's `tlk1` at 32441 / 62143. 483 (`wof2`, Ru'Lude Gardens 10050) has no routines at 49618 | the 0x5B bands, `EventVm.MotionBankFileId` | 0x66 (25 uses, 24 name a routine of that file) | read as a bank (`EventMotionBank.PackageFiles`, [#228](https://github.com/GordianXI/GordianXI/issues/228)). **Provisional:** whether retail plays them or ignores the package is not verified; the files match too exactly to be chance, so the gesture the author named plays | same scan |
| packages 9, 19, 29, 39, 49, 59, 69 | the race sets, package = skeleton slot · 10 + 9 (Hume male 9, Hume female 19, Elvaan male 29, Elvaan female 39, Tarutaru 49, Mithra 59, Galka 69): `sha0` kneels (Tarutaru hunch over, `rh0` / `rh1`), `sha1` gets up (not in 29, 39, 49), `sit0` / `sitl` / `sit1`, `sir0-1`, `tlk0-1`, `thk1-2` | `32712 + n` (32721, 32731, ... 32781; the first table is empty for them) | 0x66 from a work value: Port Jeuno 324 reads the actor's race (fact 0x7F07), takes 1 off (2 above 5: the Tarutaru share a skeleton), multiplies by 10 and adds 9, in a subroutine of each block (Joachim's at 94, the player's at 23814) | loaded. The "package -1" first noted in [#193](https://github.com/GordianXI/GordianXI/issues/193) was this formula run with no race (0) | Port Jeuno 324 script and retail DATs, 2026-10-02 |
| idle name | the idle the actor returns to (`idl0` 3,283 / 4,320 uses, `dft0` 23 / 45, `chi0`, `id10`, `1tl0`) | the actor's model | 0x5E / 0x6B | name not used; the entity's own idle plays (`ResetMotion`) | XiEvents OpCodes/0x005E, 0x006B |
| stop / wait by tag | ends or waits for the gesture of that FourCC | - | 0x50 / 0x53 | `Scene.EndEntityAction`, `ActionMotion.EventMotionStop` | XiEvents OpCodes/0x0050, 0x0053 |

**Beyond XiEvents and xi-tools:** the package file ids (XiEvents names ReadTpcEventMotionRes but not its files; xi-tools' cutscene docs give package numbers, not files), the default talk set of package 0 confirmed in the retail file, the race sets 9-69, the three race sets tables of packages 70-139 at `61171 + n` (#209), 140-209 at `87685 + n` and 210-279 at `102029 + n`, and that the scripts' package numbers from 280 on are 0x5B bank numbers (#228, the last provisional).

## Clip and routine names

Routines (Section 0x07) play clips (Section 0x2B). A routine names a clip by its three-letter stem and a wildcard (`tl1?`); a clip's last digit is its body-region part on fixed NPC models, emotes and packages: 0 legs, 1 upper body with the weapon joints, 2 waist. `EventMotionBank` and `EntityModelLoader.JoinBodyRegionParts` join the parts under the stem when they drive disjoint joints; on a model whose same-stem clips overlap (variants, not body regions) the stem is part 0 (#75; [world/entities-and-animation.md](../world/entities-and-animation.md)).

| name / id | what it is | where it lives | used by | GordianXI | source |
|---|---|---|---|---|---|
| `idl0` / `idl`, `std0`, `1dl` / `2dl`, `1tl` / `2tl`, `gid`, `gud`, `btl`, `cmb` | idle and combat stances (by weapon count) | the model's DATs | client (no opcode); 0x5E / 0x6B name `idl0` | `NpcStanceResolver.TryGetClip` fallback lists | retail DATs |
| `wlk0`, `run0`, `mvb`, `mvl`, `mvr`, `cwlk`, `crun` | locomotion | the model's DATs | client; event walks 0x1F | `NpcStanceResolver` | retail DATs |
| `dft0` | an idle name some scripts give 0x5E / 0x6B | - | 0x5E / 0x6B (23 / 45 uses) | not used | corpus scan |
| `tlk0` / `tlk1` / `tlk2` | talk gesture (legs / upper body / waist) | banks and packages | 0x5B / 0x66 / 0x2C | played | retail DATs |
| `thk0`-`thk2`, `ten0`-`ten2`, `dis0`, `pas0`, `tla0`-`tlc1`, `oti0-1`, `oro0-1` | think, other talk and gesture variants of the talk sets | package 0, bank 70 | 0x5B / 0x66 | played | retail DATs |
| `sha0` / `sha1` | kneel down and hold the kneel (the last clip loops until replaced) / get up | race packages 9-69 | 0x66 | played; the kneel holds until `sha1`, a reset or the event's end | [#193](https://github.com/GordianXI/GordianXI/issues/193); the retail recording of Port Jeuno 324 shows Joachim kneeling and the Tarutaru player hunched over from the wake-up to about 2:34, both standing by 2:49 |
| `corp` | lie on the ground: the PC corpse pose (`cor?` for 2 ticks, held) | the race base motions (`ROM/27/82`, ...) | 0x2C | played and held like `sha0` | retail DAT, #193 |
| `kka0` | Cornelia's gesture | package 12 | 0x66 | played | xi-tools docs/cutscene_authoring.md |
| `ati0`-`ati9`, `atnn`...`atwn` (by bearing, #637), `atf0` / `atb0` / `atl0` / `atr0`, `cni0`..., `ca??` -> `sh??`, `cm0` | combat routines | the model's DATs | S2C 0x028 (not events) | `ActionMotion` | [world/entities-and-animation.md](../world/entities-and-animation.md) |
| `mou4` | talking mouth: the mouth joint over 31 frames at 15 fps (2 s, three flaps), looped for a spoken line's flaps (one per 17.8 characters) | every humanoid skeleton (Hume male joint 54, Hume female 32, Elvaan male 34, Elvaan female 63, Tarutaru 11, Mithra 46, Galka 44) | client, on each line an actor speaks (0x1D / 0x2B) | `FaceMotion.MouthClip` | retail skeletons, 2026-10-01 (#185) |
| `eye3` | blink: the eyelid joints close and open in 4-11 frames | every humanoid skeleton (Elvaan male 33 and 42, Tarutaru 14-17) | client, at random 2-6 s (not measured); off while an event's 0x81 says so | `FaceMotion.BlinkClip` | same |
| `chor` / `coff` / `cdam` | chocobo dig (`chh`, 168 ticks) / dismount / (not played) | the chocobo riding packs (`ROM/90/14` + 6 per race), the chocobo race `ROM/169/11`, the mount rider packs (`ROM/351/61` + 3 per race: `coff`, `cdam`) and every mount DAT (`moun/coff`, `moun/cdam`) | client, on S2C 0x02F (`chor`) and when a player dismounts (`coff`) | `MountTransitions` ([#437](https://github.com/GordianXI/GordianXI/issues/437)) | retail DATs, 2026-10-24 |
| `em00`-`em07` | the eight emote routines of one emote file | the race's emote files (next section) | 0x6E | renamed `emote<id>` by `EmoteMotion.LoadBank` | retail DATs, 2026-10-01 (#176) |
| `clp0` / `clp1` / `clp2`, `bow?`, `kne?`, `sl1?`-`sl3?`... | emote clips by part | emote files (+6 for part 2) | 0x6E; 0x2C (`clp0` 405 own uses) | joined by stem | same |

## Emotes (0x6E)

0x6E reads an actor and a work value: low byte = emote id (the ids of C2S 0x05D and LandSandBoat's `Emote` enum), high byte = a variant. `EmoteMotion.Slot` maps the id to a slot; slot `s` is routine `em0(s % 8)` of emote file `base + s / 8`, its waist part in `base + 6 + s / 8`.

**Emote files per race** (`EmoteMotion.FileNumber`, folder * 1000 + file; source xi-tools src/xi/entity/anim/xi_export.py `_EMOTE_MOTION_FILE`):

| name / id | what it is | where it lives | used by | GordianXI | source |
|---|---|---|---|---|---|
| Hume male | emote files | 32040 = ROM/32/40 (waist ROM/32/46) | 0x6E | `EmoteMotion` | xi-tools; retail DAT (`em00`-`em07`, clips `bow`, `poi`, `sl1`-`sl3`, `kne`, `lau`, `wee` in ROM/32/40) |
| Hume female | emote files | 37013 | 0x6E | same | xi-tools |
| Elvaan male / female | emote files | 41114 / 46075 | 0x6E | same | xi-tools |
| Tarutaru male / female | emote files | 51037 / 51071 | 0x6E | same | xi-tools |
| Mithra | emote files | 56041 | 0x6E | same | xi-tools |
| Galka | emote files | 61008 | 0x6E | same | xi-tools |
| robe bodies | said to use +12 for part 2 | - | - | not done | xi-tools |

**Slot table.** Clips read from the Hume male files (2026-10-01, [world/entities-and-animation.md](../world/entities-and-animation.md)); "uses" = 0x6E immediates over all zones; names from LandSandBoat src/map/enums/emote.h.

| id | name | slot | file / routine | clip | uses | GordianXI |
|---|---|---|---|---|---|---|
| 0 | Point | 1 | +0 `em01` | `poi` | 571 | played |
| 1 | Bow | 0 | +0 `em00` | `bow` | 352 | played |
| 2 | Salute | 2-4 by variant (0-2) | +0 `em02`-`em04` | `sl1`-`sl3` | 446 (variant 0: 225, 1: 114, 2: 107) | played; variant as the slot offset (presumed nation, not verified) |
| 3 | Kneel | 5 | +0 `em05` | `kne` | 30 | played |
| 4 | Laugh | 6 | +0 `em06` | `lau` | 340 | played |
| 5 | Cry | 7 | +0 `em07` | `wee` | 152 | played |
| 6 | No | 8 | +1 `em00` | `den` | 1,220 | played |
| 7 | Yes | 9 | +1 `em01` | `nod` | 2,324 | played |
| 8, 9 | Wave, Goodbye | 10, 11 | +1 `em02`, `em03` | `wav` | 269 / 42 | played |
| 10 | Welcome | 12 | +1 `em04` | `wel` | 248 | played |
| 11 | Joy | 13 | +1 `em05` | `gla` | 456 | played |
| 12 | Cheer | 14 | +1 `em06` | `che` | 286 | played |
| 13, 14 | Clap, Praise | 15, 16 | +1 `em07`, +2 `em00` | `clp` | 428 / 123 | played |
| 15 | Smile | 17 | +2 `em01` | none (face only) | 4 | nothing plays |
| 16, 17 | Poke, Slap | 18, 19 | +2 `em02`, `em03` | `pok` | 153 / 1 | played (a player's `/slap` plays nothing, as retail; slot 19 is the player's `/doubt`) |
| 18 | Stagger | 20 | +2 `em04` | `sta` | 55 | played |
| 19 | Sigh | 21 | +2 `em05` | `sig` | 307 | played |
| 20 | Comfort | 22 | +2 `em06` | `cmf` | 90 | played |
| 21 | Surprised | 23 | +2 `em07` | `sur` | 988 | played |
| 22 | Amazed | 24 | +3 `em00` | `why` | 527 | played |
| 23 | Stare | 25 | +3 `em01` | none | 0 | nothing plays |
| 24 | Blush | 26 | +3 `em02` | `blu` | 108 | played |
| 25 | Angry | 27 | +3 `em03` | `ang` | 341 | played |
| 26 | Disgusted | 28 | +3 `em04` | `ups` | 347 | played |
| 27, 28 | Muted, Doze | 29, 30 | +3 `em05`, `em06` | none | 0 / 1 | nothing plays |
| 29 | Panic | 31 | +3 `em07` | `pan` | 461 | played |
| 30, 31 | Grin, Dance | 32, 33 | +4 `em00`, `em01` | none | 3 / 0 | nothing plays |
| 32 | Think | 34 | +4 `em02` | `thk` | 455 | played |
| 33 | Fume | 35 | +4 `em03` | `fum` | 93 | played |
| 34, 35 | Doubt, Sulk | 36, 37 | +4 `em04`, `em05` | none | 87 / 78 | nothing plays for 0x6E; a player's plays slot 19 / 21 (next section) |
| 36 | Psych | 38 | +4 `em06` | `gut` | 456 | played |
| 37 | Huh | 39 | +4 `em07` | `rx0` / `rs0` / `rx2` (a crouch: the race's rest down, `rs0` held, rest up) | 39 | played for 0x6E; a player's `/huh` plays slot 24 (next section) |
| 38 | Shocked | 40 | +5 `em00` | `def` | 96 | played |
| 39-45 | (39), Logging, Excavation, Harvesting, Hurray, Toss, (45) | 41-47 | +5 `em01`-`em07` | none | 39: 101, 40-42: 35 / 57 / 27, Hurray 311 (variants 0-6), Toss 41, 45: 78 | nothing plays |
| 46-75 | 46 and 48-57 (no name), Dance1-Dance4 (65-68), Bell (73), Job (74), 75 | none | - | - | 46: 56, 48-57: 68, 65-68: 118, 73-75: 8 | not mapped for 0x6E (`Slot` returns -1); a player's dances, bell and job emotes play (next section) |

**Beyond LandSandBoat / xi-tools:** the slot order (point and bow swapped, three salute slots, then id + 2) and the clips per slot were read from the retail files; the variant values seen for Salute (0-2), Hurray (0-6) and Job support a variant byte, but its meaning is not verified.

## Player emotes (S2C 0x05A)

A player's emote (S2C 0x05A `MesNum`, everyone's in range, ours included) plays from the race's **emote block** of the client's file table, not from the event slot alone (`EmoteMotion.PlayerMotion`, #1017 / #1018). Recorded on LSB beside the retail client (Elvaan female Metronome, Bastok Mines, 2026-12-10), with the retail packet log and the retail FTABLE; evidence in the #1017 research recordings.

**Emote block** (`EmoteMotion.EmoteBlockFileId`; file index `i` is `block + i`, its waist part `block + 64 + i`, the robe-body waist part `block + 128 + i`):

| name / id | what it is | where it lives | used by | GordianXI | source |
|---|---|---|---|---|---|
| Hume male / female | block start | 10056 / 13232 | S2C 0x05A | `EmoteMotion.EmoteBlockFileId` | retail FTABLE, 2026-12-10 |
| Elvaan male / female | block start | 16408 / 19584 | same | same | same |
| Tarutaru male / female | block start | 22760 / 22984 | same | same | same |
| Mithra / Galka | block start | 26160 / 29336 | same | same | same |
| 0-5 | the first emote set (the files 0x6E reads, above) | Hume male ROM/32/40-45 | every emote below 46 | played | same |
| 6-8 | seated emotes (`dig`, `mow`, `xe0`-`xe6`) | ROM/123/13-15 | - | not played | same |
| 9 | `/hurray`, `em00`-`em06` = `ye0`-`ye6`, one per weapon draw | ROM/136/119 (Elvaan female ROM/138/5) | 43 | played | same |
| 10 | an event crouch (`rx0` + `rs0` held, `rs0` held, `rs0` + `rx2`) | ROM/136/120 | - | not played | same |
| 11 | `/toss` (`tos`) | ROM/136/121 | 44 | played | same |
| 12 | `/dance1`-`/dance4` (`em00`-`em03`, `dc0`-`dc3`) | ROM/198/3; Elvaan female ROM/197/88, Elvaan male ROM/198/9, Tarutaru female ROM/198/32 (the same clips as male's ROM/198/12) | 65-68 | played | same; Elvaan files told apart by their idle frame against each race's `/bow` |
| 13 | `/bell` (`em00`-`em07`, the same `bel` clip, one per note) | ROM/220/103; Elvaan female ROM/220/42, male ROM/220/78 | 73 | played (motion only; the note's sound is not found) | same |
| 14-16 | more bell files | ROM/223/84-86 | - | not played | same |
| 17 | WAR / MNK job emotes | ROM/259/82 (+3 a race) | 74, 75 | played with their particles | same |
| 18-26 | job pairs WHM / BLM, RDM / THF, PLD / DRK, BST / BRD, RNG / SAM, NIN / DRG, SMN / BLU, COR / PUP, DNC / SCH | ROM/259/111-119 | 76-93 | same | same |
| 27 | GEO / RUN | ROM/338/97 | 94, 95 | same | same |
| 28, 29 | 28 not read; 29 the chair set (`ce0`-`ce6`) | ROM/317/24 (28), ROM/335/36 (29) | - | not played | same |

**Commands that play another slot.** Retail plays these commands from another routine than their event slot (side-by-side recordings, frame sheets in the research folder): `/huh` (37) plays `/amazed`'s shrug, slot 24 (`why`, 152 ticks; retail 2.40-2.56 s on four races); `/doubt` (34) slot 19 (`pok`, 110 ticks, the hand to the face; retail 1.7-1.9 s); `/sulk` (35) `/sigh`'s turn, slot 21; `/slap` (17) nothing (only the log line). Slot 39, the event slot of id 37, is a crouch events use. **Beyond XiPackets / LandSandBoat**, which name the commands only.

**`/hurray`'s draw.** The echo's `Param` is the main weapon's item id (0 unarmed, XiPackets world/server/0x005A); the item table's skill picks the routine (`EmoteMotion.HurrayVariant`): sword, dagger, club, great katana `ye0`; axe `ye1`; katana `ye2`; hand-to-hand `ye3`; great sword `ye4`; great axe, scythe, polearm, staff `ye5`; unarmed `ye6`. Matched by comparing each clip's opening with the weapon's own draw clip (`in?1`) on the Elvaan female and Hume male skeletons (sword pack `ye0` within 7°, axe `ye1`, great sword `ye4`, polearm and great axe `ye5`, hand-to-hand `ye3`), and against retail recordings of each weapon (WAR / NIN / SAM with a plain weapon of each kind). Katana, great katana and unarmed match no draw clip: their routines follow the recordings (great katana, first given `ye2`, reached over the shoulder where retail draws it from the hip like the sword). **Beyond XiPackets**, which says only that a non-zero `Param` plays the armed motion.

**Dances and the bell.** `/dance1`-`/dance4` are routines `em00`-`em03` of index 12. The bell plays only with a bell in the main hand (Dream Bell 18863; LSB drops it otherwise); the echo is motion-only (`Mode` 2) with `Param` = the C2S note - 6, so c4-c5 are 0-7 (`em00`-`em07`) and c3-b3 13-19 (played as `em00`). The eight routines play the same `bel` clip; the note's pitch is a sound that is not in the routine.

**Job emotes.** `MesNum` 74-95 is 73 + the job (LSB 2026-12-10: `/jobemote brd` echoes 83 with `Param` 9). The job's file holds two jobs: `em00` the first, `em01` the second (BST / BRD: `em00` links `bst0`, `em01` `brd0`); `em00`-`em01` of index 17 are WAR and MNK, index 27 GEO and RUN. The emote routine only links the job's routine, and each job's routines, particle generators, meshes, textures and sounds sit in a directory named after it (ROM/259/114: `hm_e` with the eight `em0?`, `hm_m` with the clips `jba0` / `jba1`, then `brd0` and `bst0`, each with its own `cst0` and `kila`). The two jobs of a file reuse routine and generator names with different contents (104 differing duplicates over the eight races, e.g. Hume male WHM / BLM `8040`), so `ActionMotionLibrary.ResolveEmotePackage` builds the presentation from that directory alone (`DirectorySlice`) with a `main` linking the job's routine, and the viewport reads the generators from the same directory (`ResourceManager.GetSceneEffects(fileId, directory)`). It plays like an action's presentation (one body request carrying the asset): the body, the particles and the generators' sounds (the bard's `4015`, which retail plays 1.6 s in) toward the emote's target.

## Not done

- Scene routine ops 0x05 (motion clip on the actor: played since #238, `EventDialogController` scene motions), 0x22 / 0x7F and 0x43 / 0x46 / 0x48 / 0x54 (actor stand-ins, specular power and the actor texture wrap by xi-tools' names, not played; below and [#206](https://github.com/GordianXI/GordianXI/issues/206)). Op 0x60 (sound) is played since [#167](https://github.com/GordianXI/GordianXI/issues/167) ([audio.md](../design/audio.md#cutscene-sound-effects)). 0x29 / 0x2E are read since #206 (actor colour and its hold); the colour part (white wash, seen in `Shooting_Fish.mp4`) is #590's.
- **Held sounds, ops 0x8A / 0x8B ([#206](https://github.com/GordianXI/GordianXI/issues/206), 2026-11-18, awaits the in-game test).** `8A size delay duration name` names a 0x3D sound section of the same file and `8B` the same name later: every name in the retail files resolves to a sound of its file, and each start has its stop (30982, Jade Sepulcher event 4's file: `04se` holds `0019` = sound 10019 for 35 frames, `0s11` holds `4051` for 89, `0s05` starts `6112` and the next shot `0s06` stops it). 59 starts and 48 stops in 21 scene files (30734, 30828, 30856, 30865, 30895, 30980, 30982, 30991, 56949-57395, 70771, 70965, 71007, 71209, 71210). GordianXI plays the sound from the 0x8A like a sound generator (the file's own looping, at the task's actor) and stops it at the 0x8B (`SceneCommandKind.HeldSound` / `StopHeldSound`, `EventPresentation.AddSounds`; the event's end stops it too). *Inference* from the data: no reference names the ops, and the capture `Zone67_CS4.mp4` was not timed against them.
- **Census of the other unknown scene ops (#206, 2026-11-18, every routine of the 3,359 scene and effect-package files in the scheduler bands that parse):** 0x22 84 uses in 57 files (always at a routine's frame 0, no operand: 5019 `main`, the `sub0` of 5104-5109, 51268, 51316 `strt`, 51327...), 0x43 94 in 41, 0x46 208 in 50, 0x48 44 in 16, 0x54 26 in 23, 0x7F 15 in 9 (5036, 5069-5071, 51230, 51316, 51317, 51327, 51341), 0x15 164 in 107 (no operand, at frame 0 of routines that spawn generators: 56746 / 56747 `arm_/mg01`-`mg03`, `hd01`, used in Jade Sepulcher event 4). Many sit in the 0x62 effect packages (5019, 5022, 5036, 5037, 5069, 5098, 5104-5109), so a scene that starts one of those (via 0x62) is the next place to look. **Port Jeuno 324's explosion (`Zone246_CS324_SkyExplosion_2026-10-01.mp4`, 2026-11-18):** the glow grows from a small pink disc at about 1:13 to a large one by 1:20, turns to a white core with a pink ring and coloured rays at 1:24-1:27, then a purple sphere and a thin beam 1:28-1:36, and white from 1:37. `cas1` (51327, 343 frames = 5.7 s) can be only one of these phases, most likely the core-to-rays stretch, and its 0x46 alpha profile (0 over the first 35 frames, up to 0x3A at frames 35-40, then down to 0x28, 0x20, 0x0A and 0 by frame 329) fits a quick flare that fades over about 5 s; the camera cuts between shots of the sky and the town too often to measure a brightness curve against it, and nothing in the video isolates 0x43 (a float 1.1 over 330 frames), 0x48 (0.02 over 330) or 0x54 (`uv`, 0x44). Not implemented. None of these ops is used by the scenes of the four retail captures read for #206 / #217 (`Shooting_Fish.mp4`: 5013 / 5014; `Deraquien.mp4`, `Cacaroon.mp4`: no scene files; `Zone67_CS4.mp4`: 30904, 30905, 30982, 51310, 51437, 56691, 56746-56748), apart from 0x15, whose effect the capture cannot isolate.
- **Names and pattern of the unknown scene ops (#206, 2026-12-13).** xi-tools names them in its routine opcode table (`src/xi/ability/xi_inspect.py`, read only): 0x15 / 0x16 "SpawnDoll" (a still stand-in copy of the caster / target that the rest of the routine plays on), 0x22 / 0x23 "TrackingDoll" (a copy that follows the real actor), 0x40 / 0x41 "ActorWrapTexture", 0x42 / 0x43 "ActorWrapUV", 0x44 / 0x45 "ActorWrapColor", 0x46 / 0x47 "ActorColorFade", 0x49 "ActorDistortion", 0x7F "SpecularPower"; its effect doc (`docs/fx/effect_system.md`) sums up 0x40-0x47 as a texture overlaid on the source or target actor. It does not name 0x48 or 0x54. Read against the retail routines (scratch dump of 51327, 5019, 5022, 5036, 5037, 5069, 5098, 5104, 5107), the ops come as one set: a texture of the same file named by 0x40 (`un  ` in 5104 / 5107, `lp  ` in 5069, `sf  ` in 5098 `cef0`, `ei31` in 5022) or by 0x54, which adds a word (0x44 or 0x48) to the name (`uv  ` in 51327 `cas1`, `mba1` in 5019, `un  ` in 5036 / 5037 `kp00`); a 0x46 colour that starts at alpha 0 and rises (80 80 80 19, 62 80 80 5A, 07 00 0B 80) then falls back to alpha 0; one float in 0x43 over the same span (1.1 in 51327 and 5069, 0.64 in 5019, 1.42 and -1.53 in 5036 / 5037, 1.9 in 5098, 0.6 in 5104 / 5107), set back to 0 by a last 0x43 at the end; 0x42 (5022: 0 at frame 0, then 3.0) and 0x48 (0.02 in 51327, 0.01 in 5022) floats alongside. 0x7F carries 0 or 0x80 (`s000` of 51327 and 5069: 0x7F 0 at frame 0 with 0x29 to 80 80 80 80, as a reset would; 5036 `main`: 0x80 at frame 0, 0 at frame 142). *Inference*, consistent with xi-tools: the texture is drawn over the actor's model, tinted and faded by 0x46, its UVs moved by the 0x42 / 0x43 / 0x48 values; Port Jeuno 324's `cas1` then puts a moving `uv` texture on its invisible marker 0x010F608F, which would draw nothing unless the marker has a model. **Beyond xi-tools:** the 0x54 form with its extra word, the ranges above, and 0x48 used with them. Retail capture (local LSB, 2026-12-13, Gemini): Cloister of Gales `!cs 32003` "Run away" (Retail Captures `206-cloister-of-gales-cs32003-pkg5107-actor-wrap.mp4`), which starts 5107: the wind protocrystal's surface brightens and its sheen moves over about 5 s while Gemini walks into it, then the screen goes white and Gemini stands at the entrance. The footage does not separate an overlay on the crystal from the crystal's own look and the package's generators, so it settles none of the values. Not implemented: the renderer would need a second, textured pass over an actor's model. What would settle it: a GordianXI render of the same scene beside the capture once a wrap pass exists, or a close shot of a player during 5104-5109 (the player's own `gh00` / `gh10` clips run there).
- The race sets' waist parts (70 files on from each table) and the robe-body twins; whether retail honours 0x66 package numbers from 280 on as bank numbers ([#228](https://github.com/GordianXI/GordianXI/issues/228), provisional).
- Emote ids 39-42 and 45-64 (event-only or the gathering motions; the seated emotes and the event crouch of the emote block are not mapped); robe-body emote waist parts (`block + 128`); the bell note's sound; ROM/223/84-86 (more bell files, not read).
