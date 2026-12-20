# Wire Enums

> Scope: the numeric ids that travel on the wire or in retail data and that more than one GordianXI subsystem reads: emotes, action kinds and action results, cutscene mode flags, party kinds, weather, the two different "status" enumerations, sub-animation values, entity kinds, position modes, races and jobs, item containers, equipment slots and item targets. Each table gives the value, its name, the reference it comes from and the GordianXI type that holds it; every type was checked in `src/`. Flag words of the entity updates are in [entity-flags.md](entity-flags.md); units and clocks in [conventions.md](conventions.md). Date of this pass: 2026-10-01.

## Emotes (C2S 0x05D `Number`, event opcode 0x6E)

GordianXI type: `EmoteId` (`Network/Packets/CombatPackets.cs`), written by `CombatPacketBuilder.BuildEmoteRequest` (payload 6 `Number`, 7 `Mode`, 8 `Param`). Ids from XiPackets `world/client/0x005D` and LandSandBoat `src/map/enums/emote.h` (the two agree on every id below). Before [#178](https://github.com/GordianXI/GordianXI/issues/178) the client numbered them from its own list.

`Mode`: 0 text and motion, 1 text only, 2 motion only (LandSandBoat `EmoteMode`; GordianXI `EmoteMode`, which the S2C 0x05A echo also carries). There is no "none" id. The echo's log line is the emote table's message `2 * id` (with a target) or `2 * id + 1` (file id 7025, [dat-files.md](../world/dat-files.md#client-message-tables)).

The motion slot is where the race's emote motion DATs keep the emote (`EmoteMotion.Slot`; file n / 8, routine `em0(n % 8)`), read from the Hume male DATs on 2026-10-01 ([world/entities-and-animation.md](../world/entities-and-animation.md)). **Beyond XiPackets / LandSandBoat:** neither gives the id-to-slot mapping; it is slot = id + 2 from Kneel on, with Point and Bow swapped and Salute taking one of three slots.

| Id | Name | Motion slot | Notes |
|---|---|---|---|
| 0 | Point | 1 | |
| 1 | Bow | 0 | |
| 2 | Salute | 2-4 | the variant (high byte of 0x6E's value, or `Param`) is presumed to pick the nation's salute; not verified |
| 3 | Kneel | 5 | |
| 4 | Laugh | 6 | |
| 5 | Cry | 7 | |
| 6 | No | 8 | Northern San d'Oria 0x010E70C5 after "But, I ramble. Many pardons!" |
| 7 | Yes | 9 | |
| 8 | Wave | 10 | |
| 9 | Goodbye | 11 | |
| 10 | Welcome | 12 | |
| 11 | Joy | 13 | |
| 12 | Cheer | 14 | |
| 13 | Clap | 15 | Rahal in the Southern San d'Oria intro |
| 14 | Praise | 16 | |
| 15 | Smile | 17 | face only: the slot plays nothing |
| 16 | Poke | 18 | |
| 17 | Slap | 19 | |
| 18 | Stagger | 20 | |
| 19 | Sigh | 21 | |
| 20 | Comfort | 22 | |
| 21 | Surprised | 23 | |
| 22 | Amazed | 24 | |
| 23 | Stare | 25 | slot plays nothing |
| 24 | Blush | 26 | |
| 25 | Angry | 27 | |
| 26 | Disgusted | 28 | |
| 27 | Muted | 29 | slot plays nothing |
| 28 | Doze | 30 | slot plays nothing |
| 29 | Panic | 31 | |
| 30 | Grin | 32 | slot plays nothing |
| 31 | Dance | 33 | slot plays nothing |
| 32 | Think | 34 | |
| 33 | Fume | 35 | |
| 34 | Doubt | 36 | slot plays nothing |
| 35 | Sulk | 37 | slot plays nothing |
| 36 | Psych | 38 | |
| 37 | Huh | 39 | |
| 38 | Shocked | 40 | |
| 40-42 | Logging, Excavation, Harvesting | (42-44) | HELM motions; the server sends them, the client never requests them |
| 43 | Hurray | (45) | sent with `Param` 1 |
| 44 | Toss | (46) | |
| 65-68 | Dance1-Dance4 | none | `/dance1`-`/dance4`, `Param` 2-5 ([#1018](https://github.com/GordianXI/GordianXI/issues/1018)) |
| 73 | Bell | none | `/bell [note]`, `Param` the note (c4-c5 = 6-13, c3-b3 = 19-25) |
| 74 | Job | none | `/jobemote <job>`, `Param` = job id + 30; the echo is 73 + job |
| 96 | Aim | none | `Param` 53; not routed |

Slots in parentheses are what `EmoteMotion.Slot` computes (id + 2 for ids 3-45); the slot survey lists clips only up to slot 40, so these are not checked against the DATs. `/sit` is not an emote (C2S 0x0EA, [#111](https://github.com/GordianXI/GordianXI/issues/111)); the S2C 0x05A echo ([#110](https://github.com/GordianXI/GordianXI/issues/110)) prints the emote table's line and plays `EmoteMotion.PlayerMotion` on the caster: mostly these slots, but `/huh`, `/doubt`, `/sulk` and `/slap` play other ones or none, and `/hurray`, `/toss`, the dances, the bell and the job emotes come from the race's emote block ([Player emotes](../events/schedulers-and-motions.md#player-emotes-s2c-0x05a), [#1017](https://github.com/GordianXI/GordianXI/issues/1017)).

## Action kinds (C2S 0x01A `ActionID`)

GordianXI type: `CliActionId`; every request goes through `CombatPacketBuilder.BuildAction` and can be sent with `CombatPacketModule.RequestActionAsync`. Values from LandSandBoat `src/map/packets/c2s/0x01a_action.h` and XiPackets `world/client/0x001A` ([network/session-and-packets.md](../network/session-and-packets.md#c2s-0x01a-action-kinds)). None of the kinds has been checked against a retail capture.

| Value | Name | GordianXI caller |
|---|---|---|
| 0x00 | Talk | Confirm on an NPC (`PlayerActionService.TalkToTargetAsync`); `/refa` releases Trusts with it |
| 0x02 | Attack | `/attack`, command menu Attack; not on a player, NPC, door, Trust or your own pet, and the engagement starts with the server's 0x037 ([#739](https://github.com/GordianXI/GordianXI/issues/739)) |
| 0x03 | CastMagic | `/magic` (adds the ground-target offset) |
| 0x04 | AttackOff | `/attackoff`, `/attack off` and a bare `/attack` while engaged, naming the character itself as retail does ([#1306](https://github.com/GordianXI/GordianXI/issues/1306)); the let-go of an engaged target, or a selected monster, that turns untargetable, naming the character itself (`PlayerActionService.LetGoOfUntargetableTarget`, [#710](https://github.com/GordianXI/GordianXI/issues/710)) |
| 0x05 | Help | `/help` (retail's), `/callforhelp` (`/cfh`) |
| 0x07 | Weaponskill | `/ws` |
| 0x09 | JobAbility | `/ja` |
| 0x0B | HomepointMenu | the dead window's Back to Home Point, `/homepoint`; `ActionBuf[0]` = `HomepointMenuChoice` 0 home point, 1 / 2 Monstrosity Cancel / Retry ([#103](https://github.com/GordianXI/GordianXI/issues/103)) |
| 0x0C | Assist | `/assist` |
| 0x0D | RaiseMenu | the Raise prompt, `/acceptraise [decline]`; `ActionBuf[0]` = `ReviveMenuAnswer` 0 accept, 1 decline (#103) |
| 0x0E | Fish | `/fish` |
| 0x0F | ChangeTarget | `/attack` on another target while engaged, and the engaged command menu's Switch Target (#770; also on the monster already fought, as retail sends it); the server's 0x058 moves the engagement (#739) |
| 0x10 | Shoot | `/shoot` |
| 0x11 | ChocoboDig | `/dig` (then S2C 0x02F and C2S 0x063) |
| 0x12 | Dismount | the mounted command menu's Dismount (after "Dismount?"), `/dismount` ([#87](https://github.com/GordianXI/GordianXI/issues/87)) |
| 0x13 | TractorMenu | the Tractor prompt, `/accepttractor [decline]`; `ActionBuf[0]` = `ReviveMenuAnswer` 0 accept, 1 decline (#103) |
| 0x14 | SendResRdy | no named caller |
| 0x15 | Quarry | no named caller |
| 0x16 | Sprint | `/sprint` (LandSandBoat does nothing with it) |
| 0x17 | Scout | no named caller |
| 0x18 | Blockaid | `/blockaid [on|off]`; `ActionBuf[0]` = `BlockaidMode` 0 off, 1 on, 2 toggle |
| 0x19 | MonsterSkill | `/monsterskill` (`/ms`); the id is sent as given (retail sends the ability id less 1536) |
| 0x1A | Mount | the mount list (Abilities > Mount), `/mount <name>`; `ActionBuf[0]` = the client's mount id (0 Chocobo, 1 Raptor ...), which LandSandBoat stores plus 1 (#87) |

## Action results (S2C 0x028)

GordianXI types in `CombatPackets.cs`, values from LandSandBoat `src/map/enums/action/*.h`, read by `ActionPlaybackQueue` and `CombatLogFormatter`.

`ActionCategory` (`cmd_no`):

| Value | Name | Value | Name |
|---|---|---|---|
| 0 | None | 8 | MagicStart |
| 1 | BasicAttack | 9 | ItemStart |
| 2 | RangedFinish | 10 | AbilityStart |
| 3 | SkillFinish | 11 | MobSkillFinish |
| 4 | MagicFinish | 12 | RangedStart |
| 5 | ItemFinish | 13 | PetSkillFinish |
| 6 | AbilityFinish | 14 | Dancer |
| 7 | SkillStart | 15 | RuneFencer |

`ActionResolution` (`miss`): 0 Hit, 1 Miss, 2 Guard, 3 Parry, 4 Block. `ActionReactKind` (`react_kind`): 0 none, 1-10 the spikes (Blaze, Ice, Dread, Curse, Shock, Reprisal, Wind, Earth, Water, Death), 63 Counter. `ActionProcAddEffect` (`proc_kind`): 0 none, 1-8 elemental damage (Fire ... Dark), 9 Sleep ... 19 Death, 20 Shield, 21 HP drain, 22 MP drain. Result `scale`: bits 0-1 hit distortion (0, 0.25, 0.5, 1), bits 2-4 knockback level 1-7 (`ActionPlaybackQueue.DistortionOf`, `KnockbackLevelOf`).

## Cutscene flags (event mode)

The `Mode` of S2C 0x032 / 0x033 / 0x034 and the zone-in `EventMode` of S2C 0x00A. GordianXI type: `CutsceneFlags` (`Events/CutsceneFlags.cs`). Values from LandSandBoat `scripts/enum/cutscene_flag.lua`.

| Value | LandSandBoat name | Meaning | In `CutsceneFlags` | Read by GordianXI |
|---|---|---|---|---|
| 0x0001 | RESET_CAMERA | at the end, the player back at the server's position and the camera behind | `ResetCamera` | no |
| 0x0002 | NO_PCS | other players not in the event are not drawn | `NoPcs` | yes: `EventDialogController` hides them, late arrivals too; from the server's flags and from 0x38's mask ([#704](https://github.com/GordianXI/GordianXI/issues/704)) |
| 0x0004 | SEND_POSITION | keep sending the player's position while the event moves it | `SendPosition` | no |
| 0x0008 | UNKNOWN_0008 | often set, unused by the client | absent | |
| 0x0010 | NO_NPCS | NPCs and monsters not in the event are not drawn | `NoNpcs` | yes, as NO_PCS (both sources) |
| 0x0020 | NO_PARTICIPANT_ANIM | drop scheduler packets whose caster or target is in the event | `NoParticipantAnimation` | no |
| 0x0040 | NO_DIALOGUE | suppress the server's zone messages (TalkNum family) | `NoDialogue` | no |
| 0x0080 | OPENING_MODE | zone-in only: opening cutscene mode | `OpeningMode` | no |
| 0x0100 | NO_IDLE_WAIT | start at once without waiting for the actors to be idle | `NoIdleWait` | no |
| 0x0200 | KEEP_ACTOR_COLOR | do not reset actor colour at the start | absent | |
| 0x0400 | NO_BATTLE_ANIM | drop battle actions of event participants | absent | |
| 0x0800 | NO_MAGIC_ANIM | drop all scheduler packets during the event | absent | |
| 0x1000 | ALLOW_OWN_ACTION | let the player's own action animations play | absent | |
| 0x2000 | IGNORE_UNLOCK | ignore the server's event-unlock message | absent | |
| 0x4000 | UNUSED_4000 | never read by the client | absent | |
| 0x8000 | GROUND_SNAP_ON_END | put actors back on the terrain when the event ends | absent | |
| 0x10000 | HIDE_TARGET_WINDOW | no target window during the event | `HideTargetWindow` | no |

**Differs from LandSandBoat:** `CutsceneFlags` declares 10 of LandSandBoat's 17 bits. The new-character intros use RESET_CAMERA | NO_PCS | OPENING_MODE, the Windurst Waters and Woods intros add NO_NPCS (`CutsceneFlags` doc comment). The event's own mode mask set by opcode 0x38 (`EventScene.EventModeLocal`, retail `CliEventModeLocal`) is a separate word ([ui/stock-ui.md](../ui/stock-ui.md#dialog-text-chunk-6)). GordianXI reads its NO_PCS (0x02) and NO_NPCS (0x10) bits at these positions, OR'ed with the server's flags ([#704](https://github.com/GordianXI/GordianXI/issues/704), [events/opcodes.md](../events/opcodes.md#0x38)); its other bits are not read.

## Party kinds (C2S 0x06E, S2C 0x0DC)

GordianXI type: `PartyKind` (`Network/Packets/PartyPackets.cs`), from LandSandBoat `src/map/enums/party_kind.h` and XiPackets `world/client/0x006E`.

| Value | Name | Notes |
|---|---|---|
| 0 | Party | |
| 5 | Alliance | not 1: the server rejects any other value ([#98](https://github.com/GordianXI/GordianXI/issues/98)) |

## Weather

Server weather numbers (S2C 0x00A login, S2C 0x057, event opcode 0x77) are held as `WorldState.WeatherId` and turned into the zone's weather directory by `VanaTime.GetWeatherId` / `VanaTime.WeatherNames`; a weather the zone authors no directory for shows the clear set `fine` (`ZoneEnvironmentData.ResolveWeather`, #1024; [rendering/sky-and-weather.md](../rendering/sky-and-weather.md)). Names from LandSandBoat `data/enums/weather.yaml`.

| Id | LandSandBoat name | DAT directory |
|---|---|---|
| 0 | none | `fine` |
| 1 | sunshine | `suny` |
| 2 | clouds | `clod` |
| 3 | fog | `mist` |
| 4 | hot_spell | `dryw` |
| 5 | heat_wave | `heat` |
| 6 | rain | `rain` |
| 7 | squall | `squl` |
| 8 | dust_storm | `dust` |
| 9 | sand_storm | `sand` |
| 10 | wind | `wind` |
| 11 | gales | `stom` |
| 12 | snow | `snow` |
| 13 | blizzards | `bliz` |
| 14 | thunder | `thdr` |
| 15 | thunderstorms | `bolt` |
| 16 | auroras | `aura` |
| 17 | stellar_glare | `ligt` |
| 18 | gloom | `fogd` |
| 19 | darkness | `dark` |

Ids above 19 read as `fine`. A zone that authors nothing for the weather shows `fine`, or for a zone without one the first of `suny`, `clod`, `mist` it has (#1024; until #1024 each weather had its own "sky fallback", most of them the overcast `clod`).

Rain (6) and squall (7) wet the ground: the footstep sounds and foot effects use the zone's rain sets `fser` / `fser/fefr` (`ZoneSoundTable.IsWetWeather`, #342, [audio.md](../design/audio.md#footsteps-40)). Thunder (14) and thunderstorms (15) are read as dry (provisional).

The client's English weather name table (`ROM/165/79`, `DMsgCategory.WeatherNames`, read for the forecast lines, [#125](https://github.com/GordianXI/GordianXI/issues/125)) lists the same ids in order, each row a noun and an adjective: 0 "fine patches" / "fine", 1 "sunshine" / "sunny", 2 "clouds" / "cloudy", 3 "fog" / "foggy", 4 "hot spells" / "hot", 6 "rain" / "rainy", 10 "winds" / "windy" ... 19 "darkness" / "dark" (some adjectives repeat the noun: "sand storms", "gales", "thunderstorms", "auroras", "stellar glare"). **Differs from LandSandBoat / xi-tools:** they call id 0 none; the client's table names it fine weather, which fits GordianXI's `fine` directory for 0 (the Japanese table `ROM/165/65` has 40 rows, the 20 names followed by rows starting `fine`, `suny`). The weather forecast files ([events/vm.md](../events/vm.md#weather-forecast-0x72)) use ids 1-19 and 0xFF for an empty slot.

The compass above the log shows the elemental weathers' element as icons at its top left, one for 4, 6, 8, ... 18 and two for the double weathers 5, 7, ... 19; 0-3 show none (`StockUiCompass.WeatherIcons`, [#604](https://github.com/GordianXI/GordianXI/issues/604); retail on local LSB 2026-11-20 for 1, 4, 5 and 18, the other pairs by the same element order).

## Server animation status

Two LandSandBoat enumerations are both called "status"; they travel in different bytes.

**Animation status** (LandSandBoat `data/enums/animation.yaml`): the `server_status` byte of 0x00D / 0x00E (payload 27, packet 0x1F) and of 0x037 (payload 44). GordianXI keeps it as `WorldEntity.AnimationState` and reads these values:

| Value | LandSandBoat name | GordianXI use |
|---|---|---|
| 0 | none | |
| 1 | attack (engaged) | `PlayerActionService.StatusEngaged`: entering it starts the local engagement (#739), leaving it ends it (#67); `EntityRenderer` / `WorldEntity` treat 1 as engaged for the battle stance |
| 2 | despawn | `PlayerActionService.StatusDespawning`: the engaged target is dropped. **Differs from LandSandBoat:** retail sends the player's own character 2 for a death out of battle (Windower `res/statuses.lua`: 2 "Dead", 3 "Engaged dead"; a dead login's S2C 0x00A, [#578](https://github.com/GordianXI/GordianXI/issues/578) round 4), so with 0% HP it is dead like 3 (`LocalPlayerState.StatusDeadUnengaged`, `IsDeathStatus`): home point window, death music, no movement |
| 3 | death | `PlayerActionService.StatusDead`; `LocalPlayerState.StatusDead` (with 0% HP: dead, `IsDead`; the player cannot move or turn); `AnimationStateClassifier` plays death; a monster, pet or Trust at 3 is dead (`WorldEntity.IsDeadBattleEntity`): grey name, untargetable, dropped as the target ([entity-flags.md](entity-flags.md#dead-monsters-327), #327) |
| 4 | event | |
| 5 | chocobo | `MountAppearance.StatusChocobo`: riding a chocobo (rental, personal or the Noble Chocobo), drawn on the chocobo race model ([#87](https://github.com/GordianXI/GordianXI/issues/87)) |
| 6 | fishing | |
| 8 / 9 | open_door / close_door | `ZoneDoors.StatusOpen` / `StatusClosed`: `DoorAnimator` plays the door's routines and `ZoneDoors` blocks the doorway while not 8 (#15), and a trap door is a floor while not 8 (#1448); events set them as `WorldEntity.EventStatus` (0x4C / 0x4D, #200) |
| 10 / 11 | elevator_up / elevator_down | `MovingPlatforms.AnimationUp` / `AnimationDown` pick the leg direction |
| 33 | healing | `RestPosture.StatusHealing`: `AnimationStateClassifier` plays the resting posture (`res0` / `res1` / `res2`, #343); the player's own comes from 0x037 onto its entity; moving sends /heal off (`PlayerLocomotionController.UpdateHealCancel`) |
| 44 | synth | `RestPosture.StatusSynthesis`: drawn with the Healing posture (`res0` / `res2`), as a retail video shows the crafter sit and stand up (Tarutaru `rx2`'s roll onto the back); also S2C 0x030's `Status`, put on the crafter by `SynthesisAnimationController` ([#315](https://github.com/GordianXI/GordianXI/issues/315)) |
| 47 | sit | `RestPosture.StatusSitting`: the sitting posture (`sit0` / `sit1` / `sit2`, #343) |
| 48 | ranged | |
| 63-73 | sitchair_0-10 | `RestPosture.ChairFor`: chair 0-10, category `ChairSitting`: the race's chair pack (`chi0` / `chi1` / `chi2`) seats the character on chair model 100507 + n drawn under it (`ChairTransitions`, `EntityRenderer.PrepareChair`); moving sends /sitchair off ([#379](https://github.com/GordianXI/GordianXI/issues/379)) |
| 85 | mount | `MountAppearance.StatusMount`: riding mount (wire number - 1), drawn on its own model (#87) |
| 90 | trust (spawn-in) | |

Values not listed (the fishing family 38-62, numbered unknowns) are not read.

**Entity status** (LandSandBoat `data/enums/status.yaml`: 0 normal, 1 update, 2 disappear, 3 invisible, 4, 5, 6 cutscene_only, 7, 18, 20 shutdown) is the low byte of Flags1, so it shows up as MonsterFlag / HideFlag / SleepFlag bits: see [entity-flags.md](entity-flags.md#landsandboat-status-in-flags1). GordianXI has no enum for it.

## Sub-animation (MonStat)

0x00E Flags3 bits 16-18 (`S2C_0x00E_CharNpc.AnimationSub`), interpreted per monster family by `NpcStanceResolver.ResolveEffectiveStance`, which picks stance 0, 1 or 2 of the model's clip families. Family values from LandSandBoat family mixins (cited in the resolver). On a race-model NPC (a character model) only 1 means something: the race's NPC motion set (`NpcMotionStance`, [#967](https://github.com/GordianXI/GordianXI/issues/967)). **Beyond XiPackets.**

| Family (detected by clip names) | Value → stance | Source |
|---|---|---|
| Uragnite (`shel`, `1tl`) | 4 out of shell → 0, 5 in shell → 1 | LandSandBoat `mixins/families/uragnite.lua` |
| Adamantoise / tortoise | 1 in shell → 1; 0 or 2 → 0 | LandSandBoat `Aspidochelone.lua` |
| Gargouille (`garg`) | 4 or 0 standing → 0, 5 flying → 1, 2 roosting → 2 | `mixins/families/gargouille.lua` |
| Imp (`imp`) | 4 or 0 horn intact → 0, 5 or 1 horn broken → 1 | `mixins/families/imp.lua` |
| Hpemde (`hebi`, or `2dl0` / `2tl0` with `sp20` / `sp30`) | 0 or 6 surfaced → 0, 3 open mouth → 1, 5 diving → 2 | `mixins/families/hpemde.lua` |
| Omega (`omeg`, or `1dl0` / `1lk0` / `1un0`) | 0 quadruped → 0, 1 biped → 1 | LandSandBoat Apollyon / Proto-Omega skill lists |
| Any model with mode-1 / mode-2 clips | 1 → 1, 2 → 2 | GordianXI convention, not from a reference |
| State-driven models (the routine `ids0`: treasure caskets 965 / 966, the furnaces, gates, crates) | low two bits: 1 → `1dl`, 2 → `2dl`, else `idl`; bit 2 (4-7), the spawn bit, sets the state without its transition only when the entity is first seen; a change on an entity in view plays the `sp??` routine `mse<state>` links first, with or without the bit. Casket on the wire: 4 at spawn, 5 opened, 6 after the event (retail and local LandSandBoat, [#582](https://github.com/GordianXI/GordianXI/issues/582), [#707](https://github.com/GordianXI/GordianXI/issues/707); see [entities-and-animation.md](../world/entities-and-animation.md)) | LandSandBoat `caskets.lua`, `nyzul/armoury_crate.lua`, `entity_update.cpp`; *inference* |
| Any fixed model with the routine `@scd` | 3 (7 in LandSandBoat's spawn packet, which sets bit 2 under any non-zero value) while idle → loops `@scd`, the NPC at work ([#455](https://github.com/GordianXI/GordianXI/issues/455)); the stance is unchanged | LandSandBoat `npcs.yaml` (85 of its 86 sub-animation-3 fixed-model NPCs); *inference* |

## Entity kinds and looks

`EntitySubKind` (0x00E payload 0x2C bits 0-2, LandSandBoat `entity_update.h` look sizes, XiPackets 0x000E `SubKind`) and the `EntityType` GordianXI derives from it in `EntityPacketModule`:

| SubKind | Name | `EntityType` | Notes |
|---|---|---|---|
| 0 | Standard | Npc below index 1024, Monster at 1024 and up; MonsterFlag makes an index below 1024 a Monster, TrustFlag makes one at 1024 and up a Trust | model id at payload 0x2E (`GetModelId`) |
| 1 | Equipped | as 0 | 20-byte look (race, face, eight gear slots), read only with the Model send flag (#532) |
| 2 | Door | Door | no model, not drawn |
| 3 | Elevator | Elevator | FourCC, leg start, travel time (`TryGetTransport`) |
| 4 | Ship | Ship | FourCC, leg start |
| 5 | Unknown5 | as 0 | simple model id |
| 6 | Automaton | as 0 | simple model id; also Mamool Ja, Lamia and Troll monsters, so it says nothing about being a pet: a player's pet, the automaton included, becomes Pet from CharmFlag or its owner's pet index ([#906](https://github.com/GordianXI/GordianXI/issues/906), [entity-flags.md](entity-flags.md#players-pets-906)). Their DATs are part models that `EntityModelLoader.LoadMonsterModel` builds on the base their `init` names (routine op 0x98, [#608](https://github.com/GordianXI/GordianXI/issues/608), [entities-and-animation.md](../world/entities-and-animation.md#part-models-subkind-6-608)) |
| 7 | Chocobo | as 0 | full look, read only with the Model send flag; `GrapIDTbl[0]` is the race, 32 + the chocobo's colour (32 yellow, 33 black, 34 blue, 35 red, 36 green), and the slots its parts: body, head, feet, hands (tail), legs (armour) ([#716](https://github.com/GordianXI/GordianXI/issues/716), **Beyond XiPackets**) |

`EntityType` itself (Player 0, Npc 1, Monster 2, Pet 3, Trust 4, Elevator 5, Ship 6, Door 7) is internal, not a wire value. Pet is any player's pet, yours or another's ([entity-flags.md](entity-flags.md#players-pets-906)).

## Position modes (S2C 0x05B / 0x065 WPOS)

`PosMode` (`Network/Packets/LifecyclePackets.cs`), behaviour from XiPackets `world/server/0x005B`, `0x0065` ([world/collision-and-physics.md](../world/collision-and-physics.md), [#101](https://github.com/GordianXI/GordianXI/issues/101)):

| Value | Name | GordianXI |
|---|---|---|
| 0x00 | Normal | places the entity |
| 0x01 | Event | places |
| 0x02 | Clear | clears flags only |
| 0x03 | PlaceAndDeletePop | places, then removes another entity (pop effect not played); the local player is only placed |
| 0x05 | Reset | places; also releases a 0x08 lock |
| 0x06 | PlaceAndDeleteMaterialize | as 0x03 |
| 0x07 | OpenIndoor | places; the indoor area is not modelled |
| 0x08 | Lock | locks movement until 0x09 / 0x05 or a zone change |
| 0x09 | Unlock | |
| 0x0A | Rotate | turns only |

## Logout states (S2C 0x00B)

`LogoutState`, from LandSandBoat `GP_GAME_LOGOUT_STATE`: 0 None, 1 Logout, 2 ZoneChange, 3 MyRoom, 4 Cancel, 5 PolExit, 6 JobExit, 7 PolExitMyRoom, 8 Timeout, 9 GmLogout, 10 End. The zone transition states 1-3 are the ones described in [network/session-and-packets.md](../network/session-and-packets.md#packet-engine-phase-3); LandSandBoat sends state 1 for both Log Out and Shut Down (`charutils::SendDisconnect`), so the client tells them apart by its own C2S 0x0E7 kind (1 logout, 3 shutdown). Every state but 0 and 4 suspends C2S 0x015; 1, 5 and 10 end the session. The client raises 8 Timeout itself (`SessionLogout`) when the map server has not answered for 60 s, and returns to the character select screen as for a Log Out ([session-and-packets.md](../network/session-and-packets.md#packet-engine-phase-3), #235). How retail handles the rest is not checked (XiPackets: the client checks only 1, 4 and 8).

## Mog House exit (C2S 0x05E `MyRoomExitBit` / `MyRoomExitMode`, S2C 0x00A `MyRoomExitBit`)

GordianXI types: `MogHouseExitBit`, `MogHouseExitMode` (`Network/Packets/LifecyclePackets.cs`), sent with `zmrq` by `RequestMogHouseExitAsync`. Values from LandSandBoat `packets/c2s/0x05e_maprect.h` / `.cpp` and `s2c/0x00a_login.cpp` ([#354](https://github.com/GordianXI/GordianXI/issues/354)).

| Exit bit | City | Areas for modes 1-4 (`MogHouseRooms.ExitAreas`) |
|---|---|---|
| 0 | none (the area entered from) | - |
| 1 | San d'Oria | 230, 231, 232 |
| 2 | Bastok | 234, 235, 236 |
| 3 | Windurst | 238, 239, 240, 241 |
| 4 | Jeuno | 243, 244, 245, 246 |
| 5 | Whitegate | 48, 50 |
| 6-8 | Ronfaure / Gustaberg / Sarutabaruta fronts | none |
| 9 | Adoulin | 256, 257 |

Modes: 0 the area entered from, 1-4 the city area above (offered by `MogHouseExitMenu` when S2C 0x00A sends the bit), 125 to the second floor, 126 to the first ("Change floors.", `MogHouseRooms.FloorChangeMode`; offered on the second floor, where `(MyroomSubMapNumber >> 1) & 3` is set, and on the first once S2C 0x067 `MogExpansionFlag` says the second is unlocked: `MogHouseRooms.CanChangeFloors`), 127 the Mog Garden (the area list's last row). LandSandBoat toggles the floor on either 125 or 126.

## Races, look slots and jobs

`CharacterRace` (the look's race byte; `Resources/Tables/CharacterEquipmentResolver.cs`): 1 Hume male, 2 Hume female, 3 Elvaan male, 4 Elvaan female, 5 Tarutaru male, 6 Tarutaru female, 7 Mithra, 8 Galka; NPC-only children 29 Mithra kitten, 30 girl, 31 boy; 32-36 a chocobo, 32 + its colour (`MountModels.ChocoboRaceFirst`, not a `CharacterRace` member: S2C 0x00E SubKind 7 and 0xB6 0x0D / 0x0E, [#716](https://github.com/GordianXI/GordianXI/issues/716)). Female races (2, 4, 6, 7) choose the `[his/her]` words of event text.

`CharacterSlot` (grap table index, 0x00D / 0x051 / 0x00A): 0 race and face, 1 head, 2 body, 3 hands, 4 legs, 5 feet, 6 main, 7 sub, 8 ranged.

`JobId` (`EntityPackets.cs`): 0 none, 1 WAR, 2 MNK, 3 WHM, 4 BLM, 5 RDM, 6 THF, 7 PLD, 8 DRK, 9 BST, 10 BRD, 11 RNG, 12 SAM, 13 NIN, 14 DRG, 15 SMN, 16 BLU, 17 COR, 18 PUP, 19 DNC, 20 SCH, 21 GEO, 22 RUN.

## Item containers, equipment slots and item targets

`ContainerId` (`InventoryPackets.cs`; the `Category` of C2S 0x028 / 0x029 / 0x037 / 0x03A / 0x050 and S2C 0x01C-0x020 / 0x050, LandSandBoat `CONTAINER_ID`): 0 Inventory, 1 Mog Safe, 2 Storage, 3 Temporary Items, 4 Mog Locker, 5 Mog Satchel, 6 Mog Sack, 7 Mog Case, 8 Mog Wardrobe, 9 Mog Safe 2, 10-16 Mog Wardrobe 2-8, 17 Recycle Bin. Items are used from 0, 3, 8, 10-16 and worn from 0, 8, 10-16 (LandSandBoat `0x037_item_use.cpp`, `0x050_equip_set.cpp`; `StockUiItems.UsableContainers` / `EquippableContainers`, #351 / #352). S2C 0x01C gives each size as 1 + its slots. The Temporary Items (3, 50 slots on LSB, `charutils` `AddBuff(50)`) are listed first in the stock Items lists, names pale peach, and their own fraction on the help bar ([#596](https://github.com/GordianXI/GordianXI/issues/596)).

`EquipSlotId` (S2C 0x050 / C2S 0x050 `EquipKind`, LandSandBoat `SLOTTYPE`): 0 Main, 1 Sub, 2 Ranged, 3 Ammo, 4 Head, 5 Body, 6 Hands, 7 Legs, 8 Feet, 9 Neck, 10 Waist, 11 Ear1, 12 Ear2, 13 Ring1, 14 Ring2, 15 Back, 16-17 linkshells. A DAT item's `EquipSlotsMask` bit n is slot n (`StockUiItems.FitsSlot`); its `JobsMask` bit n is `JobId` n.

Item valid targets (the DAT item record's `ValidTargets`, LandSandBoat `TARGETTYPE` in `battle_entity.h`; `StockUiItems.Target*`): 0x001 self, 0x002 party, 0x004 enemy, 0x008 alliance, 0x010 player, 0x020 dead player, 0x040 NPC, 0x080 party (Pianissimo), 0x100 pet. 0 means the item cannot be used (the Items window greys Use).

DAT item types (the item record's type field, read from the English item DATs 2026-10-12; `StockUiItems.ItemType*`, and `ItemTableDecoder.WeaponType` / `ArmorType` for 4 and 5, the only types whose records carry the weapon fields or the equipment Use, [#799](https://github.com/GordianXI/GordianXI/issues/799)): 1 general (materials, key-like items, also some usable boxes and food flagged CanUse), 4 weapon (weapons, ammo, instruments, lures), 5 armour (armour and shields), 6 linkshell / pearl, 7 usable (medicine, food, boxes), 8 crystal, 10 furnishing, 12 flowerpot (Brass Flowerpot 217), 14 mannequin (256-263; types 12 and 14 checked against the retail item DAT 2026-11-02, `MogHouseFurniture.*ItemType`, #93). **Beyond xi-tools / LandSandBoat:** on types 10, 12 and 14 the field equipment uses for its level (+0x10 in the retail DAT) is the furnishing's element in the usual order (0 Fire ... 3 Earth ... 7 Dark), LandSandBoat's `item_furnishing.element` less one (the Oak table 3, the Oak bed 2, the Falsiam vase 4, the Simple bed 5, the mannequins 6; checked 2026-12-12, #1150), and the slots field (+0x12) its Storage; the item box draws both as "&lt;[element] STG:n&gt;". Only types 4 and 5 are equipment: a Linkshell's equip-slot field reads 0x01. The Items window's Type 1 sort is built on these (`StockUiItems.SortCategory`, [stock-ui.md](../ui/stock-ui.md#items-and-equipment-windows-351-352)).

## Spell and command target bits

`ActionTargetFlags` (`Actions/ActionCatalog.cs`), the target word of the client's spell (`mgc_` +0x06) and command (`comm` +0x0A) records ([dat-files.md](../world/dat-files.md#spell-and-command-tables)): what the Magic and Abilities menus' sub-target cursor offers. Read in retail on local LandSandBoat, WHM 99 and DRG 99 / WHM 49 casters, 2026-12-06 and -07 ([#811](https://github.com/GordianXI/GordianXI/issues/811)); which actions carry which bits read from the retail table the same day.

| Bit | GordianXI name | Offers | Carried by |
|---|---|---|---|
| 0x01 | `Self` | yourself | every self-target action; Escape, Trusts 0x01 |
| 0x02 | `Pet` | your own pet (PROVISIONAL: read from the table only; your pet is also offered by 0x10) | Cure, Full Cure, Curing Waltz (0x3F); every pet command and Ready move (0x03) |
| 0x04 | `Party` | your party's players and your own trusts, not their pets | Curaga, Regen (0x05); Martyr, Devotion (0x04) |
| 0x08 | `Alliance` | the alliance's other parties' players | Protect, Shell, Haste, the -na spells, Embrava (0x1D); Raise, Arise, Tractor (0x9D) |
| 0x10 | `Outsider` | players outside your party and alliance, every pet (yours and your party's too), other players' trusts | as 0x08 |
| 0x20 | `Enemy` | monsters | Cure; every weapon skill, Fire, Provoke (0x20) |
| 0x40 | | no action has it | |
| 0x80 | `NoTrust` | takes away every trust, yours or another player's; it does not limit the cursor to KO'd targets (a living player is offered) | Raise I-III, Arise, Tractor I-II |
| 0x100 | `Npc` | NPCs and doors: GordianXI's own bit, never in the table (item use, Trade, `<stnpc>`) | |

**Differs from Windower's resources**, which name 0x02 "Player" and 0x10 "NPC": no spell's menu cursor offers a talkable NPC, Cure included (the gate guards of West Ronfaure). **Differs from LandSandBoat**, whose `TARGETTYPE` numbers the kinds differently (enemy 0x04, player 0x10, dead player 0x20). 0x08 and 0x10 can't yet be told apart, as every spell with one has both. Open: once, Raise offered Zovriace, a patrolling West Ronfaure NPC passing close by, while Protect, Cure and the gate guards (the same kind of NPC in LandSandBoat's data) never were.

A typed `<st>`, `<stpc>` or `<stnpc>` ignores these bits: retail's `<st>` cycles everything targetable, `<stpc>` players and pets, `<stnpc>` monsters and pets; GordianXI's `<stnpc>` also takes NPCs, and trusts follow `<stpc>` (PROVISIONAL). `<stpt>` and `<stal>` narrow the bits ([console-and-input.md](../input/console-and-input.md)).

## Area-of-effect shapes (`AreaOfEffectShape`)

The shape byte of the client's spell (`mgc_` +0x47) and command (`comm` +0x12, xi-tools' "AoE type") records, read from the retail table 2026-11-12 (#356); the radius beside it (+0x46 / +0x11) is a code in the range table, not yalms ([dat-files.md](../world/dat-files.md#spell-and-command-tables)). 0 single target (a few self buffs such as Occultation carry radius 15 with shape 0), 1 around the target (the -ga spells, Curaga, Protectra, party songs, Horde Lullaby, Corsair's Rolls, Circle Blade, Cyclone, Warcry), 2 cone (Poison Breath, Radiant Breath, Sonic Thrust, Foxfire, breath moves), 3 around the caster (Self-Destruct, Cold Wave, Mysterious Light, monster self-centred moves). **Beyond xi-tools:** the meanings, named from the spells and moves carrying each value. Only 1 draws the range guide.

## Collision terrain types (`CollisionTriangle.Terrain`)

The terrain of a collision triangle, from bit 3 of each of its four index words' top nibbles (xi-tools `docs/sounds/footsteps.md` §1, after xim `TerrainType`). It names the footstep pointer `0<terrain><move><shake+1>` and the foot effect `0<terrain hex>00` (#40, #342); the sound ids and the census of foot effects per terrain are in [audio.md](../design/audio.md#footsteps-40).

| Index | xim name | Footprint (`ROM/0/0` `fmrk`) | GordianXI |
|---|---|---|---|
| 0 | Object | no | silent: no zone has an `00xx` pointer |
| 1 | Path | no | dirt steps; dust (`fefs`) in 70 zones, a ripple in the rain (outdoors only) |
| 2 | Grass | no | |
| 3 | Sand | yes | sand puff and print |
| 4 | Snow | yes | powder puff and print |
| 5 | Stone | no | |
| 6 | Metal | no | moving platforms report Metal (`MovingPlatforms`) |
| 7 | Wood | no | |
| 8 | ShallowWater | no | splash |
| 9 | DeepWater | no | splash |
| 10 | (Unk0xA) | no | has pointers (`0a11` → 100010) in 298 zones |

## Particle attach types (Section 0x05 `attachFlags & 0x0F`)

`ParticleAttachType` (`WeatherSkyDefinition.cs`); names from xi-tools `docs/fx/effect_system.md` and xi-model-viewer `ui/js/particle/types.js`. How GordianXI places each in a zone DAT (#232 / #121, 2026-10-18) and on an actor (model, scene and action DATs):

| value | name | in a zone DAT | on an actor |
|---|---|---|---|
| 0x0 | None | placed in the zone | the actor's origin |
| 0x1 | SourceActor | rides the routine's caster (else target) | source joint reference (bits 4-9) |
| 0x2 | TargetActor | rides the target (else caster) | target joint reference (bits 10-15, or bits 4-9 when those are 0 and the routine plays toward a target: #750, #825, PROVISIONAL, [particles](../rendering/particles.md)); the action's or the model routine's target |
| 0x3 | SourceToTargetBasis | rides the caster | source joint; in an action effect +X runs along the line to the target's target joint, one unit the whole way (positions only; references 49 / 50 at either end are the centre, 21), `ActionEffectPlayer.SpanBasis`, #731 (Spirits Within checked in retail, the rest PROVISIONAL). **Beyond xi-tools and xi-model-viewer** |
| 0x4 | TargetActorSourceFacing | **placed in the zone** (its bases are zone positions; **Beyond xi-tools**, *inference*) | target joint (as 0x2); the action's or the model routine's target; +X along the action, from the source through the target (`AlongTheActionBasis`, #731, PROVISIONAL; **Beyond xi-tools**, which keep the carrier's heading) |
| 0x5 | SourceActorTargetFacing | rides the caster (weather sky layers: the camera) | source joint; in an action effect turned to face the other actor (+Z toward it along the ground, +X on the carrier's right, `ActionEffectPlayer.FacingBasis`; the spikes' rings, retail capture of `sb00` 2026-11-30, #718; the other 24 of `ROM/0/0` PROVISIONAL). **Beyond xi-tools and xi-model-viewer**, which place it in the actor's heading |
| 0x6 | TargetToSourceBasis | rides the target | target joint (as 0x2); the action's or the model routine's target; in an action effect +X along the line to the actor's source joint, as for 0x3 (not checked against retail) |
| 0x9 | SourceActorWeapon | rides the caster | source joint |
| 0xA-0xC | ZoneActor0xA-0xC | rides the caster: the door for a door's routines, else the entity the map scheduler or 0x2D names (*inference*) | source joint |
| 0xE / 0xF | Sun / Moon | the sky | not drawn |

## Particle actor scale (Section 0x05 additional attach flags, +0x02)

`ParticleActorScale` (`ParticleGeneratorDecoder.cs`): the actor whose size scales a generator's particles, bits 6 / 7 for their positions (amount at +0x10) and bits 10 / 11 for their size (amount at +0x14). Bit layout from xi-model-viewer `ui/js/particle/parser.js` (after xim); how GordianXI applies it: [particles](../rendering/particles.md#generators-scaled-by-an-actor-813) (#813).

| bits | name | meaning |
|---|---|---|
| neither | None | not scaled by an actor |
| 6 / 10 | Source | the actor the effect comes from |
| 7 / 11 | Target | the actor the effect is aimed at |

## Indi- aura elements (S2C 0x00D `Flags5` / 0x037 `Flags4` bits 0-3)

`GeoIndiAura.Element` (#813): LandSandBoat sends the `COLURE_ACTIVE` effect's power (`char_update.cpp`, `char_status.cpp`), numbered by its `geomancer.lua` `indiVisualEffect`. Each value draws the bubble of model 1916 + value (`GeomancyModels.IndiAuraModelId`, [particles](../rendering/particles.md#geomancy-bubbles-813)).

| value | element | for | e.g. |
|---|---|---|---|
| 0-7 | fire, ice, wind, earth, thunder, water, light, dark | allies | Indi-Fury 0, Indi-Regen 6 |
| 8-15 | fire, ice, wind, earth, thunder, water, light, dark | enemies | Indi-Poison 13 |

## Magic scheduler types (S2C 0x03A)

`MagicSchedulerType`; names from XiPackets `world/server/0x003A` (which warns the list is not reliable). What `SchedulerPlayback` plays (#311, 2026-10-18; **Beyond XiPackets**, *inference*: `fileNum` read as the action animation number of the family):

| type | XiPackets | plays |
|---|---|---|
| 0 | cast spell | the spell presentation 2800 + n (LandSandBoat: `xi.magic.spell.WARP`, 122) |
| 1 | use item | the item use presentation 4912 + n ([#1088](https://github.com/GordianXI/GordianXI/issues/1088); event opcode 0xAD sub 0 plays it, [#953](https://github.com/GordianXI/GordianXI/issues/953)) |
| 2 | ability | the job ability presentation 4412 + n |
| 3, 4, 5, 8, 10, 11, 12 | events, banners, warps, casts | nothing (LandSandBoat's 250-252 with type 4: lightbulb, hearts, music notes) |
| 6 | weapon skill | the weapon skill of the caster's race (`ActionMotionLibrary.WeaponSkillFileId`) |
| 7 | unknown | nothing |
| 9 | monster skill | the monster skill presentation (3900 + n, 50159 + n - 512) |

