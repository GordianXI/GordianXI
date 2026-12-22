# Desktop Shell & Account Profiles

> Phase 1 foundation of `Gordian.App`: the Avalonia control panel, account profiles and the packet inspector. Status and open work: [ROADMAP.md](../../ROADMAP.md) and GitHub Issues.

## Foundation (Phase 1)

- Decoupled monorepo (`Gordian.Core`, `Gordian.Engine`, `Gordian.Automation`, `Gordian.Addons`, `Gordian.App`); layers in [architecture.md](../architecture.md)
- Clean-room reverse engineering boundaries enforced in `AGENTS.md`
- Modern dark HUD UI with Avalonia MVVM
- Encrypted profile storage with master AES key and defensive plaintext migration
- Account profile management (Add, Edit, Delete, Select for Launch)
- The profile editor lays its fields out in two columns (the server and accounts on the left; two-factor, login mode and game folder on the right) and drops to one column when the editor is narrower than 860 px (a `ContainerQuery` on the editor border). Save Profile and Cancel stay fixed under the scrolling form, like the launch bar under the profile list.
- Profile & Global session termination commands (`TerminateCommand`, `TerminateAllCommand`)
- Live Packet Inspector UI with Hex/ASCII view, pause/clear, and real-time capture

## View models and the UI thread (#859)

Every collection or property a view binds changes on the UI thread only. Session, world and packet events arrive on the thread that raised them (the launch task, the packet thread), so their handlers post to `Dispatcher.UIThread` before touching anything bound. Avalonia 12.2 keeps the subscriber lists of its weak `CollectionChanged` and `PropertyChanged` events in one static, unlocked pool per event type (`WeakHashList<T>.s_listPool`), so two threads raising either event at once can throw `InvalidOperationException: Stack empty` from whichever control's subscription loses the race. It does not have to be the same collection.

The crash in #859 surfaced in the State Inspector's `FilteredEntities.Clear()` at login. A temporary probe that logged every bound change off the UI thread found the other side: `MainWindowViewModel.OnSessionRegistryChanged` rebuilt the Controls page's bindings table on the registering thread, answering the same `SessionRegistered` event that clears the inspector. The probe also found the inspector's entity rows updating on the packet thread and the profile list's online lights refreshing on the registering thread (LSB, Linux, 2026-12-06). Those handlers:

- `OnSessionRegistryChanged` posts `RefreshAllStatuses`. The Controls page and the rendering session follow the console's character, which the console moves on the UI thread.
- The State Inspector's entity list and rows are UI-thread only. World events record which entities changed, or that the world was cleared, and post one flush. The flush brings those rows up to date with the shown character's world as it is at that moment (after a clear, it rebuilds the whole list from that world), so a burst of entity packets costs one dispatcher operation, and nothing from a previous character or zone survives. Switching character unhooks the previous one's world.

## Developer launch options

