# Event Opcodes

Every opcode of the retail event VM (0x00-0xD9), what it does, and what GordianXI does with it. Written 2026-10-01 from the XiEvents opcode notes (https://github.com/atom0s/XiEvents, `OpCodes/`), the PS2-era names and typed layouts in xi-tools (https://github.com/vekien/xi-tools, `docs/events/`), GordianXI's `EventVm` and the retail event DATs; everything is restated in our own words. How the VM runs (request stacks, operands, waits, cutscene staging) is in [vm.md](vm.md); how often retail uses each opcode and sub-case is in [opcode-usage.md](opcode-usage.md).

Where a finding goes beyond or disagrees with a reference it is marked **Beyond <source>:** or **Differs from <source>:**, so it can be shared back.

**Status** (checked against the case labels of `EventVm.Step` and the helpers they call):
- `runs`: GordianXI implements it.
- `partial`: some sub-cases or side effects only; the detail section says which.
- `stepped`: skipped by its length (`EventOpcodeTable`) and reported through `IEventVmHost.OnSkippedOpcode` (EVENT, Debug).
- `ignored`: skipped, or passed at once, by design and without a diagnostic.
- `ends`: GordianXI ends the request when it meets it.
- `no length`: the length table has no length, so the request ends there.

**Events** is the number of retail event entries that use the opcode, from [opcode-usage.md](opcode-usage.md) (see its caveats: script tables walked as code inflate a few rows). **Operands** in the detail sections: `work` is a 16-bit work reference (bit 15 set = immediate value), `actor:u32` an actor id as [vm.md](vm.md#entities-and-request-stacks) describes.

When a change makes an opcode run, update its row and detail section in the same PR, and regenerate [opcode-usage.md](opcode-usage.md) if `EventOpcodeTable` changed. `EventOpcodeCensusTests.OpcodesDoc_HasEveryOpcode` fails when an opcode has no row here.

## Summary

| Op | Name | Bytes | Status | Events | What it does |
|---|---|---|---|---:|---|
| 0x00 | | 1 | runs | 207,922 | Frees the running request stack; the event ends once no entity that carries it has a stack left. |
| 0x01 | | 3 | runs | 21,496 | Jumps to an absolute code offset (a goto: nothing is pushed). |
| 0x02 | `CodeIF` | 8 | runs | 20,872 | Compares two work values by one of eleven tests and jumps to an absolute offset when the test holds. |
| 0x03 | | 5 | runs | 23,916 | Copies the second work value into the first. |
| 0x04 | | 3 | ignored | 707 | Does nothing in retail; stepped over by its length without a diagnostic. |
| 0x05 | | 3 | runs | 4,761 | Sets a work value to 1. |
| 0x06 | | 3 | runs | 5,677 | Sets a work value to 0. |
| 0x07 | | 5 | runs | 3,623 | Adds the second work value to the first. |
| 0x08 | | 5 | runs | 3,798 | Subtracts the second work value from the first. |
| 0x09 | | 5 | runs | 662 | Sets bit n (the second value) of the first work value. |
| 0x0A | | 5 | runs | 264 | Clears bit n (the second value) of the first work value. |
| 0x0B | | 3 | runs | 4,927 | Adds 1 to a work value. |
| 0x0C | | 3 | runs | 1,929 | Subtracts 1 from a work value. |
| 0x0D | | 5 | runs | 98 | Bitwise AND of two work values into the first. |
| 0x0E | | 5 | runs | 544 | Bitwise OR of two work values into the first. |
| 0x0F | | 5 | runs | 1,179 | Bitwise XOR of two work values into the first. |
| 0x10 | | 5 | runs | 1,143 | Shifts the first work value left by the second. |
| 0x11 | | 5 | runs | 158 | Shifts the first work value right by the second. |
| 0x12 | | 3 | runs | 28 | Stores a random number. |
| 0x13 | | 5 | runs | 1,084 | Stores a random number from 0 to the second work value. |
| 0x14 | | 5 | runs | 2,037 | Multiplies the first work value by the second. |
| 0x15 | | 5 | runs | 3,496 | Divides the first work value by the second (0 when either is 0). |
| 0x16 | | 7 | runs | 671 | Stores -r sin(angle) of a radius and a 4096-step angle. [#197](https://github.com/GordianXI/GordianXI/issues/197). |
| 0x17 | | 7 | runs | 1,239 | Stores r cos(angle) of a radius and a 4096-step angle. [#197](https://github.com/GordianXI/GordianXI/issues/197). |
| 0x18 | | 7 | runs | 63 | Stores the angle (atan2) of a vector, 8192 steps to a turn; every corpus hit is table data. [#197](https://github.com/GordianXI/GordianXI/issues/197). |
| 0x19 | | 5 | runs | 22 | Exchanges two work values. |
| 0x1A | | 3 | runs | 10,304 | Calls: pushes the return position on the 8-deep jump stack and jumps. |
| 0x1B | | 1 | runs | 4,980 | Returns from the last call; with nothing to return to it frees the running stack. |
| 0x1C | | 3 | runs | 28,161 | Waits a number of 60 Hz frames, yielding each frame. |
| 0x1D | | 3 | runs | 17,009 | Prints a dialog message with the event's own entity as the speaker. |
| 0x1E | | 5 | runs | 16,101 | Turns the event's entity toward an actor and has it look at the actor ([#174](https://github.com/GordianXI/GordianXI/issues/174)). The turn starts a frame after the opcode (the player's on the script's first tick: on that tick); it plays `@tl0` / `@tr0` beyond 45 degrees unless the entity plays a gesture, and counts as turning until 0.025 rad remain, at least 16 ticks ([vm.md](vm.md), [#969](https://github.com/GordianXI/GordianXI/issues/969)). **Beyond XiEvents.** |
| 0x1F | `CodeMOVE` | by sub | runs | 25,020 | Stores a walk goal (sub 0), then walks the entity there on the ground one frame at a time (sub 1). |
| 0x20 | | 2 | runs | 15,139 | Locks or releases the player's control of the character. |
| 0x21 | | 1 | runs | 31,959 | Ends the whole event on every entity. |
| 0x22 | | 2 | runs | 10,789 | Sets or clears the event hide flag of the event's own entity. |
| 0x23 | `CodeMESWAIT` | 1 | runs | 33,114 | Waits while a printed message is open. |
| 0x24 | `CodeQUERY` | 7 | runs | 15,194 | Opens a choice menu from a message, a default option and a hidden-option mask. |
| 0x25 | `CodeQUERYWAIT` | 1 | runs | 15,207 | Waits for the choice; stores it in zone work value 0, or 254 and ends the event when cancelled. Cancel is refused where the event forbids it (0x42, see [0x23](#0x23-codemeswait), [#1076](https://github.com/GordianXI/GordianXI/issues/1076)). |
| 0x26 | | 1 | ends | 247 | Yields forever in retail; GordianXI frees the running stack instead. |
| 0x27 | | 7 | runs | 5,059 | Queues the event at a slot of another entity's own offset table and goes on. |
| 0x28 | `CodeREQSW` | 7 | runs | 244 | Queues the event at a slot of another entity and waits until the entity has started it. |
| 0x29 | `CodeREQEW` | 7 | runs | 10,036 | Queues the event at a slot of another entity and waits until the entity has finished it. |
| 0x2A | | 6 | runs | 2,716 | Waits until another entity has no request at or above a priority. |
| 0x2B | | 7 | runs | 6,344 | Prints a dialog message with a named actor as the speaker. |
| 0x2C | `CodeSCHEDULOR` | 13 | runs | 3,340 | Plays one of the actor's own motion routines toward a target ([#165](https://github.com/GordianXI/GordianXI/issues/165)), with its effects as S2C 0x038's: the model's generators (target-side ones on the target) and the shared `ROM/0/0` routine of that name ([#750](https://github.com/GordianXI/GordianXI/issues/750): the Home Point's `bind`, `kesu` fades). |
| 0x2D | `CodeMAPSCHEDULOR` | 13 | runs | 464 | Plays a routine of the zone DAT on two actors, as an S2C 0x039 map scheduler does (doors and set pieces; [#226](https://github.com/GordianXI/GordianXI/issues/226)). |
| 0x2E | | 1 | runs | 1,044 | Arms the event cancel data flag (and the cancel flag when cancelling is allowed): Cancel on a message may cut the event short ([#413](https://github.com/GordianXI/GordianXI/issues/413), see [0x23](#0x23-codemeswait)). |
| 0x2F | | 6 | ignored | 10,668 | Sets or clears `Render.Flags0` bit 19 of an actor. |
| 0x30 | | 1 | stepped | 848 | Clears the client's "continue after control release" flag. |
| 0x31 | `CodeSMOVE` | by sub | runs | 308 | A floor-following walk in three axes with a time operand: sub 0 stores the goal (x, y, height, as 0x1F) and the time, sub 1 walks there at the main speed facing it ([#459](https://github.com/GordianXI/GordianXI/issues/459) round 4: Lower Delkfutt's Tower event 38 walks Wolfgang out of the shot with it; stepped over, he vanished). The time bounds the walk in frames (1/60 s): run out, the walk ends where it stands and the script goes on (round 5: Wolfgang's time is 120 and his goal 7.3 yalms away at 1.3 yalms/s; retail shows a 2 s walk before the cut; walked to the goal, he was still walking at the next shot; round 6: passed in game). **Differs from XiEvents:** its pseudo code scales the time by 0.001 and leaves the opcode waiting once it runs out; *inferred from the retail capture*. |
| 0x32 | | 3 | runs | 19,170 | Sets the entity's walk speed in tenths of a yalm per second. |
| 0x33 | | 2 | runs | 1,627 | Sets or clears `Render.Flags0` bit 21 of the event's own entity: the event keeps its placed height instead of the floor ([#192](https://github.com/GordianXI/GordianXI/issues/192)). [#198](https://github.com/GordianXI/GordianXI/issues/198). |
| 0x34 | | 3 | runs | 1,297 | Removes every actor and opens another zone for the scene ([#175](https://github.com/GordianXI/GordianXI/issues/175)). |
| 0x35 | | 3 | runs | 882 | Like 0x34 without closing the current zone; the intros use it to return to their own zone. |
| 0x36 | | 7 | runs | 883 | Places the event's entity at x, y, height. |
| 0x37 | | 9 | runs | 12,635 | Places the event's entity and sets its heading. |
| 0x38 | | 3 | partial | 5,425 | Sets the low word of the event mode mask (`CliEventModeLocal`); its NO_PCS / NO_NPCS bits hide the entities outside the event ([#704](https://github.com/GordianXI/GordianXI/issues/704)), the other bits are not read. |
| 0x39 | | 3 | runs | 1,065 | Sets the event's entity heading (4096 steps per turn). Not measured on retail: a turn at once with no routine, as before #969. |
| 0x3A | | 7 | runs | 588 | Reads an actor's heading into a work value. [#197](https://github.com/GordianXI/GordianXI/issues/197). |
| 0x3B | | 11 | runs | 783 | Reads an actor's position into three work values. [#197](https://github.com/GordianXI/GordianXI/issues/197). |
| 0x3C | | 7 | runs | 3,082 | Sets bit n of a run of work values, when n is inside the run. |
| 0x3D | | 7 | runs | 7,788 | Clears bit n of a run of work values, when n is inside the run. |
| 0x3E | | 7 | runs | 2,842 | Tests bit n of a run of work values and jumps when it is clear. |
| 0x3F | | 7 | runs | 944 | Stores the remainder of two work values (0 when either is 0). |
| 0x40 | `CodeSETBITWORK` | 9 | runs | 9,696 | Writes a value into a bit field (bits from..to) of a work value. |
| 0x41 | `CodeGETBITWORK` | 9 | runs | 3,796 | Reads a bit field (bits from..to) of a work value. |
| 0x42 | | 1 | runs | 19,085 | Clears the event cancel data flag (and the cancel flag when cancelling is allowed): Cancel on a message does nothing ([#413](https://github.com/GordianXI/GordianXI/issues/413)), and Cancel on a query only buzzes and leaves it open ([#1076](https://github.com/GordianXI/GordianXI/issues/1076)). |
| 0x43 | | 2 | runs | 6,818 | Sends the event update (C2S 0x05B mode 1) or waits for the server's answer. |
| 0x44 | | 5 | runs | 74 | Jumps when the server id in a work value names no entity in the zone. |
| 0x45 | `CodeLOADSCHEDULER` | 17 | runs | 10,696 | Plays a routine of a scene resource DAT as a task on two actors: camera shots and fades ([#165](https://github.com/GordianXI/GordianXI/issues/165)). |
| 0x46 | `CodeDEFCAMERA` | by sub | runs | 5,811 | Takes the camera from the player, gives it back, or reads who has it. |
| 0x47 | | by sub | runs | 1,931 | Sends a position update (C2S 0x05C) for the player or waits for the answer. |
| 0x48 | | 3 | runs | 12,944 | Prints a dialog message with no speaker (narration). |
| 0x49 | | 7 | runs | 52 | Prints a dialog message with no speaker prefix, an actor's name bound for the text. |
| 0x4A | `CodeDTURA` | 9 | partial | 8,753 | Turns one actor toward another and has it look at it. The turn starts a frame after the opcode (the player's on the script's first tick: on that tick); it plays `@tl0` / `@tr0` beyond 45 degrees on the player only, none on an NPC ([vm.md](vm.md), [#969](https://github.com/GordianXI/GordianXI/issues/969)). How long it counts as turning is not measured. **Beyond XiEvents.** |
| 0x4B | | 7 | partial | 2,253 | Sets an actor's heading. Not measured on retail: a turn at once with no routine, as before #969. |
| 0x4C | | 1 | runs | 884 | Opens the event's entity as a door (event status 8, `WorldEntity.EventStatus`, [#200](https://github.com/GordianXI/GordianXI/issues/200)); the door opens through `DoorAnimator` ([#15](https://github.com/GordianXI/GordianXI/issues/15)). |
| 0x4D | | 1 | runs | 777 | Closes the event's entity as a door (event status 9, [#200](https://github.com/GordianXI/GordianXI/issues/200)). |
| 0x4E | | 6 | runs | 4,334 | Sets or clears the event hide flag of a named actor. |
| 0x4F | | 3 | stepped | 77 | Sets the event's entity event status to a value plus 18. |
| 0x50 | `CodeENDSCHEDULOR` | 13 | runs | 140 | Stops an actor's motion routine. |
| 0x51 | `CodeENDMAPSCHEDULOR` | 13 | runs | 67 | Ends a zone routine of 0x2D ([#226](https://github.com/GordianXI/GordianXI/issues/226)). |
| 0x52 | `CodeENDLOADSCHEDULER_Main` | 15 | runs | 5,071 | Stops a scene task of 0x45. |
| 0x53 | `CodeWAITSCHEDULOR` | 13 | runs | 23,558 | Waits while an actor's motion routine plays. |
| 0x54 | `CodeWAITMAPSCHEDULOR` | 13 | runs | 82 | Waits while a zone routine of 0x2D plays ([#226](https://github.com/GordianXI/GordianXI/issues/226)). |
| 0x55 | `CodeWAITLOADSCHEDULER_Main` | 15 | runs | 4,864 | Waits while a scene task of 0x45 runs. |
| 0x56 | | 5 | stepped | 6 | Reads an actor operand, does nothing with it and yields a frame. |
| 0x57 | | 3 | runs | 90 | Adds the frames since the last tick to a work value. |
| 0x58 | | 1 | runs | 5 | Yields one frame. |
| 0x59 | | by sub | partial | 5,279 | Sets turn speeds, the walk speed or a render flag of an actor, or waits for its emote. [#197](https://github.com/GordianXI/GordianXI/issues/197), [#198](https://github.com/GordianXI/GordianXI/issues/198). |
| 0x5A | `CodeMOVE2` | by sub | runs | 758 | Like 0x1F, but moves in all three axes without following the floor. |
| 0x5B | `CodeLOADEXTSCHEDULERMain` | 15 | runs | 21,066 | Loads an event motion DAT onto an actor and plays one of its routines. |
| 0x5C | | by sub | runs | 2,888 | Sets the music of a music slot, or its volume ([#167](https://github.com/GordianXI/GordianXI/issues/167)). |
| 0x5D | | 5 | runs | 2,139 | Moves the music volume to a level over a time ([#167](https://github.com/GordianXI/GordianXI/issues/167)). |
| 0x5E | | 5 | partial | 3,008 | Ends the event entity's action and returns it to an idle motion it names. |
| 0x5F | | by sub | runs | 1,508 | A dispatcher: a render flag, or non-yielding forms of 0x5B / 0x66 / 0x53 / 0xC1 ([#237](https://github.com/GordianXI/GordianXI/issues/237)). |
| 0x60 | | by sub | partial | 50 | Sets `Render.Flags1` bit 30 (subs 0/1, stepped) or plays a zone routine with no actors (sub 2, runs; [#226](https://github.com/GordianXI/GordianXI/issues/226)). |
| 0x61 | | 2 | stepped | 327 | Sets or clears `Render.Flags2` bit 0 of the event's own entity. |
| 0x62 | `CodeLOADEVENTSCHEDULER` | 17 | runs | 1,701 | Like 0x45, from scheduler file 5012 + n: one effect package per file (warps `wp00` / `wp01`...). [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0x63 | | 3 | stepped | 0 | Plays an emote id on the event's entity and waits while one plays. |
| 0x64 | | 11 | stepped | 176 | Stores the 2D distance between two points held in work values. |
| 0x65 | `CodeGETDISTANCEAA` | 11 | stepped | 13 | Stores the 3D distance between two actors, in thousandths of a yalm. |
| 0x66 | `CodeLOADEXTSCHEDULERMain` | 15 | runs | 14,143 | Plays a routine from the actor's player-model event motion package. |
| 0x67 | | 5 | runs | 108 | Turns on the event message mode and hides the HUD and compass. |
| 0x68 | | 1 | runs | 122 | Turns the event message mode off and shows the HUD again. |
| 0x69 | | 4 | runs | 102 | Mutes or unmutes sound categories (effects, system, zone, master, chat sounds) ([#167](https://github.com/GordianXI/GordianXI/issues/167)). |
| 0x6A | | 7 | runs | 191 | Moves the volume of sound categories to a level over a time ([#167](https://github.com/GordianXI/GordianXI/issues/167)). |
| 0x6B | | 9 | partial | 1,145 | Like 0x5E for a named actor. |
| 0x6C | `CodeTRANSPAR` | 9 | runs | 14,433 | Fades an actor's alpha to a value over a number of frames, yielding until done. [#197](https://github.com/GordianXI/GordianXI/issues/197). |
| 0x6D |  | 7 | stepped | 2 | No-op in the current client. All three census hits are 0x9D table data, not code (see [0x9D](#0x9d)). |
| 0x6E | `CodeEMOT` | 7 | runs | 5,216 | An actor plays an emote; it waits while that actor still plays an action. |
| 0x6F |  | 1 | runs | 23,520 | Sleeps for 16 frames unless a wait is already running on the stack. |
| 0x70 |  | 1 | runs | 8,350 | Waits while the event's own entity is still turning; when it lets go it cancels the turn (XiEvents' TurnCancel): the turn routine ends there ([vm.md](vm.md), [#969](https://github.com/GordianXI/GordianXI/issues/969)). |
| 0x71 | `CodeOPENPASSWIN` | by sub | partial | 2,163 | Text and number input windows (passwords, counts), the linkshell concierge window and a few unknown menus. Number subs 0x10-0x13 run (#582). |
| 0x72 | `CodeGETWEATER` | by sub | runs | 244 | Reads the weather forecast file and writes a zone's forecast for a day into zone work values 2-4 ([#125](https://github.com/GordianXI/GordianXI/issues/125)). |
| 0x73 | `CodeMAGICSCHEDULOR` | 11 | runs | 947 | One actor casts a spell animation (file 2800 + n) on another: the field manuals' support spells ([#953](https://github.com/GordianXI/GordianXI/issues/953)). |
| 0x74 |  | 2 | stepped | 12 | Sets or clears bit 31 of the event entity's `Render.Flags1`. |
| 0x75 | `CodeLOADROOM` | by sub | runs | 951 | Opens an indoor room of the zone and reports the player's sub-region to the server (C2S 0x0F2, [#117](https://github.com/GordianXI/GordianXI/issues/117)). |
| 0x76 |  | 5 | runs | 4,173 | Waits while the named actor is still turning. Its TurnCancel (XiEvents) is not done: no retail run measured it. |
| 0x77 |  | 5 | runs | 1,181 | Stops the clock at an hour and / or sets the weather for the event; 255 leaves either alone. |
| 0x78 |  | 1 | runs | 1,240 | Restarts the clock and gives the zone its own weather back. |
| 0x79 |  | by sub | runs | 3,925 | One actor looks at another (subs 0 / 1), or holds its head on a fixed axis (sub 2, [#188](https://github.com/GordianXI/GordianXI/issues/188)). An unknown sub ends the request ([#201](https://github.com/GordianXI/GordianXI/issues/201)). |
| 0x7A |  | by sub | stepped | 594 | Request-stack control on another entity: clear its whole VM or one slot, borrow or return its event data, copy or reset a request. |
| 0x7B |  | 5 | runs | 3,113 | An actor stops looking and talking. |
| 0x7C |  | 6 | ignored | 1,576 | Sets or clears `Render.Flags2` bit 17 of an actor; no visible effect beyond possibly the idle blink in the Cacaroon capture (2026-10-17, [#217](https://github.com/GordianXI/GordianXI/issues/217)). Not only a blink pair: Jade Sepulcher event 4 (the `Zone67_CS4.mp4` scene) clears and sets it on 0x010430EF without any 0x81, and on 0x010430EC beside 0x81 (traced 2026-11-18). |
| 0x7D |  | 3 | runs | 57 | Starts scene task `main` on the local player from file 5112 + n: the rank-up banner ([#1032](https://github.com/GordianXI/GordianXI/issues/1032)). |
| 0x7E | `CodeCHOCOBO` | by sub | partial | 547 | Puts an actor on or off a chocobo or mount for the event: subs 0-2, 5, 7 and 8 run (the chocobo stables' rental ride, [#1034](https://github.com/GordianXI/GordianXI/issues/1034)); the coloured chocobos of subs 3 and 6 are stepped. |
| 0x7F | `CodeQUERYWAIT2` | 1 | runs | 6 | Waits for the open query like 0x25, but a cancel stores 255 and does not end the event. Cancel is refused where the event forbids it, as for 0x25. |
| 0x80 | `CodeLOADWAIT` | 5 | ignored | 7,553 | Waits until an actor's model and action resources have loaded. |
| 0x81 |  | 6 | runs | 2,179 | Turns an actor's eye blinking on or off (`EventRenderFlags.NoBlink`, [#198](https://github.com/GordianXI/GordianXI/issues/198)). |
| 0x82 |  | 7 | partial | 9 | Branches on whether the event entity stands inside a named zone rectangle. |
| 0x83 |  | 3 | runs | 230 | Stores the current game time in a work value. |
| 0x84 |  | 1 | stepped | 134 | Sets `Render.Flags3` bit 0 of the event entity. |
| 0x85 |  | 1 | stepped | 7 | Opens the Mog House menu. |
| 0x86 |  | 6 | stepped | 194 | Sets or clears `Render.Flags3` bit 3 of an actor. |
| 0x87 |  | 2 | stepped | 10 | World pass request: sends C2S 0x01B and waits for the answer. |
| 0x88 |  | 2 | stepped | 15 | The other world pass request (C2S 0x01B with another mode). |
| 0x89 |  | 3 | runs | 179 | Opens a zone map for the event, on its first map (`IEventVmHost.OpenEventMap`, `EventMapState`; [#168](https://github.com/GordianXI/GordianXI/issues/168)). |
| 0x8A |  | 1 | runs | 229 | Closes the event map (`CloseEventMap`, [#168](https://github.com/GordianXI/GordianXI/issues/168)). |
| 0x8B | `CodeSETEVENTMARK` | 25 | runs | 101 | Places a named marker on the open event map: world x / z in thousandths, a 16-byte name with `_` for spaces (`SetEventMapMarker`, [#168](https://github.com/GordianXI/GordianXI/issues/168), see [0x8B](#0x8b)). |
| 0x8C |  | by sub | runs | 55 | Crafting requests (recipes, synthesis support) sent as C2S 0x058, and the wait for the answer ([#405](https://github.com/GordianXI/GordianXI/issues/405), see [0x8C](#0x8c)). |
| 0x8D |  | 5 | stepped | 85 | Opens the map window on a map and sub-map without markers. |
| 0x8E |  | 1 | stepped | 27 | Sets the event entity's event status to 45. |
| 0x8F |  | 1 | stepped | 23 | Sets the event entity's event status to 46. |
| 0x90 |  | 1 | runs | 23 | Sets render flags on the event entity (`Flags0` bit 17, `Flags1` bit 12): hides it, as 0x22 01 ([#198](https://github.com/GordianXI/GordianXI/issues/198)). |
| 0x91 |  | 3 | stepped | 7 | Sets the event entity's base walk speed. |
| 0x92 |  | 6 | runs | 8,349 | Sets or clears `Render.Flags3` bit 16 of an actor: no name plate for the event (#191; `WorldEntity.HidesEventName`). [#198](https://github.com/GordianXI/GordianXI/issues/198). |
| 0x93 |  | 3 | runs | 5,479 | Opens the item information window on an item id, or closes it for 0 ([#1033](https://github.com/GordianXI/GordianXI/issues/1033)). |
| 0x94 |  | 6 | runs | 3,902 | Sets or clears `Render.Flags3` bit 17 of an actor; kept on the entity, no visible effect in the Deraquien capture ([#198](https://github.com/GordianXI/GordianXI/issues/198)); [#217](https://github.com/GordianXI/GordianXI/issues/217). |
| 0x95 |  | 3 | stepped | 378 | Marks the event entity as an event NPC and clears its attachments. |
| 0x96 |  | 1 | stepped | 167 | Ends that event NPC state and clears the attachments again. |
| 0x97 |  | 5 | stepped | 165 | Saves the zone's wind values and sets new ones. |
| 0x98 |  | 1 | stepped | 15 | Waits while the zone is still reading extra data (a room). |
| 0x99 |  | 5 | runs | 5,220 | Yields one frame while an actor plays an action, then goes on. |
| 0x9A |  | 1 | runs | 2,058 | Waits until the music server has read the current song ([#167](https://github.com/GordianXI/GordianXI/issues/167)). |
| 0x9B |  | 1 | stepped | 130 | Waits while the event entity plays an action. |
| 0x9C |  | 3 | runs | 71 | Stores the client language (2 = English). |
| 0x9D |  | by sub | partial | 1,850 | Script tables inside the byte code: read, write, share and jump through them, plus string copies and compares. |
| 0x9E |  | 2 | stepped | 21 | Says whether a room load during the event should report the sub-region to the server. |
| 0x9F | `CodeLOADEVENTSCHEDULER2` | 17 | runs | 1,883 | Starts a scene task like 0x45, from file 51183 + n: effect routines ([#192](https://github.com/GordianXI/GordianXI/issues/192)). |
| 0xA0 | `CodeWAITLOADSCHEDULER_Main` | 15 | runs | 27 | Waits for a scene task like 0x55, file base 5012 (the 0x62 tasks). [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xA1 | `CodeENDLOADSCHEDULER_Main` | 15 | runs | 0 | Stops a scene task exactly like 0x52 (base 30704, remapped), not a 0x62 task. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xA2 | `CodeWAITLOADSCHEDULER_Main` | 15 | runs | 18 | Waits for a 0x9F task ([#192](https://github.com/GordianXI/GordianXI/issues/192)). |
| 0xA3 | `CodeENDLOADSCHEDULER_Main` | 15 | runs | 5 | Stops a 0x9F task ([#192](https://github.com/GordianXI/GordianXI/issues/192)). |
| 0xA4 |  | 2 | stepped | 442 | Sets or clears `Render.Flags3` bit 26 of the event entity. |
| 0xA5 |  | 2 | stepped | 406 | Sets or clears `Render.Flags3` bit 11 of the event entity. |
| 0xA6 |  | by sub | runs | 203 | Asks the server for the event map number (C2S 0x0EB, answer S2C 0x10E), waits, or reads the sub-map. Real use: one event (see Part 2). |
| 0xA7 |  | by sub | stepped | 55 | Battlefield registration handshake: waits for the server's answer and stores its result. |
| 0xA8 |  | 6 | stepped | 56 | Resets an NPC map marker to an empty entry, opening the map first if needed. |
| 0xA9 |  | 3 | stepped | 6 | Stops the clock at a time derived from a work value (minute 30). |
| 0xAA |  | 17 | stepped | 190 | Splits a game time value into Vana'diel year, month, day, weekday, hour, minute and moon phase. |
| 0xAB |  | by sub | partial | 2,130 | Sets or clears single render flags on the event entity (or an actor), and a few global flags. The entity flags are kept, the global ones stepped ([#198](https://github.com/GordianXI/GordianXI/issues/198)); [#217](https://github.com/GordianXI/GordianXI/issues/217). |
| 0xAC |  | by sub | stepped | 687 | Sets the event entity's server or event status, or render flags 6 / 7 on an actor (asking for it with C2S 0x016 when absent). |
| 0xAD |  | 12 | partial | 420 | Scheduler actions (tag `main`) from one actor toward another; the kind is the low nibble of the sub byte. Sub 0 runs: an item use effect (file 4912 + n) such as the field manuals' food and Circumspection ([#953](https://github.com/GordianXI/GordianXI/issues/953)); the other subs are stepped. |
| 0xAE |  | by sub | stepped | 115 | Assorted: a weather change, an actor's name colour, its mouth clip set, actor-to-actor links, its environment area. |
| 0xAF |  | 8 | stepped | 0 | Stores the camera's eye (sub 0) or look-at point (sub 1). |
| 0xB0 |  | 12 | runs | 42 | Prints a message with a speaker and a listener actor. |
| 0xB1 |  | 4 | stepped | 28 | Stores bits of a client-wide flag value (always 128 in practice). |
| 0xB2 |  | by sub | stepped | 1 | Delivery box: wait a number of frames, or ask to open it. The one census hit is table data. |
| 0xB3 |  | by sub | stepped | 14 | Ranking boards (fishing and others): request a list, wait, read entries. |
| 0xB4 |  | by sub | partial | 1,575 | Strings and small windows: copy text into work strings, target window, cast bar and event timer windows, chocobo race windows, map window update. The event timer subs 0x0A-0x0C and the query press 0x06 run ([#1035](https://github.com/GordianXI/GordianXI/issues/1035)), and so do the string copies 0x00, 0x01 and 0x13 ([#1042](https://github.com/GordianXI/GordianXI/issues/1042)). |
| 0xB5 |  | 4 | stepped | 1,339 | Renames the event entity from a work string. |
| 0xB6 |  | by sub | partial | 8,292 | Changes the event entity's look: race, single gear slots, the full look, model size and some render flags. Subs 0x00-0x0B, 0x0D / 0x0E (a chocobo's look, [#716](https://github.com/GordianXI/GordianXI/issues/716)) and 0x0F run, for the event only ([#704](https://github.com/GordianXI/GordianXI/issues/704)). |
| 0xB7 |  | by sub | stepped | 27 | Actor queries: write into another entity's VM, read an actor's name, server id or index. |
| 0xB8 |  | 27 | stepped | 36 | Adds a named marker on a map and shows it, opening the map if needed. |
| 0xB9 |  | 8 | stepped | 9 | Renames a map marker from the event read buffer. |
| 0xBA |  | 13 | runs | 3,560 | Places another actor of the event: position and heading. |
| 0xBB |  | 17 | runs | 478 | Starts a scene task like 0x45, from file 56685 + n. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xBC |  | 15 | runs | 55 | Waits for a 0xBB task. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xBD |  | 15 | runs | 1 | Stops a 0xBB task. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xBE |  | 3 | runs | 0 | Stores the server id of the entity that queued the running request. |
| 0xBF |  | by sub | stepped | 60 | Chocobo racing: reads race, chocobo, section or result parameters. |
| 0xC0 |  | 3 | runs | 1,073 | Sets or clears `Render.Flags3` bit 12 of the event entity from a work value; kept on the entity, no visible effect in the Zone 67 CS 4 capture ([#198](https://github.com/GordianXI/GordianXI/issues/198)); [#217](https://github.com/GordianXI/GordianXI/issues/217). |
| 0xC1 |  | 5 | stepped | 1 | Once an actor's resources have loaded, ends its last action and releases a loaded resource set. |
| 0xC2 |  | by sub | runs | 35 | Party Mog House visits: mask of members that can be visited, the chosen member's character id when their house is open ([#509](https://github.com/GordianXI/GordianXI/issues/509)). |
| 0xC3 |  | 7 | runs | 54 | Copies a work string and a value into one of eight 20-byte slots, the name slots the 0x01 kinds `84` / `85` read ([#1042](https://github.com/GordianXI/GordianXI/issues/1042)). |
| 0xC4 |  | 12 | stepped | 206 | The 0x73 spell-casting task with three more kinds chosen by the sub byte. |
| 0xC5 |  | 17 | runs | 708 | Starts a scene task like 0x45, from file 67355 + n. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xC6 |  | 15 | runs | 47 | Waits for a 0xC5 task. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xC7 |  | 15 | runs | 4 | Stops a 0xC5 task. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xC8 |  | 7 | runs | 29 | Opens a zone's map on one of its maps: the intro map tutorial (`OpenEventMap`, [#168](https://github.com/GordianXI/GordianXI/issues/168), see [0x8B](#0x8b)). |
| 0xC9 |  | 1 | stepped | 16 | Restarts the clock (unlike 0x78 it leaves the weather). |
| 0xCA |  | ? | no length | 0 | No handler in the current client. |
| 0xCB |  | ? | no length | 8 | No handler in the current client; all eight census hits are 0x9D table data. |
| 0xCC |  | by sub | stepped | 2,689 | Item information windows, the zone search menu and the event item window. |
| 0xCD |  | 17 | runs | 1,039 | Starts a scene task like 0x45, from file 70435 + n. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xCE |  | 15 | runs | 71 | Waits for a 0xCD task. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xCF |  | 15 | runs | 1 | Stops a 0xCD task. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xD0 |  | 17 | runs | 453 | Starts a scene task like 0x45, from file 70691 + n. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xD1 |  | 15 | runs | 0 | Waits for a 0xD0 task. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xD2 |  | 15 | runs | 0 | Stops a 0xD0 task. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xD3 |  | 6 | stepped | 89 | Clears an actor's queued motions. |
| 0xD4 |  | by sub | runs | 655 | The query with the zone map behind it (home point lists) and each option's place on it ([#168](https://github.com/GordianXI/GordianXI/issues/168), see [0xD4](#0xd4)). |
| 0xD5 |  | 17 | runs | 73 | Starts a scene task like 0x45, from file 102449 + n. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xD6 |  | 15 | runs | 4 | Waits for a 0xD5 task. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xD7 |  | 15 | runs | 1 | Stops a 0xD5 task. [#199](https://github.com/GordianXI/GordianXI/issues/199). |
| 0xD8 |  | by sub | stepped | 46 | Sets another entity's event roll, heading or pitch, or copies them from its last position. |
| 0xD9 |  | 2 | stepped | 24 | Sets a sound-effect related flag (thought to lift the limit on sounds playing at once). |

## Details

### 0x02 `CodeIF`

- Layout: `02 a:work b:work kind:u8 target:u16`. The test is the low nibble of `kind`; `target` is an absolute code offset (XiEvents OpCodes/0x0002).
- Jump when:

| kind | jumps when |
|---|---|
| 0 | a != b |
| 1, 7 | a == b |
| 2 | a <= b |
| 3 | a >= b |
| 4 | a < b |
| 5 | a > b |
| 6, 9 | (a & b) == 0 |
| 8 | (a \| b) == 0 |
| 10 | (~a & b) == 0 |
| 11-15 | always |

- GordianXI: `EventVm.ExecIf`, the same table; otherwise it steps 8.
- **Differs from XiEvents:** the prose describes the else-offset as added to the program position; its pseudo code assigns it, and GordianXI treats it as absolute, like every other jump (0x01, 0x1A, 0x3E, 0x44).

### 0x16, 0x17, 0x18

- Layout: `16 out:work angle:work r:work` stores -r sin(angle); `17` the same with r cos(angle). The angle is in 4096 steps per turn (XiEvents OpCodes/0x0016, 0x0017). `18 out:work a:work b:work` stores atan2(-a, b) scaled by 4096 / pi (XiEvents OpCodes/0x0018).
- GordianXI (`EventVm.Step`, [#197](https://github.com/GordianXI/GordianXI/issues/197)): the same, cut toward zero into the work value. Retail's angle step is 0.0015339355 = 6.283 / 4096 (the rounded 2π of 0x47), not 2π / 4096, so a half turn's cosine falls just short of -1: r = 1500 gives -1499, as here. The scripts use 0x16 / 0x17 in a shared routine that adds `r cos(a)` to x and `-r sin(a)` to the second position axis (Southern San d'Oria event 23 runs it).
- 0x18 keeps XiEvents' scale: 4096 / pi per radian is 8192 steps to a turn, twice the 4096 of 0x16 / 0x17 / 0x3A. **Beyond XiEvents:** no retail script runs 0x18. All 63 census entries that contain it are table data walked as code (their operands are table words such as `0x1880`), so the scale has no effect on any retail event (corpus probe, 2026-10-03).

### 0x19

- Layout: `19 a:work b:work`. Exchanges the two work values (XiEvents OpCodes/0x0019 pseudo code). GordianXI does the same.
- **Differs from XiEvents and xi-tools:** both describe it as an endian swap (xi-tools `docs/events/opcodes.md`: "byte-flipped"); the pseudo code swaps the two values and touches no bytes.

### 0x1A

- At depth 8 the call does not happen: retail sets the yield flag without moving on, so the request retries the call every frame. GordianXI does the same.
- **Differs from XiEvents:** the prose says the request is killed on a ninth call; the pseudo code only yields.

### 0x1F `CodeMOVE`

- Layout: `1F 00 x:work y:work height:work` (8 bytes), then `1F 01` (2 bytes), repeated by the script until the walk ends. Positions are thousandths of a yalm (XiEvents OpCodes/0x001F).

| sub | bytes | events using | meaning | GordianXI |
|---|---|---|---|---|
| 0x00 | 8 | 24,548 | store the goal in the running stack (retail also cancels a turn) | runs |
| 0x01 | 2 | 24,545 | step toward the goal at the walk speed, face the way, yield; at the goal snap to it and go on | runs |
| 0x17 | - | 411 | not a sub-case: inline string data after `1F 17` ([vm.md](vm.md#event-files), corpus walk) | logged, steps 2 [#197](https://github.com/GordianXI/GordianXI/issues/197). |
| 0x80, 0x81 | - | 59, 2 | no retail sub-case (retail neither moves on nor yields) | logged, steps 2 |

- GordianXI (`EventVm.ExecMove`): the distance is horizontal; the walk speed is 0x32's, else the entity's own, else 4.0. An entity whose place is unknown is put at the goal at once. The renderer draws the entity on the floor below its event position.
- **Upper Jeuno 10221, Tenzen ([#456](https://github.com/GordianXI/GordianXI/issues/456), trace of 2026-11-18, not settled).** Tenzen (0x010F4043) only moves when the director runs his request slots: each is `32 <speed>` then one `1F 00` goal. The first walks 3.3 yalms at 1.3 yalms/s (ref 4, tick 94-247); the next five run at 4.0 (ref 10): 9.5 yalms to (-73.3, 91.6) at tick 586, 12.2 to (-67.2, 80.9) at 845, then at 1601 toward (-76.0, 91.4), during which the director's 0xBA puts him at (-63.8, 80.0) at tick 1782 and he runs the rest of the way from there (15 yalms more), 17.4 to (-62.0, 83.5) at 2782, then 0xBA moves him up to the stage at (-42.7, 8.0, 91.8) at 3319 for the last short runs. Every goal is the script's own and is reached exactly, so a run "too far" is either the 0xBA mid-run placement (retail may cut away there, or the placement may end the walk) or the run speed. **Retail capture (`UpperJeuno_CS10221_Retail.mp4`, Retail Captures, 2026-11-18; video seconds):** Tenzen and the player from 22.5 s, Volto Oscuro leaping 30-42 s, Tenzen running across the plaza 42-44.5 s (about 2.5 s on screen), a white then grey cut at 45 s, black 46.5-51 s, **a painted still picture at about 52.5 s** (the interface-faded black stretch of 30904 `fdos` / `fdis`), the white flash at 57 s, Tenzen close up, then Tenzen running toward the camera behind Iroha's body for about 2 s (58-60 s) before the cut to Volto Oscuro; the wide shot after it (63-68 s) has no Tenzen in it. Every shot is third person: no shot follows Tenzen in first person before the flash. So the still picture is retail's, and the run before the white cut matches (the tick-845 leg runs 2.4 s before `who0` covers it). The open point is the run after the flash: GordianXI keeps walking him to his goal (-76.0, 91.4) after the 0xBA placement at (-63.8, 80.0), 15 yalms more, which later shots can show where retail has him out of frame. XiEvents' 0xBA only sets the event position (and 0x1F sub 1 steps from it toward the stored goal), so that he stops there is not established; to settle, time GordianXI's shots 1691-2033 against 58-68 s of the capture.
- **Differs from XiEvents:** retail sets the height to the goal's height on every frame and then snaps it to the floor. GordianXI moves the height with the walk instead: the Southern San d'Oria knights walk from height -2 to a goal at 0, and taking the goal height at once sank them into the floor (code note in `ExecMove`).
- **Beyond XiEvents:** in the pseudo code of 0x1F, 0x31, 0x36 and 0x37 the floor snap is skipped when the entity has `Render.Flags0` bit 20 or 21 or `Render.Flags2` bit 14 set. Bit 21 is the one 0x33 (own entity) and 0x59 sub 5 (another actor) set, so those opcodes are how a script keeps an actor off the floor. GordianXI runs both (`WorldEntity.KeepsEventHeight`, #192): the renderer then draws the entity at its placed height instead of the floor below. Port Jeuno 324 sets it with 0x59 sub 5 on its invisible marker 0x010F608F right before 0xBA places the marker about 50 yalms up, where the sky explosion plays; with the floor snap the explosion was buried in the street (in-game test, 2026-10-02).

### 0x20

- Layout: `20 flag:u8`, retail `CliEventUcFlag`.
- GordianXI holds the character for the whole event (`IsMovementLocked` in `EventDialogController`); the host honours only the release (`SetControlLock(false)`).

### 0x23 `CodeMESWAIT`

- GordianXI yields while the scene's message is open (`EventScene.IsMessageHeld`) and steps 1 once it closes. A message that closes by itself (0x7F 0x34, intro narration) holds it 4 ticks more after its window closes (`EventScene.TimedMessageCloseTicks`, [#984](https://github.com/GordianXI/GordianXI/issues/984): the Bastok Markets intro, zone 235 event 0, at 30 fps, where the step after each of the narration lines 7417-7423 comes 4 ticks later in retail than in GordianXI while the lines stay open equally long; a confirmed line releases on the same tick in both). **Beyond XiEvents:** the hold.
- Retail also ends the event as cancelled when it meets 0x23 while the message state is 2, and stops the speaker's mouth when it moves on (XiEvents OpCodes/0x0023). GordianXI's mouth clip plays once per line ([#185](https://github.com/GordianXI/GordianXI/issues/185)).
- **Cancel on a message ([#413](https://github.com/GordianXI/GordianXI/issues/413), 2026-10-24; R2 passed in game 2026-10-25):** the message state 2 is read as the player's Cancel on an open line where the event allows it. GordianXI: Cancel (`EventDialogController.CancelLine` → `EventScene.CancelMessage`) closes the line and marks it cancelled when `EventScene.MessageCancelAllowed` is set; the next 0x23 then ends the event as cancelled (`EventVm.CancelledEndParameter`, as a cancelled query). Where it is not allowed, Cancel does nothing (before, Cancel closed the line like Confirm). 0x2E allows it and 0x42 forbids it (XiEvents OpCodes/0x002E, 0x0042: `CliEventCancelSetData`, copied to `CliEventCancelFlag` while `CliEventCancelSetFlag` is set). It is on at the event's start: of the events with messages, 16,097 never touch it (plain NPC talk, Southern San d'Oria 509), 8,510 clear it with 0x42 before their first message (the cutscenes on the player's block, Southern San d'Oria 23) and 7,804 clear it later (Southern San d'Oria 650 before its image support animation); 988 arm it with 0x2E (a guild NPC's loop back to its menu, Southern San d'Oria 648). **Beyond XiEvents:** the start value and that the message state 2 comes from Cancel are inferred from that corpus scan (2026-10-24), not read from the client; `CliEventCancelSetFlag` is taken as always set. Round 1 (2026-10-25): the maintainer will not check every retail NPC, so the rule stands as Cancel on every event that is not a cutscene unless the data says otherwise. One more rule makes that hold for the cutscenes that never use 0x42: Cancel does nothing while the event holds the camera (0x46 sub 1, `EventScene.IsCameraHeld`). Of the events with messages that take the camera before their first message, all but 11 clear the flag first (corpus scan 2026-10-25; Upper Jeuno 10038 and Port Jeuno 428 are two that do not). *GordianXI's rule, not read from the client.*
- **Cancel on a query ([#1076](https://github.com/GordianXI/GordianXI/issues/1076), 2026-12-11):** the same flag governs the event's questions (0x25 and 0x7F). Where the event has cleared it, Cancel on the open query plays Unavailable (se4) and leaves the question open (`StockUiOpenMenu.RefusesCancel`, set by `EventDialogController` from `EventScene.MessageCancelAllowed` when the query opens); where it is set, Cancel answers 255 with se3 as before. Retail on local LSB with music off: Escape on Keturah's "Square your love?" (Bastok Mines event 546, which runs 0x42 first) played se4 (r 0.98) and the question stayed; on Arva's "What would you like to know?" (event 3, which never touches the flag) se3 (r 0.84) and the event ended. The camera rule for messages is not applied to queries (not checked on retail). **Beyond XiEvents:** that the cancel flag covers queries is read from these two events.

### 0x26

- Retail sets the yield flag and never moves on, so the request spins until the event ends (XiEvents OpCodes/0x0026). GordianXI frees the running stack (`EndRequest`), since nothing after it would ever run.

### 0x27, 0x28 `CodeREQSW`, 0x29 `CodeREQEW`, 0x2A

- Layout: `27|28|29 priority:u8 actor:u32 slot:u8`, `2A priority:u8 actor:u32`.
- GordianXI: `EventVm.ExecRequest` and `ExecRequestLevelWait` on the target's VM in the same `EventScene` ([#85](https://github.com/GordianXI/GordianXI/issues/85)); an actor outside the event is skipped. The wait state is kept in the running stack's request flag (1 = queued, 2 = started).
- **Beyond XiEvents:** `slot` indexes the target's own offset table; it is not an event id (xi-tools `docs/events/retail-events.md`, "The one rule").
- **Differs from XiEvents:** read literally, the decompiled status tests of 0x28 and 0x29 are inverted against their PS2 names (start wait, end wait) and an end wait would never release. GordianXI follows the names: 0x28 waits until the target has started the request, 0x29 until it has finished it.
- 0x29 keeps the decompile's frame structure: from the queued state it only sets the started flag and yields, whether the request is running or already gone, so it goes on one frame after the request ended ([#970](https://github.com/GordianXI/GordianXI/issues/970)). Retail, Southern San d'Oria event 3504 at 30 fps: each gesture after a line starts 2 ticks later than GordianXI did before this (its `0x53` request returns through 0x29), and each line after a gesture 2 ticks later (6 ticks after the gesture, against 4), in every run. 0x28 is unchanged (no retail measurement).
- **Differs from xi-tools:** xi-tools `docs/events/opcodes.md` says 0x2A ends by calling `GetReqStatus`; XiEvents OpCodes/0x002A calls `GetReqLevel`, which is what GordianXI does.

### 0x2D `CodeMAPSCHEDULOR`

- Layout: `2D actor:u32 target:u32 routine:u32`; 0x51 stops it and 0x54 waits for it, same operands (XiEvents OpCodes/0x002D, 0x0051, 0x0054: `XiZone::SetAction`, `KillAction`, `IsMovingAction`). Retail runs it only when both actors' models are loaded (`Render.Flags0` bit 9). The routine is a Section 0x07 of the zone DAT, the same kind an S2C 0x039 map scheduler names (LandSandBoat sends `1pa1` / `1pb1` / `2pb1` after an Alzadaal zone-in; the zone's events 6-11 and 124-126 play the same three with 0x2D on the player, 117 / 118 play the activations `1pa2` / `1pb2` on the event's own entity, 116 and 405-410 the second portal's `2pb2`, `2pbk`, `2pb1`).
- GordianXI ([#226](https://github.com/GordianXI/GordianXI/issues/226), 2026-10-03, awaits the in-game test): `EventVm.ExecZoneScheduler` resolves both actors like the scene tasks (an actor not in the zone steps the opcode over), 0x2D asks the host to play the routine (`IEventVmHost.StartZoneScheduler` → `WorldState.PostMapScheduler` → `ZoneRoutinePlayer`, [particles.md](../rendering/particles.md#how-zone-routines-start-210)) and registers it as an `EventScene` task under the file key -1 with the routine's length from the loaded zone DAT (`EventDialogController.ZoneRoutineFrames`; the longest routine of that name), 0x54 waits while that task runs and 0x51 removes it and ends the routine (`ZoneRoutinePlayer.Stop`: the routines it started and its particles go on, as a scene task's stop leaves them). A routine the zone lacks lasts no frames, so a wait on it never holds the scene. Since [#232](https://github.com/GordianXI/GordianXI/issues/232) the two actors bind the routine's generators that ride an actor (`ZoneRoutineActors`, [particles.md](../rendering/particles.md#generators-attached-to-an-actor-and-doors-232-121-227)). Since [#233](https://github.com/GordianXI/GordianXI/issues/233) (2026-10-18) a 0x2D naming a door entity with `open` / `clos` / `into` / `intc` plays that door's own routine and moves its leaves, and the task lasts the door's leaf move (`EventDialogController.DoorRoutineFrames`), so a 0x54 on it waits while the door moves (no retail script does this: Mog Garden's 40 door waits, zone 280, wait on the door's own routine without a 0x2D and end at once; see [particles.md](../rendering/particles.md#generators-attached-to-an-actor-and-doors-232-121-227)); and an event's 0x2D / 0x51 is queued for the zone the scene shows (the event zone while one is open). Of the 476 uses naming routines outside the zone DAT, most play in the zone the event opens with 0x34 first: zone 14's event 50 opens the cutscene stage zone 541, whose model DAT is file 641 (`e_cr`, 100 + the zone, as for every stage zone 500-699 since 2026-10-24), and Windurst Woods 588 opens zone 192 for its `skai` ([particles.md](../rendering/particles.md#routines-outside-the-zone-dat-233)).
- Routines the zone DAT lacks ([#233](https://github.com/GordianXI/GordianXI/issues/233)): most play in the stage zone the event opens with 0x34 first; zone 32's `sc51`-`sc54` / `kc51`-`kc54` / `endf` are in an entry no server starts (2026-11-20). Details: [particles.md](../rendering/particles.md#routines-outside-the-zone-dat-233).
- Corpus (2026-10-03, operands read from the 1,500 0x2D, 96 0x54, 79 0x51 and 173 0x60 sub 2 occurrences the walk reaches; the `?1?2` / `?7??` tags with `NN80` actors in every city's event 30034 are script tables walked as code): 0x2D names its two actors alike in 1,440 uses, the event's own entity (0x7FFFFFF8) in 763, the player (0x7FFFFFF0) in 548 and an NPC id in 189; 1,024 of its routines are in the zone DAT (863 on demand, 93 under door directories, 6 ambient) and 476 are not (zone 14's `sc11` / `kaks` / `4aks`, all in file 641 `e_cr`; zone 9's, zone 32's `sc51`...). The most used names: `1pb1` 75, `sta1`-`sta4` 251 (zones 16-22's `dor1`-`dor3` doors, whose `sta3` / `stb3` / `stc3` 0x54 waits for), `2pb1` 34, `kill` 27, `1pb2` 22, `kaks` 20, `2end` / `3end` 18. 0x51's real uses are few: Pso'Xja (170) event 42's `hshi` / `kika` / `izum` / `yomi` and zone 192's `kbas` / `kkid` / `kkai` (the rest are table data). Starter-zone uses: Lower Jeuno (245) events 196 and 204 play `sc00` (`t_ju/effe/tama`, 80 frames) on the event's entity; Windurst Waters 976 names `1pb1` and Windurst Woods 588 `skai`, neither in those zones' DATs; San d'Oria, Bastok and the other Windurst and Jeuno zones have no real use. **Beyond XiEvents:** the counts and that the routine is the zone DAT's own.

### 0x31 `CodeSMOVE`

- Layout: `31 00 x:work y:work height:work time:work` (10 bytes), then `31 01` (2 bytes) (XiEvents OpCodes/0x0031).

| sub | bytes | events using | meaning | GordianXI |
|---|---|---|---|---|
| 0x00 | 10 | 297 | store the goal and a time (the operand times 0.001) in the running stack | stepped |
| 0x01 | 2 | 188 | step toward the goal in three axes while the time lasts, counting it down by the frame delay; snap to the floor | stepped |
| 0x80, 0x81 | ? | 10, 1 | no retail sub-case | no length: ends the request |

- **Differs from xi-tools:** xi-tools `docs/events/typed_opcodes.md` names the fourth operand `dir`; XiEvents reads it as the move time.

### 0x34, 0x35

- Layout: `34|35 zone:work`. In retail the first call removes every actor, a second marks the load, the third opens the zone (`XiZone::Open`) and goes on; 0x34 can instead close the event zone when an internal flag is set (XiEvents OpCodes/0x0034, 0x0035). xi-tools names both after `XiZone::Open` (`docs/reference/ps2_decomp_crosscheck.md` 4.4).
- GordianXI (`EventVm.ExecOpenZone`) treats both alike: it asks the host to draw the zone (`IEventVmHost.OpenEventZone`) and waits while it loads, at most 900 frames. Evidence and the Windurst intros: [vm.md](vm.md#another-zone-for-a-scene-175-2026-10-01).
- The host is told which opcode ran (`OpenEventZone(zone, removesActors)`): after 0x34, even on the session's own zone, `WorldState.EventActorsRemade` is set until 0x35 or the event's end, and NPCs draw no name plate ([#614](https://github.com/GordianXI/GordianXI/issues/614), 2026-11-20: Lower Delkfutt's Tower's event 38 opens zone 184 from zone 184 and retail shows no NPC plate). *Inference* that the remade actors carry no plate; the stage-zone rule (#459) had read it as the stage zones' missing entity list.
- Room numbers ([#233](https://github.com/GordianXI/GordianXI/issues/233), 2026-11-20, awaits the in-game test): an operand that is a room number above 0xFF (0x100-0x102, 0x120-0x124, `MogHouseRooms`) opens that room (file 100 + the number), not the zone of that id (`EventDialogController.EventZoneKey`). Windurst Waters' event 976 runs `34 288` for its bedroom scene: file 388 holds `m_bed_02` and Windurst window pieces, while zone 288 drew Escha - Zi'Tah. The interior ids are one series with these numbers (259-640 over every zone, file 100 + the id below 625), and 288-292 are no zone's interiors; the event predates zone 288. *Inference* that the client opens the id as a room.

### 0x36, 0x37

- Layout: `36 x:work y:work height:work`, `37 x:work y:work height:work heading:work` (thousandths of a yalm; 4096 heading steps per turn). Retail snaps the height to the floor (see 0x1F), copies the event pose to the entity and requests a hit check (XiEvents OpCodes/0x0036, 0x0037).
- GordianXI sets the event pose (`SetEventPosition`, `SetEventHeading` without a turn); the renderer draws on the floor below. No hit check.

### 0x38

- Layout: `38 mask:work`.
- GordianXI stores `(mask & 0xFF) | 0x2000` in `EventScene.EventModeLocal` ([#176](https://github.com/GordianXI/GordianXI/issues/176)). Values seen: 0x13 for the Southern San d'Oria aerial shots, 0x03 when the player walks in, 0x12 in Bastok Markets ([vm.md](vm.md#emotes-and-the-mode-mask-176-2026-10-01)).
- GordianXI reads the mask's NO_PCS (0x02) and NO_NPCS (0x10) bits, LandSandBoat's `cutscene_flag` bits as in the server's start flags ([#704](https://github.com/GordianXI/GordianXI/issues/704)): `EventDialogController.ApplyEventMode` hides the other players, or the NPCs and monsters, that take no part in the event, and shows the ones it hid when a later 0x38 drops the bit. An entity is hidden when the server's flags or the script's mask hide it; a later 0x38 replaces only the script's part (the maintainer's choice, 2026-11-29: no evidence settles how retail combines the two, and none of the scripts below drops a bit the server's flags are known to set). The other bits (0x01, 0x08, 0x80) are not read.
- Evidence: Rabao event 155 runs `38 09 80` (ref 9 = 0x13) on the driver 0x010F705F at 1.02 s; Jourdenaux 0x010F705E has no part in it and his stand-in 0x010F7060 stands on his spot, and the maintainer's retail client on local LandSandBoat shows one Jourdenaux (2026-11-29). `!cs 155` sends no start flags, so only the mask can hide him.
- Census ([#704](https://github.com/GordianXI/GordianXI/issues/704), 2026-11-29, walking every entry): 5,191 of 32,842 distinct (zone, event id) pairs run 0x38 in some block (the table row above counts entries, one per block and event: 5,425), nearly all multi-block cutscenes; plain talk events do not. 4,319 pairs set 0x10. Values by entries: 0x13 3,232, 0x03 757, 0x1B 679, 0x93 399, 0x00 81, a work value 57, 0x12 44, 0x08 42, 0x09 25, others under 15. 40 entries drop a hide bit later in the same entry: the Southern San d'Oria intro (230 event 503: 0x13, then 0x03), and 0x1B / 0x12 followed by 0x00 in several city NPCs (230 / 234 / 241 events 988-990, 600-602, 841-843).
- **Differs from xi-tools:** xi-tools `docs/events/event_mode_bits.md` (correction of 2026-07-06) reads the handler as taking the operand's high byte, `(mask >> 8) | 0x20`, so nearly every retail value would collapse to 0x20. GordianXI keeps the low byte under a 0x20 high byte, which matches XiEvents' own example (OpCodes/0x0038: Ailevia's camera tour in Southern San d'Oria sets the flag to 0x2003). The decompiled line is ambiguous between the two. Rabao event 155 supports the low byte: its 0x13 hides the in-zone Jourdenaux as retail does, where the high byte would give 0x20 and hide nothing ([#704](https://github.com/GordianXI/GordianXI/issues/704)).

### 0x3A

- Layout: `3A actor:u32 out:work`. Stores the actor's heading in 4096 steps per turn (0 when the actor resolves to no entity) (XiEvents OpCodes/0x003A).
- GordianXI (`EventVm.Step`, [#197](https://github.com/GordianXI/GordianXI/issues/197)): the named actor's event heading when it takes part in the event, else its world heading, scaled as the 0x7F03 fact. An actor code that names nobody leaves `out` unchanged; an actor not in the zone stores 0.
- **Differs from XiEvents and xi-tools:** both describe a single-byte yaw; the pseudo code scales by 4096 / 2 pi, the same unit as 0x39.

### 0x3B

- Layout: `3B actor:u32 x:work y:work height:work`. Stores the actor's position in thousandths of a yalm: its event position when it takes part in an event, else its world position (XiEvents OpCodes/0x003B).
- GordianXI (`EventVm.Step`, [#197](https://github.com/GordianXI/GordianXI/issues/197)): the named actor's event position when it takes part in the event, else its world position, in the scripts' order (x, the other ground axis, height; the axes 0x36 / 0x37 take). An actor code that names nobody leaves the work values unchanged; an actor not in the zone stores zeros.
- Scripts read their own position with 0x3B / 0x3A and add 0x16 / 0x17 offsets to it. In Lower Jeuno event 70 all seven NPCs do this (`3B F8FFFF7F` / `3A F8FFFF7F`, the VM itself). With the two opcodes stepped, the NPCs stood at the origin of Ru'Lude Gardens, where the scene plays, and none showed on camera (in-game test, 2026-10-03).
- Over the corpus, 1,110 of the 2,914 reads name the VM itself and 1,744 another actor. For those, XiEvents' pseudo code reads the running VM's own event position when the actor is in an event (open question below); GordianXI reads the named actor's.

### 0x43

- Layout: `43 sub:u8`. Sub 0 sends C2S 0x05B mode 1 with zone work value 1 (the end parameter) and marks a reply pending (retail retries while the send fails); sub 1 yields until the pending flag clears (XiEvents OpCodes/0x0043).
- GordianXI: sub 0 `IEventVmHost.SendEventUpdate`, sub 1 waits on `ReceivePending` (cleared by S2C 0x052 mode 1). Checked against the maintainer's home point capture (`HomePointCaptureTests`, 2026-09-28; [vm.md](vm.md#checked-against-captures)).
- Subs 0x80 and 0x81 appear in the home point scripts. In XiEvents' pseudo code any sub other than 0 and 1 yields without moving on; GordianXI logs them and steps 2.

### 0x45 `CodeLOADSCHEDULER`

- Layout: `45 p:work actor:u32 target:u32 routine:u32 value:work`. The scene file is 30704 + p, with p from 300 shifted by 25937 and from 600 by 39643 (XiEvents OpCodes/0x0045; `EventSceneResource.GetFileId`).
- GordianXI: `EventVm.ExecStartTask`; the task runs for the routine's length and the tick after, as gestures do ([#984](https://github.com/GordianXI/GordianXI/issues/984), [0x55](#0x53-codewaitschedulor-0x54-codewaitmapschedulor-0x55-codewaitloadscheduler_main)). Retail hands `value` to the scheduler; GordianXI does not use it (0 in every intro). Details: [vm.md](vm.md#cutscene-schedulers).

### 0x46 `CodeDEFCAMERA`

| sub | bytes | events using | meaning | GordianXI |
|---|---|---|---|---|
| 0x00 | 2 | 5,565 | give the camera back: restore the view mode, end every camera task, re-centre on the player | runs: `IsCameraHeld = false`, `SetEventCamera(false)` |
| 0x01 | 2 | 5,496 | take the camera: view mode 0, no user camera, menu list drawing off | runs: `SetEventCamera(true)` |
| 0x02 | 4 | 101 | store 1 in the work value at +2 while the player has the camera, else 0 | runs |
| 0x03, 0x65, 0x80, 0x81 | 2 | 4, 4, 14, 1 | no retail sub-case; retail steps 2 | steps 2 without a diagnostic |

- Retail does all of this only when the local player's model is loaded (`Render.Flags0` bit 9); otherwise it steps 2 even for sub 2 (XiEvents OpCodes/0x0046).

### 0x47

| sub | bytes | events using | meaning | GordianXI |
|---|---|---|---|---|
| 0x00 | 10 | 1,821 | send C2S 0x05C with x, y, height (work values, thousandths) and a 4096-step heading | runs: `SendEventUpdateXzy` |
| 0x01 | 2 | 1,812 | yield until the reply has come | runs: waits on `ReceivePending` |
| 0x80, 0x81 | 2 | 109, 1 | no retail sub-case (retail yields without moving on) | logged, steps 2 |

- Retail's sub 1 waits for two pending flags, the update's and the position update's (XiEvents OpCodes/0x0047); GordianXI has one.
- **Beyond XiEvents:** the 0x05C send does not exist in the 2003 PS2 client (xi-tools `docs/reference/ps2_decomp_crosscheck.md` 4.4).

### 0x48, 0x49

- Layout: `48 msg:work`, `49 actor:u32 msg:work`. 0x48 prints in message mode 919 with no names bound; 0x49 prints in mode 662 (as 0x1D / 0x2B) with the actor bound as the text's caster and target name, but no "Name : " prefix (XiEvents OpCodes/0x0048, 0x0049).
- GordianXI prints both with `EventSpeaker.None`; 0x49 passes the actor.
- Every print (0x1D, 0x2B, 0x48, 0x49, 0xB0) yields a frame after it ([#984](https://github.com/GordianXI/GordianXI/issues/984)): in the Bastok Markets intro (zone 235) at 30 fps, a 0x1C wait right after a print ends 2 ticks later in retail than in GordianXI, after 0x48 in event 0 (7417, then `ovl1` 32 ticks later) and after 0x2B in event 7 (7468 to 7469, 92 ticks against 90), while the same waits after other opcodes match. **Beyond XiEvents:** the yield.
- **Differs from xi-tools:** xi-tools `docs/events/opcodes.md` puts 0x49's message operand at byte 1; it is at byte 5, after the actor (XiEvents, and the 0x2B layout).

### 0x4A `CodeDTURA`, 0x4B

- Layout: `4A actor:u32 target:u32`, `4B actor:u32 heading:work`.
- Retail turns an actor outside any event by setting its world heading (XiEvents OpCodes/0x004A, 0x004B). GordianXI turns only actors that take part in the event (`RequestTarget`), hence `partial`. 0x4A also sets the head look as 0x1E does ([#174](https://github.com/GordianXI/GordianXI/issues/174)).
- **Differs from XiEvents:** its 0x4A pseudo code reads the second position from the first actor too, which would give a zero vector; GordianXI uses the target's position (taken as a transcription slip).

### 0x4C, 0x4D, 0x4F

- 0x4C sets the event entity's event status to 8 (open), 0x4D to 9 (close), `4F n:work` to n + 18, each only when `Render.Flags0` bit 2 is clear (XiEvents OpCodes/0x004C, 0x004D, 0x004F).
- GordianXI ([#200](https://github.com/GordianXI/GordianXI/issues/200)): 0x4C / 0x4D set `WorldEntity.EventStatus` to 8 / 9 on the event's own entity while its `EventRenderFlags.Flags0Bit2` (0xAB sub 3) is clear; the status is cleared when the event ends, with the other event state (retail's `StatusEvent` reset at the event's end is *inference*). `DoorAnimator` plays the door's `open` / `clos` routines from it, and `ZoneDoors` blocks the doorway while it is not open ([#15](https://github.com/GordianXI/GordianXI/issues/15), [collision-and-physics.md](../world/collision-and-physics.md)). 0x4F is stepped over.

### 0x53 `CodeWAITSCHEDULOR`, 0x54 `CodeWAITMAPSCHEDULOR`, 0x55 `CodeWAITLOADSCHEDULER_Main`

- GordianXI: 0x53 yields while `EventScene.IsEntityActionPlaying` for the actor and routine, which counts a gesture as playing until the tick after its routine's length has passed: retail counts a routine as playing until the frame after its last clip ends ([#966](https://github.com/GordianXI/GordianXI/issues/966); event 3504 answer 1: `pas0`, waited on `tlb1` with 0x53 and no prompt between, starts 88 ticks after `tlb1` (80 long) in retail, 84 in GordianXI before this). 0x55 while `IsTaskRunning`, 0x54 while the zone routine task of 0x2D runs ([#226](https://github.com/GordianXI/GordianXI/issues/226), see [0x2D](#0x2d-codemapschedulor)); a task, too, runs until the tick after its length ([#984](https://github.com/GordianXI/GordianXI/issues/984): in the Bastok Markets intro every scene task on the player ends 2 ticks after its length in retail, `s001` 802 of 800, `s005` 422 of 420, `fdi2` / `fdo2` 122 of 120, `ovl1` 62 of 60, and the line after the 0x55 on `s000` shows 2 ticks later; the zone routines were not measured and follow the same rule); all step past once the motion or task is over, or when an actor is not in the zone.
- **Differs from XiEvents:** as transcribed, the 0x54 and 0x55 pseudo code never moves past the opcode once the action has finished (it only steps past when an actor is missing), which would stall the request; 0x53 has the step. GordianXI steps past.

### 0x56

- Retail reads the actor operand and yields one frame (XiEvents OpCodes/0x0056). GordianXI steps over it without yielding (6 events).

### 0x59

| sub | bytes | events using | meaning | GordianXI |
|---|---|---|---|---|
| 0x00 | 4 | 9 | body turn speed of the event's own entity | runs: `SetEntityTurnSpeed` (provisional unit) |
| 0x01 | 8 | 107 | body turn speed of a named actor | runs |
| 0x02 | 4 | 10 | head turn speed of the event's own entity | runs: `SetEntityHeadTurnSpeed` |
| 0x03 | 8 | 53 | head turn speed of a named actor | runs |
| 0x04 | 8 | 4,308 | walk speed (operand times 0.1) of the VM's own walks | runs |
| 0x05 | 7 | 755 | `Render.Flags0` bit 21 of a named actor (literal byte at +6) | runs: `SetEntityKeepsHeight` (Port Jeuno 324 keeps its sky marker 0x010F608F up, #192) |
| 0x06 | 6 | 24 | yield while the actor's emote action plays | runs (`EventScene.IsEntityActionPlaying` on the `emot` tag of 0x6E) |
| 0x07 | 4 | 0 | a movement flag (0 or 1) of the event's own entity | stepped |
| 0x08 | 8 | 1 | the same flag of a named actor | stepped |
| 0x80 | ? | 102 | no retail sub-case | no length: ends the request |

- Layout: `59 sub value:work` (subs 0, 2, 7), `59 sub actor:u32 value:work` (1, 3, 4, 8), `59 05 actor:u32 flag:u8`, `59 06 actor:u32` (XiEvents OpCodes/0x0059; xi-tools `docs/events/typed_opcodes.md`).
- Sub 4 is the most used. In XiEvents' pseudo code it sets the walk speed (`MainSpeed`) of the running VM, as 0x32 does, and the named actor only has to have a model. GordianXI does the same ([#197](https://github.com/GordianXI/GordianXI/issues/197)). **Beyond XiEvents:** the scripts confirm the reading. Of the 4,684 sub 4 uses, 2,399 name the VM itself (0x7FFFFFF8) and 281 its own server id, and those that name another actor are still followed by a walk of the VM's own entity. Wajaom Woodlands actor 0x01033243 names three actors in turn (0x010332CD, 0x010332A6, 0x010332C4), each sub 4 followed by `1F 00` / `1F 01` and `00` (corpus probe, 2026-10-03).
- Subs 0 / 1 set retail's `TurnSpeed`. Its unit is not known; GordianXI reads it as 4096ths of a turn per 60 Hz frame (provisional). The scripts set 5 to 900, mostly 50 to 100, which at that unit turn a quarter turn in 10 to 20 frames, close to the turn ease used when no speed is set. With a speed, the event turn is timed at that rate (0x70 / 0x76 wait for it), and the renderer turns the body at that constant rate (`EventPoseSmoother`). Cleared when the event ends. See [reference/calibrations.md](../reference/calibrations.md).
- The head turn speed: [#188](https://github.com/GordianXI/GordianXI/issues/188), [world/entities-and-animation.md](../world/entities-and-animation.md).

### 0x5A `CodeMOVE2`

| sub | bytes | events using | meaning | GordianXI |
|---|---|---|---|---|
| 0x00 | 8 | 692 | store the goal | runs |
| 0x01 | 2 | 688 | step toward it in three axes, no floor snap; snap to the goal at once when no zone is loaded | runs |
| 0x80, 0x81 | - | 65, 1 | no retail sub-case | logged, steps 2 |

- **Differs from XiEvents:** as transcribed, the pseudo code adds the horizontal component of the step to the height axis and the height component to the horizontal one. GordianXI moves each axis by its own component; which retail does is not checked.

### 0x5B `CodeLOADEXTSCHEDULERMain`, 0x66 `CodeLOADEXTSCHEDULERMain`

- Layout: `5B|66 res:work actor:u32 target:u32 routine:u32` (15 bytes). Retail loads the motion resource onto the actor (0x5B: an event motion DAT; 0x66: the player-model package), yields until it has been read, ends the actor's last action and starts the routine, then yields one frame. It needs both actors in an event with their models loaded (XiEvents OpCodes/0x005B, 0x0066).
- GordianXI: `ExecEntityMotion` with `EventMotionSource.Bank` / `Package`, then yields a frame; routine 0 and `xxxx` start nothing. A resource new to the actor in this event (`IEventVmHost.LoadEntityMotion`) is read first: the opcode yields for `EventVm.MotionResourceReadTicks` (6 ticks) before it starts the routine ([#970](https://github.com/GordianXI/GordianXI/issues/970)). **Beyond XiEvents:** the read's length, calibrated on Southern San d'Oria event 3504 at 30 fps: the first gesture of each package (`oro0`, `tlb0`, `dis0`) starts 6 ticks later in retail than in GordianXI over the same script steps, in every run, a second run in the same zone included (the banks are dropped at the event's end, so each event reads them again), and a package already on the actor waits for nothing (`oro1`, `tlb1`, `pas0`, the second `tlk0`). File ids and packages: [vm.md](vm.md#cutscene-schedulers). The race sets 9-69 and the "package -1" of [#193](https://github.com/GordianXI/GordianXI/issues/193): [schedulers-and-motions.md](schedulers-and-motions.md#motion-resources).
- **Beyond XiEvents:** 0x66 packages 70-279 are three tables of ten per player race, not the tables of 0-69: `61171 + n` for 70-139 ([#209](https://github.com/GordianXI/GordianXI/issues/209): Port Jeuno 324's player look up, `atp0` from package slot · 10 + 70), `87685 + n` for 140-209 and `102029 + n` for 210-279 ([#228](https://github.com/GordianXI/GordianXI/issues/228): Upper Jeuno 10221's `orz0` from slot · 10 + 140, the race talk sets at slot · 10 + 149, the Rhapsodies finale's 210-279). The scripts' package numbers from 280 on (25 uses) name routines of the 0x5B bank file of that number; GordianXI reads it (provisional: retail's handling is not verified). Per package: [schedulers-and-motions.md](schedulers-and-motions.md#motion-resources).
- **Beyond XiEvents:** XiEvents lists a 17-byte form of both. That form is reached only through 0x5F subs 5 and 6 (one more work value at +15, which retail hands to the actor); a top-level 0x5B or 0x66 is always 15 bytes (xi-tools `docs/events/opcodes.md`: no 17-byte instance in 67k and 82k decodes; the corpus walk agrees).

### 0x5C, 0x5D

- `5C sub song:work` (4 bytes) sets the song of music slot `sub` (0-7) at full start volume; `5C 8n song:work volume:work` (6 bytes) the same for slot n with a start volume; `5C A0|A1 volume:work time:work` moves the playing music's volume. `5D volume:work time:work` does the same as 0xA0 (XiEvents OpCodes/0x005C, 0x005D). Slots: 0 day idle, 1 night idle, 2 solo battle, 3 party battle, 4 mount, 5 death, 6 and 7 unknown. GordianXI runs them (`EventVm.Sound.cs`, #167): slots go to an event layer of `ZoneMusicState` (the same slots S2C 0x05F sets; XiPackets names 6 Mog House and 7 fishing) and the volume to its music volume, both dropped when the event ends so the zone music comes back (**Beyond XiEvents:** retail overwrites the slots; the restore is ours, asked for in #167). The 0x8n start volume is not applied (tracks start at full volume). A write of the track already playing leaves it playing (**Differs from XiEvents:** its pseudo-code resets the current music number, read as a restart; retail does not restart the zone music, maintainer's check 2026-10-05). A write that changes the track gives the new song full volume again, after a 0x5D fade-out (Port Jeuno 324). An unknown sub ends the request (retail does not advance). 0x9A yields until `MusicDirector.IsSettled` (no fade pending, no track loading); without an audio device it never waits.

| sub | bytes | events using | GordianXI |
|---|---|---|---|
| 0x00, 0x01 | 4 | 2,869, 2,869 | runs |
| 0x02, 0x03 | 4 | 633, 632 | runs |
| 0x06 | 4 | 10 | runs |
| 0x80-0x83 | 6 | 49, 36, 22, 22 | runs (start volume not applied) |
| 0xA0, 0xA1 | 6 | 90, 90 | runs |
| 0xB0 | ? | 4 | no length: ends the request (retail has no such sub) |

- Implemented for [#167](https://github.com/GordianXI/GordianXI/issues/167).

### 0x5E, 0x6B

- Layout: `5E idle:u32`, `6B idle:u32 actor:u32`. Retail ends the actor's last action, makes the FourCC `idle` its default idle motion and plays it (XiEvents OpCodes/0x005E, 0x006B).
- GordianXI ends the event gesture (`ResetMotion`) and the entity's own idle plays; the named idle (`idl0`, `dft0`) is not used, hence `partial` ([#166](https://github.com/GordianXI/GordianXI/issues/166)).

### 0x5F

| sub | bytes | events using | meaning | GordianXI |
|---|---|---|---|---|
| 0x00, 0x01 | 2 | 15, 18 | set `Render.Flags1` bit 29 of the event's own entity to the sub | stepped (effect unknown) |
| 0x02 | 6 | 41 | the body of 0xC1 at +1 | runs: the actor's action ends |
| 0x03 | 16 | 404 | the body of 0x5B at +1, without the closing yield | runs |
| 0x04 | 16 | 106 | the body of 0x66 at +1, without the closing yield | runs |
| 0x05 | 18 | 463 | as 0x03 with a work value at +16 handed to the actor | runs (the extra value is not used) |
| 0x06 | 18 | 308 | as 0x04 with that work value | runs (the extra value is not used) |
| 0x07 | 14 | 768 | the body of 0x53 at +1, waiting while the motion plays | runs |
| 0x80 | ? | 37 | no retail sub-case | no length: ends the request |

- Retail retries a sub-case from the 0x5F byte while its body cannot finish (motion resources still loading) (XiEvents OpCodes/0x005F). Lengths confirmed by the corpus walk (#73, [vm.md](vm.md#event-files)).
- GordianXI (`EventVm.ExecMotionDispatch`, [#237](https://github.com/GordianXI/GordianXI/issues/237), 2026-10-24): subs 2-7 run as the opcodes they borrow, one byte on, and none yields once done (retail's RetFlag 0). Before, they were stepped over, which left those gestures out of 1,508 events: Upper Jeuno 10221's Iroha stood still instead of kneeling (`hiz0`, bank 70204), writhing (`kru0`, 70209) and getting up (`hiz1`). What retail does with subs 5 / 6's extra work value (an unnamed actor call in XiEvents) is open.

### 0x60

| sub | bytes | events using | meaning | GordianXI |
|---|---|---|---|---|
| 0x00, 0x01 | 4 | 0, 0 | set `Render.Flags1` bit 30 of the event's own entity to the sub | stepped |
| 0x02 | 6 | 49 | play the zone routine `routine:u32` (at +2) with no actors (`XiZone::SetAction` with null actors) | runs ([#226](https://github.com/GordianXI/GordianXI/issues/226)): played like 0x2D's, its task kept under actors 0 / 0 |
| 0x03-0xFF | 2 | 1 (0x80) | the old two-byte form, stepped in retail | stepped |

- Sub 2's 173 uses lie in six zones and name `i0on`-`i3on` (152, lamps turned on in sets of four), `d0on` / `d0of`, `s000`-`s002`, `sta1`; 156 of them are in their zone DAT (corpus, 2026-10-03).
- **Differs from xi-tools:** xi-tools `docs/events/opcodes.md` lists 0x60 as deprecated; only the two-byte form is (XiEvents OpCodes/0x0060).

### 0x62 `CodeLOADEVENTSCHEDULER`

- Same layout as 0x45; the scene file is 5012 + p, with no 300 / 600 shift (XiEvents OpCodes/0x0062).
- Runs as an `EventScene` task on file `5012 + p` (#192, [#199](https://github.com/GordianXI/GordianXI/issues/199)). Each file 5013-5109 is a self-contained effect package (routines, generators, meshes, textures, sounds), such as the warp `wp00` / `wp01` of battlefield entry and exit; the files are listed in [schedulers-and-motions.md](schedulers-and-motions.md#the-5012-band-0x62--0xa0).

### 0x64, 0x65 `CodeGETDISTANCEAA`

- `64 out:work x1:work y1:work x2:work y2:work` stores the plain distance of the two points (same unit as the operands). `65 out:work actor:u32 target:u32` stores the 3D distance of two actors in thousandths of a yalm, from their event positions when in an event, 0 when either is missing (XiEvents OpCodes/0x0064, 0x0065).
- GordianXI steps over both; `out` keeps its old value.

### 0x69, 0x6A

- `69 mute:u8 kinds:work`: `kinds` bits 0x01 effects, 0x02 system, 0x04 zone, 0x08 master, 0x10 chat sounds; volume 0 when `mute` is nonzero, else 1. `6A volume:work time:work kinds:work` moves the volume of the first four kinds to `volume` / 1000 over `time` (XiEvents OpCodes/0x0069, 0x006A).
- GordianXI runs both (`EventVm.Sound.cs`, #167): the masks go to `WorldState.EventSoundVolumes`, which the audio engine applies as script fades on the Effects / System / Zone buses (master on all of them and the music); time in 1/60 s frames (provisional). They reset when the event ends. The chat-sound bit (0x10) is stored but nothing plays chat sounds yet.
- **Differs from [#167](https://github.com/GordianXI/GordianXI/issues/167):** the issue and xi-tools `docs/events/cutscenes.md` call these sound effect opcodes; per XiEvents they only set category volumes, they play nothing.

### 0x6C `CodeTRANSPAR`

- Layout: `6C actor:u32 alpha:work frames:work`. On the first call retail reads the actor's colour, takes the target alpha and the frame count (0 taken as 1); on each later call it steps the alpha toward the target and yields; when the time has run out it applies the target alpha and goes on. An actor that is missing or has no model is stepped over (XiEvents OpCodes/0x006C).
- GordianXI (`EventVm.ExecTransparency`, [#197](https://github.com/GordianXI/GordianXI/issues/197)): the same, with the alpha kept on the entity (`WorldEntity.EventAlpha`, 0x80 = opaque, back to opaque when the event ends). The fade state is kept per VM, as retail keeps it in the VM's `ExtData`. An actor counts as missing when it is not in the zone. The renderer draws an entity under 0x80 after the others: first a depth-only pass, then a blended pass at alpha / 0x80 (`EntityRenderer`). An entity at 0 is not drawn. Values above 0x80 draw opaque.
- The alpha is half scale, like the other model colours: the scripts' targets are 0 (8,961 uses) and 128 (7,095), then 64, 127, 80 and 100. The frame count is 1 in 14,832 uses, which sets the alpha within one frame (corpus probe, 2026-10-03).
- **Differs from XiEvents:** the decompiled pseudo code writes the target alpha on every step and never uses the stepped `NowAlpha` it computes; the final write subtracts the alpha byte instead of adding it. GordianXI reads both as decompiler slips: it writes the stepped alpha, so the fade is gradual, and it sets the target at the end.
- Test scenes: Southern San d'Oria `!cs 686` fades NPC 0x010E60F5 in to about 0x48 and back out; `!cs 945` (Femitte's mithra dancer) sets 16 bystanders to 0x60 at once.
- **0x6C and a scene routine's 0x29 share the alpha ([#238](https://github.com/GordianXI/GordianXI/issues/238), 2026-10-24):** Northern San d'Oria 898 makes the Trust Mumor (0x010E7178) invisible with 0x6C at its start and brings her in only with the 0x29 fade of file 70612's `main` (alpha 0, then to 0x80 over frames 31-71); no later 0x6C restores her. So the two write one actor colour alpha. GordianXI: a scene task whose routine (or one it starts with 0x03) has colour commands takes the alpha over: the entity's `EventAlpha` goes back to opaque and its `ActorColorTrack` starts from the alpha 0x6C left (`EventDialogController.StartSceneTask`). *Inferred from that scene*, not read from the client.

### 0x6E `CodeEMOT`

- Layout: `6E actor:u32 emote:work`. The work value's low byte is the emote id, its high byte a variant (XiEvents OpCodes/0x006E).
- GordianXI (`EventVm` case 0x6E): an actor that resolves to nobody steps over; while the actor plays an event action (`EventScene.IsEntityActing`) the opcode yields; otherwise it plays the race's emote motion (`IEventVmHost.PlayEntityEmote`) and records it under the scene tag `emot`. A fixed-model NPC has no emote motions and passes at once.
- Evidence ([events/vm.md](vm.md)): the low byte is the C2S 0x05D / LandSandBoat `Emote` id. Rahal's clap in the Southern San d'Oria intro is emote 13, right before "General Curilla, bravo."; the maintainer's retail recording (2026-10-01) shows his hands brought together at that moment.
- **Beyond XiEvents:** XiEvents names the operand only as the value passed to the emote call; the retail scripts and recording tie it to the protocol emote ids.

### 0x6F

- Layout: `6F`. Retail starts a 16-frame wait only when the stack's wait timer is free, so an interrupted 0x1C wait keeps its own time (XiEvents OpCodes/0x006F). GordianXI does the same on the running stack's `WaitTime`.

### 0x70, 0x76

- Layout: `70`; `76 actor:u32`. Retail yields while `Render.Flags3` bit 1 (a turn in progress) is set; 0x70 checks the event's own entity, 0x76 a named actor whose model is ready, and both cancel the turn when it is over (XiEvents OpCodes/0x0070, 0x0076).
- GordianXI: the turn's timing differs by opcode ([events/vm.md](vm.md), [#969](https://github.com/GordianXI/GordianXI/issues/969)): 0x1E and 0x4A start a frame after the opcode (the player's on the script's first tick: at once) and 0x1E counts as turning until 0.025 rad remain (at least 16 ticks), both measured on retail; 0x4A's turning time and 0x39 / 0x4B are timed as before (`ln(angle / 0.05) / 8` s from the opcode). 0x70 / 0x76 yield while `EventScene.IsTurning`.

### 0x71 `CodeOPENPASSWIN`

- Layout: `71 sub ...`. Open opcodes yield once after opening; the matching wait sub yields until the window closes.

| Sub | Bytes | Events | Meaning (XiEvents OpCodes/0x0071) | GordianXI |
|---|---|---|---|---|
| 0x00 | 2 | 21 | Open the text (password) window, 16 characters | runs: the password window `passinpu` (`IEventVmHost.OpenPasswordInput`) |
| 0x01 | 2 | 23 | Wait for the text, then send it with C2S 0x060 | runs: yields while the window is open, then sends the text, cancelled or not (`SendPassword`) |
| 0x02 | 2 | 17 | Wait for the server's answer | runs: yields until S2C 0x052 mode 3 (`PasswordAnswerPending`) |
| 0x03 | 4 | 5 | Run the text through the vulgar-word filter, store the result | stepped |
| 0x10 | 4 | 254 | Open the number window (digits from a work value) | runs: up to 8 digits typed in the chat input line (`IEventVmHost.OpenNumberInput`) |
| 0x11 | 4 | 254 | Wait for the number, store it | runs: yields while the line is open, stores the number, 0 when cancelled |
| 0x12 | 6 | 1,855 | Open the number window with a size and type | runs: digits from the second work value (a treasure casket's combination: 2) |
| 0x13 | 4 | 1,855 | As 0x11 | runs |
| 0x20 | 16 | 22 | Open an input menu from seven work values (Moblin Maze Mongers) | stepped |
| 0x21 | 2 | 22 | Send that menu's choice (C2S 0x0D8) | stepped |
| 0x30 | 4 | 3 | Open a text window (quill count) | stepped |
| 0x31 | 4 | 11 | Wait for it, store the text in a work string | stepped |
| 0x32 | 6 | 8 | Open a text window with a size and type | stepped |
| 0x40 | 4 | 3 | Open the linkshell concierge window | stepped |
| 0x41 | 8 | 3 | Wait for its choice, store three values | stepped |
| 0x50-0x53 | 4 / 2 / 4 / 2 | 1 each | Unknown menu: create, destroy, update, wait | stepped |
| 0x54 | 10 | 1 | Unknown menu: size and place from four work values | stepped |
| 0x55 | 4 | 0 | Unknown menu call with one work value | stepped |

- The open and wait subs come in pairs in the corpus (0x10 / 0x11 and 0x12 / 0x13 have equal counts).
- Stepping (subs 0x03, 0x20-0x55) means no input window opens and no 0x0D8 packet is sent, so the server never receives the player's input. Subs 0x03, 0x30-0x32 and 0x50-0x55 are [#1450](https://github.com/GordianXI/GordianXI/issues/1450).
- The password subs ([#1321](https://github.com/GordianXI/GordianXI/issues/1321), 2026-12-18): Castle Oztroja's last Brass Statue (zone 151, event 13, LandSandBoat `Brass_Statue.lua`) asks for three words, each `71 00`, `71 01`, `71 02`, then reads the answer's first number (S2C 0x05C: 1, 2, 3). Retail on local LSB: Enter and Escape both send what was typed (Escape with "Ab" sent "Ab"; an empty line sends an empty string), a wrong word prints "Incorrect." and ends the event, and the third right word opens the trap door. The 0x05C comes before the 0x052, so sub 0x02 also waits until the next tick has put its numbers in the work zone. The three words open the door from GordianXI too (the maintainer's in-game test, 2026-12-19). A server that never sends mode 3 leaves the script waiting, as retail's. Tests: `EventPasswordTests`, `MultiEntityEventTests.CastleOztrojaStatue_SendsThreePasswords`, `StockUiChatTests.Input_TakesAnEventPassword`.
- The number subs (#582 rounds 2-3, 2026-11-15) open the chat input line for a number (`StockUiChatInput.OpenNumber`): retail takes a casket's combination typed into the chat input line, not in a window (the maintainer's retail check, round 3). Only digits are typed, up to the subs' digit count; Enter answers (an empty line reads as 0, as retail's `atoi` reads an empty buffer, XiEvents), and Escape, or anything else closing the line, cancels, which also stores 0. The line is not sent as chat and is kept out of the Up / Down history. Round 2's stand-in (the quantity window `itemctrl` with no item) is gone. A treasure casket's event 1002 (Valkurm Dunes, actor 0x01073201) then ends with the number in the top 16 bits (`0x002A0101` for 42), which LandSandBoat `scripts/globals/caskets.lua` reads as `option >> 16`; stepped over, the work value stayed 0, the script turned it into 9999 (`0x270F0101` in the maintainer's retail log) and the server answered "You were unable to enter a combination". Whether retail shows a prompt or a different mode tab on the line is not checked. Tests: `MultiEntityEventTests.TreasureCasketCombination_SendsTheNumberEntered`, `StockUiChatTests.Input_TakesAnEventNumber`.
- `EventOpcodeTable` has XiEvents' 0x54 = 10 and 0x55 = 4 bytes ([#201](https://github.com/GordianXI/GordianXI/issues/201), 2026-10-03); before, the one 0x54 event ended at that opcode. The corpus walk lands one more entry with them (207,658 of 209,144).

### 0x72 `CodeGETWEATER`

- Layout: `72 00 zone:work` (4), `72 01 zone:work day:work` (6). Sub 0 asks for weather file 7033 (7037 for zone 100 and up); sub 1 yields until it is read, then writes three forecast values into zone work values 2-4 (XiEvents OpCodes/0x0072).
- Both subs run ([#125](https://github.com/GordianXI/GordianXI/issues/125), 2026-10-03, `EventVm.ExecWeatherForecast`): sub 0 reads the file through the resource manager and goes on by 4, or by 10 when the file cannot be read or has no block for the zone; sub 1 writes the day's normal, common and rare weather ids (255 = none) into zone work values 2, 3 and 4. The file format and the zone-to-block tables are in [vm.md](vm.md#weather-forecast-0x72). Retail reads asynchronously and sub 1 waits; here sub 0 reads, so sub 1 never waits. Sub-cases other than 0 and 1 are stepped (none in the corpus outside table data).
- **Beyond XiEvents / xi-tools:** the record layout (2,160 days x 3 bytes per 6,480-byte block, no header), the meaning of the three values, and the zones' blocks, derived by matching both files against LandSandBoat's weather table ([vm.md](vm.md#weather-forecast-0x72)).
- **Beyond XiEvents / xi-tools:** XiEvents' sub 0 advances 10 bytes when the read cannot start, and xi-tools lists a 10-byte form it never found. Both subs occur 702 times in 234 events in the census: the scripts always write `72 00` then `72 01`, so the 10 is 4 + 6, sub 0 skipping its own `72 01`, not a third encoding.

### 0x73 `CodeMAGICSCHEDULOR`, 0xC4, 0xAD

- Layout: 0x73 `73 resource:work actor:u32 target:u32` (11); 0xC4 and 0xAD `op sub resource:work actor:u32 target:u32` (12). All start a task with the routine tag `main` between two actors whose models are ready (XiEvents OpCodes/0x0073, 0x00C4, 0x00AD). 0xC4 subs 0 / 1 / 2 pick three more task kinds; 0xAD uses the sub's low nibble (0-9) and does nothing when the high nibble is set.
- 0x73 runs ([#953](https://github.com/GordianXI/GordianXI/issues/953), 2026-12-11, `EventVm.ExecMagicTask`): the first actor casts spell animation `resource` on the second, played as an S2C 0x03A magic scheduler of type 0 (`IEventVmHost.StartMagicTask` -> `SchedulerPlayback.PlayMagic`: presentation file 2800 + n, its release motion on the caster and its effects on the target). An actor not in the zone skips it, as retail does. The event does not wait for it. Tests: `EventSchedulerTests.MagicScheduler_0x73_*`, `EventMagicTaskTests`.
- **Beyond XiEvents:** XiEvents names the call only as a virtual of the actor (its helper's kind 1). The resource is the spell's animation number: the field manuals' and grounds tomes' event (West Ronfaure 61, from the book to the buyer) passes 137 (Reraise), 108 (Regen), 109 (Refresh), 43 (Protect), 48 (Shell) and 122 (Teleport-Holla's, Repatriation), the same numbers as LandSandBoat's `spell_list.animation`. None of them is an item's `item_usable.animation` (retail DATs and the LSB database, 2026-12-11).
- 0xAD sub 0 runs ([#953](https://github.com/GordianXI/GordianXI/issues/953), 2026-12-13, `EventVm.ExecItemTask`): the first actor plays item use effect `resource` on the second, as an S2C 0x03A magic scheduler of type 1 (`IEventVmHost.StartItemTask` -> `SchedulerPlayback.PlayMagic`: presentation file 4912 + n, the run an item finish plays, [#1088](https://github.com/GordianXI/GordianXI/issues/1088), [entities-and-animation.md](../world/entities-and-animation.md#action-presentations-132)). An actor not in the zone skips it; the event does not wait. The field manuals and grounds tomes name the book (`0x7FFFFFF8`) first and the buyer (`0x7FFFFFF0`) second: West Ronfaure's field manual (0x010642DD / DE) plays 25 (`up_dex`) for its four foods (LandSandBoat options 117-165); King Ranperre's Tomb's grounds tome (0x010BE23B / 3C) 25 for four foods, 27 (`up_mnd`) and 29 (`up_vit`) for Dried Agaricus and Instant Rice, and 76 (`all_good`, the EXP rings' effect, generators from the book to the buyer) on the branch before the foods, Circumspection (matched by elimination). Subs 1-9 call other actor functions with the same operands, and what their resources point at is not known: stepped (reported as skipped). A sub with the high nibble set does nothing, as in retail. Tests: `EventSchedulerTests.ItemScheduler_0xADSub0_*`, `EventMagicTaskTests.StartItemTask_*`.
- **Beyond XiEvents:** XiEvents does not name 0xAD sub 0's call; the resource is the item's `item_usable.animation` (LandSandBoat), read from those events against the retail effect files' textures (2026-12-12).
- 0xC4 is stepped. Census of the operands (every zone, linear walk, 2026-12-11): 0xAD sub 0 (918 of its uses with resource 25, then 76, 29, 27) and sub 2 (316, 91, 205...); 0xC4 sub 2 (2166, 48, 1504, 1808...), sub 1 (resource 0) and sub 0 (84). Subs with the high nibble set are table data. What 0xC4's kinds and 0xAD sub 2 play is not known.
- **Differs from XiEvents:** XiEvents gives 0xC4 as 11 bytes, but its own pseudo code steps 12 (the 0x73 helper with one extra byte), and it reads 0xC4's first actor at +3, inside the resource operand. The corpus walk confirms 12 ([events/vm.md](vm.md), 2026-09-28), and xi-tools `docs/events/typed_opcodes.md` lays it out as sub, resource, actor, actor. GordianXI uses 12. xi-tools `docs/events/opcodes.md` still says 11.

### 0x75 `CodeLOADROOM`

- Layout: `75 00 room:work` (4), `75 01` (2), `75 02` (2). Every sub yields while the zone is still reading room data. Sub 0 opens the indoor room without telling the server, sub 1 passes, sub 2 sends the player's sub-region (C2S 0x0F2) and retries until it is queued (XiEvents OpCodes/0x0075).
- GordianXI (#117): sub 0 records the room as `WorldState.SubMap.IndoorRoom` (`IEventVmHost.OpenIndoorRoom`) for the renderer of building interiors ([#68](https://github.com/GordianXI/GordianXI/issues/68)), which draws that interior and hides its plug wherever the player stands until the event ends (`SubAreaTracker`, [#233](https://github.com/GordianXI/GordianXI/issues/233), 2026-11-20: Windurst Woods' event 588 opens interior 423, Apururu's house, file 523, for its first scene while the player stands in the street); sub 2 sends C2S 0x0F2 state 2 through `LifecyclePacketModule.SendSubMapChangeAsync` and stores the number as the sub-map. Nothing reads room data yet, so `IsReadingRoomData` never makes a sub wait. A sub other than 0-2, where retail stalls, is stepped over with a diagnostic.
- Where `75 02` runs (2026-10-10 scan, every zone): Port Bastok (236) event 322, Norg (252) events 209 / 210, Lower Jeuno (245) events 99 / 100 and 10057-10070, the room a block constant (operand `0x80nn`), and 17 events in Heavens Tower (242). Port Jeuno (246) has none: its airship doors (event 54 of the Arrivals Entrance, 0x010F6053) walk the player with 0x1F in the player's block instead.
- **Beyond XiEvents:** XiEvents' sub 2 moves the program position back 6 bytes before it reads its operand, and moves forward 8 once the packet is queued. Every one of the 33 retail `75 02` sites (2026-10-01, all zones) follows `75 00 room 75 01`, so sub 2 reuses the room operand of the `75 00` six bytes earlier and is 2 bytes long.

### 0x77, 0x78, 0xC9

- Layout: `77 hour:work weather:work`; `78`; `C9`. 0x77 stops the game clock and sets the hour (minute 0) unless the hour is 255, and sets the weather unless it is 255. 0x78 restarts the clock if an event stopped it and always resets the weather; 0xC9 restarts the clock only (XiEvents OpCodes/0x0077, 0x0078, 0x00C9).
- GordianXI: 0x77 calls `IEventVmHost.LockEnvironment` (`WorldState.LockTimeOfDay`, read by the sky and lighting) and 0x78 `UnlockEnvironment`; the event's end releases both. 0xC9 is stepped. Used by the Windurst intros to hold the clock at midnight ([events/vm.md](vm.md)).

### 0x79

- Layout: `79 sub actor:u32 ...`.

| Sub | Bytes | Events | Meaning (XiEvents OpCodes/0x0079) | GordianXI |
|---|---|---|---|---|
| 0x00 | 10 | 3,860 | `actor target:u32`: lookatone with speech frame 6 | runs (`IEventVmHost.SetEntityLook`); the head aims at the target's reference 6 |
| 0x01 | 12 | 7 | `actor target:u32 frame:work`: lookatone with that speech frame | runs; the head aims at the target's reference of that index ([#555](https://github.com/GordianXI/GordianXI/issues/555)) |
| 0x02 | 10 | 143 | `actor x:work y:work`: look mode 2 with a fixed look axis | runs, provisional (`SetEntityLookAxis`) |

- **Beyond XiEvents:** the speech frame, which XiEvents only stores (`NpcSpeechFrame`), is the index of the target's skeleton reference the looker's head aims at; the mouth does not use it. Retail client against LandSandBoat, Rabao event 155 (NPC 0x010F7060 looking at a Hume male player), the value overwritten at the event's menu close-up (2026-11-28, [#555](https://github.com/GordianXI/GordianXI/issues/555)): 6 aims at the point in front of the face, 10 / 11 at the hands, 8 at a foot, 0 at the root, 2 above the head, 25 at the ground in front; 65535 (-1) while the look is set broke the NPC's pose. Every retail sub 1 passes 10 (9 sites in 7 events); four of them are self-looks (the player at their own hand in Northern San d'Oria 37, Midras in Western Adoulin 5087), which GordianXI keeps.
- Evidence: the head turns in-game (2026-10-01); the sub 2 axis is read as a turn and a tilt from a 2026-10-02 scan of zones 0-299 and the maintainer's Port Jeuno recording ([#188](https://github.com/GordianXI/GordianXI/issues/188), [world/entities-and-animation.md](../world/entities-and-animation.md)).
- An unknown sub has no length and retail does not advance on it. `EventVm` reports it through `OnSkippedOpcode` and ends the request at once ([#201](https://github.com/GordianXI/GordianXI/issues/201)); before, it added 0 and spun until the 2,000,000-step guard ended the request.

### 0x7A

- Layout: `7A 00 actor:u32` (6) clears every request stack of the actor's VM; `7A 01 actor:u32 slot` (7) clears the stack running that slot; `7A 02 actor:u32` (6) makes this VM act on the actor's event data (yields until it can); `7A 03` (2) goes back to its own; `7A 04 ? actor:u32 slot` (8) copies a request onto the actor; `7A 05 actor:u32` (6) undoes 0x04 (XiEvents OpCodes/0x007A).
- Census subs: 0x00 3,149 uses in 533 events, 0x02 22, 0x03 4, 0x04 23, 0x05 13 events.
- Stepped. With request stacks per entity now in `EventVm`, sub 0 / 1 would map onto freeing stacks of another VM in the scene; not done.

### 0x7B

- Layout: `7B actor:u32`. Clears the actor's look mode and sets its speech frame to -1 (XiEvents OpCodes/0x007B). GordianXI: `SetEntityLook(actor, none, -1)`, which also ends a 0x79 sub 2 axis hold. Tested in-game (2026-10-02): the head lets go at the script's 0x7B, as in retail ([world/entities-and-animation.md](../world/entities-and-animation.md)).

### 0x7E `CodeCHOCOBO`

- Layout: `7E sub actor:u32 ...`; subs 0 / 1 / 2 / 4 / 5 / 8 = 6, 3 = 16, 6 = 18, 7 = 8 (XiEvents OpCodes/0x007E; confirmed by the corpus walk, [events/vm.md](vm.md)).
- Census: 0x05 296 events, 0x04 215, 0x06 174, 0x03 41, 0x02 36, 0x01 30, 0x07 6, 0x00 3, 0x08 1.
- Retail runs it only on an actor whose model is ready, and then yields a frame on every sub; any other actor is passed over. Subs 1, 3 and 6 set the actor's `StatusEvent` to 5 (a chocobo), 7 to 85 with `MountId` = the work value at +6 plus 1, and 0, 5 and 8 back to 0 (8 also clears `MountId`). Sub 2 waits until the actor's mount attachment is ready. Subs 3 and 6 also write the chocobo's colour (the work value at +6, + 32 as in 0xB6 sub 0x0D) and four or five more work values into its `CustomProperties` (XiEvents OpCodes/0x007E).
- GordianXI ([#1034](https://github.com/GordianXI/GordianXI/issues/1034)): `EventVm.ExecChocobo` gives the mount to `IEventVmHost.SetEntityMount`, which holds it on the entity as `WorldEntity.EventMount` until the event ends. The entity is drawn on `WorldEntity.DrawnMount` (the event's mount, else the server's), through the same mount path as the server's status (`MountTransitions`, `EntityRenderer.PrepareMount`, [world/entities-and-animation.md](../world/entities-and-animation.md#mounts-and-chocobos-87)); its speed and mounted commands still follow the server's `Mount`. Sub 1 is a plain yellow chocobo, sub 7 the mount of that id; subs 0, 5 and 8 drop the event's mount, so the server's (or none) is drawn again. Sub 2 passes after its frame: GordianXI loads the mount when it first draws it. Subs 3 and 6 are stepped: which work value is which part (head, feet, tail, armour) is not known. Sub 4 does nothing, as in retail. Retail's render-flag changes (`AlterRenderFlags0` 1 / 2) and its `Render.Flags0` bit 2 guard are not modelled.
- *Rental ride:* Southern San d'Oria event 599 (Camereine): the stable keeper hides the stable's chocobo (0x4E) and runs `7E 01 player`, `7E 02 player` at 1.67 s; the player then moves out at 2.7 and 8 yalms/s on the chocobo until the fade.
- **Beyond XiEvents:** sub 4, the second most used, has no case of its own in XiEvents' pseudo code: it sets nothing and steps 6. Sub 2 does not advance until the actor's attachment call reports done, so in retail it is a wait.

### 0x7F `CodeQUERYWAIT2`

- Layout: `7F`. GordianXI: `EventVm.ExecQueryWait(endOnCancel: false)`. The choice goes to zone work value 0 as option - 1; a cancel stores 255 and the event goes on, where 0x25 stores 254 and ends it. With no query open it steps over and yields (XiEvents OpCodes/0x007F).

### 0x80 `CodeLOADWAIT`

- Layout: `80 actor:u32`. Retail yields until the actor's model is ready and its resource list has loaded; an actor that is absent, not yet created, or of types 3-5 passes (XiEvents OpCodes/0x0080).
- GordianXI passes at once: motions load when they are asked for ([events/vm.md](vm.md)).
- **Beyond the census:** about 8,300 of the 37,175 0x80 uses are 0x9D table data walked as code (the high byte of an immediate key). About 6,900 events use it outside such runs (2026-10-01 scan).

### 0x81

- Layout: `81 on actor:u32`. Sets the actor model's blink flag from the byte at +1 (XiEvents OpCodes/0x0081).
- Retail: any non-zero byte turns the blink on, zero off; an actor without a ready model is passed over. GordianXI keeps the switch as `EventRenderFlags.NoBlink` on the entity (`IEventVmHost.SetEntityRenderFlag`, held until the entity arrives), and `EntityRenderer` then starts no new blink (`FaceMotion`, [world/entities-and-animation.md](../world/entities-and-animation.md)). The flag is cleared when the event ends ([#198](https://github.com/GordianXI/GordianXI/issues/198)).
- **Beyond XiEvents:** census of the operand byte (2026-10-03): 0 in 3,146 uses, 1 in 1,873, other values in about 30 uses (table data walked as code). Scripts turn the blink off around a facial gesture and on again after it: 78% of the events that use 0x81 also play a 0x5B gesture (5% of all events), and the short talk events show the pattern whole, e.g. Ahkk Jharcham (Aht Urhgan Whitegate, event 10: `81 00 self`, 0x5B `kisi`, a line, 0x53, `81 01 self`) and Cacaroon (event 3036, the same with 0x7C 00 / 01 beside each 0x81). The gesture's own clip moves the eyes, and a random blink on top would fight it (*inference*). Some actors turn it off in one event and on in a later one (Port Jeuno actor 0x010F3038: events 18 off, 21 on, 22 off, 23 on), so retail may keep the switch past an event's end; the talk events restore it themselves, and GordianXI also clears it at the end, so an NPC never stays without a blink. Open: [#217](https://github.com/GordianXI/GordianXI/issues/217).
- **Differs from xi-tools:** xi-tools `docs/events/opcodes.md` reads it as a value in the actor's warp data and calls that unverified; XiEvents' pseudo code writes the model's blink flag.

### 0x82

- Layout: `82 rect:u32 else:u16`. Looks up a range rectangle of the zone map by id and tests the event entity's position; inside goes on (+7), outside jumps to `else` (XiEvents OpCodes/0x0082).
- GordianXI always takes the outside branch: the zone's range rectangles are not loaded.

### 0x83

- Layout: `83 dest:work`. Stores retail's game time value (XiEvents OpCodes/0x0083). GordianXI stores `IEventVmHost.GameTime`, which `EventDialogController` gives as Unix seconds. Whether retail's value uses the same epoch has not been checked; 0xAA turns this value into a Vana'diel date, so a wrong epoch would show as a wrong date.

### 0x87, 0x88

- Layout: `87 sub`, `88 sub`. Subs 0 and 2 queue C2S 0x01B (world pass) with a mode (0x87: 0 / 2, 0x88: 1 / 3) and yield; sub 1 yields until the server's answer clears the wait flag (XiEvents OpCodes/0x0087, 0x0088).
- Stepped. Most census hits are table data (25 of 37 and 20 of 32 uses); about 3 events use each as code.

### 0x8B

- Layouts: `89 map:work` (3) opens a zone's map on its first map; `C8 map:work number:work flag:work` (7) on one of its maps; `8B map:work index:work x:work z:work name:16` (25) marks it; `8A` (1) closes it (XiEvents OpCodes/0x0089, 0x00C8, 0x008B, 0x008A). The map is a zone id; x and z are world coordinates in thousandths (z north); the name's `_` are spaces.
- Retail registers an 0x8B marker without showing it when no event map is open (OpenMap2 mode 4, no ShowMark); GordianXI drops it then (logged at Debug).
- Census (2026-10-29): the intros of Southern San d'Oria (503, player actor), Northern San d'Oria (535), Port San d'Oria (500), Bastok Mines (1), Bastok Markets (7) and Port Bastok (1) run `C8 zone 0 1`, `8B zone 0 x z <guide>`, a line, then `8A`: S. San d'Oria marks Ailevia at (-10.264, -0.363), N. San d'Oria Matildie, Port San d'Oria Teilsa, Bastok Mines Arva, Bastok Markets Reet, Port Bastok Dulsie (`MultiEntityEventTests.SouthernSandoriaIntro_ShowsTheGuideOnTheMap`). The Windurst intros have none. Event 3520 in S. San d'Oria runs `89` / `8B` / `8A` once per shop NPC.
- GordianXI: `EventMapState` (open map, its markers), shown by `StockUiEventMapWindow` centred on the last marker ([ui/stock-ui.md](../ui/stock-ui.md#event-map-168)). 0xC8's third value is not used (1 in every intro).

### 0x8C

- Layout (operands are 16-bit work values, XiEvents OpCodes/0x008C): `8C 00 skill level param0` (8 bytes) sends C2S 0x058 mode 1; `8C 01` (2) waits for the answer; `8C 02 skill level rank first last` (12) mode 2 (`Param4` the rank, `Param1` / `Param2` the page's first and last index: 0 / 16, then 16 / 32...); `8C 03` / `8C 04 skill level rank index` (10) modes 3 / 4 (`Param4`, `Param3`); `8C 05 param1 skill level param4 param3 param0` (14) mode 5, which does not wait. Subs 0 and 2-4 set retail's `RecRecipeFlag`, which S2C 0x031 (`RecvRecipe`) clears; every sub yields a frame. Packet fields: XiPackets `world/client/0x0058`, `world/server/0x0031`.
- GordianXI (`EventVm.ExecRecipe`, [#405](https://github.com/GordianXI/GordianXI/issues/405), 2026-10-24): the host sends the request (`IEventVmHost.SendRecipeRequest` → `CraftingPacketModule.RequestRecipeAsync`) and holds sub 1 while the answer is pending; `EventDialogController` writes the S2C 0x031 answer into the work zone on the event thread before the scene ticks (`EventWorkZone.ApplyRecipe` / `ApplyRecipeList`). With no answer in 5 s (`RecipeAnswerTimeout`: LandSandBoat drops skill 0, the Fishermen's Guild's) the event goes on with an empty one, where retail would wait for ever.
- Where the answer lands, read from the scripts (zone 48 event 222, Southern San d'Oria 650 / 651 and the other guild and image support NPCs): a recipe (kinds 1 / 3) in zone work 0x40 product, 0x41-0x43 sub-craft skills, 0x44 crystal, 0x45-0x4C the eight ingredients, 0x4D-0x54 their counts, 0x55 the key item (the scripts pick "Necessary key item" on 0x55 and print ingredients from 0x45, counts from 0x4D); a list page (kind 2) in message parameters 0-15 (zone work 2-9, then 1700 slots 0-7) and the next page's first item in 1700 slot 8. The list query hides each empty slot and "View more recipes." (option 17) when slot 8 is 0; that option asks for the next 16, a recipe asks for its materials by `first + choice - 1`. **Beyond XiEvents / XiPackets:** the work layout, and that the client moves the packet's key item (its sixth value) to the end, are inferred from the scripts, not read from `RecvRecipe`.
- Corpus: sub 0 in 30 events, 1 in 53, 2 and 3 in 31, 4 and 5 in 3 (the Campaign Ops adjutants); the guild NPCs of the starter cities (Southern San d'Oria 648-652, Northern San d'Oria 621-630, Bastok Mines / Markets, Metalworks, Windurst Waters / Woods), zone 48 and zone 50.

### 0x90

- Layout: `90`. Sets the event hide flag (`Render.Flags0` bit 17, as 0x22 01) and `Render.Flags1` bit 12 of the event's own entity (XiEvents OpCodes/0x0090). Bit 12 makes retail's InitEvent2 ask the server for the entity again (C2S 0x016).
- GordianXI hides the entity (`IEventVmHost.SetEntityHidden`, `WorldEntity.IsEventHidden`) and does not keep bit 12: `EventDialogController` asks for missing participants itself ([#198](https://github.com/GordianXI/GordianXI/issues/198)).
- **Beyond the census:** 17 of the 23 events are one shared script: event 65 of an actor block in zones 48, 50, 80, 87, 94 and 230-241 runs `20 90 4E` at offset 3212 (control lock, hide itself, then 0x4E on an actor). The other uses in zones 222 and 241 sit among `80` table bytes.

### 0x93

- Layout: `93 item:work` (XiEvents OpCodes/0x0093). A non-zero item opens the item information window on it; 0 closes the window and clears it. Does not yield.
- GordianXI: `EventVm` calls `IEventVmHost.ShowItemInfo`, and `EventDialogController` opens `StockUiMenuController.EventItemWindow`, the `iteminfo` window describing the item, outside the menu stack (it never takes the cursor). The HUD draws it above the open query, else on the log's top edge (Window 2's with Vertical, #1257) at its left; the event's end closes it ([ui/stock-ui.md](../ui/stock-ui.md#dialog-text-chunk-6)).
- **Checked against retail** (local LSB, 2026-12-10, Southern San d'Oria, Rolandienne's Sparks exchange, `!cs 995 0 100000 0 0 0 100000`): after a row is picked the script runs 0x93 on the item before "Are you sure you want to expend 10 sparks of eminence on this?", and retail shows the Scroll of Instant Warp's window over the log there; it runs 0x93 with 0 before "Make the exchange?", whose Yes / No has no window. The window over the list while a row is highlighted is not 0x93's: the menu describes its own item rows ([#1033](https://github.com/GordianXI/GordianXI/issues/1033)). **Beyond XiEvents:** that use (XiEvents guesses at crafting results).

### 0x94

- Layout: `94 on actor:u32`. Sets `Render.Flags3` bit 17 of the actor from bit 0 of the byte at +1 (XiEvents OpCodes/0x0094).
- GordianXI keeps the bit as `EventRenderFlags.Flags3Bit17` on the entity until the event ends; nothing reads it ([#198](https://github.com/GordianXI/GordianXI/issues/198)).
- **Retail check (2026-10-17, `Deraquien.mp4`, #217):** Deraquien (Southern San d'Oria event 18) showed no visible difference from Coderiant and Glenne: all three keep their plate, turn to the player and return to idle; shadow and cursor look the same. Coderiant's talk is event 583 (LandSandBoat `Southern_San_dOria/DefaultActions.lua`) and runs no 0x94; Glenne has no event (checked 2026-11-18 by running both events headlessly), so the capture is a valid control: setting the bit changes nothing visible in a talk event. *Inference:* no visible effect in a plain talk event; it probably matters only in staged cutscenes or changes state the screen does not show. Stays stored and unread.
- **Beyond XiEvents:** census (2026-10-03): 14,815 uses set it and 140 clear it; 2,233 of the sets name the player. Most scripts set it next to 0x92 at the event's start (Port Jeuno 324 on every actor it places). It is not the name plate (the player's plate stays in 324's retail recording). The events that use it are the staged cutscenes: the opcodes most over-represented beside it are the cutscene ones (0xBA placements, 0x52 scheduler ends, 0x77 / 0x78 clock lock, 0x9A), each about 10-16 times their rate in all events, with no single opcode that would point at an effect. A plain talk event uses it too: Deraquien (Southern San d'Oria, event 18, LandSandBoat's `onTrigger`) starts `94 01 self`, then turns to the player and plays the `sl00` / `tlk0` motion packages around two lines that wait for Enter. It is not the talking mouth: the mouth follows each line's length whether the bit is set or not (in-game comparison, 2026-10-03; [world/entities-and-animation.md](../world/entities-and-animation.md)). What it changes is open. Open: [#217](https://github.com/GordianXI/GordianXI/issues/217).

### 0x99

- Layout: `99 actor:u32`. Retail moves past the opcode first and only then yields while the actor plays an animation, so it waits one frame at most (XiEvents OpCodes/0x0099). GordianXI does the same (`EventScene.IsEntityActing`).
- **Beyond XiEvents:** the description says it yields while the animation plays; the code it gives does not wait for the end.

### 0x9B

- Layout: `9B`. Unlike 0x99 it does wait: it stays on the opcode while the event's own entity plays an animation (XiEvents OpCodes/0x009B).
- Stepped, so the script goes on before the action ends (130 events). It could reuse 0x99's `IsEntityActing` test.

### 0x9C

- Layout: `9C dest:work`. Retail maps its language setting to 1 Japanese, 2 English, 3 French, 4 German, and the current client reports French and German as English (XiEvents OpCodes/0x009C). GordianXI stores 2.

<a id="0x9d"></a>
### 0x9D

- Tables are runs of 16-bit work references in the byte code, mostly immediate keys (`NN 80`). Layouts as GordianXI reads them (`EventVm.ExecTable`):

| Sub | Bytes | Events | Layout and meaning (XiEvents OpCodes/0x009D) | GordianXI |
|---|---|---|---|---|
| 0x00 | 8 | 1,630 | `table:u16 dest:work index:work`: dest = entry | runs |
| 0x01 | 8 | 6 | Copy a 16-byte string from the table into a work string | stepped ([#1450](https://github.com/GordianXI/GordianXI/issues/1450)) |
| 0x02 | 6 | 37 | `table:u16 slot:work`: share the table in zone pointer slot 0-63 | runs |
| 0x03 | 8 | 107 | `slot:work dest:work index:work`: read through a shared slot | runs |
| 0x04 | 8 | 0 | String read through a shared slot | stepped |
| 0x05 | 8 | 806 | `table:u16 value:work index:work`: write value through the entry | runs |
| 0x06 | 8 | 0 | String write through a table | stepped |
| 0x07 | 6 | 5 | `table:u16 index:work`: call the entry's offset (pushes the return like 0x1A) | runs |
| 0x08 | 23 | 10 | Compare a work string with an inline 16-byte string, branch | stepped (falls through; [#1450](https://github.com/GordianXI/GordianXI/issues/1450)) |
| 0x09 | 9 | 0 | Compare two work strings, branch | stepped (falls through) |
| 0x0A | 10 | 119 | 0x00 with a bound: an index at or past a non-zero bound reads entry 0 | runs |
| 0x0B | 10 | 0 | 0x01 with a bound | stepped |
| 0x0C | 8 | 4 | 0x02 with a bound | runs |
| 0x0D | 10 | 13 | 0x03 with a bound | runs |
| 0x0E | 10 | 0 | 0x04 with a bound | stepped |
| 0x0F | 10 | 50 | 0x05 with a bound | runs |
| 0x10 | 10 | 0 | 0x06 with a bound | stepped |

- Evidence: the home point script writes its zone lists through these tables and reads them back for the query (checked against the maintainer's recording and capture, 2026-09-28, `EventDialogController` message parameters).
- **Differs from XiEvents:** read literally, XiEvents' sub 0x0D reads only when the shared slot is empty, which cannot work; GordianXI reads when the slot holds a table. XiEvents' sub 0x00 also applies a bound read at +8, past its own 8 bytes; GordianXI applies bounds only to the 10-byte subs. Its 0x0C / 0x0D / 0x0E failure paths step 6 / 8 / 8 bytes, not their full length; GordianXI always steps the full length.
- **Census caveat (beyond the census):** a table can sit after a `00` or `1B` inside an event's offset range, and the length walk then reads it as code: every `NN 80` key counts as opcode NN. Examples from a 2026-10-01 scan: zone 4 `1B A6 80 A7 80 A8 80 ...`, zone 256 `... C9 80 CA 80 CB 80 CC 80 ...`. All the census hits of 0x6D, 0xB2, 0xCB and 0xD7, 202 of 205 of 0xA6, most of 0x87 / 0x88 / 0x91 / 0x98, and every "sub 0x80" key are such data. The census rows are therefore not strict lower bounds for opcodes that look like table bytes.

### 0x9F `CodeLOADEVENTSCHEDULER2` and the other scene task families

- Layout as 0x45 / 0x55 / 0x52: start `op resource:work actor:u32 target:u32 routine:u32 value:work` (17); wait and stop `op resource:work actor:u32 target:u32 routine:u32` (15). Only the file base changes, and only 0x45's base 30704 gets the 300 / 600 remapping (XiEvents OpCodes/0x0045 and the variants).

| Start | Wait | Stop | File base | Events (start) |
|---|---|---|---|---|
| 0x62 | 0xA0 | none (0xA1 stops 0x45 tasks) | 5012 | 1,701 |
| 0x9F | 0xA2 | 0xA3 | 51183 | 1,883 |
| 0xBB | 0xBC | 0xBD | 56685 | 478 |
| 0xC5 | 0xC6 | 0xC7 | 67355 | 708 |
| 0xCD | 0xCE | 0xCF | 70435 | 1,039 |
| 0xD0 | 0xD1 | 0xD2 | 70691 | 453 |
| 0xD5 | 0xD6 | 0xD7 | 102449 | 73 |
| 0x7D (player only, tag `main`; runs, [#1032](https://github.com/GordianXI/GordianXI/issues/1032)) | | | 5112 | 57 |

- Every family runs (#192, [#199](https://github.com/GordianXI/GordianXI/issues/199)): `EventSceneResource.GetBandBase` gives the base per opcode. 0xA1 runs as 0x52 (below). 0x9F / 0xA2 / 0xA3 run as `EventScene` tasks on file `51183 + p` (`EventVm.ExecStartTask` / `ExecWaitTask` / `ExecEndTask` with `EventSceneResource.GetSecondFileId`, [#192](https://github.com/GordianXI/GordianXI/issues/192)): in Port Jeuno event 324 they carry the eyelid opening (51402) and the flash in the sky (51327). Their routines' effect commands are played as described in [vm.md](vm.md#cutscene-schedulers). In the same scene 0xCD starts `s002` of file 70443 (`p` 8) on the player at 15.6 s, the sparkles floating in front of the camera, and `kil2` ends them at 48.4 s.
- 0xA1: XiEvents gives it the base 30704 (0x52's), and the 30704 check in the shared helper then applies the 300 / 600 remapping, so it is a copy of 0x52 although it sits in the 0x62 family's stop place (0xA0 uses 5012). GordianXI follows XiEvents. 0xA1 never occurs in the retail scripts, so the reading cannot be checked against a scene, and the 0x62 tasks have no stop opcode.

### 0xA6

- Layout: `A6 00` (2) queues C2S 0x0EB and yields; `A6 01` (2) yields until the S2C 0x10E answer clears the flag; `A6 02 dest:work` (4) stores the sub-map number (XiEvents OpCodes/0x00A6; the packet pairing is also in xi-tools `docs/reference/ps2_decomp_crosscheck.md`).
- Real use: subs 0, 1 and 2 once each, in one event (2026-10-01 scan; XiPackets 0x010E names it: Windurst mission 9-2's last cutscene, Heavens Tower to Windurst Walls, answered with 0). The other 202 census events are table data (see 0x9D). The event is Windurst Walls (zone 239) event 443, in NPC block 0x010EF064 (and 60 other blocks; LSB's Kalupa-Tawalupa.lua notes it as "CS 443, Long Star Sybil CS"); `A6 00 A6 01 A6 02 dest` sits at offset 1708, followed by `75 00 dest 75 01`, which opens the indoor room the server's number names (2026-10-10 scan, every zone). `!cs 443` in Windurst Walls plays it on LSB.
- GordianXI (#117): runs. Sub 0 sends C2S 0x0EB (`LifecyclePacketModule.RequestSubMapNumberAsync`) and marks `WorldState.SubMap.RequestPending`; sub 1 waits until S2C 0x10E clears it; sub 2 stores `WorldState.SubMap.SubMapNumber`. Every sub yields a frame, as retail's set RetFlag. LSB answers C2S 0x0EB only while an event holds the character, which is the case here.

### 0xAB

- Layout: `AB sub` (2), except 0x11 and 0x14-0x18 `AB sub value:work` (4) and 0x1B / 0x1C `AB sub actor:u32` (6). Subs 0x01-0x0E and 0x12-0x13 set or clear one render-flag bit of the event entity; 0x04 waits until the entity is in an event state or idle; 0x09 / 0x0A and 0x0F / 0x10 toggle client-wide flags; 0x11 stores a value that respawns every entity when it is not -1; 0x19 / 0x1A set `Render.Flags7` bit 19 of the event entity, 0x1B / 0x1C of an actor (XiEvents OpCodes/0x00AB).
- Census: 0x11 1,080 events, 0x0A 635, 0x09 396, 0x03 337, 0x04 301, other subs 63 or fewer, 0x1B 3.
- Partial ([#198](https://github.com/GordianXI/GordianXI/issues/198)): the entity sub-cases (0x01-0x08, 0x0B-0x0E, 0x12, 0x13, 0x19-0x1C) set or clear their bit in `WorldEntity.EventRenderFlags` (`EventVm.ExecRenderFlags`), cleared when the event ends; nothing reads them yet. Sub 4 first waits while the event's own entity plays an event action (`EventScene.IsEntityActing`, as 0x99), then clears its bit; retail also goes on at once when the entity is in an event status, which GordianXI does not model. The client-wide subs (0x09 / 0x0A, 0x0F / 0x10), the respawn value 0x11 and the helpers 0x14-0x18 are stepped without a diagnostic; any other sub is logged and ends the request (retail stalls on it). Open: [#217](https://github.com/GordianXI/GordianXI/issues/217).
- `EventOpcodeTable` has every XiEvents length (0x13 = 2, 0x14-0x18 = 4, 0x19 / 0x1A = 2, 0x1B / 0x1C = 6, added in [#198](https://github.com/GordianXI/GordianXI/issues/198)); before, the three events that use 0x1B ended at that opcode.

### 0xB0

- Layout: `B0 sub speaker:u32 listener:u32 msg:work`. With sub 0, retail prints the line with the first actor's name and ties the mouth to the second actor; any other sub does nothing and does not advance (XiEvents OpCodes/0x00B0).
- GordianXI prints it as the first actor's line (`EventSpeaker.Entity`), plays that actor's mouth clip, and ignores the sub byte and the listener.
- **Differs from XiEvents:** XiEvents sets the speaking mouth index to the second actor. If that holds, the mouth GordianXI moves for 0xB0 lines is the wrong one. Not checked against a recording.

### 0xB2

- Layout per XiEvents' pseudo code: sub 0 waits a number of frames from a work value (4 bytes); sub 1 asks to open the delivery box and yields (2 bytes).
- `EventOpcodeTable` follows XiEvents' code: 0 = 4, 1 = 2 (the two were swapped until [#201](https://github.com/GordianXI/GordianXI/issues/201)). No real use exists in the retail scripts (the one census hit is table data), so it changes nothing today. Stepped.

### 0xB4

- Layout: `B4 sub ...`, lengths per XiEvents OpCodes/0x00B4 (all in `EventOpcodeTable`). Every case yields once. Main subs by use: 0x00 (1,062 events) copies the 16-byte inline string at +4 into the work string at +2; 0x13 (237) does the same with `@` turned into spaces; 0x01 (106) copies one of four strings S2C 0x05D sent; 0x14 / 0x15 (87 / 83) update or test the map window; 0x04 (45) copies a work string into the event and world pass buffers; 0x06 (42) presses the open query's selection.
- **The string copies run** ([#1042](https://github.com/GordianXI/GordianXI/issues/1042), `EventVm.ExecWorkStringCopy`): sub 0x00 (`B4 00 dest:work text:16`) copies its own 16 bytes into the work string at `dest`, sub 0x13 the same with every `@` made a space, sub 0x01 (`B4 01 dest:work index:work`) event string `index` (0-3, any other reads 0; the S2C 0x033 / 0x05D strings). Each keeps 15 characters and a NUL and yields a frame. A work string is not a separate store: it is the 16 bytes of the four work values from `dest` on (XiEvents' `getworkstrofs` / `setworkstrofs`), so `B4 01 3F 10` fills zone values 0x3F-0x42. Retail's limits are kept: a string is written only from locals 0-63, zone values 0-79, memorized values 0-47 and 1700 values 0-15, and read from the full arrays. 0x9D's string copies and compares (subs 0x01, 0x08, 0x09) are still stepped, and so is sub 0x04, which copies a work string into the world pass buffer ([events/vm.md](vm.md), Not done).
- **The event timer and the query press run** ([#1035](https://github.com/GordianXI/GordianXI/issues/1035), `EventVm.ExecEventTimer`): sub 0x0A (`B4 0A count:work`) opens the event timer window (`eventtim`) counting down from the count unless it is open; sub 0x0B (`B4 0B`) closes it; sub 0x0C (`B4 0C dest:work`) stores the frames left, 0 with no window; sub 0x06 (`B4 06 flag`, an immediate byte) with flag 0 answers the open query with the option under its cursor, as Confirm would but with no sound; flags 1 and 2 only set the query window's flag (XiEvents), which GordianXI does not keep. Each yields a frame. `EventDialogController` counts the timer down at 60 frames a second; the HUD draws it ([ui/stock-ui.md](../ui/stock-ui.md#event-timer-window-1035)). The other subs (the cast bar 0x07-0x09 included) are still stepped.
- **Checked against retail** (local LSB, 2026-12-10, Port Windurst, Ohruru's Rune Fencer quiz, `!cs 889`): the quiz runs the timer from a helper entity (0x010F00F8) that the main script starts beside each question: `B4 0A` with 600, then `B4 0C` into a work value every 5 frames while it is above 0, then `B4 0B`, a flag cleared and `B4 06 00`; answering in time starts the helper's other entry, which sets the flag and runs `B4 06 01`. The script reads the flag after its query wait and says "Time's up!" / "You snooze, you lose-lose-lose." when it was cleared. Retail closed the window and the query together 10 s after the window opened, and played no confirm sound (se2 not found, r 0.12); GordianXI now does the same (the timer closed 10.17 s after it opened, "Time's up!" followed). **Beyond XiEvents:** the count's unit (frames, 60 a second: 600 is the quiz's "full ten seconds") and what sub 0x06's flag 0 does to the query.

### 0xB6

- Layout: `B6 sub ...`; subs 0x00-0x0A, 0x0C, 0x0F, 0x11 = 4, 0x10 / 0x12 / 0x13 = 2, 0x0B = 20, 0x0D = 14, 0x0E = 16, 0x14 / 0x15 = 6 (XiEvents OpCodes/0x00B6). Every case yields once.
- Main subs by use: 0x00 (4,066 events, hair), 0x0B (3,292, race and every gear slot from nine work values), 0x0F (776, model size = value / 100), 0x0A (203, ranged slot), 0x0E (112) and 0x0D (40) (race + 32 and a reduced slot set, other slots cleared), 0x11 (76).
- Every sub-case acts on the event's own entity (retail `EntityTargetIndex[1]`) but 0x14 / 0x15, which name an actor.
- GordianXI ([#704](https://github.com/GordianXI/GordianXI/issues/704)): `EventVm.ExecLook` runs subs 0x00-0x0B (0x01 race, 0x00 / 0x02 hair, 0x03-0x0A head to ranged, 0x0B race and hair to sub), 0x0D / 0x0E (a chocobo, below) and 0x0F (model size), and yields once for every sub, as retail. The look goes to `WorldEntity.EventAppearance` (`EventAppearanceChange.ApplyTo`, held until the entity arrives) and is drawn in place of the server's (`WorldEntity.DrawnAppearance`) until the event ends; the server's look, which its packets keep updating meanwhile, comes back then. Retail writes the entity's own look and restores nothing that XiEvents shows; restoring it is the maintainer's choice (2026-11-29). The script gives bare model ids; GordianXI's grap table carries the slot number in each id's top nibble (hands 8 is 0x3008). 0x0F sets `WorldEntity.EventModelScale`, which `EntityDrawScale` draws in place of the entity's own scale. Subs 0x0C, 0x10 (waits on the player's `Render.Flags0` bit 9), 0x11 and 0x12-0x15 (`Render.Flags2` bit 4) are stepped over.
- Subs 0x0D / 0x0E ([#716](https://github.com/GordianXI/GordianXI/issues/716)): `B6 0D flag colour body head feet hands`, 0x0E with `legs` after them, all work values. The race becomes colour + 32 (`MountModels.ChocoboRaceFirst`: 32 yellow, 33 black, 34 blue, 35 red, 36 green), the five look fields take their values, and hair, legs (0x0D), main, sub and ranged are cleared. `EventVm.ChocoboLookChange` gives that as one `EventAppearanceChange` (race and all nine fields), drawn as the chocobo model (`MountModels.ChocoboLook`): body 0 saddled / 1 bare, head, feet and hands (the tail) 0 small / 1 the raised chocobo's large beak, talons and full tail, legs 0 none / 1 the barding. Southern San d'Oria `!cs 820` runs `B6 0D 8 0 body 0` (flag 8, colour 0: a saddled yellow chocobo) and `body 1` (bare); Bastok Mines `!cs 602` rolls the colour (34-36) on the client. Census: 158 uses, almost all in request-only entries (event id 65535): Windurst Waters [S] 109, Chocobo Circuit 14, Southern San d'Oria 11, Bastok Mines 9, Windurst Woods 9, others 2 each; 0x0E only in zones 94, 88 and 96. **Beyond XiEvents** (retail on LandSandBoat, 2026-11-30): legs is the chocobo's armour and hands its tail; see [entities-and-animation.md](../world/entities-and-animation.md#mounts-and-chocobos-87). *Open:* both subs set `Render.Flags0` bit 30 when the flag operand is 3, 4 or 8 and clear bits 30 and 31 otherwise. What the bit does is not known, so GordianXI does not keep it. Both values occur: Southern San d'Oria 0x010E6122 (event 820) passes 8, and 0x010E616F and Bastok Mines 0x010EA0CB (event 602's racer) pass 0 with colours 2-4 (read from the zones' event DATs); others take it from a work value. Comparing those two scenes on retail would show what the bit changes.
- Rabao event 155 ([#704](https://github.com/GordianXI/GordianXI/issues/704)): the stand-in 0x010F7060 runs `B6 0B` at pc 0x0005 and `B6 0A 04 80` at 0x0019, which with its references give race 3, face 15, hands 8, feet 8, ranged 14: Jourdenaux's look in LandSandBoat (hands 0x3008, feet 0x5008, ranged 0x800E). Stepped over, the stand-in kept the server's Hume male look.
- **Beyond XiEvents** (census and retail, 2026-11-29, [#704](https://github.com/GordianXI/GordianXI/issues/704)): retail's hair field is the model id of an entity drawn from a fixed model. Sub 0x00 is mostly a one-opcode entry (`B6 00 ref` then `00`) with event id 65535, the id of entries that are only run by another actor's 0x27-0x29 request naming their slot (146,313 of the corpus's 209,144 entries; no server starts them by id, and XiEvents has no 0xFFFF). A scene requests them to give a cutscene NPC another model for the event and its own back at the end: Mine Shaft #2716 event 12 turns Ruby Quadav 0x0100D0C3 (LandSandBoat model 670) into 3655 and back, and the retail client against LandSandBoat draws 3655. GordianXI runs these entries through `ExecRequest` and sets `ModelId` from the hair field of a fixed-model entity, the face of a race look.
- **Beyond XiEvents** (#704 research, 2026-11-29): sub 0x0F mostly sits in tables that dress a stand-in as the player (event 53 of the three Promyvions, zones 16, 18 and 20, and the same tables in 387 uses), beside a `B6 0B` from work values. Promyvion - Holla's 0x0101014F (pc 0x332F-0x34FA) branches on the player's race (work 14, race - 1) and size (work 12, 1-3): Hume and Elvaan 95 / 100 / 105, Tarutaru 82 / 87 / 92, Mithra 89 / 93 / 97, Galka 92 / 96 / 100. These equal bytes 10-12 of each race skeleton DAT's `info` section. Race 0 is drawn as the Hume male, as a gear look with race 0 is (#426; *inference* for 0xB6).

### 0xBA

- Layout: `BA actor:u32 x:work y:work height:work heading:work`. Writes the actor's event position and heading (4096 steps per turn), grounds it unless its flags say not to, then copies the event pose to the drawn pose (XiEvents OpCodes/0x00BA).
- GordianXI: `SetEventPosition` / `SetEventHeading(turn: false)` on the actor's `EventVm` when it takes part in the event; others are left alone (retail also needs the actor to have an event VM). No ground snap here; the renderer draws event entities on the floor below them ([events/vm.md](vm.md), #86, 2026-09-30).

### 0xBE

- Layout: `BE dest:work`. Stores the server id of the entity that queued the running request (`RequestStack.Who`; the event's own entity for its first stack), XiEvents OpCodes/0x00BE.

### 0xC0

- Layout: `C0 on:work`. Sets `Render.Flags3` bit 12 of the event's own entity from bit 0 of the work value (XiEvents OpCodes/0x00C0).
- GordianXI keeps the bit as `EventRenderFlags.Flags3Bit12` until the event ends; nothing reads it ([#198](https://github.com/GordianXI/GordianXI/issues/198)).
- **Retail check (2026-10-17, `Zone67_CS4.mp4`, #217):** Aphmau in Jade Sepulcher CS 4 is drawn like the other actors in the scene over a 5-minute scene (same forest ambient and torch tint, no extra glow, no outline; no actor shows a name plate during the scene; shadows too dark to judge). *Inference:* 0xC0 changes nothing visible; possibly a bookkeeping flag (event-owned actor, hide or delete at the event's end), which would need the actor's state after the event to check. Stays stored and unread.
- **Beyond XiEvents:** every use in the census (2026-10-03) takes an immediate-data operand (`NN 80`), and in 674 events it is the whole entry: `C0 value` then `00`. These are the entries a cutscene's actors run on themselves (#85), and the actors are story characters and summons that exist for cutscenes: Disjoined One (La Theine Plateau and other zones, 211 entries), Iroha, Lilisette, Excenmille, Aphmau, Luzaf, Nashmeira, Arciela, Aldo, Odin, Fenrir, Cait Sith, and a Moogle in Southern / Northern San d'Oria (events 30023-30026). Most set the bit; some helper entries clear it again. What it changes is open; that it marks the cutscene-only story actors is the pattern (*inference*). What the bit changes is open. Open: [#217](https://github.com/GordianXI/GordianXI/issues/217).

### 0xC2

- Layout: `C2 01 dest:work` (4) stores a mask of party members whose Mog House can be visited; `C2 02 member:work dest:work` (6) says whether that member's house is open; any other sub steps 2 (XiEvents OpCodes/0x00C2).
- Real subs in the census are 0x01 (16 events) and 0x02 (16); the 19 "0x80" events are table data. `EventOpcodeTable` steps any sub other than 0 / 1 / 2 by 2, as XiEvents' code does ([#201](https://github.com/GordianXI/GordianXI/issues/201)); the census walk now continues past the table-data `C2 80`, so the opcodes after it (0xBD, 0xBE, 0xC3-0xC5) count a few more table bytes.
- Runs ([#509](https://github.com/GordianXI/GordianXI/issues/509), `EventVm.ExecPartyMogHouses`): sub 1 sets bit n for each party slot n (1-17, the VM's party slots) whose member has opened their Mog House (S2C 0x0DD / 0x0E2 `MoghouseFlg`, `PartyMember.IsMogHouseOpen`); sub 2 stores the chosen slot's character id when that house is open, else 0. The visit NPCs (Southern San d'Oria's Fulchia, event 893, and the other cities' Mog House NPCs) show "Visit the Mog House of a party member." only with a non-zero mask, XOR it with 0xFFFFFFFE for "Whose Mog House will you visit?" (row n is party slot n, `{19 n}`), and end the event with sub 2's value. **Beyond XiEvents:** that sub 2's value is the character id, from LandSandBoat's `visitNpcOnEventFinish`, which takes the event's option as the host's character id; before this the opcode was stepped and the row was hidden. Retail on LSB (2026-12-08) shows the row and lists the host by name.

### 0xC3

- Layout: `C3 slot:work text:work value:work` (7). Fills name slot `slot` (0-7) with the work string at `text` and the value at `value`: a global table of 8 entries of 20 bytes, a 16-byte string then a 32-bit value (XiEvents OpCodes/0x00C3, "copies a string value into an unknown buffer array"). Does not yield.
- Runs ([#1042](https://github.com/GordianXI/GordianXI/issues/1042), `EventVm.ExecNameSlot`): the slots are `EventWorkZone.NameSlots`, shared by every event of the zone like the work values and cleared with them on a zone change. XiEvents' code moves on only for a slot in range; GordianXI moves on for any slot rather than stall the event.
- **Beyond XiEvents:** what the slots are for. The dialog codes 0x01 kind `84` print a slot's name and 0x01 kind `85` picks from the next "[a/b]" list by a slot's value ([message-codes.md](message-codes.md#0x01-tags)). The three chocobo trainers (Bastok Mines' Zopago 0x010EA090, Southern San d'Oria 0x010E6112, Windurst Woods 0x010F1043) each have 18 `B4 01` + `C3` pairs. Zopago's event 509 starts (pc 0x0667-0x0672) with `B4 01 3F 10 01 80` (event string 0, the chocobo's name, into work string 0x103F), `03 43 10 04 10` (server parameter 2, the sex, into 0x1043) and `C3 01 80 3F 10 43 10` (both into slot 0), so "Your chocobo seems to be a [male/female]!" reads the sex long after the 0x05C updates have overwritten the parameters. Later pairs fill other slots from other strings (a rival's or friend's name) with constants. Whether the client clears the slots when an event starts is not known: every event seen fills them before it reads them.

### 0xD4

- Layout: `D4 sub ...`.

| Sub | Bytes | Events | Meaning (XiEvents OpCodes/0x00D4) | GordianXI |
|---|---|---|---|---|
| 0x00 | 8 | 488 | The 0x24 query, one byte later, with the zone's own map (type 6) opened behind it | runs: `OpenQueryMap`, then the query |
| 0x01 | 8 | 488 | `D4 01 option:work kind:work number:work`: an option's travel point | runs (`SetQueryMapEntry`); kind 0 (home points, `HomePoints`) and kind 2 (survival guides, `SurvivalGuides`, #479) are shown on the point's floor (#481). **Beyond XiEvents:** kind 2 is the survival guide network (the guide event 8500 passes a reference holding 2), its number 0x80 plus the guide's entry in the event's table at code offset 0x16FF |
| 0x02 | 8 | 166 | The 0x24 query without the map | runs (`OpenQuery`) |
| 0x03 | 6 | 163 | `D4 03 option:work value:work` | recorded (`SetQueryMapEntry`), not shown |
| 0x04 | 12 | 6 | `D4 04 option:work value:work a:work b:work c:work` | recorded, not shown |
| 0x05 | 12 | 19 | As 0x04 with another marker kind | recorded, not shown |

- Evidence: the home point lists open their query with 0xD4 and send their markers with subs 1 / 3 / 4 / 5 ([#168](https://github.com/GordianXI/GordianXI/issues/168)); the query window's geometry is from the maintainer's retail recording of the home point menu (2026-09-28, [ui/stock-ui.md](../ui/stock-ui.md), chunk 6).
- Trace (2026-10-29, `HomePointCaptureTests.TravelToAnotherZone_EndsWithTheTeleportChoice`, Southern San d'Oria event 8700 to Northern San d'Oria): before the "Teleport where? (Northern San d'Oria)" list the script sends `D4 01` for options 1-4 with kind 0 and numbers 3, 4, 5 and 98, then opens the list with `D4 00`. The option is the 0-based index of the choice ("Nowhere." is 0). The zone list and the "Teleport?" confirm get no entries, as the retail capture shows no map there.
- **Beyond XiEvents:** sub 1's two values are a travel point kind and its number. Kind 0 is the home points, numbered as the retail home point event's own tables (`HomePoints`, LandSandBoat's `hpIndex`); the census's other kinds are 2 and 3 (other travel networks: *inference*, from Adoulin and survival guide events). Subs 3-5 hold a place given directly; which value is which is not traced, so GordianXI records them and shows no map for them.
- The entries go with the query: `EventDialogController` clears them, and the map behind the query, when the query closes. While the query is open the HUD shows the map only with the cursor on an option whose place is known (`EventMapState.Focus`, `StockUiEventMapWindow`; [ui/stock-ui.md](../ui/stock-ui.md#event-map-168)).
- An unknown sub ends the request here; retail neither advances nor yields.

### 0xD8

- Layout: `D8 00 actor:u32` (6) copies the actor's last roll, heading and pitch into its event direction; `D8 0n actor:u32 angle:work` (8) sets roll (1), heading (2) or pitch (3); `D8 04 actor:u32 roll:work heading:work pitch:work` (12) sets all three; 4096 steps per turn (XiEvents OpCodes/0x00D8).
- Census: sub 0x03 38 events, 0x01 28, 0x02 24, 0x00 12. Stepped, so an actor turned with sub 2 keeps its old heading; sub 2 could reuse `SetEventHeading` the way 0xBA does.
- **Differs from xi-tools:** xi-tools `docs/events/opcodes.md` describes two handlers sharing the byte (a sound flag and the event direction) and calls that unverified; XiEvents has one handler, the event direction. The sound flag belongs to 0xD9.

## Open questions

- 0x12 range of retail rand() (GordianXI uses Random.Next, up to 2^31-1).
- 0x31 time operand: as transcribed, the walk stops moving but keeps yielding once the time runs out.
- 0x38 low or high byte (XiEvents example vs xi-tools correction).
- 0x3A / 0x3B read the running VM's own event position, not the actor's, when the actor is in an event (XiEvents as transcribed). GordianXI reads the named actor's; the two agree when the script names itself.
- 0x59 subs 0 / 1: the unit of `TurnSpeed` (read as 4096ths of a turn per frame).
- 0x5A axis cross-over.
- 0x57 rounding (GordianXI rounds the frame delay, retail's conversion not checked).
- Whether the 0x80 / 0x81 "sub-cases" of 0x1F / 0x31 / 0x47 / 0x59 / 0x5A / 0x5F are inline data like `1F 17` (retail would stall on them).
- 0x83: retail's game time value and its epoch, and whether 0xAA's date split of GordianXI's Unix seconds would match retail.
- 0xB0: whose mouth moves in retail, the speaker at +2 or the listener at +6.
- 0x9D sub 0x00: does retail really apply a bound read at +8, or is that XiEvents copying 0x0A?
- 0xB2 sub 0 reads its frame count at +1, its own sub byte, in XiEvents; probably +2.
- 0x93 in 5,479 events as an item information window: confirmed for the Sparks exchange (#1033); the other uses are not checked.
- The table-data share of 0x80 (about 8,300 of 37,175 uses) comes from a pattern heuristic (`NN 80 NN 80` around the position), not an exact count.
