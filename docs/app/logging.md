# Logging

How GordianXI logs, where the files go, and how to turn detail up or down (#564). The logger is `GordianLog` in `src/Gordian.Core/Diagnostics`.

## Folders

Everything lives under the user data logs folder, `GordianStorage.LogsDirectory`: `logs/` in the data root (#567, [desktop-shell.md](desktop-shell.md#data-folder-567)). That is `logs/` next to the executable for a portable copy, or, when the executable is in a protected folder, `%APPDATA%\GordianXI\logs` on Windows, `~/Library/Application Support/GordianXI/logs` on macOS (no separate `~/Library/Logs`) and `$XDG_DATA_HOME/GordianXI/logs` (`~/.local/share/GordianXI/logs`) on Linux. The Logs tab's tree and its **Open logs folder** button use the folder the running logger was given, `GordianLog.LogsDirectory`. For the maintainer's Debug build it is `src/Gordian.App/bin/Debug/net10.0/logs`.

```
logs/
├── status/    status_2026-11-14_08-39-12.log …   one file per launch, kept 7 days
├── system/    gordian_2026-11-14.log, _2, _3 …   diagnostics, kept 7 days, rolls at 20 MB
├── network/   network_2026-11-14.log …           packet detail, opt-in, kept 7 days, rolls at 20 MB
└── chat/<server>/<world>/<character>/2026-11-14.log   chat logs (#565), never deleted
```

- **`system/`**: every category except status messages and packet detail. The file is named by the date a line is written, so a session that runs past midnight moves to the next day's file. When a file reaches the size cap the next lines go to `_2`, `_3`, and so on; a second launch on the same day continues the newest file.
- **`network/`**: the detail (Trace and Debug) of the network categories `NET`, `PARSER`, `CRYPTO`, `DISPATCHER` and `WIRE`: datagram headers, sub-packets, unhandled packet ids, key exchange. Off by default. Their Info, Warn and Error lines (login steps, zone transitions) go to the system log as usual, and also here when the file is on, so it reads on its own.
- **`status/`**: the messages the user was shown in the Profiles and Launch status box (and the Controls tab's status line), one file per launch named by its start time. They are not repeated in the system log.
- **`chat/`**: the per-character chat logs (see [Chat logs](#chat-logs)).

At startup the writer thread deletes `system/`, `network/` and `status/` files last written more than 7 days ago. It never touches `chat/`, the pre-#564 files at the top of `logs/` (`gordian_system_<yyyyMMdd>.log`, kept by hand because some are cited as calibration evidence), or any other file.

## Chat logs

Every line a character's in-game log shows (say, shout, yell, tell, party, linkshell, unity, assist, emotes, NPC dialog, system, combat and battle messages, client notices and errors) is also written to `chat/<server>/<world>/<character>/<yyyy-MM-dd>.log` (#565, #639):

```
[21:05:09] [Tell] Gemini>> meet at the Home Point
[21:05:12] [Combat] Gemini hits the Wild Rabbit for 12 points of damage.
```

- **`<server>/<world>/<character>`** is the character's `CharacterFolderKey`, the same folders as its config ([desktop-shell.md](desktop-shell.md#character-config-folders-charconfig)): `<server>` is `Retail` for a retail profile and the server host in lower case for a LandSandBoat profile, with `_<port>` added for a port other than 54231 (`AccountProfile.ServerFolderName`, #683; an older build's `chat/<host>/` moves there once, [desktop-shell.md](desktop-shell.md#character-config-folders-charconfig)), and `<world>` is the character's world from the lobby (`LobbyCharacter.WorldName`). The same character name on two servers or two worlds never shares a file. Names keep their casing; characters a file system rejects become `_`, an empty name becomes `Unknown`, and a Windows device name such as `Con` gets a trailing `_` (`GordianStorage.SafeFolderName`, shared with the per-character config folders, [desktop-shell.md](desktop-shell.md#character-config-folders-charconfig)).
- **The date** is the local date the line was logged, so play past midnight moves to the next day's file. Chat files never roll by size and are never deleted.
- **The text** is the log line as plain text (`ChatLogFileWriter.PlainText`): element icons become their element words, line breaks become spaces, and the stock UI's drawing codes are dropped. Auto-translate phrases are written as the in-game log shows them; resolving them to words is #388.
- **How:** `ChatLogFileWriter` (`src/Gordian.Engine/Ui`), built by `CharacterSession`, listens to `StockUiChatLog.LineAdded` and hands each formatted line to `GordianLog.Chat`; the logger's writer thread opens and appends the files, so the network thread never waits on disk, and `Shutdown` flushes them.
- **Older builds' logs** (`chat/<server>/<character>/`, no world folder, and a LandSandBoat host with the casing it was typed in) move into the character's folder the first time it logs in (`ChatLogFiles.MoveLegacy`, called from `CharacterSession` before the first line). The old server folder is matched ignoring case, a day the new folder already has keeps its file and the old one moves in beside it as `<yyyy-MM-dd>_2.log` (never merged, so no line is lost or repeated), empty old folders are removed, and each old folder's move is logged under `STORAGE` with its file count; a file that can't be moved gets its own warning. A file that can't be moved stays where it is and is tried again at the next login. Tested in `ChatLogFilesTests`.
- **Setting:** `"ChatLog": false` in `logging.json` turns it off (on by default).

## Line format

```
[08:39:14.512] [INFO] [NET] [Gemini] First datagram from the new map server accepted (Seq=3); zone transition complete.
```

Time, level, category, then the character tag when the line was logged inside a character's scope (see below). An error with an exception carries the full `ToString()`, stack trace included, on the following lines. Status lines are shorter, `[08:39:14] message`, and carry no character tag: each message names its own profile or character (`[Gemini] Session disconnected.`), and the UI thread that shows it may be running another session's work.

## Levels and categories

Levels, lowest first: `Trace`, `Debug`, `Info`, `Warn`, `Error`, plus `Status` for user-facing messages (never filtered). Each category has a minimum level; a line below it is dropped before its interpolated message is formatted (`GordianLog` takes `$"..."` through interpolated string handlers, so a disabled line costs one lookup and no allocation).

The default minimum is `Debug` in Debug builds or with `GORDIAN_DEBUG=1`, otherwise `Info`. Built-in overrides for the categories that flooded the log (measured from the maintainer's 2026-11-13 session log: 680,057 lines, 108 MB, of which `DEBUG NET` 437k, `INFO Locomotion` 149k, `DEBUG Graphics` 50k, `DEBUG ENTITY` 19k, `DEBUG GPU_TEX` 6.5k):

| Category | Built-in minimum | Why |
|---|---|---|
| `LOCOMOTION` | Warn | an Info line per remote entity movement packet |
| `GRAPHICS` | Info | per-frame and per-draw detail |
| `ENTITY` | Info | per-entity update detail |
| `GPU_TEX` | Info | per-texture upload detail |
| `NET`, `PARSER`, `CRYPTO`, `DISPATCHER`, `WIRE` | Debug only into `network/` | packet detail |

The bounded wire trace (the first 20 map datagrams each way after login and each zone line, headers and sub-packets) uses its own `WIRE` category. It is a network category, so it goes to `network/` with the other packet detail; turn the network file on to capture it.

Category names are `UPPER_SNAKE` constants in `LogCategories` (`src/Gordian.Core/Diagnostics/LogCategories.cs`). Add a constant there instead of passing a new string literal. Categories that only the logger and shell use: `APP` (startup, shutdown, unhandled exceptions), `AVALONIA` (Avalonia's own warnings and errors, such as binding errors, forwarded by `AvaloniaLogSink`), `LOGGING` (retention, dropped records), `PROFILE` (profile storage, and the profile master key: where it is kept, its move into the OS key store, a store that is locked or refuses access, an unreadable key set aside, a key file set to owner-only, a secret that does not decrypt; #531), `STATUS` (status messages). `STORAGE` is written by the per-character folder code: Core's `CharacterConfigStorage` and `ChatLogFiles` when they move older builds' files, `ServerFolderMigration` when it moves a host folder to `<host>_<port>` (#683), and `CharacterSession` when it names a character's folder at login (#639) and when it seeds a character's camera zoom from its profile (#680). At startup it also says where the data root and settings folder are, and logs each step of the data root migrations (#567) and the `logging.json` migration (#693).

## Settings

The `logging` section of `app_settings.json` in the settings folder (`GordianStorage.UserSettingsDirectory`, `settings/` in the data root; #693, [desktop-shell.md](desktop-shell.md#app-settings-and-the-application-tab-693)). Every field is optional; a missing one keeps the built-in default, so the file never freezes an old default. The section does not exist until something saves it. `Program.Main` reads it before logging starts and passes it to `GordianLog`; the Logs tab's **Logging settings** (#566, [desktop-shell.md](desktop-shell.md#status-box-and-logs-tab-566)) edits it and applies it live through `GordianLog.ApplySettings`, rewriting only this section. A section that does not read falls back to the defaults with a warning, and the file's other sections keep their values. Names are read in any case.

```json
{
  "windowingBackend": "Auto",
  "logging": {
    "defaultLevel": "Info",
    "categories": { "LOCOMOTION": "Info", "GRAPHICS": "Debug" },
    "networkFile": true,
    "chatLog": true,
    "retentionDays": 7,
    "maxFileBytes": 20971520
  }
}
```

**Migration from `logging.json`.** Earlier builds kept these settings in their own `logging.json`. At startup, when `app_settings.json` has no `logging` section and `logging.json` exists in the settings folder (the settings copy below brings it from the old folder), its settings become the section and the file is renamed `logging.json.migrated` (`AppSettings.LoadWithMigration`, logged under `STORAGE`). A `logging.json` that does not read is left as it is, with a warning. `LoggingSettings` itself stays in Core (`Load`, `Parse`), so a headless client on Core can keep its own file.

Turning `NetworkFile` on lowers the network categories to `Debug` unless `Categories` gives one its own level.

Environment overrides, for development:

| Variable | Effect |
|---|---|
| `GORDIAN_DEBUG=1` | default level `Debug` in a Release build |
| `GORDIAN_LOG_NETWORK_DISK=1` | network file on, whatever the `logging` section says |
| `GORDIAN_LOG_CONSOLE=1` | also write every line to standard output |

`GORDIAN_LOG_TO_DISK` is gone: the system log is always written.

## Character scope

Multi-box sessions share one process, so lines carry the character they belong to. `SessionNetworkManager.LogScope` (also `CharacterSession.LogScope`) is named from `CharacterName`.

- The network loops (inbound read, outbound flush, the 0x00A retransmit tasks) call `GordianLog.SetFlowScope(LogScope)` once at the top, so everything they run, including every packet handler in Core and the engine, logs under the character.
- A session's state change (`SessionNetworkManager.CurrentState`) runs its handlers inside that session's scope, whichever thread changes it (a disconnect from the UI, another session's cleanup).
- Synchronous per-character work on a shared thread wraps itself in `using (GordianLog.BeginScope(session.LogScope))`; `MainWindow`'s input loop does this around `CharacterSession.Update`. A thread scope does not survive an `await`.

## Writing

Records go onto a bounded queue (65,536) and one background thread writes them, flushing whenever the queue is empty. If the queue is ever full the record is dropped and counted, and the writer logs `N log record(s) dropped` under `LOGGING`. `GordianLog.Flush()` waits until everything logged so far is on disk; the shell calls `Shutdown()` on exit and flushes from the unhandled-exception handler. Files are opened shared, so they can be read and tailed while the client writes them.

Before `GordianLog.Initialize` runs nothing is logged, so tests and tools that use Core never write into a real logs folder.

## Status messages

`MainWindowViewModel.StatusMessage` and `ControlsInputViewModel.StatusMessage` write every non-empty message to the status file as it is set (`GordianLog.Status`), including a repeat of the previous one, so callers set it only when there is something new to say: a session's state change sets it for the states that have a message, and a disconnect once (`MainWindowViewModel.SessionStateStatus`). A failure the user has to act on is a status message and also leaves a `Warn` or `Error` with the technical detail in the system log, since the system log does not repeat status messages.

## Verification

```bash
dotnet test tests/Gordian.Core.Tests --filter "FullyQualifiedName~Gordian.Core.Tests.Diagnostics"
```

`GordianLogTests` covers level gating (a disabled interpolated line is not formatted), routing of each category to its file, status files per launch, the character tag and full exceptions; `LogFilesTests` covers rolling, write-date naming, retention (chat is never deleted) and `LoggingSettings` files; `AppSettingsTests` covers the `logging` section, a bad section falling back on its own and the `logging.json` migration; `ChatLogFilesTests` covers chat folder naming.

```bash
dotnet test tests/Gordian.Engine.Tests --filter "FullyQualifiedName~ChatLogFileWriter"
```

`ChatLogFileWriterTests` covers the line format and plain text, per-day files across midnight, separate files per character, the setting and logout.