`--profiles-dir <path>` reads profiles from that folder instead of the `profiles` folder beside the build, and `--profile <name>` logs that profile in when the main window opens. Names are unique per launch-list folder, not overall (#638), so `--profile` also takes a path: everything before the last `/` is the folder and the rest the name (`--profile Horizon/Gordian`, `--profile Test2/Test3/Gordian`, `--profile /Gordian` for the top level). A bare name launches only when one profile has it; when profiles in several folders share it, nothing launches and the status box and log list the paths to use. Matching ignores case (`ProfilePath.Find`). Together they let a script start any build, including a worktree's, on a known test character:

```bash
dotnet run --project src/Gordian.App/Gordian.App.csproj -- --profiles-dir <path> --profile <name>
```

`--profile` takes retail and private server profiles alike, with the same checks as the Launch button; a retail profile logs in to Square Enix's live servers. Profile passwords are encrypted with the per-user master key in the OS key store (or `~/.gordian_key` without one, [Profile secrets](#profile-secrets-and-the-master-key-531)), so a shared folder works from every build under the same user. Selection state for the launch list is not changed.

**Avalonia DevTools (Debug builds only, #676)** opens with **Ctrl+Alt+Shift+D** (`Program.DevToolsGesture`). Its default, F12, is a gameplay key (#669), and Ctrl+F12 / Ctrl+Shift+F12 are viewport shortcuts. Release builds do not include DevTools.

## Data folder (#567)

Everything GordianXI writes lives under one data root, `GordianStorage.RootDataDirectory`, with the same layout whether the copy is portable or installed; only the root differs:

```
<root>/
  settings/       app_settings.json, input_profile.json, viewport_settings.json, sound_settings.json,
                  window_placements.json, known_servers.json   (GordianStorage.UserSettingsDirectory)
  profiles/       account profiles
  CharConfig/     per-character config (below)
  addons/  scripts/  screenshots/
  logs/           status, system, network, chat (logging.md)
```

| Where the executable is | Root |
|---|---|
| Any folder the user owns (portable) | the executable's own folder |
| Windows: Program Files, Program Files (x86), the Windows folder | `%APPDATA%\GordianXI` |
| macOS: inside an `.app` bundle, or under `/Applications`, `~/Applications`, `/Library`, `/System`, `/usr`, `/opt`, `/var` and `/private/var` (the temp folder, where macOS also runs a translocated, read-only copy of a downloaded app) | `~/Library/Application Support/GordianXI` (logs included) |
| Linux: under `/usr`, `/opt`, `/var`, `/etc` | `$XDG_DATA_HOME/GordianXI`, else `~/.local/share/GordianXI` |

- **Portable copies are self-contained.** Settings sit in the copy's own `settings/` folder, so two copies (say one for retail and one for a private server) run side by side without sharing the input profile, viewport, sound or window placements. Two installed copies share the per-user root. A system folder matches only as a whole path segment (`/optional` is not `/opt`).
- **Testable on any OS.** `GordianStorage.IsProtectedSystemDirectory(directory, StorageEnvironment)` and `ResolveRootDataDirectory(StorageEnvironment)` take the platform and its folders as a `StorageEnvironment`; `StorageEnvironment.Current` reads the running system. Tested in `GordianStorageRootTests`.
- **Migrations at startup** (`LegacyStorageMigration.Run`, before logging starts; each step is logged under `STORAGE` once it does, and does nothing once the files are in place; tested in `LegacyStorageMigrationTests`):
  1. *Linux and macOS, installed copies:* an earlier build installed in a protected folder kept all its data in `~/.config/GordianXI` (or `$XDG_CONFIG_HOME/GordianXI`), what .NET returns for `SpecialFolder.ApplicationData` there. Each entry moves into the new root unless the root already has one of that name (then the old one stays, with a warning); a move across file systems copies instead and keeps the original. The old folder is removed once empty. Portable copies leave it alone: it belongs to the installed copy.
  2. *Every platform:* when `settings/` has no settings file yet, the settings files are **copied** (never moved, never overwritten) from the folder earlier builds kept them in: what .NET returns for `SpecialFolder.LocalApplicationData` plus `GordianXI` (`%LOCALAPPDATA%\GordianXI` on Windows, `~/.local/share/GordianXI` on Linux, `~/Library/Application Support/GordianXI` on macOS), then `~/.config/GordianXI`. Copying lets a second portable copy, or an installed one, find them too. Only the known settings file names are copied.
  3. `logging.json` then moves into `app_settings.json` ([logging.md](logging.md#settings)).
- The startup log says which root is in use and why (`STORAGE: Data folder: ... (portable | per-user)`), and the Application tab shows the data and settings folders.

## App Settings and the Application tab (#693)

`app_settings.json` in the settings folder holds settings that belong to the whole client (`AppSettings`, `src/Gordian.App/Services`): the Linux windowing backend, the logging overrides (`logging` section, [logging.md](logging.md#settings)) and the lobby Config window's settings (`lobby` section, `LobbySettingsStore`, [character-lobby.md](../design/character-lobby.md#config-window-554)), and the install time generated for a game folder that has none (`installTime`, Unix seconds, `InstallTimeStore`, #1582; sent in C2S `0x0E0`). `Program.Main` loads it before Avalonia starts, since the windowing backend is fixed for the process once it does; the loader is plain .NET. Each top-level section loads on its own: a malformed section falls back to its defaults with a warning and the others keep their values; a missing or unreadable file means all defaults and never blocks startup. Saving writes one section and keeps the rest of the file (a section from a newer build survives); a file that is not JSON is copied to `app_settings.json.bad` first. Tested in `AppSettingsTests`.

The **Application** tab (last tab) shows the data folder, whether it is portable or per-user, and the settings folder. On Linux it also shows:

- **Windowing backend:** Auto / X11 / Wayland, saved at once (`windowingBackend`). Auto means X11 for now; it becomes "Wayland when a compositor answers" once Wayland has been tested more widely (#687), as a separate change. Precedence: `GORDIAN_X11=1` (the recovery switch for a black screen), then `GORDIAN_WAYLAND=1`, then the file, then the default (`WindowingBackendChoice.Resolve`).
- **Running: Wayland / X11:** the backend the main window actually got, also in the startup log (`APP: Windowing: ...`).
- **No compositor:** on a desktop with no Wayland compositor socket (`$WAYLAND_DISPLAY`, default `wayland-0`, under `$XDG_RUNTIME_DIR`) the choice is greyed out with a line saying so. When Wayland is asked for and no compositor answers, the client starts on X11 and the tab says "Wayland requested, no compositor found, running X11".
- **Restart to apply:** when the saved choice differs from the backend running (and no environment variable overrides it), a notice warns that relaunching logs every character out, since all characters share one process, and **Relaunch** closes this copy cleanly and then starts a new one with the same executable and arguments (`Program.RequestRelaunch`). Window placements are saved on the way out, so windows reopen where they were. A line explains why this needs a restart when the GPU backend (Graphics & Viewport) only needs the viewports reopened. Switching backends without logging characters out is out of scope (Avalonia fixes the backend per process).

Tested in `WindowingBackendChoiceTests` and `ApplicationSettingsViewModelTests`.

## Mods tab (#382)

The **Mods** tab, before Application, lists the DAT and asset packs in `resources/vfs.json` with a switch, ▲ / ▼ for the priority order, the file count and whether each is in use, plus the VFS and hot reload switches. Save writes `vfs.json`; with hot reload on it also reloads, and with it off the page says the saved changes wait for Reload DATs (or the next start). Discard and Reload DATs are beside it. How it works: [world-state-and-resources.md](../world/world-state-and-resources.md#virtual-file-system-and-asset-overrides).

## Native Wayland (opt-in, #687)

On Linux the shell runs on Avalonia's X11 backend (Xwayland on a Wayland desktop) unless the Application tab's windowing backend is Wayland or `GORDIAN_WAYLAND=1` is set (#693). Then it uses Avalonia's native Wayland backend when a compositor answers, and X11 otherwise. `GORDIAN_X11=1` forces X11 whatever is saved:

```bash
GORDIAN_WAYLAND=1 dotnet run --project src/Gordian.App/Gordian.App.csproj
```

The launcher, popups and input behave as on X11. The 3D viewport presents to a Wayland sub-surface, and a borderless viewport window is fullscreen (covering the desktop's panels), since a Wayland client cannot position itself. See [viewport-and-terrain.md](../rendering/viewport-and-terrain.md#linux-wayland-viewport-687) for how it works, the differences from X11 and the measurements. A lost compositor ends the client (Avalonia's reconnects are off).

**Window icons.** A Wayland window has no icon of its own: the compositor shows the icon of the desktop file named by the window's app id (`GordianXI`), and a portable build installs none, so KDE showed its generic Wayland icon (maintainer's test, 2026-11-28). Avalonia.Wayland 12.2 ignores `Window.Icon`, so `WaylandWindowIcon` sets it through `xdg_toplevel_icon_v1` as each window opens (a class handler on `Window.WindowOpenedEvent` in `App`): one icon for the process, from `Assets/gordian.png` at 256 and 64 pixels in `wl_shm` buffers, kept for the process's life as the protocol requires. KWin has the protocol; a compositor without it (GNOME's Mutter, for one) shows the desktop file's icon, which needs a `GordianXI.desktop` installed with the app. Checked in a nested KWin 6.8 on 2026-11-28: the launcher and the viewport window (also after closing and reopening it) show the GordianXI icon in their title bars.

## Status box and Logs tab (#566)

The **status box** under the Profiles and Launch tab lists this launch's latest status messages (the last 50, 13 px monospace, newest at the bottom, `MainWindowViewModel.RecentStatusLines`) instead of only the newest one. It is a fixed five lines tall and scrolls; it does not grow as messages arrive. **View full log** opens the Logs tab on this launch's status file.

The **Logs** tab is the second tab (`MainWindowViewModel.LogsTabIndex`):

- **Left: the logs folder.** **Open logs folder** opens `GordianLog.LogsDirectory` in the OS file manager through Avalonia's `Launcher.LaunchDirectoryInfoAsync`: the folder the logger writes to, `logs/` in the data root ([Data folder](#data-folder-567)), next to the exe or in the per-user data folder when the exe is in a protected folder (`GordianStorage.ResolveRootDataDirectory`). It is never a path built from `%LOCALAPPDATA%` or `%APPDATA%`. **Status (this session)** is pinned above the tree. The tree (`LogTreeBuilder`) lists `status`, `system`, `network` and `chat` first, then other folders, then loose files (the pre-#564 logs); files are newest first. A `FileSystemWatcher` marks it for rebuild when files appear or go, keeping expanded folders and the highlighted file; **Refresh** rebuilds it by hand.
- **Right: a terminal-style viewer.** 13 px monospace on near-black, virtualized. A file is read and its lines parsed off the UI thread (`LogFileReader`, `LogsViewModel.LoadSelectedAsync`, which logs the line count and time at Debug); one larger than 32 MB loads only its last 32 MB, which the header line says. While the file grows (this launch's status file, today's system or chat file) the view's half-second timer calls `LogsViewModel.Poll`, which reads only the appended lines; **Follow** keeps the newest in view by scrolling the viewer to its end, never `ScrollIntoView` on the last line: on a 15 MB system log that realized and recycled rows on the UI thread for up to a minute, and the game loop stalled with it (#1036). Search filters lines as you type and highlights the matching text (`LogLineSegments`, drawn by `LogLineTextBlock`); the level filter (system and network files) keeps a stack trace with the error above it. Each line is coloured per token: timestamp sage green, level by severity, category purple, character or channel teal, message by level. A newly shown file or filter starts at the top, then follows to the newest line, so a short file always sits at the top. **Copy** copies the selected lines, or all shown lines when none is selected.
- **Logging settings** (expander): the default level, per-category levels (each shows its built-in default), the network packet log and chat logs. **Save and apply** writes the `logging` section of `app_settings.json` with only what differs from the defaults and applies it to the running logger at once (`LoggingSettingsViewModel`); retention and file size keep the file's values and apply at the next launch. Details: [logging.md](logging.md).

## Character config folders (CharConfig)

Everything GordianXI keeps for one character is in one folder under `GordianStorage.RootDataDirectory` (#639): server, then world, then character:

```
CharConfig/
  127.0.0.1/            (a LandSandBoat profile's server host, default port 54231)
    Gordian/            (the world the server names)
      Akaden/
        macros.json             MacroStore
        equipment_sets.json     EquipmentSetStore
        ui_layout.json          StockUiLayoutStore
        ui_settings.json        StockUiSettingsStore (also the camera zoom, #680)
        synthesis_history.json  SynthesisHistoryStore
        spell_order.json        StockUiActionOrderStore (the one spell order, #897)
        job_ability_order.json  StockUiActionOrderStore (Job Abil., Weapon Skl. and Mount orders, #1071)
        weapon_skill_order.json
        mount_order.json
  127.0.0.1_54331/      (a second server on the same host, another port, #683)
    ...
  Retail/
    Asura/
      Akaden/
        ...
```

- **The folder key** is `CharacterFolderKey(Server, World, Character)`. `CharacterSession.Folder` builds it, and the stores and the chat logs (`logs/chat/<server>/<world>/<character>/`, [logging.md](logging.md)) both use it, so a character's config and chat logs sit under matching folders. The same character name on two servers or two worlds never shares macros, sets or layouts.
- **The server** is the launching profile's `AccountProfile.ServerFolderName`: `Retail`, or a LandSandBoat profile's server host in lower case (host names ignore case, so `Play.Example.com` and `play.example.com` share a folder on Linux too). A port other than the default 54231 is added as `<host>_<port>` (#683, through `GordianStorage.SafeFolderName`, since `:` can't be in a Windows folder name), so two servers on one host keep apart; the default port adds nothing, so those folders keep their names.
- **Moving a host folder to `<host>_<port>`** (#683): older builds named the folder by host alone. Before a non-default-port profile's character loads, `ServerFolderMigration.MoveLegacyFolders` (called by the launcher, `StartLsbSessionAsync`) moves `CharConfig/<host>/` and `logs/chat/<host>/` (matched ignoring case) to `<host>_<port>/` and logs `STORAGE: Moved '<old>' to '<new>': the server folder now names the port (#683).` It moves only when that port is the only one any LandSandBoat profile uses with the host: with two servers on one host there is no telling whose files the shared folder holds, so it stays as the default-port server's (or untouched) and the move is logged as skipped. A folder that already has the new name is never replaced, so the move happens once; a failed move is warned and tried at the next login. Tested in `ServerFolderMigrationTests` and `ChatLogFilesTests.ServerFolderName_AddsANonDefaultPort`.
- **The world** is the one the lobby's character list gives the character (`LobbyCharacter.WorldName`): a retail world such as Asura, or the name a LandSandBoat server gives its own. Both ticket builders (`XiloaderLobbyHandoff.CreateTicket`, `PolLobbyHandoff.CreateTicket`) copy it to `MapSessionTicket.WorldName`, and the launcher passes it to `CharacterSession` as `worldName`. Every server type gets the world folder, retail and LandSandBoat alike.
- **Names** go through `GordianStorage.SafeFolderName`: casing is kept, characters a file system rejects become `_`, an empty name becomes `Unknown`, and a Windows device name gets a trailing `_` on every platform (a character named Con keeps its files in `Con_/`, since Windows can't make a `Con` folder). `CharacterConfigStorage` builds every path with `Path.Combine`.
- **Camera zoom** (#550, #680) is saved per character in `ui_settings.json` (`StockUiSettings.CameraZoom`: the base distance in yalms and whether the view is first person), not on the launch profile, since one account holds several characters. `CharacterSession` restores it before the first frame and saves it once it has settled for `PlayerLocomotionController.ZoomSaveDelaySeconds` (1 s) and at logout; a character that never zooms writes nothing, and Reset All in the config menu leaves it. **Seed:** older builds saved one zoom on the profile; a character with no zoom of its own starts from it once (`AccountProfile.LegacyCameraZoom`, read from `CameraZoom` in `profiles.json`, logged `STORAGE: '<character>': camera zoom seeded from the launching profile`). This build never writes that field: it stays in the file as it was, so each of the account's characters can seed from it, until a later build drops it. Tested in `CameraZoomSessionTests` and `ProfileStorageServiceTests.LegacyCameraZoom_IsReadAndKept_ButNeverAdded`.
- **An unreadable `ui_settings.json`** is copied to `ui_settings.json.bad` before the defaults are used (`StockUiSettings.LoadOrDefault`, #672), as the input profile does (#358), because the next save writes the defaults over it. Tested in `StockUiSettingsLoadTests`.
- **Older builds** kept each kind of file in its own flat folder named by character only (`macros/<name>.json`, `equipment_sets/`, `ui_layouts/`, `ui_settings/`, `synthesis_history/`). Those files carry no server or world, so the first character of that name to log in, anywhere, takes them: `CharacterConfigStorage.Resolve` moves the file into that character's folder when the character has none there yet, logs `STORAGE: Moved '<old>' to '<new>'.`, and removes the old folder once it is empty. A same-named character elsewhere then starts empty. If the move fails, the character keeps using the old file until the app closes (logged as a warning), and the move is tried again at the next launch. Tested in `CharacterConfigStorageTests` (the paths and the move), `CharacterConfigMigrationTests` (each store taking an old file) and `CharacterConfigStoresTests` (the separate folders per server and world). Each login logs `STORAGE: '<character>' keeps its config and chat logs under '<server>/<world>/<character>'.`, or warns instead when the server or world name is missing.

## Profile secrets and the master key (#531)

The secrets in a profile (`Password`, `PolPassword`, `OtpSeed`) are always encrypted in `profiles.json`: AES-256-GCM, each value with its own random salt and nonce and a key derived by PBKDF2-SHA256 (100,000 iterations) from one 32-byte master key (`ProfileCrypto`; `AccountProfile.SealSecret` / `OpenSecret` write and read them). The cipher is symmetric and stays as it is. Where the master key is kept (`MasterKeyStore`, `MasterKeyResolver`, `src/Gordian.Core/Profiles/KeyStorage`):

| System | Store | Where |
|---|---|---|
| Windows | DPAPI, current user (`ProtectedData`, `DpapiMasterKeyVault`) | `~/.gordian_key.dpapi`, readable only by that Windows user |
| macOS | login Keychain (Security.framework `SecItem*`, `MacKeychainMasterKeyVault`) | generic password, service `GordianXI_MasterAppKey`, account `MasterKey` |
| Linux | Secret Service through `libsecret-1.so.0` (non-variadic `secret_password_*v_sync`, `LibsecretMasterKeyVault`) | schema `net.gordianxi.MasterKey`, `application = GordianXI_MasterAppKey`, default collection |
| Any, without a store | the key file, as earlier builds kept it | `~/.gordian_key` (64 hex digits, set to `chmod 600` on Linux and macOS whenever it is created or used), with a `PROFILE` warning |

The OS libraries are called directly, guarded by `OperatingSystem.Is*()`; DPAPI comes from the `System.Security.Cryptography.ProtectedData` package. A Linux system without libsecret or a running Secret Service (a minimal window manager, SSH, a container) uses the key file.

The launcher reads `profiles.json` on a background task once its window is up (`MainWindowViewModel.LoadProfilesAsync`), because decrypting the secrets looks the key up and a keyring may first ask to unlock. The status box says "Reading the saved profiles..." meanwhile, and nothing writes `profiles.json` until the list has loaded (`ProfilesLoaded`). On Linux the lookup first searches without unlocking (`secret_password_searchv_sync`, `SECRET_SEARCH_ALL`): no item means no prompt at all, and an item means one unlock prompt at most.

- **A store that holds the key but refuses it this session** (`VaultReadStatus.Refused`, PR #830): a locked gnome-keyring or KWallet whose unlock prompt was cancelled (the search found our item, but the lookup brought nothing back or failed), Deny on macOS (`errSecUserCanceled`, -128), a Keychain that can't ask now (`errSecInteractionNotAllowed`, -25308, e.g. started over SSH) or can't be unlocked (`errSecAuthFailed`). Then:
  - No key is made, in the store or in a file; no key file is written or changed, and nothing is renamed or moved aside (`MasterKeyStore.IsLocked`, the resolution has no key).
  - Profiles load with their secrets held exactly as saved (`AccountProfile.SecretsLocked`): a ciphertext loads as empty, legacy plain text as itself. They are not marked for re-entry, no `.undecryptable` copy is made, and every save writes the held values back unchanged.
  - Those profiles can't launch ("can't be read while the OS key store is locked or refuses access: unlock it (or allow GordianXI access) and restart GordianXI"). The editor refuses to save a typed or changed password or key, and the LSB Accounts tab's updated password is not saved to the profiles, each with a status message. A secret can never be written as plain text: one that can't be encrypted is not saved.
  - The status box shows the store's message ("`<store>` is locked or refused access to the profile master key (...). Unlock it (or allow GordianXI access) and restart GordianXI.") and names the waiting profiles. The next start with the store unlocked reads everything as before. There is no Retry button: the key is looked up once per run.

- **Migration:** an existing `~/.gordian_key` next to a working store is written into the store, read back, and deleted only when the read matches (logged `PROFILE: Moved the profile master key from '<file>' into <store> and deleted the file.`). If the store refuses it, the file stays and is used. A leftover file holding the store's key is deleted; one holding a different key is left alone with a warning.
- **An unreadable key is never overwritten.** A key file that isn't 64 hex digits, or a DPAPI blob that no longer decrypts (an administrator reset the Windows password), is renamed to `.corrupt` (then `.corrupt2`...) and a new key made. A Keychain item is set aside by renaming its account to `MasterKey.corrupt-<time>`. A libsecret entry can't be set aside: it is left as it is and the key file is used. A refusal is never treated as damage (see above). Each case is logged as an error and shown in the status box (`MasterKeyStore.Problem`).
- **A value that does not decrypt** (a lost or different key) loads as empty, never as the ciphertext, so ciphertext is never sent as a credential. The profile is marked `SecretsNeedReentry` (saved in `profiles.json` while true), the status box names the profiles that need their secrets entered again, and launching one is refused with that reason (`AccountProfile.GetLaunchProblem`). Saving the profile from its editor clears the mark. Before the empty values are saved, `profiles.json` is copied once to `profiles.json.undecryptable`, so with the old key put back the secrets can still be recovered.
- **Legacy plain text** from a profile saved before encryption is read as it is only when the value can't be ours (`ProfileCrypto.LooksLikeCiphertext`: not base64 of more than the 44 bytes of salt, nonce and tag); the next save encrypts it.
- Tested in `MasterKeyResolverTests` (the store, the migration, the corrupt key, a refused store and the key file's mode, with a fake store, plus the real DPAPI store on Windows) and `ProfileSecretsTests` (including `LockedStore_LeavesTheSavedSecretsUntouched`, through `MasterKeyStore.LockedStoreForTests`). Tests use a random per-run key (`TestMasterKeyIsolation`) and never touch the real store. The Keychain and libsecret stores need a check on macOS and Linux.

## Screenshots

`/screenshot [hide] [name]` saves the viewport's next frame as a PNG in the `screenshots` folder under `GordianStorage.RootDataDirectory`, and the chat log prints the saved path.

- **`hide`** saves the 3D scene without the stock UI and overlays, which also leaves out name plates.
- **File names** follow Windower: `img_yyyyMMdd_HHmmss.png`. A name may use letters, digits, `-`, `_` and `.`, so it can't leave the folder. An existing file is kept, and the new one takes a numbered name (`shot-2.png`).
- **No stall:** `ViewportScreenshot` copies the swapchain image to a staging texture before presenting and reads it on the next frame, when the GPU has finished. `PngEncoder` then runs on a worker thread.
- **The frame is exact:** it is read inside the client, so it has no mouse cursor and doesn't depend on window position. Outside tools can't do this reliably: `ffmpeg`'s window capture returns black frames for the viewport.

Checked on Vulkan and Direct3D 11 (Valkurm Dunes, 2026-11-06). Retail's `/screenshot` under Windower gave no reply and no file we could find, so this follows Windower's own screenshot naming.

## Profile list and editor (#527)

The Profiles and Launch tab shows one of two views. The **launch list** fills the tab: folders, drag and drop, launch checkboxes, the **+ New Profile** button and the launch bar. **+ New Profile** or a card's **Edit** (or **Copy**) swaps it for the **editor**, and Save or Cancel swaps back (`MainWindowViewModel.IsEditorOpen` / `IsListVisible`). A new profile goes in the folder highlighted in the list (or the folder of the highlighted profile), the root otherwise. After that, dragging moves it: the editor has no folder field.

The editor's **Server** toggle (`AccountProfile.ServerType`) decides which fields show. Save keeps only the chosen type's fields.

| Field | Retail | LandSandBoat | Stored as |
|---|---|---|---|
| Profile Name | ✓ | ✓ | `ProfileName` |
| Server Host and Port | | ✓ (required) | `ServerHost`, `ServerPort` (54231) |
| Advanced: data and view ports | | ✓ | `DataPort`, `ViewPort` (0 = 54230 / 54001) |
| POL ID, POL Password | ✓ (8 and up to 16 characters) | | `PolId`, `PolPassword` (encrypted) |
| Square Enix ID / Account Name, Password | ✓ (ID up to 16 characters) | ✓ | `Username`, `Password` (encrypted) |
| Two-factor authentication | ✓ | ✓ | `TwoFactor`, `OtpSeed` (encrypted) |
| Login: Character Select / Auto-Login | ✓ | ✓ | `LoginMode`, `CharacterName`, `CharacterSlot` |
| Game Folder | ✓ | ✓ | `GameDirectory` |
| Send rate: Retail (every 0.4 s, the default) / PacketFlow (every 0.25 s, detectable on retail) | ✓ | ✓ | `SendCycle` ([#991](https://github.com/GordianXI/GordianXI/issues/991), [session-and-packets.md](../network/session-and-packets.md)) |

The retail field limits come from [retail-login-spec.md](../network/retail-login-spec.md) section 6.1. **Show passwords** reveals the password fields and the authenticator key.

- **Profile names are unique within their launch-list folder**, ignoring case (#638): `Horizon/Gordian` and `Retail/Gordian` can both exist, but a second `Gordian` in `Horizon` cannot. Save refuses a clash ("A profile named '<name>' already exists in '<folder>'. Choose another name.") and a name with `/` or `\`, which separate folders in a profile path. Copy picks a name free in the source's folder (`<name> - Copy`, then `- Copy 2`), and a new profile from the LSB Accounts tab adds a number when its folder has the name. Dragging a profile into a folder that has its name is refused with a message, and so is renaming a folder onto an existing sibling when a profile name would then be in it twice; otherwise the rename merges the two folders (subfolders of the same name merge too).
- **Hidden profile id.** Every profile has a stable id (`AccountProfile.Id`, a GUID in `profiles.json`), and the editor and online status track a profile by it, so a rename or move keeps them on the same profile. `ProfileStorageService.Load` gives a profile from an older store (or one whose id another profile already has) a new id and saves the store, so ids stay the same between launches. The id is never shown, never typed (`--profile` takes a name or path) and never a file or folder name; per-character data lives in readable server and character folders (#639). A profile's path as shown in messages is `ProfilePath.Format`: `<folder>/<name>`, or the name at the top level.

- **Two-factor modes** (`TwoFactorMode`):
  - **None**: no code is sent.
  - **Authenticator key (automatic)**: the Base32 key from the authenticator setup is stored, and the code is computed at every login (`TotpEngine`). The key must be at least 16 Base32 characters; spaces, dashes and `=` padding are ignored. The card shows the current code.
  - **Enter code at launch**: the card gets a 6-digit code box. Launch uses the code once and clears it (`AccountProfile.EnteredOneTimeCode`, never saved), so a later login, such as the return to character select after Log Out, needs a new code typed on the card. A profile in this mode with no valid code is not launched.
  - Switching modes keeps a stored key, because an authenticator key is hard to get again.
- **Default FFXI install** (the Profiles and Launch tab, above the list; `ProfileStoreDocument.DefaultGameDirectory` in `profiles.json`, #652): the install new profiles start with and the one a profile without a folder uses (`GameDirectoryDetector.DetectGameDirectory`: this folder, else the registry's). Off Windows there is no registry, so this is where the install is set once; empty shows the registry's install as the placeholder. A Linux player with retail's client and a private server's own client (Horizon) sets the retail one here and the other on that server's profiles.
- **Game Folder** starts as the default install in a new profile; change it for a separate install, such as a private server's own client: Horizon ships one with changed DATs applied through XIPivot, and it can lag behind retail. Empty means the default install. Save checks that the folder has `VTABLE.DAT` and `FTABLE.DAT`, and a 📦 on the card marks a profile whose folder differs from the default. The LandSandBoat lobby login reports this install's FFXI version (`patch.cfg`), and a launch stops if it can't be read ([session-and-packets.md](../network/session-and-packets.md#lobby-over-tls-xiloader-30-656)). One install is loaded at a time (`AppResourceManager`): the zone, model and UI caches and the static DAT loaders are shared by all sessions, so two installs are never mixed. A launch loads the profile's folder (or the default install when it has none), and opening the viewport with no lobby or character loads the default install. The install switches without a restart (#665), but only while nothing uses the loaded one: no viewport window open (the lobby reads the DATs too), no character logged in (collision and events read them with every window closed) and no launch still logging in (`AppResourceManager.LaunchHold`, so one batch never switches under itself). Otherwise the profile is not launched, with a message naming both installs: "Close the game windows and log out of the characters on '<A>' to switch." Switching only happens when an install is about to be used: changing a profile's folder or the default install in the settings switches nothing until the next launch or empty viewport. A switch resets the shared DAT caches (`ResourceManager.ResetSharedCaches`, the same reset `/reloaddats` runs), points item names and the sound library at the new install, disposes the old manager and logs `RES: install switched '<A>' -> '<B>'`. Cache generations are unique across the process, so everything keyed by `CacheGeneration` (GPU model keys, the stock UI library, item icons, footwear) rebuilds as after a VFS reload. The GPU texture, model and zone caches live on the shared graphics device, which is disposed with the last viewport window, and a switch waits until it is gone. Two installs at the same time need a second portable copy of GordianXI (#567). Tested with two fake installs (`AppResourceManagerSwitchTests`).
- **Retail launch.** A retail profile logs in directly ([network/retail-login.md](../network/retail-login.md)). No bootloader is started and the game folder is not changed.
- **Older profiles** load without the new fields and keep working:
  - Without a server type, a profile is LandSandBoat when it names a server host and retail otherwise.
  - The removed `BootloaderPath` and `Arguments` fields are ignored when a file loads and dropped when it is saved. They are not migrated: the bootloader launch was never distributed.
  - A stored key means the authenticator-key mode.
  - Without a send rate, a profile sends at retail's rate.
  - The old Folder Group, Target Bootloader and Custom Arguments fields are gone from the editor.

## LSB Accounts tab (#652)

The second tab (`LsbAccountsViewModel`) manages LandSandBoat accounts as xiloader's menus do, over the xi_connect account commands ([session-and-packets.md](../network/session-and-packets.md#account-management-652)). Retail accounts are managed on Square Enix's account website and are not here.

- **Server and account.** Host, auth port and account name, typed or filled from a saved LandSandBoat profile (which also fills its password). The tab lists the saved profiles of this account on this server (same host, auth port and account name, case-insensitive).
- **Create account.** Password and confirmation (6-32 printable ASCII characters; names 1-16). On success the editor opens on the Profiles tab with a new profile filled in: name (numbered if taken), server, ports, account, password and the default install (`MainWindowViewModel.OpenPrefilledProfile`); nothing is saved until Save. With **Set up two-factor for the new account** ticked, the two-factor setup below runs first (QR code and key, Fill code, Confirm); the new profile gets the key in Authenticator key mode, and the editor opens from **Continue to the new profile** under the recovery code, so the code is seen before the tab changes. Cancel, or a setup the server refuses, opens the profile without two-factor.
- **Change password.** Current password, new password and confirmation, and the two-factor code if the account has one. With **Update saved profiles of this account** on (the default), the new password is saved to those profiles.
- **Two-factor.** **Set Up Two-factor** shows the server's key as a QR code (QRCoder, rebuilt `otpauth://` link) and as text in groups of four with **Copy key**; **Fill code** makes the current code from that key (or from a saved profile's key), and **Confirm Two-factor** turns it on. The login is unchanged until it is confirmed; Cancel leaves it off. On confirmation the recovery code is shown once (with **Copy recovery code**; never saved), and with Update saved profiles on the profiles get the key in **Authenticator key (automatic)** mode, so GordianXI makes their codes. **Remove Two-factor** and **New Recovery Code** take a current code or the recovery code; removal also clears the profiles' key. When no code is typed, a saved profile's key makes one.
- Passwords and keys are stored only in profiles (encrypted, as the editor stores them). The server's certificate is trusted on first use with the same prompt and `known_servers.json` as the login.

## Profile character and online status (#179, #180)

- **Choosing the character (LandSandBoat).** A profile picks its character by `CharacterName` and/or `CharacterSlot` (editor drop-down "Character Slot": "Not set" or 1-16, stored as 0-16; it and the name field show only for Auto-Login). The slot is the 1-based position in the xi_view `0x20` list as the select screen shows it, counting free slots, so a character stays in slot 3 when slot 2 is empty (`LsbLoginClient.ParseCharacterSlotList`, `LsbCharacterSlot`). `ChooseCharacter` order: name (any case), then slot, then character id, then the first character (with a warning). A slot that is empty or past the list **throws** ("Character slot N is empty or not on this account") instead of logging in as another character. `CharacterSlot` is stored in the profile JSON next to the name; a profile saved before it existed has no key and loads as 0, so old profiles behave as before. The log line `LSB_LOGIN: Character choice: requested name=... slot=... -> slot N 'Name' (ID ...)` shows what was chosen. The editor's login mode radio picks "Character Select screen" or "Auto-Login" (`LoginMode`, saved with the profile; Auto-Login needs a name or a slot). A profile saved without the field auto-logs in when it names a character and opens the character select screen otherwise ([character-lobby.md](../design/character-lobby.md#launch), #32); before #32 such a profile logged in as the first character. Not done: listing the account's characters in the editor.
- **Online status** is per profile, not per account. `CharacterSession.ProfileId` (and `ProfileName`, for messages) is set when a profile launches the session; `SessionRegistry.IsProfileOnline(profileId, profileName, characterName)` matches that id (#638: names repeat across folders), or, for sessions without a tag (retail handoff), the profile's character name (or profile name). The account is never matched, so two characters of one account (multi-box) each show their own state in Profiles and Launch. Terminate on a profile ends only its own session. A launch is skipped when the profile is already online, and again after login if the resolved character id is already in the game (`IsCharacterIdActive`), which covers two profiles that resolve to the same character.

- **Trusting a server's certificate (#445).** The first LandSandBoat login to a server whose TLS certificate does not verify (usually a self-signed `login.cert`) shows a modal over the main window: "Trust the certificate of host:port?" with its SHA-256 fingerprint, subject, issuer and validity (selectable, so it can be compared with what the operator publishes). "Trust this certificate" pins it for that server and the login continues; "Don't connect" stops the login ("Login stopped: the server's certificate was not trusted."). A pinned server is not asked about again. If its certificate changes, the modal comes back with a red border, "Certificate of host:port changed", and the old and new fingerprints. The password is never sent before the server is trusted. Mechanism: [session-and-packets.md](../network/session-and-packets.md#auth-handshake-xi_connect).
- **One session per account.** LandSandBoat (like retail) denies a second login on an account and drops the first, so `MainWindowViewModel.GetLaunchSkipReason` refuses to launch a profile whose account already has a live session (`SessionRegistry.TryGetActiveAccountSession`): "Account 'X' already has a character in game (Knot). Skipped.". This is the only launch path (Launch selected). Online status and Terminate stay per profile. Detecting the first session being dropped by the server is not handled yet (separate issue).
- **Logins run in parallel by account ([#1385](https://github.com/GordianXI/GordianXI/issues/1385)).** A launch of several profiles, retail and LandSandBoat alike, logs in the profiles of different accounts at the same time, each account starting 0.5 s after the one before (`LaunchSchedule.DefaultOffset`) so the login servers don't get every login in the same moment. Profiles of one account still log in one after another, in launch order, so the one-session check above sees the first in game before the next starts; with only an offset, the second would log in over the first. Accounts match as the check does, ignoring case. A failed login reports its error and the others go on. Each LandSandBoat login has its own `LsbLoginClient` (it carries the install's FFXI version). Untrusted server certificates are asked about one at a time (`ServerCertificatePrompt`): before #1385 a second question replaced the one on screen and refused it, and logins that meet the same certificate together now get one question and share its answer. Before #1385 every profile of a launch waited for the one before; a retail login spends about 6-7 s before it reaches the FFXI lobby, so six took a minute or more. Profiles that open character select each get their own screen, queued in the viewport (see [character-lobby.md](../design/character-lobby.md), Several lobbies at once); before, the second was skipped. Checked by `LaunchScheduleTests`, `ServerCertificatePromptTests` and the lobby queue tests in `ViewportViewModelTests` / `ViewportWindowManagerTests`.
- **Saving keeps the position.** Editing a profile without changing its folder puts it back at its old index in its folder (or the tree root) and in `Profiles`; a folder change appends it to the new folder.

## Viewport window shell (#319, #320, #302, #380)

- **Graphics backend:** chosen once, when the first viewport window creates the shared device. Settings > Display and the floating pill's **Graphics** drop-down change the saved choice; **Reopen viewport to apply** (shown only when the choice differs from the running backend) closes and reopens the main window and the pop-outs with the sessions connected. Details: [viewport-and-terrain.md](../rendering/viewport-and-terrain.md) (backend selection).
- **Floating pill:** its header has minimise and close buttons for the viewport window (useful in borderless and full-screen modes, which have no title bar). Closing leaves the sessions connected; Settings > Open Viewport Window reopens it.
- **PiP deck:** live thumbnails of the background characters ([viewport-and-terrain.md](../rendering/viewport-and-terrain.md#live-pip-thumbnails-302)).
- **ImGui input:** interactive Tier 3 overlays get the mouse and keyboard when visible; Ctrl+Shift+F11 shows a test window.
