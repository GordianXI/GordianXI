# Command Console & Input

> The in-client command console, `PlayerActionService`, and keyboard/mouse/gamepad input (Phase 5). Status and open work: [ROADMAP.md](../../ROADMAP.md) and GitHub Issues.

## Command console and action service

- Unified `PlayerActionService` in `Gordian.Engine` (typed methods for combat, magic, abilities, targeting, and locomotion)
- In-client interactive console tab in `Gordian.App` with history navigation (Up/Down arrows), color-coded output, autoscroll, and slash commands (`/pos`, `/target`, `/attack`, `/ws`, `/magic`, `/vitals`, `/nearby`, `/moveto x height y` (or `x y`, or `x _ y`, keeping the current height; coordinates typed and printed in the server's order, x, height, y, as `!pos` takes them, [#496](https://github.com/jimmy58663/GordianXI/issues/496)), `/collision [ground|walls|entities|all] [on|off]`, `/anchor [on|off]`, `/actionfreeze [actions|engage|all] [on|off]` (`/freeze`; keep, ignore or, with no state, toggle the action freezes, on by default, [#511](https://github.com/jimmy58663/GordianXI/issues/511); see [entities-and-animation.md](../world/entities-and-animation.md#transient-combat-and-action-animation-phase-5d1)), `/uilayout [scale n | reset | <window> <args>]`, `/stockui [hide | show <element ...|all>] | reset` (run-time stock HUD hiding, [#29](https://github.com/jimmy58663/GordianXI/issues/29)), `/perf [off | fps | full | next]` (the viewport performance overlay, also Ctrl+F12 in a viewport window, [#30](https://github.com/jimmy58663/GordianXI/issues/30); see [viewport-and-terrain.md](../rendering/viewport-and-terrain.md#tier-3-imgui-overlays-and-the-performance-overlay-30)), `/campose look EX EY EZ TX TY TZ [ROLL] | fov DEG | off | get` (holds the viewport camera at an exact eye, aim and field of view for retail comparisons, [#766](https://github.com/jimmy58663/GordianXI/issues/766); see [viewport-and-terrain.md](../rendering/viewport-and-terrain.md)), `/lockstyle [on|off]`, and the C2S 0x01A kinds `/fish`, `/dig`, `/sprint`, `/blockaid [on|off]`, `/callforhelp`, `/monsterskill <id>`, `/refa <name|all>`, and while dead `/homepoint`, `/acceptraise [decline]`, `/accepttractor [decline]` (GordianXI commands for the death menus, #103); see [session-and-packets.md](../network/session-and-packets.md#c2s-0x01a-action-kinds)), and the everyday commands `/heal [on|off]`, `/sit [on|off]`, `/sitchair [n] [on|off]`, `/logout [on|off]` and `/shutdown [on|off]` (C2S 0x0E7, [#270](https://github.com/jimmy58663/GordianXI/issues/270)), `/random`, `/nominate [scope] "question" "option" ...` (`/propose`), `/vote <n> [proposer]`, `/widescan`, `/track [index|name|off]` (`/untrack`), `/conquest` (`/cq`) and `/jobmasterdisp on|off` (C2S 0x11B, [#115](https://github.com/jimmy58663/GordianXI/issues/115)); see [session-and-packets.md](../network/session-and-packets.md#everyday-commands-111). `/jump` sends the character's own target index, which LandSandBoat requires. Wide scan lists, vote text and the conquest summary print to the message log until their windows exist Debug audio commands, client only: `/playsound <id> | stop` and `/playmusic <n> | stop` ([audio.md](../design/audio.md#debug-commands)). `/reloaddats` (`/reloaddat`), client only: re-reads the VFS packs and every DAT, as the Graphics & Viewport page's Reload DATs button does ([#374](https://github.com/jimmy58663/GordianXI/issues/374); see [world-state-and-resources.md](../world/world-state-and-resources.md#virtual-file-system-and-asset-overrides)).
- **Spells, job abilities and weapon skills by name ([#240](https://github.com/jimmy58663/GordianXI/issues/240), [#353](https://github.com/jimmy58663/GordianXI/issues/353), awaiting the in-game test).** `/ma` (`/magic`, `/cast`), `/ja` (`/jobability`) and `/ws` (`/weaponskill`) take the name as retail does: quoted or not, any case, extra spaces ignored (`/ma "Cure IV" <t>`, `/ma cure iv <t>`, `/ja Provoke Forest_Hare`), or the numeric id as before. Names come from `ActionCatalog` (Engine `Actions/`): the client's spell and command tables (file id 81, `SpellCommandTables`) with the d_msg name tables ROM/181/73 (spells, row = spell id) and ROM/181/72 (commands: weapon skills at their id, job abilities at 512 + the LSB ability id), loaded once from the game's resources by the app (`ActionCatalog.Provider`). `ChatCommandRouter.SplitActionArguments` splits name and target: a quoted name, then anything; an unquoted name ending in a placeholder; a number, then anything; else the whole text is the name, and the action service splits a trailing target name off when the whole text is not a known name (`/ma Cure Gemini`). Targets: a name, or `<t>` (current target), `<me>` / `<p0>`, `<p1>`-`<p5>` (party slots, party window order), `<bt>` (the engaged monster), `<lastst>` (the last sub-target), and the **sub-target cursor** `<st>` (anything targetable, whatever the action), `<stpc>` (players, trusts and pets; trusts PROVISIONAL), `<stnpc>` (NPCs, monsters and pets), `<stpt>` (party), `<stal>` (alliance) (the cursor's rules are under *Sub-target cursor* below). Without a target an action only you can take (target bits 0x01: Trusts, Berserk) goes on yourself, anything else opens the sub-target cursor (PROVISIONAL: that retail does the same for a macro without a target). Without the game's tables only numbers work and no target means the current target, else yourself, as before. Unknown names and missing targets warn and send nothing; whether the action is learned, the MP, TP and recast are left to the server for typed commands. Casting or using a job ability on yourself now sends your own ActIndex (it was 0; LandSandBoat finds the target by the index, so `/ma ... <me>` failed). The C2S 0x01A kinds are cast magic 3, weapon skill 7 and job ability 9 (LandSandBoat `c2s/0x01a_action.cpp`). A cast, job ability, pet command or weapon skill that goes out prints nothing in the log, as retail does: only the server's lines follow ("Ephemeris starts casting Protect on Ephemeris.", "Ephemeris uses Light Arts."; the maintainer's retail check on local LSB, 2026-12-06, [#818](https://github.com/jimmy58663/GordianXI/issues/818)). The send goes to the Action log category. Warnings and refusals still print. `/check`, `/ra`, `/assist` and `/monsterskill` keep their notices, which name the target's entity whenever it is in the world.
  - *Sub-target cursor (`SubTargetSelection`, `PlayerActionService.BeginSubTarget` / `BeginItemSubTarget`):* the entry point for anything that needs a target picked on screen: typed placeholders, every spell or ability chosen in the Magic and Abilities windows (even self-only ones: the maintainer's retail video, 2026-10-11, Advancing March), ranged attacks from Abilities, the engaged command menu's Switch Target ([#770](https://github.com/jimmy58663/GordianXI/issues/770), [stock-ui](../ui/stock-ui.md) chunk 6b), the command menu's Trade with no partner ([#756](https://github.com/jimmy58663/GordianXI/issues/756)), and item use (`BeginItemSubTarget(container, slot, itemId, validTargets, preferred)` maps the item DAT's target bits, 0x01 self, 0x02 party, 0x04 enemy, 0x08 alliance, 0x10 player, 0x40 NPC, with `ItemTargetFlags.ToActionTargets` and sends C2S 0x037 with count 0 on Confirm, as LandSandBoat requires). It starts on the preferred entity (a command menu's target) when allowed (or, with `startOnPreferred`, even when not: Trade starts on yourself, whom the target keys then leave and Confirm refuses, [#756](https://github.com/jimmy58663/GordianXI/issues/756), [stock-ui.md](../ui/stock-ui.md#trade-windows-486)), else on the current target, else on yourself, else on the nearest allowed entity (50 yalms); **a monster is skipped for the start when the action may land on yourself** ([#562](https://github.com/jimmy58663/GordianXI/issues/562); retail on local LSB, 2026-11-15, Gemini 99BRD/49WHM with a Pinetorum targeted: Cure chosen from that mob's command menu starts the cursor on Gemini, `562-cure-subtarget-mob-targeted.png` in Retail Captures; Cure's target bits allow enemies because it hurts the undead). An enemy-only action (Fire) still starts on the mob. Your own target, the target window and lock-on do not change; the cursor is the target arrow in violet (peak (132, 102, 213) in the video), drawn 12 px above the gold target arrow when both mark the same entity, and above the name plate otherwise (`EntityRenderer.SubTargetAnchor`, `StockUiHud`). The menu keys and the target keys (Tab / Shift+Tab, d-pad, arrows) move it through the allowed entities in screen order, wrapping, but never back to yourself (retail's Tab leaves you for the next one to your right and never comes back, from the Magic menu and from a typed `<st>` alike, and Curaga in a party walks the party's rows without you; local LSB, [#811](https://github.com/jimmy58663/GordianXI/issues/811), 2026-12-07; the Party menu's own cursors still walk every row); F1 puts it on yourself, F2-F6 on party members; Confirm (Enter too) runs the action there and Cancel drops it. What the open menus do meanwhile is the cursor's `SubTargetMenus`: a typed command's cursor closes them; a menu choice sets them aside while it is up (`StepAside`, `StockUiMenuController.Suspended`) and brings them back after (the video); Switch Target leaves the command menu on screen with its own help bar while the cursor has the keys, buttons, clicks and wheel; the pointer still moves the menu's highlight, and a click on it confirms the cursor (`Stay`, `StockUiMenuController.InputHeld`; retail on local LSB, 2026-12-03). A cursor may carry its own test in place of its target bits (`SubTargetSelection.Accepts`), and a filter that narrows them (`SubTargetSelection.Filter`: Trade takes players and NPCs only, #756): Switch Target's takes what `/attack` may engage but no player's pet, and is coloured by its own 25-yalm range (violet, then red; `SubTargetRange.AttackRangeYalms`). Allowed entities follow the action's client target bits (`ActionTargetFlags`, [enums.md](../reference/enums.md#spell-and-command-target-bits); [#811](https://github.com/jimmy58663/GordianXI/issues/811)): 0x01 yourself, 0x02 your pet (PROVISIONAL), 0x04 your party's players and your own trusts, 0x08 the alliance's other parties, 0x10 everyone else on your side (players outside party and alliance, every pet, other players' trusts), 0x20 monsters, 0x80 never a trust (Raise, Arise, Tractor); no spell offers an NPC. Party and alliance come from the party list, a trust is yours when it is in your party or names you as its summoner, and another player's pet is recognised by the owner's S2C 0x00D pet index, as LandSandBoat sends it as a monster (`PlayerActionService.AcceptsTarget`). A typed placeholder's cursor moves through the placeholder's own set whatever the action's bits, as retail's does (local LSB, #811, 2026-12-06 and -07): `<st>` everything targetable, NPCs and monsters too (Cure, Curaga, Protect, Regen, Raise, Protectra, Dia); `<stpc>` players, trusts and pets; `<stnpc>` monsters, NPCs and pets (trusts PROVISIONAL: `<stpc>` takes them, `<stnpc>` does not); `<stpt>` and `<stal>` still narrow the action's bits to your party, and your party and alliance (not checked in retail). The action's bits still pick where it starts and draw the area guide, so a song without Pianissimo starts on you. The client sends whatever is picked; LandSandBoat answers a wrong target ("You cannot attack that target."). The help bar's line under the action's name, "Select target of spell." / "of item." / "of ability." by kind, or the cursor's own `SubTargetSelection.Help` (Trade's "Select target to trade with.", #756) (`StockUiHud.DrawActionHelpBar`), and the AoE range guide the video shows (`AreaOfEffectGuide`, `ZoneTerrainRenderer.AoeGuide`) are drawn ([stock-ui.md](../ui/stock-ui.md#magic-and-abilities-windows-240-353)). The same session showed Cancel bringing the Magic list back with its cursor where it was. With another player or a party member targeted, a beneficial spell starts on them (the maintainer's retail check, 2026-11-15 test round). PROVISIONAL: the cycling order and keys.
  - *Round 1 changes (2026-10-12, the maintainer's in-game notes):* while the cursor is up the target window shows the entity under it, and a member of your party or alliance gets the half-size menu cursor beside their row (retail image-26; `StockUiTargetWindow.DrawRowSelector`); a lock-on lets go while the player picks and locks again on the same target afterwards (the engagement and auto-attacks are untouched: the cursor never changes the battle target). A left click confirms the cursor, and an NPC's waiting dialog line, as Enter does (`ViewportWindow.TryStockUiPress`). `BeginItemSubTarget(ContainerId container, byte slot, ushort itemId, int validTargets, WorldEntity? preferred = null, Action? onFinished = null)` calls `onFinished` once when the cursor ends, after the use is sent on Confirm or on Cancel (not when it does not start). Target tokens from the bg-wiki Macro page: also `<pet>` (your pet's actor index from S2C 0x037), `<r>` (the chat's tell partner; retail: the last who sent you a tell), `<scan>` (the wide scan's tracked entity, S2C 0x0F5), `<ht>` (the nearest monster whose name plate has CalledForHelp), `<a10>`-`<a25>` (the alliance's other parties in party-number order, as the alliance windows; PROVISIONAL); `<ft>` and `<focust>` answer that they are not supported. `/pet` takes pet commands, blood pacts and Ready moves by name (they are job abilities to the server). Keypad minus opens the main menu in every preset (retail's default), and saved profiles get it unless the key is already bound (`InputProfile.EnsureKeypadMinusMenuBinding`).
- Command permission & policy gating: distinction between standard vanilla commands (always allowed), server admin passthrough (`!pos`, `!zone`), and synthetic locomotion gated behind `FeatureRestrictions.Movement`
- **Commands while unconscious ([#843](https://github.com/jimmy58663/GordianXI/issues/843)).** While the character is KO'd (`LocalPlayerState.IsDead`), a line retail refuses sends nothing and prints retail's "You cannot use that command while unconscious." in the error colour (`PlayerActionService.RefuseWhileUnconscious`, checked in `ExecuteCommandAsync` for typed lines, macros and the console, by `StockUiChat` for lines with auto-translate phrases, and by the desktop chat panel, `ChatViewModel`, which dispatches on its own). The main menu and its keyboard shortcuts don't open while KO'd, as in retail, so its Log Out and social entries are out of reach ([stock-ui.md](../ui/stock-ui.md#dead-window-103)). The keys that stand for a refused command are refused too (`PlayerActionService.RefuseKeyWhileUnconscious`): the Heal keys (Ctrl/Alt+H, H on the compact layouts, and L3 / keypad `*` with nothing targeted) print the refusal, as retail's H and keypad `*` do; the Log Out key (Pause, gamepad Start) and the attack and check keys (Ctrl+A, Ctrl+C) send nothing and print nothing, as retail's Pause, Ctrl+A and Ctrl+C do while KO'd (retail under Ashita on LSB, 2026-12-07). Retail client under Ashita on local LSB after `!hp 0`, 2026-12-06: it still takes `/p`, `/l`, `/l2`, `/unity`, `/assistj`, `/assiste` (and a plain line in those modes), `/t`, `/blockaid`, `/lockstyle`, `/lockstyleset`, `/itemsearch`, `/servmes`, `/chatmode` and `/ignorepet`, and refuses everything else it knows: GM `!` commands, `/say`, `/sh`, `/yell` and a plain line in those modes, emotes, `/echo`, `/help`, targeting, combat and job commands, items and equipment, `/heal`, `/sit`, `/logout`, `/pcmd`, `/acmd`, `/macro`, `/recast` and the rest (the full list is on `PlayerActionService.UsableWhileUnconscious`). GordianXI's other names for a refused command are refused with it (`/leave`, `/kick`, `/aoff`, and `/callforhelp`, which is retail's `/help`), and so is every help listing (`/commands`, `/cmds`, `/?`, `/help gm`, `/gmhelp`, which share `/help`'s handling); GordianXI's commands that stand in for a retail menu, which stays shut while KO'd, are refused when they are game actions (`/lot`, `/pass`, `/widescan`, `/track`, `/conquest`, `/moveto`, `/synth`, `/guild`; retail prints nothing for these verbs, dead or alive, because it has none of them); `/cancel`, `/screenshot` and `/wait` stay usable, as do GordianXI's client-only commands (`/pos`, `/vitals`, `/stockui`, `/perf`, `/campose`, debug commands) and `/homepoint`, `/acceptraise`, `/accepttractor`. A malformed command (a usage notice) still gets its usage line. A KO'd character can't `/logout`, as in retail: raise it from a second character first.
- Console text selection & copy support (`SelectableTextBlock`), robust comma/parenthesis coordinate parsing for `/moveto`, categorized command discovery (`/help`, `/commands`), GM command discovery (`/gmhelp`, `/gmcommands`) gated by GM permissions (`"You are not a GM."`), and `FeatureRestrictions` filtering
- Headless/early verification of movement, combat, and zoning against live server without requiring 3D rendering
- Robust locomotion keepalive synchronization and automated C2S 0x016 CharReq entity discovery for reliable live server and Windower multi-session pairing

- **Macro commands and chat placeholders ([#362](https://github.com/jimmy58663/GordianXI/issues/362), awaiting the in-game test):** `/macro book|set n`, `/wait`, `/recast "name"`, `/targetnpc`, `/targetbnpc`, `/lastsynth`, `/acmd`, `/pcmd leader`; chat text fills `<hp>`, `<mp>`, `<hpp>`, `<mpp>`, `<tp>`, `<job>`, `<mjob>`, `<sjob>`, `<pethpp>`, `<petmpp>`, `<pettp>`, `<recast=X>` and the target placeholders with their values before it is sent (`StockUiChat.ExpandTokens` -> `PlayerActionService.ExpandChatTokens`). Details and the provisional formats: [macros.md](../ui/macros.md#commands-362).

## Chat auto-translate

The App's `AutoTranslateKeyRoutingTests` exercise the real viewport's registered
key handlers on an isolated Avalonia headless dispatcher. Tab and Shift+Tab complete
a synthetic phrase without entering gameplay target input; routed Escape cancels
completion before the draft, and target bindings work again after chat closes.
This is routed-event integration coverage, not native OS input, rendering or in-game
acceptance. Run with `dotnet test tests/Gordian.App.Tests --filter FullyQualifiedName~AutoTranslateKeyRoutingTests`.

### Fixed-phrase data and protocol

`AutoTranslateCatalog` reads installed English `ROM/168/25.DAT` through the normal
ResourceManager/VFS. No phrase assets are bundled. **Differs from xi-tools:** the
observed category header is 76 bytes: four-byte key, two 32-byte CP932 names,
little-endian count at 68 and payload size at 72. Entries have a four-byte key,
one-byte length and CP932 text including a trailing NUL. Bounds, count/size,
identity, uniqueness and terminators are validated; invalid data fails closed.

References (schemas only; independently authored C#, no source copied):
- [xi-tools format notes](https://github.com/vekien/xi-tools/blob/main/docs/dats/ROM_168_25.md)
- [Windower ResourceExtractor linked-name schema](https://github.com/Windower/ResourceExtractor/blob/master/Program.cs)
- [Independent dictionary format description](https://github.com/ejouanchicot/ffxi-macro-editor/blob/main/docs/FORMAT.md)
- [#388 six-byte wire requirement](https://github.com/jimmy58663/GordianXI/issues/388)
- LandSandBoat C2S `0x0b5_chat_std.h`, `0x0b6_chat_name.h` (existing packet builders)

`@J`, `@A`, `@C`, `@Y` plus a hexadecimal index resolve respectively through the
existing Jobs, ZoneNames, Spells and Abilities DMsg tables. Blank and unresolved rows are excluded, never
shown as fake names. Missing dictionaries/references produce menu notices. Installed
content is not evidence of a private server's gameplay availability.

`ChatText` keeps plain display text separate from immutable phrase spans. Only
explicit spans become `FD type language group id FD`; CP932 text cannot inject
an FD via a private-use Unicode character. Encoding validates before writing and
never splits/truncates a marker or multibyte character. Span packet builders retain
the allocation-free plain-text path. ChatPacketModule sends the same reliable
0x0B5/0x0B6 packets as before; synthetic loopback covers its outbound builder and
incoming dispatcher. Incoming fixed phrases resolve into the local English label;
unknown and malformed markers remain visible placeholders, not dropped bytes.

Chat routing supports default channels, channel slash aliases, tells (including
last partner), local `/echo` and server `!` commands. The router's message-body suffix is projected back
onto the identity spans; phrase identities in the recipient are rejected.
A `!` command line keeps the phrases in its arguments and goes out as say text (C2S 0x0B5), whole and
unexpanded, as a plain `!` command does ([#779](https://github.com/jimmy58663/GordianXI/issues/779)):
LandSandBoat's `!zone` takes a zone name phrase, finding its `FD` marker after `!zone ` and reading the group and
id bytes that follow it (`scripts/commands/zone.lua`).
A complete leading slash-command phrase is consumed as syntax **only** when its
identity resolves in the installed catalog to the exact displayed local English
label, and the entire verb ends at whitespace or end-of-line. On explicit submission
it uses the ordinary command dispatcher and its existing policy; Tab never executes
it. No Unicode/braces stripping, guessed aliases, a phrase as a `!` command's verb, partial verbs
or arbitrary recipient/action-argument conversion is performed. A command phrase
inside `/party`, `/tell`, `/say`, `/echo` or ordinary text remains a binary body token.
Use `/say ` explicitly to send a leading command phrase as conversation. Unknown or
mismatched identities do not gain execution authority.

Placeholder expansion transforms only plain rich-body segments, not phrase labels,
and cannot reparse an expanded rich body as a command. Other commands with remaining
rich arguments are refused explicitly, rather than silently flattened or executed
with altered syntax. This does **not** implement `/ma` or `/ja` phrase arguments.
The official guide documents selected phrases and macro
usage, but does not specify every command-position rule; this narrow routing policy
is a Gordian choice, not a claim of complete retail parity.

### Scope and verification

This implements the installed English fixed dictionary, not all of #388: dynamic
item/key-item catalogs, macro editing/import, rich `/ma` and `/ja` arguments,
non-English UI/IME and mouse/controller completion remain unsupported. The ASCII
editor/font limit remains. The catalog is a resource snapshot attached when a
viewport session is added, not a live dictionary reload feature.

Core `AutoTranslateTests` independently check synthetic dictionary boundaries,
identity and packet bytes, incoming decoding, CP932 injection rejection and the
127-byte content budget. Engine `AutoTranslateInputTests` and `PhraseCommandTests`
check completion, editing/history, body slicing, expansion and command safety;
App `AutoTranslateMenuTests` check completion menu layout. Run `dotnet build
GordianXI.slnx` and `dotnet test GordianXI.slnx --no-build` with a private absolute
TMPDIR. Fixtures use no server login or public messages. CPU tests do not establish
native-window, GPU, Windows or live-server acceptance; maintainer in-game testing
remains required. A safe manual first check is `/shut`, Tab, inspect the marked
still-open draft, then Escape, not Enter.

## Input subsystem

- **Keyboard & Mouse:** Default layouts for FFXI Compact (WASD + IJKL camera) and FFXI Full (Numpad) with smart text-input isolation
- **Gamepad / Controller:** Full XInput, DirectInput, and SDL gamepad support (Xbox, PlayStation, generic HID) with deadzone, rumble, and axis calibration
  - Driver order (`MainWindow`): `SdlGamepadDriver` when SDL initializes, else `XInputGamepadDriver` on Windows, else `VirtualGamepadDriver`.
  - Which character the pad drives (#150): the one in the focused viewport window, main or popped out; with no viewport focused, the one in the viewport focused last (`ViewportWindowManager.WindowFocus`, the app's one window-focus tracker, shared with the sound controls since #304; see [multi-box](../rendering/viewport-and-terrain.md#multi-box-windows-switching-and-input-154)). The pad is read while a GordianXI window has the focus, or always with *Always Enable Gamepad* (Controls & Input; Enable, Always Enable and Rumble apply to every character, and since #314 so does the rest of the profile, see [below](#input-profiles-and-multi-boxing-314)). Every other character gets a disconnected pad. While the character lobby is on show in the window the player is using, the lobby takes the pad instead and no character gets it (#553, [character-lobby](../design/character-lobby.md#screens-and-input-lobbycontroller)).
  - Several GordianXI processes (#150, 2026-10-07): on Windows `SdlGamepadDriver` turns off SDL's Raw Input, GameInput and Windows.Gaming.Input joystick drivers (`SDL_HINT_JOYSTICK_RAWINPUT` / `_GAMEINPUT` / `_WGI` = 0), which can hand the pad to one process (fits "only the last launched window"); XInput pads are then read through XInput and others through DirectInput / HIDAPI, which any process can poll, and each process acts on the pad only while one of its windows has the focus. Checked in game with two processes (2026-10-07).
  - `SdlGamepadDriver` runs on SDL3 through [ppy.SDL3-CS](https://github.com/ppy/SDL3-CS) (#261, 2026-10-05; SDL2 through Silk.NET.SDL before). It polls each frame: `SDL_PumpEvents`, then slot N opens the Nth gamepad in `SDL_GetGamepads()` by instance id, and a slot whose gamepad reports disconnected is closed and refilled on a later poll (hot-plug). Face buttons map by position (South/East/West/North = A/B/X/Y), sticks are normalized to -1..1 with Y inverted (+Y up), triggers to 0..1 with a 0.15 press threshold, and rumble refreshes a 1000 ms `SDL_RumbleGamepad`. Background joystick events are allowed so a pad works while the window is unfocused.
  - Native library: `SDL3.dll` / `libSDL3.so` / `libSDL3.dylib` from the package's `runtimes/<rid>/native` (win x86/x64/arm64, linux x86/x64/arm/arm64, osx x64/arm64). A `DllImport` resolver falls back to that folder when the host's dependency manifest doesn't list it (the CI test host).
- In-game chat line: Space (every layout, also over a menu, a target, an event dialog or the log; [#780](https://github.com/jimmy58663/GordianXI/issues/780)) or the `OpenChat` key (slash; Back on a gamepad, B closes it) opens the stock chat input, which then owns the keyboard and runs lines through the same dispatcher as the console (see [ui/stock-ui.md](../ui/stock-ui.md#chat-and-log-windows-chunk-5)); walk/run toggle is on keypad `/`; keypad + / gamepad Y select a log window to scroll; Tab / Shift+Tab cycle targets left and right on screen outside chat (see [Target cycling](#target-cycling)); inside chat they open/cycle [auto-translate](../ui/stock-ui.md#auto-translate-interaction)
- Rebindable control mapping engine with JSON persistence and modifier key support (`keybinds.json`)
- Real-time 60Hz locomotion and camera controller updating `WorldEntity` coordinates and dispatching to server Pos loop
- Dedicated "Controls & Input" dashboard tab with live input monitor and preset switcher

### Input profiles and multi-boxing (#314)

- The user's input profile (`input_profile.json` under LocalAppData/GordianXI: key bindings, mouse and gamepad sensitivity, deadzones, the gamepad button map) is the same for every multi-boxed character. `ControlsInputViewModel` loads it and publishes it to `InputProfileHub.Default` (Engine `Input/`); each `CharacterSession` runs on its own deep copy (`InputProfile.Clone`, a JSON round trip so no setting is left out) and takes a fresh copy whenever the hub reports a change (Controls & Input, or the in-game gamepad key-assignment list).
- Copies, not one shared object: a session's edits to its copy never reach another character. Camera inversion is not in the profile at all: it is per character, from the Mouse/Cam. rows (see [First- and third-person camera settings](#first--and-third-person-camera-settings-306)).
- Saving and loading (#358): every edit on Controls & Input saves at once (`ControlsInputViewModel.Commit`). The save writes a temporary file and moves it over the old one, so a crash or another process never sees half a file. The bindings are read name by name: an action or chord this build does not know (one a newer branch added) is kept aside and written back unchanged, instead of failing the whole file. Before #358 such a file failed to load and `InputProfile.LoadOrCreate` saved the defaults over it, so switching between builds (a lane branch, then main) lost every setting, the gamepad camera inversion included. A file that still cannot be read is copied to `input_profile.json.bad` before the defaults are used. Checked by `InputProfileTests.LoadOrCreate_*` and `ControlsInputViewModelTests.GamepadAndCameraSettings_SurviveARestart_IntoTheSession`.
- Tests never touch the player's settings (#383): the shell's per-user files (`input_profile.json`, `viewport_settings.json`, `sound_settings.json`, `window_placements.json`) live under `GordianStorage.UserSettingsDirectory` (`settings/` in the data root since #567, [desktop-shell.md](../app/desktop-shell.md#data-folder-567)); the App test assembly points it at a scratch folder from a module initializer (`TestSettingsIsolation`) before any test runs, so `MainWindowViewModel` and the view models it owns read and write nothing real. Gamepad d-pad right in the paged main menu turns the page, and the menu hints follow the device in use and this profile: see [stock-ui.md](../ui/stock-ui.md#target-command-menu).
- Before #314 only the Command Console's selected character got the saved profile (`ControlsInputViewModel.SetSession` handed it the object); the others ran on `InputProfile.CreateCompact()` defaults. `SetSession` now only picks whose telemetry the page shows.

### Shared keyboard layouts and automatic migration

`keyboardLayout` lives beside the bindings in the shared `input_profile.json`, with
`revision: 1`, numeric `mode` (0 Full, 1 Compact 1, 2 Compact 2), and `overrides`
keyed by action name. Missing overrides inherit defaults; `[]` explicitly unbinds;
a nonempty list replaces that action's keyboard chords. New storage uses Full.
Both Controls & Input and Config → Misc. 2 → Keyboard Size edit this **same shared
mode for every character**. Old character-local KeyboardSize values are ignored;
other character settings, including camera inversion, stay per character.

`FromJson` automatically migrates a legacy version-1 map without keyboardLayout:
a Full-named profile stays Full; Compact and other custom legacy names use Compact 2
(the old default). Names only choose the base, never classify keys as customized.
Every known action, including missing/unbound actions and keys identical to old
defaults, becomes an explicit override. Unknown actions, empty entries, unreadable
future chords and JSON extension fields are retained. The exact input JSON string
is archived once as `legacySnapshot`. `LoadOrCreate` atomically saves this migration;
if saving fails it retains the original file and the migrated in-memory map, logs
the failure and can retry on the next load. Clone never migrates again. Unsupported
profile versions, catalog revisions and modes are not migrated or reinterpreted.

Switching layouts never resets explicit overrides. A separately confirmed **Restore
default keys** releases known keyboard overrides to inheritance, preserving
unknown entries/chords, the archive, mouse/gamepad bindings and all camera settings.
There is no Convert button or frozen-legacy mode. Cancellation changes nothing;
a profile/layout change while confirmation is pending invalidates that confirmation.
Older builds cannot promise lossless editing of this schema: keep the archive when
downgrading. The retained bindings map is not a flattened modern keyboard export.

The Keyboard Layouts card names the layouts Compact 1, Compact 2 and Full, as the
in-game Keyboard Size row does (`ControlsInputViewModel.DisplayName`), and shows
"Unknown (saved by a newer version)" for a profile version, catalog revision or mode
this build cannot edit; its buttons then change nothing. The restore question sits in
a box under the buttons with Restore and Cancel, and keeps its own text while other
status lines (a save, a gamepad reset) go to the status line; choosing a layout, on
the card or in game (Keyboard Size), closes it (#677).

Sessions resolve deep copies, then apply their own camera choices. Shared changes
refresh both assignment displays and open config rows, and block held keys until
release (including native repeats), preventing new actions under a changed map.
The viewport checks this block before either chat-opening path, so a repeated
Compact movement key cannot start Full typing until released and pressed again.
Keyboard assignment capture owns keys before chat opening and keeps ownership
through the assigned key's release; ordinary letters and modified chat shortcuts
reach the assignment list rather than opening a draft.
Draft text survives. Explicit keys suppress inherited collisions only in the same
menu/game context; explicit collisions retain both definitions and use enum order.
The in-game assignment UI records both sides of a swap as overrides.

#### Catalog sources and limits

The clean-room Full/Compact 2 catalog references the [Square Enix PC manual,
printed pp. 2–3](https://support.na.square-enix.com/document/manual/20/FFXI_manual_vc09_AE5.pdf)
and [March 27, 2012 controls table, post 298313](https://forum.square-enix.com/ffxi/threads/22099?p=298313#post298313).
Compact 1 is a **partial community fallback**, not certified retail parity:
[FFXIclopedia's Starter Guide](https://ffxiclopedia.fandom.com/wiki/Starters_Guide#List_of_controls)
labels its table only “Compact”, omits keys and conflicts with the official Compact 2
R/zoom rows. [Horizon Controls](https://horizonffxi.wiki/Controls) has similar conflicts
and apparently reversed movement headings; it does not establish retail defaults.
Existing maintainer key-assignment observations corroborate Compact 2's Y/N,
V/H/F/Z, period/comma, A/D left-stick and Q/E right-stick behavior.

All rows below describe inherited keys, not migrated overrides. Num means the physical
numeric keypad, independent of Num Lock. “Fallback” is not a retail assertion.

| Function | Full | Compact 1 | Compact 2 |
|---|---|---|---|
| Movement | Num8/2/4/6 | W/S/A/D | W/S/A/D |
| Turn in place / camera pan | no Q/E default | Q/E unbound | Q/E virtual-right-stick pan |
| Strafe | Shift+Num4/6 | Shift+A/D fallback | Shift+A/D |
| Camera | arrows | I/J/K/L plus arrows fallback | arrows, no inherited IJKL |
| Autorun | Num7 | unbound: source blank | R |
| Walk/run | Num/ | R | Z plus Num/ fallback |
| Heal / lock | Num* contextual LockOnOrHeal | H contextual; T/Num* lock-only fallback | H heal; T/Num* lock-only fallback |
| View | Num5 | V | V |
| Confirm / cancel | Enter/NumEnter; Esc | Enter/NumEnter plus Y/Space (Space only while the stock chat is hidden or an event's message mode hides the log); N/Esc | Enter/NumEnter plus Y/Space fallback (Space as in Compact 1); Esc plus N fallback |
| Chat | Space, slash, ordinary typing | Space, slash | Space, slash |
| Select window | Num+ | F plus Num+ fallback | F plus Num+ fallback |
| Main menu | Num- | main minus | minus/M/Num- fallback |
| Target cycle | Tab/Num0, Shift+Tab previous | Tab/Shift+Tab fallback | Tab/Shift+Tab fallback |
| Zoom in/out | PageUp/Num9, PageDown/Num3 | PageUp/Down; conflicting punctuation left unbound | period/comma plus PageUp/Down fallback |
| Center view | Home uses existing ResetCamera, not fixed-view parity | End fallback differs from community Home | End fallback |
| Hide/show / screenshot | ScrollLock / PrintScreen | ScrollLock / PrintScreen | ] / [ |
| Logout | Pause | unbound | unbound |
| Party slots | F1–F6 | F1–F6 | F1–F6 |
| F7/F8/F9 | self / nearest non-player / nearest other player | same | same |
| F10/F11/F12 | self / first member of other alliance parties | same | same |
| Ctrl/Alt + 1–0 | macros | macros | macros |
| Ctrl/Alt + P/S/L/T/R | Party/Say/Linkshell/Tell/Reply drafts | shared fallback | same |
| Ctrl/Alt + A/B/C/E | attack toggle / pet commands / check / equipment | shared fallback | same |
| Ctrl/Alt + H/I/J/M/W | heal / items / abilities / spells / weapon skills | shared fallback | same |
| Ctrl/Alt + minus/V | main menu / view | shared fallback | same |
| Ctrl/Alt + D/F/G/N/Y/Z/brackets | unbound | community-only rows not implemented | unbound |

Full Num3 zoom follows both official sources, not the community Num6 typo (movement).
F11/F12 select first displayed members, **not leader flags**. F8 includes monsters
and pets, using existing targetability and 50-yalm range guards; exact retail frustum
eligibility is unverified. Plain F7–F12 are gameplay keys for layered profiles, even
when unbound; modified diagnostic/emergency shortcuts and window fullscreen controls
remain. German AltGr bracket symbols apply only to bound display shortcuts after
editor/chat routing, with physical release tracking. No global keyboard hooks.
Hide/show uses a separate transient stock-UI visibility owner and preserves other
hide requests; screenshots use the existing handler. Actions use existing service
and menu constructors. Attack/check remain available in the engaged command menu;
other menu shortcuts are gated while a menu is open. Mouse schemes and controller
camera direction are unchanged by this feature.

Exact Compact 1 assignments (autorun, R/Z, punctuation, Q/E, target cycle, Home/End),
Compact 2 simultaneous Q/E/arrow priority, rates, view cycling and moving-only autorun
still need retail validation. Full is Gordian's new-install policy, not a claim that
modern retail starts Full. The official 2012 new-character default is Compact 2.

Regression coverage lives in the solution: `SharedKeyboardMigrationTests`,
`KeyboardLayoutTests`, `KeyboardPresetUiTests`, `KeyboardShortcutTests`,
`StockUiKeyAssignTests`, `StockUiKeyboardChatTests`, `KeypadIdentityTests` and
`ViewportShortcutsTests`. `ViewportKeyboardRoutingTests` constructs the real window
on Avalonia's headless backend and raises KeyDown, TextInput and KeyUp through its
registered tunnelling handlers; it covers Full assignment capture, held-repeat
layout changes, release and fresh presses. These are routed-event tests, not native
keyboard injection. They cover migration, exact archive/idempotence, unknown
schemas/entries, all layout transitions, customization/unbinding, fresh-hub disk
restart, two-character sharing, stale character settings, drafts, held keys,
assignment swaps and non-keyboard preservation. Run `dotnet build GordianXI.slnx`
and `dotnet test GordianXI.slnx --no-build`. These isolated unit tests are not
Windows, physical-controller, native-compositor or in-game acceptance.

### Gamepad layout and key assignment (#21, #326)

- **Defaults** (`InputProfile.BindDefaultGamepadButtons`), retail's layout from the maintainer's checks (in-game test rounds 1-2, 2026-10-10) plus the GordianXI additions:

  | Button | In a menu | Otherwise |
  |---|---|---|
  | A / B | Confirm / Cancel | Confirm / Cancel |
  | X | page turn | main menu |
  | Y | select window | select window |
  | Back | | chat line |
  | Start | | /logout (`Logout`, a toggle: again cancels) |
  | D-pad up / down | menu cursor | cycle own party up / down including self (`TargetPartyUp` / `TargetPartyDown`; no target starts at self) |
  | D-pad left / right | menu cursor | cycle targets left / right through yourself (`TargetCursorLeft/Right`), repeating while held |
  | LT / RT | | hold for the Ctrl / Alt macro palette (`MacroPaletteCtrl/Alt`, [#339](https://github.com/jimmy58663/GordianXI/issues/339)) |
  | L3 | | lock-on with a target, /heal without one (`LockOnOrHeal`) |
  | R3 | | camera: third person -> first person -> free camera -> third person (`ToggleCameraMode`) |
  | RB | | auto-run |
  | LB | | next character (GordianXI multi-box) |

  The d-pad is two-purpose, as in retail: each direction is bound to a menu action and a targeting action, and `InputProfile.TryGetAction`'s menu context picks one. Its menu bindings are part of the gamepad layer (`BindDPadDefaults`); in rounds 1-2 they were only bound with the keyboard presets, so the gamepad reset (Controls & Input or the in-game list) dropped them (round 2, B12). Held left / right repeat the target cycle after 0.5 s, then every 0.10 s (`PlayerLocomotionController.TargetRepeatDelay` / `TargetRepeatInterval`, the maintainer's values from in-game rounds 2-4; 0.10 s is the floor they chose); the same holds for Tab / Shift+Tab. L3's "target" means a selected target, a lock-on, or a fight the server started (which lock-on then selects); the keyboard's T / keypad `*` stay plain lock-on. Earlier layouts: round 0 had L3 walk / run, RB / LB macros Alt+1 / Ctrl+1; round 1 LT / RT cycled targets and Start opened the main menu; rounds 1-2 had L3 plain lock-on and R3 reset camera. Cycle Target Left / Right (skipping yourself, Tab / Shift+Tab) and plain lock-on (T / keypad `*`) are keyboard-only: the list has no rows for them since round 4, the combined d-pad and L3 rows covering them on the pad. Walk / run keeps keypad `/` and the stick tilt (walk below `WalkTiltThreshold`).
- **Macro palettes ([#339](https://github.com/jimmy58663/GordianXI/issues/339), awaiting the in-game test):** while LT or RT is held the pad's other buttons drive nothing else (`InputState.Update`), so LT + A does not also confirm, as with retail's palette; `MacroController` reads them from `InputState.GamepadButtonsPressed`: the d-pad moves as the arrow keys (left / right pick a macro, up / down change the set) and Confirm runs the picked macro (the maintainer's retail check, 2026-10-13). On the keyboard Ctrl / Alt show the palette and Ctrl/Alt + 1..0 run macros; with Ctrl or Alt held the digits, arrows and Enter do not fall back to their unmodified bindings (`InputState.IsMacroPaletteKey`). Keys, windows and storage: [macros.md](../ui/macros.md).
- **Next character** (`InputAction.CycleCharacter`, LB) is a GordianXI multi-box function, not retail: the main window's input loop runs it for the gamepad's character with `ViewportViewModel.CycleFrom`, as Ctrl+Tab does (#151), popped-out characters included. One cycle per press: a character that takes the pad ignores the buttons still held from the previous one until they are let go (`InputState.IgnoreHeldGamepadButtons`, called by `MainWindow` when the gamepad's character changes). Round 1 cycled through every character while LB was held, because each newly focused character saw LB as a fresh press.
- **Saved profiles** move to the new buttons on load only where the old default still stands: `InputProfile.EnsureGamepadShortcutBindings` (L3 / RB / LB; an empty `CycleCharacter` entry marks it done), `EnsureGamepadRetailBindings` (LT / RT from Cycle Target, Start from the main menu; marker `MacroPaletteCtrl`), `EnsureGamepadStickBindings` (L3 from Toggle Lock-On to Lock On / Heal, R3 from Reset Camera to Change View; marker `LockOnOrHeal`), so a later choice of no button is kept. `EnsureNoHiddenGamepadBindings` (every load) takes a plain pad button off any action the list has no row for, so no button stays bound where the list cannot show it; keyboard bindings stay. `EnsureDPadBindings` runs on every load: a d-pad direction that drives nothing in one context (menu, or the rest) gets its default function there back; a direction the user gave another function in that context keeps it.
- **Retail check:** the layout above is from the maintainer's knowledge of retail; retail's PC client itself has no in-game gamepad assignment. The config list's Gamepad entry "Boots up the FINAL FANTASY XI GAMEPAD Config program" (help text 1092, ROM/165/75), the separate `FFXiPadConfig.exe`, which stores its layout in the registry (`padsin000`, `padmode000`, `padguid000` under the FinalFantasyXI key). That function order is not decoded, so retail's default button for each function (and whether L3 / R1 / L1 carry a retail function) is **not confirmed**; to check against FFXiPadConfig's defaults. The in-game `k1assign` / `k2assign` windows ("Key Assignment (Movement/Camera/Cursor, etc.)", help 277 "(Only when using compact keyboard.)"; "Key Assignment (Shortcut Commands)", help 278) are the keyboard's, opened from Misc. 2's Key Assignment row, and `keypad*` is the software keyboard; none is a gamepad editor.
- **Binding model** (`GamepadAssignments`, Engine `Input/`): one row per function; a function that does different things by context names both, menu first, as retail's own "Menu/Target Cursor Left" does ("Menu Up / Target Party Up", "Lock On / Heal (no target)"). So a two-purpose button shows on one row that says both purposes, rather than on two rows. The assignable functions (`GamepadFunction`: a label, the config row table row with retail's wording where there is one, ROM/165/74 rows 89-142, and the actions one button drives), each function's buttons in a profile, and `Assign`, which gives a function one button and swaps: another function of the same context (menu navigation vs. the rest) that had the button gets the function's previous one, and actions outside the list let it go. A function can drive actions of both contexts (Menu/Target Cursor Left = `MenuLeft` + `TargetCursorLeft`), resolved by `InputProfile.TryGetAction`'s menu context. Only plain gamepad chords are touched; keyboard bindings never. `ResetDefaults` restores the default buttons and keeps the gamepad settings.
- **The list** (Config -> Gamepad, [stock-ui.md](../ui/stock-ui.md#gamepad-key-assignment-21)): Confirm on a row waits for the next pad button (`InputState.GamepadButtonsPressed`, the edge of the effective buttons, triggers included) and assigns it to the shared profile. While it waits, and until the assigned button is let go, the pad drives no action (`InputState.SuppressGamepadActions`, set from `StockUiMenuController.IsCapturingGamepad` each tick), so assigning L3 never also toggles lock-on. The keyboard's Cancel or 5 s without a button give up.
- The Controls & Input page lists Toggle Lock-On, Change View and Next Character with their chords.
- **Keyboard key assignment ([#337](https://github.com/jimmy58663/GordianXI/issues/337), awaiting the in-game test):** Config -> Misc. 2 -> Key Assignment's Movement and Commands open retail's `k1assign` / `k2assign` windows, Default resets the keys ([stock-ui.md](../ui/stock-ui.md#keyboard-key-assignment-337)). `KeyboardAssignments` (Engine `Input/`) is the keyboard twin of `GamepadAssignments`: functions named after config rows 89-142, a key per function with a swap on conflict, keyboard chords only (gamepad and mouse untouched). While a row waits for its key `InputState.SuppressKeyboardActions` keeps every key from acting (set from `StockUiMenuController.IsCapturingKeyboard` each tick), and `InputState.KeysPressed` gives the key to assign.

### Party cycling and controller assignment compatibility

Outside menus, `TargetPartyUp` / `TargetPartyDown` start at self when no own-party member is selected, then step through own-party window order in opposite directions and wrap, including self. Members absent/unspawned in the current world and other alliance parties are excluded. Solo self does not require a party packet. Menu and sub-target cursors retain their menu context; F1–F6 remain fixed shortcuts. The initial Down-to-self expectation is owner-reported; exact cycling/wrapping still needs physical-controller and Windows in-game acceptance.

`InputProfile.EnsurePartyCycleBindings` migrates only old-default-shaped vertical D-pad pairs: Up with MenuUp/TargetParty1, Down with MenuDown/TargetParty2, without competing gameplay chords. Either cycling action's presence, including an empty entry, marks migration complete. Arbitrary custom buttons, modifiers, keyboard chords, shoulders and camera settings are not reset. Custom fixed-slot buttons remain visible as explicit F2/F3 assignment rows. A deliberate configuration identical to the old defaults is indistinguishable and migrates; a remapped fixed-slot row stays fixed-slot.

`ControllerFollowupTests` checks disconnected sessions, solo/party/wrapping/other-party targeting, absent-zone members, menu/sub-target contexts, macro suppression, fixed keyboard slots, migration, custom shoulders, disk reload and hub refresh. The owner's report that physical LB activates an RB-labelled Autorun is **unresolved**: logical SDL shoulder mapping and profile labels must not be globally swapped on that report alone. Use the existing Controls & Input live monitor to record device name, Buttons for LB then RB, and the Autorun row in the same session. This is an app-scoped observation, not a global input grab.

### Moving stands you up from /heal or /sit

- Any movement input (movement keys, turn keys, the left stick past its deadzone, auto-run) while the server reports the Healing status (S2C 0x037 status 33, LandSandBoat `xi.animation.HEALING`) sends /heal off (C2S 0x0E8, `RestMode.Off`) once, and while it reports Sit (47, `xi.animation.SIT`) sends /sit off (C2S 0x0EA) once (`PlayerLocomotionController.UpdateHealCancel`); it can be sent again only after the status has changed. LandSandBoat does not end a sit on movement itself (`c2s/0x015_pos.cpp` leaves the animation alone), so without the /sit off other players would keep seeing the character sit. The maintainer's request (round 3; /sit in #343 round 1).
- **Rooted until the stand-up ends (#343 round 1, the maintainer's retail check).** While the status is seated, and after it leaves until the drawn character has stood up (`EntityAnimationState.IsStandingUp`, the `rx2` / `si2` clip, 0.93 s / 2.0 s; [entities](../world/entities-and-animation.md)), the player neither moves nor turns (`SeatedMovementHold`, checked beside the event movement lock), so the position reported to the server does not change. Held input then moves the character. The hold ends after at most 3 s past the status change (`SeatedMovementHold.MaxStandUpSeconds`) in case the character is not drawn (culled, no model) and never plays the clip.

### Auto-run

- R (keyboard) or RB toggles auto-run (`InputState.AutorunActive`). Retail behaviour (the maintainer's check, 2026-10-10): the character runs the way it faces; left / right (A / D, read as the stick's sideways push since round 5 of the 2026-11-03 test, or the stick sideways) steer it round in an arc at the turn speed (`TurnSpeedDegreesPerSec`, full rate at full tilt) and it carries on the new way when released; running backwards (S, or the stick pulled mostly back past `PlayerLocomotionController.AutorunCancelStickY` = 0.5) ends it. Forward input keeps running. Before round 2, auto-run ran toward the camera's direction and the stick ignored it. Locked on, auto-run still runs toward the target as before.

### First- and third-person camera settings (#306)

- Camera inversion comes only from the character's Mouse/Cam. page (`conf7`) rows, as in retail (#672): Third-Person and First-Person Camera Y / X Axis, Normal or Inverted. `CharacterSession` turns the rows into a `CameraInversion` (Engine `Input/`) and sets `PlayerLocomotionController.CameraInversion` at login and on every row change. One value drives mouse look, the right stick and the compact Q / E pan keys. A row never chosen is Normal, and first person never borrows the third-person rows. The rows persist per character in `ui_settings.json`. Controls & Input has no inversion toggles any more. Each camera card shows a line pointing to Config > Mouse/Cam. instead.
- Sensitivity stays on Controls & Input, since retail has no rows for it. Mouse (`InputProfile`) and the right stick (`GamepadSettings`) each have an optional first-person set (`SeparateFirstPersonMouse` / `SeparateFirstPersonCamera`, #306). It is off by default, and first person then uses the third-person sensitivity. `UpdateCamera` picks the set by camera mode (`InputProfile.MouseCamera(firstPerson)`, `GamepadSettings.Camera(firstPerson)`).
- Before #672: #668 wrote the rows into the session's profile copy, over the Controls & Input values, and left an unchosen row to the profile, so the Controls & Input toggles looked dead once a row was set. Choosing a first-person row also turned on the separate first-person settings, and an unchosen first-person row followed third person. All three are gone.
- **Old profiles (#672):** builds before #672 always saved `invertMouseX`, `invertMouseY`, `firstPersonInvertMouseX` and `firstPersonInvertMouseY` at the top level, and `invertCameraX`, `invertCameraY`, `firstPersonInvertCameraX` and `firstPersonInvertCameraY` under `gamepadSettings`, so their presence marks such a file. This build does not read them as settings. They stay in the extension data (`InputProfile.ExtensionData`, `GamepadSettings.ExtensionData`) and are written back unchanged. When a character logs in, or the shared profile changes, `CameraInversion.FromLegacyProfile` works out what that build applied for the character. A Mouse/Cam. row the character had chosen replaced the profile value for both devices (#668). An unchosen first-person row used the device's first-person value when its separate set was on, else the third-person one (a chosen third-person row included). "Was on" means the flag as that build saved it: `InputProfile.FromJson` pins it once into the extension data (`separateFirstPersonMouseBefore672`, `separateFirstPersonCameraBefore672`), because the live flag now covers sensitivity and a player may change it before every character has logged in. An axis counts as inverted when either device had it inverted, because one row now drives both. The character's unchosen rows are then written once with those values, Normal included, and saved, so a row chosen later on this build is never taken for an old one. A row the player chose is left alone. A profile this build created (no old keys) seeds nothing. The `INPUT` log records each seed with the rows it wrote (`ThirdPersonInvertY=1 ...`).
- **Normal direction oracle:** the owner's explicit retail comparison defines third-person Left → view Right, Right → Left, Up → Down, Down → Up; first person follows the stick on both axes. Inverted reverses only the chosen axis. This is owner-provided evidence, not an independent implementer retail capture.
- SDL Y is negated on entry to `GamepadState` (up-positive, like XInput). `ViewportCamera` positive pitch looks down in orbit but up in first person. `UpdateCamera` corrects first-person pad yaw before the common yaw negation and reverses pad pitch in first-person/orbit only. Third-person X, free-camera, mouse look, normalization and settings defaults remain unchanged. Compact Q/E use the virtual right-stick X, so they take its inversion; literal directional camera actions remain unchanged, with no virtual keyboard stick Y.
- `CameraConfigMotionTests` checks all four config paths and cardinal directions in both Normal/Inverted through real locomotion into `ViewportCamera.Forward/Right`. `CameraConfigSessionTests` activates real option rows with synthetic geometry, checks live motion, persistence, fresh session loads, hub replacement, separate characters, mouse/Q/E parity and sensitivity/unselected axes. `CameraInversionTests` checks Normal with no rows chosen, one row driving mouse and pad together, and the old-profile seed (read rules, round trip, seeded once, a chosen row wins). These disconnected engine fixtures do not establish physical-controller, owner-compositor or Windows in-game acceptance.

  ```sh
  dotnet test tests/Gordian.Engine.Tests --filter 'FullyQualifiedName~CameraConfig|FullyQualifiedName~CameraInversion|FullyQualifiedName~ControllerFollowup'
  ```
- Controls & Input: "Separate First-Person Mouse Sensitivity" and "Separate First-Person Camera Sensitivity" (gamepad) reveal the first-person sensitivity; turning one on copies the shared sensitivity in, so it changes nothing until edited.

### Target cycling

`TargetCycling` (Engine) picks the target for the targeting keys, matching retail (checked in retail by the maintainer, 2026-09-29, #134).

- **Candidates:** spawned entities the server's flags leave targetable (`WorldEntity.IsServerTargetable`: not hidden, invisible, asleep, TargetOff, auto-target only or a dead monster) other than elevators and ships, with or without a name ([#747](https://github.com/jimmy58663/GordianXI/issues/747): retail on local LSB, 2026-12-05, Tabs to Sea Serpent Grotto's nameless door `_4w0`, shows it in the target window with no name and opens it on Enter, and Tabs to Al Zahbi's nameless model-52 point; the nameless banners and doors it skips carry LandSandBoat's untargetable flag, TargetOff), within 50 yalms of the player (the monster draw distance) and inside the camera's horizontal field of view, ordered left to right on screen (at the same position, nearest first). The screen side is worked out on the ground plane in the renderer's mirrored display space ((-x, z); the camera's yaw is a display-space yaw, `TargetCycling.ViewBasis`), with the orbital eye `Distance` behind the player; projecting raw world positions instead mirrors left and right and misplaces the eye (the first in-game test: d-pad reversed, only a Rarab 5 yalms away targetable). `Gather_ScreenSideMatchesTheRenderedCamera` checks the side against the display camera's own matrices.
- **A current target that leaves the screen** (or the 50-yalm range) stays in the order past the edge it left by, so the next press carries on from that side (maintainer's in-game test).
- **Tab / Shift+Tab** (`TargetNearest` / `TargetPrevious`, also the right / left triggers): with nothing targeted, the closest candidate by distance; otherwise the next candidate to the right / left of the current target, wrapping to the left-most / right-most. Your own character is never picked.
- **D-pad right / left** (`TargetCursorRight` / `TargetCursorLeft`): with nothing targeted, yourself; otherwise the next candidate to the right / left, with you in the order at your own screen position (the centre in first person); past the edge of the screen it returns to you. Profiles saved before these actions existed have the d-pad moved onto them on load (`InputProfile.EnsureTargetCursorBindings`).
- **Confirm** (every Confirm key: Enter and keypad Enter in every layout, Y and Space in the Compact layouts, gamepad A) with nothing targeted targets the closest candidate; with a target it is Confirm (talk, or the target command menu). Enter never opens the chat line ([#673](https://github.com/jimmy58663/GordianXI/issues/673); before it, only the gamepad's Confirm targeted and Enter opened chat on a fresh profile). In the Compact layouts Space is also bound to Confirm, but it opens the chat line first in every state: with a target, over the engaged command menu or any other menu, with the sub-target cursor, during an event dialog and with the log or full-screen log selected; whatever was up stays as it was under the line. Space confirms or targets only while the stock chat is hidden, or while an event's message mode (0x67) hides the log between the lines that wait for Confirm (`EventDialogController.HidesLog`): no chat key opens the line then, as it is drawn on the log and would not show (retail's behaviour there is unchecked). An event keeps running while the line is open: its waits, timed lines and end go on under it (`PlayerLocomotionController` ticks it before the chat takes the input). Evidence: the retail client under Ashita on LSB in a Compact layout (W walks), 2026-12-03, Space in each of those states opened the Say line and confirmed nothing ([#780](https://github.com/jimmy58663/GordianXI/issues/780); before it, Space confirmed the highlighted command-menu entry while engaged). A migrated legacy profile keeps its own Confirm and chat keys, so whatever it binds to Confirm follows the same rule.
- **F1-F6:** F1 targets yourself, F2-F6 (`TargetParty1`-`TargetParty5`) the other members of your own party in party window order (`PlayerActionService.SetTargetByPartySlot`); an empty slot or a member outside the zone does nothing.

### Engage versus lock-on (#137)

Evidence: the maintainer's retail recording of 2026-10-03 (29 s, an Island Rarab in a canyon, 1 fps frames f01-f29) and the maintainer's in-game description of retail lock-on (2026-10-04): "while locked on you strafe or back up while facing the target, it limits how far your camera can go left and right, and if you push it all the way left it stays there, it doesn't snap back behind the player".

**Retail-confirmed:**
- Engaging does not turn the character (f03-f05: "Start auto-attack", weapon drawn, target window turning red; the character keeps facing the camera, away from the Rarab, through f09).
- Facing away from the target the client keeps reporting "Unable to see the Island Rarab" / "is out of range" (chat from f09): auto-attack needs the player to face the target and the client does not turn you for it while not locked.
- The command menu stays open while engaged (f05-f29), so lock-on keys must work with a menu open.
- Locked on, the character circles the target facing it: forward runs toward the target, back backs away from it, left/right strafe around it (maintainer's description; f11, f19, f23 show the character side-on to the Rarab with the Rarab beside it while the player moves round it, f13 / f25 behind it).
- Locked on, the camera is limited to an arc left and right and stays at the limit when pushed (maintainer). In the recording the Rarab stays within about 100 px of screen centre (about 10 degrees) in f11-f29 while the player moves from its left (f11-f17) to its right (f21-f29).

**What GordianXI does (`PlayerLocomotionController`):**
- Engage / disengage touch only the engaged flag and target. The engaged flag is set when the server confirms the attack (S2C 0x037 status engaged), not when it is sent ([#739](https://github.com/jimmy58663/GordianXI/issues/739)); disengage clears it at once. Lock-on (`PlayerActionService.IsLockedOn`) is set by T / NumPad `*` / gamepad L3 (#326), `/lockon`, or auto lock-on, and cleared by the same key, target clear and `/attackoff`. While locked on, Cancel does nothing (it neither clears the target nor releases the lock; maintainer, 2026-10-20); without a lock, Cancel clears the target, and with nothing targeted it shrinks the log by a line.
- Auto lock-on (`AutoLockOnEngage`, `/lockon auto [on|off]`, default **on**): engaging selects the fought target if none is selected and locks on. Not a retail config row (none of the ten decoded pages has one; "Controls: Auto-target during battle" is the server's re-target flag, LandSandBoat `AutoTargetOffFlg`). Not confirmed: whether retail locks on at engage.
- Locked-on locomotion: input is relative to the target (forward toward, back away, strafe around) and the character turns to face the target at the stick-turn rate (720 degrees/s, `TurnTowards`) **only while the player is moving**, never on the engage or lock frame and not while idle. This choice is PROVISIONAL: the recording does not show when retail starts turning, so "once you move, at the stick-turn rate" was chosen over snapping.
- Locked-on camera, measured from the maintainer's retail recording of 2026-10-03 (10 fps frames, tNNN = (NNN - 1) / 10 s; 60 degree vertical field of view assumed, as the name-plate calibration does; details and constants in [calibrations](../reference/calibrations.md)):
  - *Yaw arc* (`LockOnCameraArcRightDegrees` 32, `LockOnCameraArcLeftDegrees` 31): at the right limit (10.2-10.6 s) the character stands at x = 175 of 640 (145 px left of the view centre), at the left limit (11.8-12.6 s) at x = 460 (140 px right of centre). With a 91 degree horizontal field of view that is 24.9 / 24.2 degrees of view offset, plus about 6 degrees of parallax (target about 10 yalms off per the retail distance read-out, camera about 3 yalms behind the character after the zoom) = about 32 / 31 degrees of camera yaw either side of the character-to-target line. Left and right agree within the measuring error.
  - *Pitch* (`LockOnCameraPitchMinDegrees` 0, `LockOnCameraPitchMaxDegrees` 14.5): at 17.8-18.0 s the horizon sits on the view centre (level); at 16.7-17.3 s the far horizon is 120 of 540 rows above centre (14.4 degrees down). The high value comes from the far hills' base, so it is good to a few degrees.
  - *Zoom* (`LockOnZoomFactor` 0.48, `LockOnZoomSeconds` 0.3): at engage, 4.1 s nothing, 4.3 s about 40 %, 4.4 s about 95 %, 4.5 s done; the character grows from about 125 px to 250-275 px tall (2.0-2.2 times), so the camera distance drops to about 0.48 of what it was. It eases (a smooth rise over about 0.3 s), it is not instant. Retail turns the zoom back out when lock-on ends (maintainer); the recording does not show the return, so ours eases back at the same speed. Whether retail zooms to a share of the user's distance or to a fixed one is not known (one sample). `CameraDistance` itself is never changed, so the user's distance is back when lock-on ends.
  - *Unassisted* (12-16 s, the player runs left starting from the left limit, no camera input): the camera does not turn on its own. The character crosses the screen from x = 460 to x = 180 between 12.6 and 13.8 s (the camera holds its world yaw while the player circles), then stays at x about 165-190 for 13.8-14.4 s and after, running (the camera is carried along at the limit). `ClampLockOnCamera` does exactly this: it only acts when a limit would be passed (by input or by the player's circling) and never eases or recentres. A camera already outside the arc is left alone and cannot go further out.
  - *Re-aim* (`ViewportCamera.AimPoint` / `AimBlend`, `LockOnAimWeight` 1.0): retail keeps the target within about 5 degrees of the view centre throughout (the Rarab sits at x = 290-350 of 640 in 10-18 s, run1/run2/pitch frames) while the character moves across the screen, so the view faces the target while the camera keeps orbiting the character. Measured how: yaw only. When the camera is level (17.8-18.0 s) the Rarab sits on the centre row (275 of 540), and pitched down (16.7-17.3 s) it sits 45 rows above it, so the vertical view is the camera pitch, not an aim at the target's body. Exactly at the target in yaw (weight 1): the plus or minus 5 degrees scatter looks like lag in the aim, which is not modelled. While locked the view yaw turns to the bearing from the camera to the target; the camera position, the arc (still measured from the character-to-target line), the pitch range, the zoom and the carry-along are unchanged, and the character stays on screen (at an arc limit it is about 25 degrees off the centre of a 91 degree wide view). The aim eases in and out on the zoom's smoothstep (0.3 s); the recording gives no separate evidence for the aim's transition. Not locked: `AimBlend` is 0 and the view looks at the character as before.
  - Unlocked, the camera is unchanged.
- `ToggleLockOn` with nothing selected but a server-started engagement selects the engaged target and locks on.

**Why T and NumPad `*` did nothing in-game (found 2026-10-04):** the toggle lived in `UpdateActionTriggers`, which `PlayerLocomotionController.Update` skips while a stock menu is open, and the command menu is open while engaged. It is now evaluated before that gate (`UpdateLockOnToggle`). The key path is traced in `logs/system/gordian_<date>.log` under `LOCK_ON` (`KeyDown ... reached the game input`, `Lock-on key held (...)`, `Lock-on toggled by key`). Saved input profiles with no `ToggleLockOn` binding get T and NumPad `*` on load (`InputProfile.EnsureLockOnBindings`).

**Where the zoom and aim reach the screen (found 2026-10-04):** the viewport draws with its own `ViewportCamera` (`VeldridViewportControl.Camera`, display space), fed from the controller's public values, not with the controller's private `_camera`. The first zoom and aim code only changed the private camera, so neither was ever drawn (yaw, pitch and the arc worked because they travel through `CameraYaw` / `CameraPitch`). The viewport now draws with `PlayerLocomotionController.EffectiveCameraDistance` (the zoomed distance, through its tick smoother) and calls `ApplyLockOnAim(Camera)` each frame. The zoom is logged under `LOCK_ON` (`Zoom in starts: distance a -> b`, `Zoom in done`, `Zoom out starts`, `Zoom out done`) in `logs/system/gordian_<date>.log`. `RenderedCamera_*` tests run the same path the viewport does and measure the eye that would be drawn.
