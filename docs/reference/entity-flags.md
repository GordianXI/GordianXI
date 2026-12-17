# Entity Flags and Bit Fields

> Scope: every entity flag word GordianXI knows. The first half is the wire: the send flags and the four flag words of the entity updates S2C 0x00D (players) and 0x00E (NPCs, monsters, pets, trusts), the local player's S2C 0x037, and the values LandSandBoat writes into them. The second half is the retail client's in-memory `Render.Flags0`-`Flags7` words, which the event VM sets and tests (named by XiEvents), with the event opcodes that touch each bit. Many event opcodes GordianXI does not run yet only change one of these bits, so this is also the map of what such an opcode would need. Bit numbering and offsets follow [conventions.md](conventions.md#byte-and-bit-order): bit n of a word is `(W >> n) & 1` of the u32 read little-endian; "payload" offsets are packet offsets minus 4. Every "GordianXI use" entry was checked in `src/`. Date of this pass: 2026-10-01; the 0x00D / 0x00E rows were updated for #334 / #327 on 2026-10-10 (tests: `EntityFlagBitsTests`).

Sources: XiPackets `world/server/0x000D`, `0x000E`, `0x0037` (bit names and documented effects), LandSandBoat `src/map/packets/entity_update.cpp` (what the server writes) and `data/enums/{status,entity_flags,name_vis}.yaml`, XiEvents `OpCodes/*.md`, "Event VM Functions.md" and "Event VM Structures.md" (render flags). Readings marked *inference* are ours, from the pattern of uses; the sources do not name them.

## Send flags (0x00D / 0x00E payload 6, packet 0x0A)

| Bit | Name | Meaning | GordianXI use | Source |
|---|---|---|---|---|
| 0 | Position | position, heading, speed fields are valid | `EntityUpdateFlags.Position`; `EntityPacketModule` moves the entity only with it, and reads GroundFlag only then | XiPackets 0x000D / 0x000E |
| 1 | ClaimStatus | the claim / battle target field is valid | `ClaimServerId` taken only with it | same |
| 2 | General | HP, status and the flag words are valid | 0x00D: every Flags1-6 field is read only with it: name plate flags, linkshell colour, GraphSize, HideFlag, SleepFlag, InvisFlag, CharmFlag, the non-blocking bit (a position-only update made a running player's pearl vanish, and drew Medium and Large players at the Small size until the next General update, #577). LandSandBoat `char_update.cpp` fills Flags1-3 only under `SendFlg.General`. 0x00E: the flag words are read with it, except HideFlag and SleepFlag, which are also read with Position (below) | same |
| 3 | Name | the name is present | `GetName` | same |
| 4 | Model | 0x00D: the grap id table is present. 0x00E: a gear look (SubKind 1 / 7) carries its look; without the flag the look bytes are not data | `TryGetGrapIdTable`; 0x00E `HasModel`: `TryGetEquippedLook` reads the look only with it (#532). Retail sends gear-look NPCs updates with no send flags whose look is zero but for SubKind 1 (Port Windurst, 2026-11-12); read as a look, race 0 drew a Hume male. **Beyond LandSandBoat**, which writes the look into every update and never sends send flags 0. A fixed model id (SubKind 0 / 5 / 6) is read whatever the flags, as XiPackets' SubKind 0 handler does (LandSandBoat spawns those with 0x0F, no Model flag); id 0 is ignored | same |
| 5 | Despawn | the entity leaves | `WorldState.RemoveEntity`; 0x00E: `EntityPacketModule` keeps the entity's last state until the zone changes, and a later update with send flags but no Position flag brings it back as it was (#533). Retail sends a same-zone Home Point warp's destination Home Point a full update, a despawn, the 0x065 move and then a name-only update (Windurst Waters, 2026-11-12), and draws it at once; the next full update came a minute later. **Beyond XiPackets** (*inferred* from that sequence). An update with no send flags makes no entity | same |
| 6 | Name2 | 0x00E only: the name is updated, read from payload 0x40 for SubKind 1 | `HasName2` | XiPackets 0x000E (0x000D marks bits 6-7 unused) |

## Flags0 (0x00D / 0x00E payload 20, packet 0x18)

| Bits | XiPackets name | Meaning | GordianXI use |
|---|---|---|---|
| 0-12 | MovTime | movement counter, 60 per second since the move began | 0x00D: `S2C_0x00D_CharPc.MovTime` drives remote movement playback (`WorldEntity.AddServerSample`). 0x00E: ignored; LandSandBoat writes NPC database flags in the low bits (`EntityPacketModule`) |
| 13 | RunMode | used by events | 0x00D: `RunMode`; the local player's own is kept (`LocalPlayerState.ServerRunMode`) and reflected back in C2S 0x015 byte 21 bit 1 (#723). LandSandBoat always sends 0 |
| 14 | (PS2 TargetMode) | unknown | 0x00D: `TargetMode`; the local player's own is kept (`LocalPlayerState.ServerTargetMode`) and reflected back in C2S 0x015 byte 21 bit 0 (#723). LandSandBoat always sends 0 |
| 15 | GroundFlag | the entity ignores world collision | `IgnoresWorldCollision`: `EntityGrounding` keeps the reported height instead of the floor |
| 16 | KingFlag | the client waits at zone-in until the 0x00A `SendCount` number of "king" entities have arrived | 0x00E decoded (`IsKing`), not used (no zone-in wait) |
| 17-31 | facetarget | target index the entity's head turns toward | `FaceTargetIndex` (both packets, taken only with the Position send flag, which is when LandSandBoat writes it: the u16 at packet 0x1A holding `m_TargID << 1`; an NPC's database `LookAt`, or whom a script has it look at; a player's current target, from its C2S 0x015 `facetarget`; a GordianXI player sent its own index there until #723). `EntityRenderer.HeadTurn` turns the head toward that entity with `HeadLook`'s turn limit and ease (held at 45 degrees within 90 degrees of the facing, `FaceTargetFollowRange`, ahead past it, #1020; tilt 40, 8 per second) whenever no event look is set, the entity is not in the running event and is not dead (#334). The local player's own 0x00D facetarget is ignored: its head turns toward its main target instead (#1020). Frozen by MotStopFlag |

## Flags1 (0x00D / 0x00E payload 28, packet 0x20)

LandSandBoat writes the entity's status (`data/enums/status.yaml`) as the whole low byte of this word for every entity, so status values land on the first bits (see [LandSandBoat status in Flags1](#landsandboat-status-in-flags1)). For NPCs and monsters it then writes its database `m_flags` as a u32 at packet 0x21, which covers bits 8-31 of this word and bits 0-7 of Flags2 (see [LandSandBoat database flags](#landsandboat-database-flags-and-name-visibility)).

| Bit | XiPackets name | Meaning (XiPackets; 0x00D unless noted) | GordianXI use |
|---|---|---|---|
| 0 | MonsterFlag | monster: yellow name, attackable (else NPC, green) | 0x00E `IsMonster` makes a 0-1023 index a monster, kept once seen (`EntityPacketModule`) |
| 1 | HideFlag | fully hidden and untargetable | `IsHidden` (0x00D General updates; 0x00E Position or General updates, see SleepFlag): not drawn unless the entity takes part in the running event (`WorldEntity.IsDrawn`), skipped by targeting (`TargetCycling`), no name plate; bumps the player only while drawn (`EntityBumpCollision`, #715); a selected or engaged target that turns it on is let go (`PlayerActionService.OnEntityUpdated`, [#710](https://github.com/GordianXI/GordianXI/issues/710)): the target is dropped, and the attack-off retail sends for TargetOff (*Inference* for this flag) goes out only when engaged on it or when it is a monster, ending the engagement; a sub-target cursor on it is cancelled. Cleared again, it brings a burrowed worm back up with its `init` (`EntityAnimationState.NoteShownAgain`, #710). **Beyond XiPackets:** the maintainer's retail check with a second character (2026-12-01): a selected player under a GM `!hide` is dropped as the target, while one under the Invisible spell (InvisFlag) stays selected; GordianXI drops a hidden player or NPC without sending anything |
| 2 | SleepFlag | the entity's scheduler is suspended; not rendered, not targetable | `IsSleeping` (0x00D: General updates only, #577. 0x00E: read with HideFlag from Position or General updates, since it sits in the status byte LandSandBoat writes into every 0x00E update and XiPackets lists Flags1 under Position for 0x000E; the rest of Flags1 is LandSandBoat's database flag word, written only with General): not drawn unless the entity takes part in the running event (`WorldEntity.IsDrawn`), no name plate, skipped by targeting (`WorldEntity.IsServerTargetable`); bumps the player only while drawn (#715); a selected or engaged target that turns it on is let go (`PlayerActionService.OnEntityUpdated`, [#710](https://github.com/GordianXI/GordianXI/issues/710)): the target is dropped, and the attack-off retail sends for TargetOff (*Inference* for this flag) goes out only when engaged on it or when it is a monster, ending the engagement; a sub-target cursor on it is cancelled |
| 3 | (PS2 MonStat) | unused | |
| 4 | | unknown | |
| 5-7 | ChocoboIndex | special chocobo type | 0x00D decoded (`ChocoboIndex`), not used |
| 8 | CliPosInitFlag | position being initialised | not decoded |
| 9-10 | GraphSize | model size 0 small, 1 medium, 2 large | `GraphSize` (both packets, General updates only, #577): picks the model's render scale, its `info` byte 10 + GraphSize over 100 (`EntityModel.SizeScaleFor`): a fixed model's (#82 round 5), a player's race model's from its race DAT (#717); a race-model NPC is drawn at its race's medium byte whatever it carries, and so is a player sent 3 (`EntityDrawScale.MediumBuild`). The bump radius scales with the same size scale (`EntityBumpCollision.RadiusOf`, #470) |
| 11 | LfgFlag | 0x00D: seeking party. 0x00E: language-specific use | 0x00D `NamePlateFlags.SeekingParty` |
| 12 | AnonymousFlag | 0x00D: `/anon`. 0x00E: language-specific | 0x00D `NamePlateFlags.Anonymous`. `/anon [on|off]` (retail's command, help text in `ROM/119/65.DAT`) sends C2S 0x0DC `AnonymityFlg` (#802) |
| 13 | YellFlag | called for help: orange name | `NamePlateFlags.CalledForHelp` (both packets) |
| 14 | AwayFlag | 0x00D: `/away` | 0x00D `NamePlateFlags.Away` |
| 15 | Gender | 0 female, 1 male; used for "sir / ma'am" text | 0x00D decoded (`Gender`), not used: `[his/her]` picks by the look's race byte ([ui/stock-ui.md](../ui/stock-ui.md#dialog-text-chunk-6)) |
| 16 | PlayOnelineFlag | 0x00D: PlayOnline icon. 0x00E: the HP bar is hidden when targeted | 0x00D `NamePlateFlags.PlayOnline`; 0x00E `NamePlateFlags.HealthBarHidden` → `NamePlateStyle.ShowsTargetHealthBar` (no HP gauge in the target window, #259) |
| 17 | LinkShellFlag | 0x00D: wears a linkshell (pearl icon) | 0x00D `NamePlateFlags.Linkshell` |
| 18 | LinkDeadFlag | 0x00D: disconnecting | 0x00D `NamePlateFlags.LinkDead` |
| 19 | TargetOffFlag | cannot be targeted by normal means | `IsTargetOff` (both packets, General updates): still drawn with its name, skipped by targeting (`IsServerTargetable`), and a selected or engaged target that turns it on is let go (`PlayerActionService.OnEntityUpdated`, #334, #710): the target is dropped, and retail's attack-off goes out when engaged on it or when it is a monster (the captured worm), ending the engagement; a selected NPC or player is dropped without it (#710 round 5: it went out for a selected Treasure Casket); a sub-target cursor on it is cancelled; never bumps the player (`EntityBumpCollision`, #425). LandSandBoat's `entity_flags.untargetable` (mob `SetUntargetable`) lands here |
| 20 | TalkUcoffFlag | used by events | not decoded |
| 21-23 | (PS2 party leader, alliance leader, debug client) | unused | |
| 24-26 | GmLevel | 1-2 trial arrow, 3 PlayOnline icon, 4-7 GM icons | 0x00D `GmLevel` → `NamePlateStyle.Icon` |
| 27 | HackMove | unused | |
| 28 | (PS2 GMInvisFlag) | unknown | |
| 29 | InvisFlag | unknown; not drawn on the compass | `IsInvisible` (both packets, General updates only, #577): not drawn by other clients (`WorldEntity.IsDrawnToOthers`, `EntityRenderer.Draws`: no body, shadow, name plate or body effects) unless it takes part in the running event; an entity that turns it on while in view loses its name plate at once but keeps its body until the action aimed at it lands, then fades out over `WorldEntity.InvisibleFadeOutSeconds` ([#777](https://github.com/GordianXI/GordianXI/issues/777), `WorldEntity.ApplyInvisible`, `ActionPlaybackQueue`), and one invisible when it comes into view is never drawn; skipped by targeting; bumps the player only while its body is drawn (#715): while it takes part in the running event, and through the kept body and its fade-out (#777). A selected target that turns it on stays selected, as in retail (the maintainer's check with a second character, 2026-12-01: the Invisible spell keeps the target, a GM `!hide` drops it, see HideFlag). The local player's own flag comes in 0x037 (below). **Beyond XiPackets:** retail checked with capture-retail on local LandSandBoat (2026-11-15, West Ronfaure, Gemini and Claude each under Invisible): the other client shows nothing of an invisible character, its own client draws it at about half alpha with its shadow and no name plate |
| 30 | TurnFlag | ease the heading over time instead of snapping | `EasesHeading` (both packets, General updates), not used: GordianXI always eases the heading (15 per second, `WorldEntity.UpdateHeading`). LandSandBoat never sets it ("get the lerp values from retail", `char_update.cpp`). Snapping a standing entity's turn while the flag is clear, as XiPackets reads, was tried for #334 and rejected in the maintainer's in-game test (2026-10-10): the snap did not look right and the eased turns looked better. Retail's turn behaviour and rate are not measured |
| 31 | BazaarFlag | bazaar icon | 0x00D `NamePlateFlags.Bazaar` |

## Flags2 (0x00D / 0x00E payload 32, packet 0x24)

| Bits | XiPackets name | Meaning | GordianXI use |
|---|---|---|---|
| 0-7 | r | 0x00D: linkshell colour red. 0x00E: Ballista name flags in PvP, else the mount id | 0x00D `LsColorR` (name plate pearl tint) |
| 8-15 | g | 0x00D: linkshell green. 0x00E: hitbox size x 10 | 0x00D `LsColorG`; 0x00E `ModelHitboxSize` / `ModelHitboxRadius` (x 0.1) → `WorldEntity.ModelHitboxRadius`, not used yet (#334). **Beyond XiPackets:** LandSandBoat writes 8 (0.8 yalms) for every mob with HP and 0 once it has none, whatever its database `modelHitboxSize`, so on LandSandBoat it is not a real size (#133 first read it as a living-mob flag) |
| 16-23 | b | 0x00D: linkshell blue. 0x00E: low 4 bits GEO Indi element, rest unknown | 0x00D `LsColorB` |
| 24 | PvPFlag | Gate Breach in PvP | not decoded |
| 25 | ShadowFlag | the shadow is hidden | `HidesShadow` (both packets): `EntityRenderer` draws no shadow for it. Nor does it for an entity it does not draw, or one drawn see-through (an event fade, ghost phase), except the invisible local player, or a model with no body (`EntityModel.HasNoBody`: the Home Point and invisible event NPC placeholders, #577 round 2). **Beyond XiPackets:** LandSandBoat writes packet byte 0x27 (Flags2 bits 24-31) from the NPC's `name_prefix`, so its retail-derived data sets ShadowFlag on most object NPCs (waypoints, rifts, Conflux, ships, scenery) but on no Home Point or casket |
| 26 | ShipStartMode | read on S2C 0x00A only (`ZoneLoginInfo.ShipReversed`): the ship run plays its Route backwards | **Beyond XiPackets**, which calls it unused: set on retail's Central → South barge rides only ([viewport-and-terrain](../rendering/viewport-and-terrain.md#vessels-and-voyage-zones-403)) |
| 27 | CharmFlag | charmed | 0x00D `IsCharmed`: for the local player, input is ignored and the server's positions are taken (`EntityPacketModule`, `PlayerLocomotionController`). 0x00E `HasPlayerMaster` → `WorldEntity.HasPlayerMaster` (General updates): the entity is a player's pet (`EntityType.Pet`, [#906](https://github.com/GordianXI/GordianXI/issues/906)) even before an owner's 0x00D names it; see [Players' pets](#players-pets-906) |
| 28 | GmIconFlag | a GM hiding the GM icon | 0x00D `NamePlateFlags.GmIconHidden` |
| 29 | NamedFlag | the name takes no "The" | 0x00E `HasProperName` → `WorldEntity.TakesArticle` (a monster or a player's pet without it takes "the"): the article of client message tables' entity tags (`ClientMessageController`, #334) and the combat log's. A charmed monster keeps its "the", and retail goes by the flag for summoned pets too: "The SheepFamiliar hits the Goblin Thug", "ColdbloodComo hits the Carrion Crow" (#1252, retail on local LSB, 2026-12-14) |
| 30 | SingleFlag | referred to in the plural | 0x00E `IsPlural`, not used (no message picks a plural form by entity yet) |
| 31 | AutoPartyFlag | 0x00D: auto-party icon. 0x00E: invisible and untargetable, auto-target still works | 0x00D `NamePlateFlags.AutoParty`; 0x00E `IsAutoTargetOnly`: not drawn, no name plate, skipped by targeting (#334), unless S2C 0x077 lists the entity for this client (`IsHiddenByServer`, [#1287](https://github.com/GordianXI/GordianXI/issues/1287); the same list lifts HideFlag); bumps the player only while drawn (#715); a selected or engaged target that turns it on is let go (`PlayerActionService.OnEntityUpdated`, [#710](https://github.com/GordianXI/GordianXI/issues/710)): the target is dropped, and the attack-off retail sends for TargetOff (*Inference* for this flag) goes out only when engaged on it or when it is a monster, ending the engagement; a sub-target cursor on it is cancelled. GordianXI has no auto-target, so the "once it attacks you" case is not applied |

LandSandBoat writes packet 0x27 (bits 24-31) from the NPC's or mob's name prefix and ORs in 0x08 (bit 27, CharmFlag) for a mob whose master is a player (`entity_update.cpp`). In its `mob_pools.sql` (2026-10-10) the prefixes are 0 (942 pools), 0x20 NamedFlag (338: notorious monsters with proper names, Adelheid, Amikiri...), 0x28 (4, named and charm-flagged: Prishe, Ajido-Marujido...), 0x08 (3: Luopan, Garrison), 0x02 (2), 0x40 SingleFlag (1: Archaic Gears) and 0x10 (1); no pool sets 0x80. Every dynamic NPC gets 0x20 (`luautils.cpp`). This matches XiPackets' names.

### Players' pets (#906)

The server sends every player's pet (a wyvern, avatar, jug pet, luopan, automaton or charmed monster) as a plain 0x00E monster, at index 1024 and up (a charmed zone monster keeps its own index). `EntityPacketModule` makes it `EntityType.Pet`, with its owner in `WorldEntity.OwnerTargetIndex`, from any of three signals, in either order of arrival:

- 0x00E CharmFlag (Flags2 bit 27, `HasPlayerMaster`, General updates): a pet, owner unknown.
- Another player's 0x00D `PetActIndex` (payload 56, read from every update; LandSandBoat's position-only updates carry it too) names it: that player is the owner. The module keeps pet index → owner index from these, so a pet that spawns after its owner's update is typed at once. A new pet index (or 0) releases the old pet: it keeps no owner and turns back into a monster, its CharmFlag dropped too, because LandSandBoat sends a charmed monster let go with Leave only a status update, which carries no flag word (`petutils.cpp` `DetachPet`); a General update with the flag makes it a pet again. A player who leaves view releases their pet the same way but leaves its CharmFlag set, so a pet still in view stays a pet with no owner until the owner's next 0x00D names it.
- Your own pet sync (0x068 mode 4) names it: you are the owner. A later sync naming another pet, or none, releases the old one the same way.

LandSandBoat's name prefixes also set CharmFlag on the Garrison pool and a few mission allies (Prishe, Ajido-Marujido), so those are typed `Pet` with no owner too: pale cyan and the pet command menu, PROVISIONAL until a retail check of such an ally. SubKind 6 is not one of them: Mamool Ja, Lamia and Troll monsters share the automaton's look size. Retail on local LandSandBoat (West Ronfaure, 2026-12-07, Ashita): another player's luopan (CharmFlag, name prefix 0x08) and its 0x00D naming it four seconds later; another player's Carbuncle, wyvern and automaton; your own luopan and wyvern: all drawn as pets, pale cyan with the owner under the name in the target window ([ui/stock-ui.md](../ui/stock-ui.md#name-plates-28)), and given the pet command menu (Magic, Abilities, Trust, Items). A dummy wearing a Mamool Ja look (SubKind 6, no CharmFlag) stayed a yellow monster in both clients. One retail capture of another player's wyvern showed it cyan with no owner line, as if its owner's pet index had not reached that client; *inference* that retail takes the colour from CharmFlag and the owner from the pet index. **Beyond XiPackets / LandSandBoat:** neither says how the client types a player's pet.

## Flags3 (0x00D / 0x00E payload 36, packet 0x28)

| Bits | XiPackets name | Meaning | LandSandBoat writes | GordianXI use |
|---|---|---|---|---|
| 0 | TrustFlag | a Trust: clicking opens the target menu | 0x45 (bits 0, 2, 6) for every Trust | 0x00E `IsTrust` → `EntityType.Trust`; 0x00D decoded, not used |
| 1 | LfgMasterFlag | 0x00D: seeking a master party; 0x00E unused | | 0x00D `NamePlateFlags.SeekingMasterParty` |
| 2 | PetNewFlag | a pet being spawned (spawn animation) | part of the Trust 0x45; also a mob's `SpawnAnimation::Special` | 0x00E `IsPetSpawning` → `WorldEntity.IsPetSpawning`: a pet or Trust first drawn within 3 s of it plays its model's appearance `spop` ([#793](https://github.com/GordianXI/GordianXI/issues/793), [#889](https://github.com/GordianXI/GordianXI/issues/889); [entities-and-animation](../world/entities-and-animation.md)) |
| 3 | (PS2 PetKillFlag) | a pet leaving | 0x08 for a mob at death animation with HP left; with status 3 on a released avatar, 0.4 s after the Release (retail and LSB packet logs, 2026-12-07) | 0x00E `IsPetKill` → `WorldEntity.IsPetDeparting`: the pet plays its model's departure `sdep`, not its death cry (a model without `sdep` keeps the cry) ([#889](https://github.com/GordianXI/GordianXI/issues/889)). **Beyond XiPackets**, which leaves the bit unnamed |
| 4 | MotStopFlag | freeze the motion (petrify, terror) | 0x10 under Terror (both packets) | `IsMotionStopped` (both packets, General updates): `EntityRenderer` stops advancing the entity's animation (the pose freezes where it is) and holds its head look, unless an event look is set (#334). An event actor with an event gesture playing or waiting plays it through the flag (`WorldEntity.IsMotionFrozen`, [#583](https://github.com/GordianXI/GordianXI/issues/583)): *inferred*, retail's Balasiel stayed idle from the neck down in Southern San d'Oria event 597 while his head followed the event look; awaits a retail log showing his flag |
| 5 | CliPriorityFlag | always draw, past the client's entity limit | 0x20 for Pso'Xja mobs and `priorityRender` | `IsPriorityDrawn` (both packets), not used: GordianXI has no per-frame entity limit, so every entity in range is drawn already |
| 6 | PetFlag | a pet | 0x40 for a triggerable NPC and for a mob at status Normal; part of the Trust 0x45 | 0x00D `IsPet` decoded, not used |
| 7 | OcclusionoffFlag | skip entity occlusion tests | | 0x00E `IsOcclusionExempt`, not used: GordianXI runs no entity occlusion tests (frustum culling only) |
| 8-15 | BallistaTeam | Ballista team (nation flags, Wyverns, Griffons) | the entity's allegiance (packet 0x29) | not decoded |
| 16-18 | MonStat | sub-animation (2 or 3 bits depending on the entity) | `animationsub` (packet 0x2A) | 0x00E `AnimationSub` (payload 0x26 low 3 bits) → `NpcStanceResolver`; on a race-model NPC, 1 selects the race's NPC idle, walk and run ([#967](https://github.com/GordianXI/GordianXI/issues/967)) |
| 19 | | language-specific | | |
| 20 | | unused | | |
| 21 | SilenceFlag | no footstep sounds | Sneak or a GM hiding (`char_update.cpp`: `m_isGMHidden \|\| HasStatusEffect(Sneak)`, General updates only) | 0x00D `IsSilent` (General updates only) → `WorldEntity.IsSilent`: `FootstepTracker` plays no step sound for the character; its footprints and foot effects are still drawn ([#595](https://github.com/GordianXI/GordianXI/issues/595), [audio.md](../design/audio.md#sneak-595)). Invisible alone does not set it, so an invisible player without Sneak is still heard. The local player's own flag comes in 0x037 Flags3 bit 2 (below) |
| 22 | | unknown | | |
| 23 | NewCharacterFlag | 0x00D: new player "?" | `!NewAdventurerOffFlg` (`char_update.cpp`, General updates only) | 0x00D `NamePlateFlags.NewPlayer`, read only from General updates (#577) → `fontshp` 129 (#557). The mark goes when the player turns it off (C2S 0x0DC `NewAdventurerOffFlg`; LandSandBoat takes it only from on to off, saves it, and answers with 0x037 and a General update) or after `main.NEW_ADVENTURER_PLAYTIME_LIMIT` hours played (`charutils.cpp`). Retail has no text command for it (the client's command help, `ROM/119/65.DAT`, has none); GordianXI has no way to send it yet (its main menu Help Desk is not built). On the plate the "?" gives way to the mentor "M" and wins over the bazaar bag, as on retail (#557, #1231) |
| 24 | MentorFlag | 0x00D: mentor "M". 0x00E: A.M.A.N. Liaison "i" | 0x00D: `playerConfig.MentorFlg` (General updates only). 0x00E: name visibility 0x01 (icon) lands here | 0x00D `NamePlateFlags.Mentor` → `fontshp` 130, 0x00E `NamePlateFlags.InfoNpc` → 145. `/mentor [on|off]` (retail's command, help text in `ROM/119/65.DAT`) sends C2S 0x0DC `MentorFlg` and the server decides: LandSandBoat never sets 0x0B4 `MentorUnlocked` (it keeps the unlock in `chars.mentor`), and the retail client sent the 0x0DC regardless (#557). On the plate the "M" wins over the "?" as on retail (#557) |
| 25 | | alternative animations (for example how the entity sits) | | |
| 26 | | sub-animation is 3 bits; also used at spawn | | |
| 27 | | entity-dependent: untargetable, off the compass, name hidden | name visibility 0x08 (`hide_name`) lands here; LandSandBoat sets it on a burrowing worm (`HideName`) | on a monster, `NamePlateFlags.MonsterNameHidden`: the name only, not the target HP gauge ([#710](https://github.com/GordianXI/GordianXI/issues/710): retail drops a burrowing Tunnel Worm's name with the update that sets it and shows it with the one that clears it, West Ronfaure, 2026-12-01). Not applied to other entity types ([ui/stock-ui.md](../ui/stock-ui.md#name-plates-28) lists them as open) |
| 28 | | non-blocking: skipped by the client's actor contact check | | `IsNonBlocking`: skipped by `EntityBumpCollision` |
| 29 | | the HP bar and the overhead name are not drawn | name visibility 0x20 lands here (Port Jeuno's Synthesis Focuser II has name_vis 0x60, bits 29 and 30) | 0x00E `NamePlateFlags.NameHidden` → `NamePlateStyle.ShowsName` and `ShowsTargetHealthBar` (no name plate, no target HP gauge; retail check 2026-10-04, #259) |
| 30 | | off the compass | | |
| 31 | | half-transparent (alpha 0.5 by distance) | name visibility 0x80 (`ghost_phase`) lands here | 0x00E `IsHalfTransparent`: `EntityRenderer` draws the entity through the event fade path at alpha 0.5 (at most; an event fade lower still wins), after the opaque entities (#334). 0x00D: unused for players (XiPackets) |

**Differs from LandSandBoat:** LandSandBoat's `hide_name` name visibility bit reaches the client as Flags3 bit 27, while GordianXI hides names on bit 29 (the XiPackets "no HP bar, no name" bit) and on bit 27 for monsters only (#710). An NPC that LandSandBoat marks `hide_name` still shows its name in GordianXI. Whether retail hides the name for bit 27 on other entity types is open (XiPackets says it depends on the entity).

## 0x00D Flags4 and Flags5, 0x00E SubKind

| Field | Bits | Meaning | GordianXI use | Source |
|---|---|---|---|---|
| 0x00D Flags4 (payload 0x2F) | 1 | TrialFlag (trial arrow) | `NamePlateFlags.Trial` | XiPackets 0x000D flags4_t |
| | 6 | JobMasterFlag (three stars) | `NamePlateFlags.JobMaster` | same |
| 0x00D Flags5 (payload 0x3E) | 0-3 / 4-5 / 6 | Indi- aura element ([enums.md](enums.md#indi--aura-elements-s2c-0x00d-flags5--0x037-flags4-bits-0-3)) / size / up | `GeoIndiAura` → `WorldEntity.GeoIndiAura`, from General updates long enough to carry it (`HasFlags5`): the renderer draws the aura ([#813](https://github.com/GordianXI/GordianXI/issues/813), [particles.md](../rendering/particles.md#geomancy-bubbles-813)) | XiPackets 0x000D flags5_t; LandSandBoat `char_update.cpp` |
| 0x00E u16 at payload 0x2C | 0-2 | SubKind (look size): 0 standard, 1 equipped, 2 door, 3 elevator, 4 ship, 5 unknown, 6 automaton, 7 chocobo | `EntitySubKind` → `EntityType` (see [enums.md](enums.md#entity-kinds-and-looks)); 6 gives no type of its own ([#906](https://github.com/GordianXI/GordianXI/issues/906)) | XiPackets 0x000E, LandSandBoat `entity_update.h` |
| | 3-15 | Status | unused | XiPackets 0x000E |

## 0x037 flag words (local player)

The local player's own flags use other bit positions than 0x00D. GordianXI decodes these (`S2C_0x037_CharStatus`, payload offsets):

| Word | Bits | XiPackets name | GordianXI use |
|---|---|---|---|
| Flags0 (36) | 4 / 5 / 6 / 7 | LfgFlag / AnonymousFlag / CfhFlag / AwayFlag | `NamePlate` (seeking, anonymous, called for help, away) |
| | 16-23 | hpp | `Hpp` |
| | 24 / 25 / 26 | PlayOnelineFlag / LinkShellFlag / LinkDeadFlag | `NamePlate` |
| | 29-31 | GmLevel | `GmLevel` |
| Flags1 (40) | 0-11 | Speed | `Speed` (no longer copied into the local entity's current speed: [ui/stock-ui.md](../ui/stock-ui.md#live-hud-chunk-3)); 0 is bind, which roots the player (`LocalPlayerState.IsSpeedHeld`, [#540](https://github.com/GordianXI/GordianXI/issues/540)) and leaves `Speed` at its last value |
| | 12 / 13 | Hackmove / FreezeFlag | `HackMove`; `IsFrozen` holds the local player in place and hides the compass (`LocalPlayerState.IsServerFrozen`, [#511](https://github.com/GordianXI/GordianXI/issues/511); LandSandBoat sets it while a treasure chest is being opened, `setFreezeFlag`) |
| | 15 | InvisFlag | `IsInvisible`, also copied to the local entity (#577 round 1; LandSandBoat `char_status.cpp` sets it for any effect with the Invisible flag, or a GM hiding): the player is drawn to itself at half alpha with its shadow, and its name plate hides (`EntityRenderer.DrawsSeeThroughAsSelf`, `NamePlateStyle.ShowsName`) |
| | 17-24 | SpeedBase | `SpeedBase` |
| | 29 / 30 / 31 | BazaarFlag / CharmFlag / GmIconFlag | `HasBazaar`, `IsCharmed`, `NamePlate` |
| Flags2 (48) | 2 | AutoPartyFlag | `NamePlate` |
| | 3-18 | PetIndex | `PetActorIndex` |
| | 19 | MotStopFlag | `IsMotionStopped` (LandSandBoat: terror): holds the local player's movement and turning (`LocalPlayerState.IsMotionStopped`, [#540](https://github.com/GordianXI/GordianXI/issues/540)) |
| Flags3 (52) | 2 | SilenceFlag | `IsSilent`, copied to the local entity: the player's own footsteps are silent under Sneak or a GM hiding (LandSandBoat `char_status.cpp` flags3_t, the same rule as 0x00D bit 21; [#595](https://github.com/GordianXI/GordianXI/issues/595)) |
| | 0 / 1 / 3 / 4 | LfgMasterFlag / TrialFlag / NewCharacterFlag / MentorFlag | `NamePlate`. The player's own "?" and "M" come from here (LandSandBoat `char_status.cpp`: `isNewPlayer()`, `aman().isMentor()`); the server sends no 0x00D for the player itself, and answers every C2S 0x0DC with a 0x037, so the plate follows a change at once (`LocalPlate_DropsTheNewPlayerMark_WithTheNext0x037`, #557) |
| Flags4 (0x54) | 0-3 / 4-5 / 6 | Indi- aura element / size / up (LandSandBoat `char_status.cpp` flags4_t, laid out as 0x00D's Flags5) | `GeoIndiAura`, copied to the local entity's `GeoIndiAura` ([#813](https://github.com/GordianXI/GordianXI/issues/813)) |
| | 7 | JobMasterFlag | `NamePlate` |

XiPackets' 0x0037 flags0 also starts with HideFlag (bit 0), SleepFlag (1) and GroundFlag (2); GordianXI does not read them for the local player.

## LandSandBoat status in Flags1

LandSandBoat writes its entity status as packet byte 0x20, the low byte of Flags1 (`entity_update.cpp`; a player-allegiance entity at status Update is sent as Normal). The values therefore decompose into the first Flags1 bits. The decomposition is *inference* from the two sources; the names are LandSandBoat's.

| Value | LandSandBoat name | Bits set | Effect in GordianXI |
|---|---|---|---|
| 0 | normal | none | NPC (no MonsterFlag) |
| 1 | update | 0 MonsterFlag | monster (mob allegiance entities spawn so) |
| 2 | disappear | 1 HideFlag | hidden (a dying mob fades to it, which also clears MonsterFlag; `EntityPacketModule` keeps a known monster a monster) |
| 3 | invisible | 0, 1 | hidden monster |
| 4 | status_4 | 2 SleepFlag | not drawn, not targetable (SleepFlag) unless in the running event |
| 5 | status_5 | 0, 2 | monster, not drawn, not targetable (SleepFlag) |
| 6 | cutscene_only | 1 HideFlag, 2 SleepFlag | hidden unless it takes part in the running event ([ui/stock-ui.md](../ui/stock-ui.md#dialog-text-chunk-6), cutscene-only NPCs) |
| 7 | status_7 | 0, 1, 2 | hidden monster |
| 18 | status_18 | 1, 4 | hidden |
| 20 | shutdown | 2, 4 | not drawn (SleepFlag); LandSandBoat sets it only on players, whose 0x00D carries real flags instead |

The server status byte at payload 27 (packet 0x1F) is a different enumeration, LandSandBoat's `animation` (engaged, dead, elevator up / down...): see [enums.md](enums.md#server-animation-status).

## Dead monsters (#327)

LandSandBoat sends no flag at a mob's death. `CDeathState::init` sets the animation status to death (3) with an HP update, so the client gets server status 3, HP 0, the hitbox byte (Flags2.g) 0 and PetKillFlag clear; the status byte in Flags1 keeps MonsterFlag (Update) until the mob fades to Disappear (HideFlag) and despawns. The retail client therefore has only the death status to go on. GordianXI takes a monster, pet or Trust at server status 3 as dead (`WorldEntity.IsDeadBattleEntity`): its name plate turns grey (`NamePlateColor.Dead`, ncol #9, the group's only grey, half-scale (64, 64, 64); retail greys it, local LSB 2026-12-10, #1022; the index is inferred from it being the only grey), targeting skips it (`IsServerTargetable`), and a selected target that dies is dropped (`PlayerActionService.OnEntityUpdated`). Players are left out of that: a dead player stays targetable for Raise. A KO'd player (status 2 or 3 with HP 0, `WorldEntity.IsKnockedOutPlayer`) gets the grey name too, yours or another's, as retail does (#1022). **Beyond XiPackets / LandSandBoat:** neither says how the client marks the dead; this is read from what LandSandBoat sends and the retail behaviour in #327.

## LandSandBoat database flags and name visibility

For NPCs and mobs LandSandBoat writes `m_flags` (`data/enums/entity_flags.yaml`) as a u32 at packet 0x21, so its bit k lands on Flags1 bit 8 + k; and `namevis` (`data/enums/name_vis.yaml`) as packet byte 0x2B, Flags3 bits 24-31. Comparing the landing bits with XiPackets' names (*inference*; the LandSandBoat file itself notes that bits 0x002-0x008 act differently per entity):

| LandSandBoat flag | Value | Lands on | XiPackets name there | Agree? |
|---|---|---|---|---|
| `entity_flags.info_icon` | 0x001 | Flags1 bit 8 | CliPosInitFlag | no |
| `entity_flags.hide_name` | 0x008 | Flags1 bit 11 | LfgFlag (language-specific on 0x00E) | no |
| `entity_flags.call_for_help` | 0x020 | Flags1 bit 13 | YellFlag | yes |
| `entity_flags.hide_model` | 0x080 | Flags1 bit 15 | Gender | no |
| `entity_flags.hide_hp` | 0x100 | Flags1 bit 16 | PlayOnelineFlag (hides the HP bar on 0x00E) | yes |
| `entity_flags.untargetable` | 0x800 | Flags1 bit 19 | TargetOffFlag | yes |
| `name_vis.icon` | 0x01 | Flags3 bit 24 | MentorFlag ("i" icon) | yes |
| `name_vis.hide_name` | 0x08 | Flags3 bit 27 | unknown_3_3 (name hidden on some entities) | yes |
| `name_vis.ghost_phase` | 0x80 | Flags3 bit 31 | unknown_3_7 (half-transparent) | yes |

**Beyond XiPackets / LandSandBoat:** neither source states where these database flags land; the table joins LandSandBoat's write offsets to XiPackets' bit names. The disagreeing rows are worth a retail check before GordianXI acts on them.

## Retail render flags (client memory, set by the event VM)

These are not wire fields. They are the retail client's per-entity `Render.Flags0`-`Flags7` words, which the event opcodes set and test (XiEvents OpCodes and "Event VM Functions.md"). GordianXI has no such words: a bit with a known effect has its own `WorldEntity` property, and the bits the event opcodes set without a known effect are kept together in `WorldEntity.EventRenderFlags` (`World/EventRenderFlags.cs`, #198), all cleared when the event ends. The "GordianXI" column says what stands in for a bit, if anything. "Own" is the event's own entity, "actor" an entity named by an operand.

### Render.Flags0

| Bit | Mask | Set / cleared by | Tested by | Reading | GordianXI |
|---|---|---|---|---|---|
| 0 | 0x1 | 0xB6 when a look sub-case changes the race | | look must be rebuilt (*inference*) | no flag: the renderer rebuilds the model from `WorldEntity.DrawnAppearance` when the look changes ([#704](https://github.com/GordianXI/GordianXI/issues/704)) |
| 1 | 0x2 | 0xAB sub 1 sets, sub 2 clears (own) | | unknown | kept as `EventRenderFlags.Flags0Bit1` (#198), nothing reads it |
| 2 | 0x4 | 0xAB sub 3 sets, sub 4 clears (own; sub 4 waits until the entity is in an event status or not animating) | 0x4C / 0x4D (door open / close status) and 0x4F, 0x8E, 0x8F (event status 45 / 46) act only while clear; 0x7E chocobo cases; XiEventInit sets up the event status only while clear | the event status is locked (*inference*) | kept as `EventRenderFlags.Flags0Bit2` (#198); 0x4C / 0x4D set the door status only while it is clear (#200); sub 4 waits while the entity plays an event action. 0x4F / 0x8E / 0x8F are not run |
| 3 | 0x8 | 0xAB sub 5 sets, sub 6 clears | | unknown | kept as `EventRenderFlags.Flags0Bit3` (#198), nothing reads it |
| 6 | 0x40 | 0xAB sub 0x0B sets, 0x0C clears | | unknown | kept as `EventRenderFlags.Flags0Bit6` (#198), nothing reads it |
| 7 | 0x80 | | 0x27-0x2A requests (both entities), 0x1E / 0x4A / 0x4B / 0x3A / 0x3B / 0x65 (use the event position when set, else the world position), 0x80, 0xC1, 0x5B | the entity takes part in the event (has an event object) (*inference*) | `EventScene.FindActor` / `WorldEntity.IsInEvent`: `EventVm.TryGetActorPosition` takes the event position of a participant, else the world's |
| 8 | 0x100 | set on each entity InitEvent2 finds for the event | | joined the event | the scene's participant list (`EventScene`) |
| 9 | 0x200 | | most actor opcodes: 0x23, 0x2C, 0x2D, 0x45, 0x46 (player), 0x50-0x55, 0x5B, 0x5E, 0x6B, 0x6C, 0x6E, 0x73, 0x76, 0x79, 0x7B-0x7E, 0x80, 0x81, 0x86, 0x95, 0x99, 0xAD, 0xB6, 0xC1, 0xD3; InitEvent2 fails without it | the actor's model is ready (the reading in [world/entities-and-animation.md](../world/entities-and-animation.md)) | no flag; how each opcode treats a model not yet loaded is not checked |
| 10 | 0x400 | | 0x7E sub 2, with an attachment present | mount or chocobo attached (*inference*) | not run |
| 14, 15 | 0x4000, 0x8000 | | InitEvent2 skips its locked-status checks when either is set | unknown | |
| 17 | 0x20000 | 0x22 (own), 0x4E (actor), 0x90 (own, also Flags1 bit 12) | the renderer | event hide | `WorldEntity.IsEventHidden` from 0x22 / 0x4E / 0x90 (`IsDrawn`); never bumps the player (`EntityBumpCollision`, #715) |
| 19 | 0x80000 | 0x2F (`op value actor`) | | unknown; the scripts pair it with the 0x4E hide | stepped over without a diagnostic (`EventVm`) |
| 20 | 0x100000 | | 0x36, 0x37, 0x1F, 0x31, 0xBA: the placement is put on the floor (VCalibrate) only while bits 20 and 21 and Flags2 bit 14 are all clear | keep the scripted height (*inference*) | |
| 21 | 0x200000 | 0x33 (own), 0x59 sub 5 (actor) | same as bit 20 | keep the scripted height (*inference*) | 0x33 and 0x59 sub 5 run: `WorldEntity.KeepsEventHeight` (held until the entity arrives, cleared at the event's end), and `EntityRenderer` then draws the event pose at its placed height (#192, Port Jeuno 324's sky marker). **Beyond XiEvents:** this is the switch between floor-snapped and floating event placements; without the bit GordianXI draws event poses on the floor below (`EntityGrounding.GetDisplayHeight`, up to `EventStepUpHeight`); only the head look reads the placed height of a target more than 2 yalms above its drawn place (`EntityRenderer`, see [world/entities-and-animation.md](../world/entities-and-animation.md)). Which scripts set the bit is not checked |
| 30 | 0x40000000 | 0xB6 subs 0x0D / 0x0E (set for some look kinds, bit 31 cleared at the same time) | | unknown | not kept: 0x0D / 0x0E run their look only ([#716](https://github.com/GordianXI/GordianXI/issues/716), [opcodes.md](../events/opcodes.md#0xb6)) |

### Render.Flags1

| Bit | Mask | Set / cleared by | Tested by | Reading | GordianXI |
|---|---|---|---|---|---|
| 12 | 0x1000 | 0x90 | InitEvent2 asks the server for the entity again (C2S 0x016) while set | entity data must be re-requested (*inference*) | not kept (0x90 runs only its hide part); GordianXI requests missing participants at the start (`EventDialogController`) |
| 17 | 0x20000 | the event walks 0x1F, 0x31, 0x5A when they move the entity; cleared before each request runs | | moved by the event this tick (*inference*) | |
| 25 | | | entity facts 0x7F0B / 0x7F8B return it (XiEvents writes the word as `Flags01`; which word is meant is not clear) | unknown | `IEventVmHost.GetEntityValue`; value not checked |
| 29 | 0x20000000 | 0x5F subs 0 / 1 (the sub-case is the value) | | unknown | not run |
| 30 | 0x40000000 | 0x60 subs 0 / 1 | | unknown | not run |
| 31 | 0x80000000 | 0x74 | | unknown | not run |

### Render.Flags2

| Bit | Mask | Set / cleared by | Tested by | GordianXI |
|---|---|---|---|---|
| 0 | 0x1 | 0x61 | | not run |
| 1 | 0x2 | 0xAB sub 8 sets, sub 7 clears | | kept as `EventRenderFlags.Flags2Bit1` (#198), nothing reads it |
| 4 | 0x10 | 0xB6 sub 0x13 sets / 0x12 clears (own); 0x15 sets / 0x14 clears (actor) | | not run |
| 14 | 0x4000 | (no opcode file sets it) | placement floor snap, as Flags0 bit 20 | |
| 17 | 0x20000 | 0x7C (actor with a ready model; operand non-zero sets, zero clears) | | stepped over silently. **Beyond XiEvents:** 55% of the events that use 0x81 (blink) also use 0x7C, and short talk events clear both before a facial gesture and set both after it (Cacaroon, Aht Urhgan Whitegate event 3036), so the bit may be another face switch, perhaps a face switch (*inference*, #198, #217). **Retail check (2026-10-17, `Cacaroon.mp4`, event 3036):** across the gesture (~1.4-8 s, 15 fps) the eye stays open, no blink or second face texture shows; the hat hides part of the eye, so a subtle lid change could be missed. Simplest reading: clearing the bit only stops the idle blink during the gesture (*inference*). Stays silent |
| 24 | 0x1000000 | 0xAB sub 0x12 sets, 0x13 clears | | kept as `EventRenderFlags.Flags2Bit24` (#198), nothing reads it |

### Render.Flags3

| Bit | Mask | Set / cleared by | Tested by | Reading | GordianXI |
|---|---|---|---|---|---|
| 0 | 0x1 | 0x84 sets | | unknown | not run |
| 1 | 0x2 | turns | 0x70 (yields while set, else cancels the movement), 0x76 (yields while set) | turning | `EventScene.StartTurn` / `IsTurning`: a 0x1E turn counts as running until its eased remaining angle is under 0.025 rad, at least 16 ticks after its start; other turns for `ln(angle / 0.05) / 8` s from the opcode (not measured). 0x70 letting go cancels the turn routine ([#969](https://github.com/GordianXI/GordianXI/issues/969)) |
| 3 | 0x8 | 0x86 (actor with a ready model) | | unknown | not run |
| 8-9 | 0x300 | lookatone (0x1E, 0x4A, 0x79 sub 0 / 1) sets a look mode; 0x79 sub 2 sets mode 2; 0x7B clears both bits; XiEventInit adjusts the word | | look mode | `WorldEntity.EventLook` (target or fixed axis) and `HeadLook`; 0x7B clears it |
| 11 | 0x800 | 0xA5 | | unknown | not run |
| 12 | 0x1000 | 0xC0 (value from a work value) | | unknown; set by cutscene-only story actors and summons on themselves at an event's start (674 entries are only `C0 value`; [events/opcodes.md](../events/opcodes.md#0xc0)) | kept as `EventRenderFlags.Flags3Bit12` (#198), nothing reads it; #217 |
| 16 | 0x10000 | 0x92 (`op value actor`) | | no name plate (*inference*, #191: Port Jeuno 324 sets it on every NPC it places and on Joachim but not on the player, and the maintainer's retail recording shows only the player's plate; the Southern San d'Oria intro never sets it and shows every plate). 8,288 of the 8,349 retail events that use 0x92 set it and 412 clear it; most leave it to the event's end | `WorldEntity.HidesEventName` → `NamePlateStyle.ShowsName`; cleared when the event ends. **Beyond XiEvents:** the name plate reading |
| 17 | 0x20000 | 0x94 (`op value actor`) | | unknown; Port Jeuno 324 sets it on the player too, whose plate stays, so it is not the plate. 14,815 retail uses set it, 140 clear it, mostly beside 0x92 at the event's start | kept as `EventRenderFlags.Flags3Bit17` (#198), nothing reads it; #217 |
| 19 | 0x80000 | 0x95 sets (sets the entity up as an event NPC), 0x96 clears | | event-based NPC | not run |
| 20-21 | 0x300000 | 0x95 (a 2-bit parameter) | | unknown | not run |
| 26 | 0x4000000 | 0xA4 | | unknown | not run |

### Render.Flags4 to Flags7

| Word | Bit | Set / cleared by | GordianXI |
|---|---|---|---|
| Flags4 | 1 | 0xAB sub 0x0D sets, 0x0E clears | kept as `EventRenderFlags.Flags4Bit1` (#198), nothing reads it |
| Flags4 | 17 | 0xB6 look sub-cases set it after changing a look field | not kept; 0xB6 subs 0x00-0x0B, 0x0D / 0x0E and 0x0F run ([#704](https://github.com/GordianXI/GordianXI/issues/704), [#716](https://github.com/GordianXI/GordianXI/issues/716)) |
| Flags5 | (unspecified) | 0x95's attachment clean-up | not run |
| Flags6 | 31 | 0xAC sub 2 sets, sub 3 clears; while clear and the actor is missing, the client asks for it (C2S 0x016) and yields | not run |
| Flags7 | 0-1 | 0xAC sub 4 ORs in a work value's low 2 bits | not run |
| Flags7 | 19 | 0xAB subs 0x19 sets / 0x1A clears (own), 0x1B sets / 0x1C clears (actor) | kept as `EventRenderFlags.Flags7Bit19` (#198), nothing reads it |

Not a render flag but in the same family: 0x81 (`op value actor`) sets or clears the actor's blink switch (`is_blinkeye` on its skeleton actor; any non-zero value turns it on). GordianXI keeps a zero as `EventRenderFlags.NoBlink` and `EntityRenderer` then starts no blink until 0x81 turns it on or the event ends (#198). Whether retail keeps the switch after the event is open ([events/opcodes.md](../events/opcodes.md#0x81)). Open: [#217](https://github.com/GordianXI/GordianXI/issues/217).

## Event opcodes that only change these bits

Every opcode below changes only render-flag bits (or the blink switch) in retail, per its XiEvents file. "Diagnostic" means `EventVm` steps over it by its table length and logs `Skipped opcode` through `IEventVmHost.OnSkippedOpcode` (Debug level); "silent" means a dedicated case steps over it without a log line.

| Opcode | Retail effect | GordianXI |
|---|---|---|
| 0x2F | Flags0 bit 19 on an actor | silent |
| 0x33 | Flags0 bit 21 on the own entity (no floor snap) | runs: `WorldEntity.KeepsEventHeight` (#192) |
| 0x4C / 0x4D | door status 8 / 9 unless Flags0 bit 2 is set | runs: `WorldEntity.EventStatus` (#200), which opens and closes the door (#15) |
| 0x4F | event status unless Flags0 bit 2 is set | diagnostic |
| 0x59 sub 5 | Flags0 bit 21 on an actor | runs: `WorldEntity.KeepsEventHeight` (#192; subs 0-4 and 6 run too: turn speeds, walk speed, emote wait, [#197](https://github.com/GordianXI/GordianXI/issues/197)) |
| 0x5F subs 0 / 1 | Flags1 bit 29 | diagnostic |
| 0x60 subs 0 / 1 | Flags1 bit 30 | diagnostic |
| 0x61 | Flags2 bit 0 | diagnostic |
| 0x74 | Flags1 bit 31 | diagnostic |
| 0x7C | Flags2 bit 17 on an actor | silent |
| 0x81 | blink on / off | runs: `EventRenderFlags.NoBlink` pauses `FaceMotion`'s blink |
| 0x84 | Flags3 bit 0 | diagnostic |
| 0x86 | Flags3 bit 3 on an actor | diagnostic |
| 0x8E / 0x8F | event status 45 / 46 unless Flags0 bit 2 is set | diagnostic |
| 0x90 | event hide (Flags0 bit 17) and Flags1 bit 12 on the own entity | runs the hide, as 0x22 01 (`IsEventHidden`); bit 12 not kept |
| 0x92 | Flags3 bit 16 on an actor: no name plate (#191) | runs: `WorldEntity.HidesEventName` (Northern San d'Oria event 878: seven NPC blocks only toggle it, [ui/stock-ui.md](../ui/stock-ui.md#dialog-text-chunk-6)) |
| 0x94 | Flags3 bit 17 on an actor | runs: kept, effect unknown |
| 0x95 / 0x96 | event NPC setup / tear-down (Flags3 bits 19-21, attachments) | diagnostic |
| 0xA4 / 0xA5 | Flags3 bit 26 / bit 11 | diagnostic |
| 0xAB | many sub-cases over Flags0, Flags2, Flags4, Flags7 (tables above) | partial: the entity bits are kept (effect unknown); the client-wide subs are stepped silently |
| 0xAC subs 2-4 | Flags6 bit 31, Flags7 bits 0-1 (subs 0 / 1 set server and event status) | diagnostic |
| 0xC0 | Flags3 bit 12 | runs: kept, effect unknown |

## Other GordianXI flag words

| Word | Bits | Where |
|---|---|---|
| `NamePlateFlags` | GordianXI's own union of the name plate bits from 0x00D, 0x00E and 0x037 (bit positions are internal, not wire) | `World/NamePlateFlags.cs`, read by `NamePlateStyle` |
| `CutsceneFlags` | the event mode word of S2C 0x032-0x034 and 0x00A | [enums.md](enums.md#cutscene-flags-event-mode) |
| `CollisionLayers` | ground, walls, entities toggles | `CollisionSettings` ([world/collision-and-physics.md](../world/collision-and-physics.md)) |
| `FeatureRestrictions` | the server kill-switch word (movement, wall / entity collision overrides, knockback override bit 8, action freeze override bit 9: `/actionfreeze` can't lift the freezes, [#511](https://github.com/GordianXI/GordianXI/issues/511)...), set only through S2C 0x0EE | `Config/SessionConfig.cs` (see `AGENTS.md`) |
