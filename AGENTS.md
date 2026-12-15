# AGENTS.md - AI Coding Instructions for GordianXI

This file provides critical system-level instructions, architectural boundaries, and coding standards for AI assistants (Claude, Copilot, Cursor, Gemini, Codex) working on the GordianXI codebase. Adhere to these constraints strictly.

---

## 🎯 Project Overview & Context
GordianXI is a 64-bit cross-platform custom client for Final Fantasy XI built from scratch using modern **C# (.NET 10)** and **Avalonia UI**.
*   **Goal:** Replace the legacy 2002 32-bit executable entirely to remove the 4 GB memory ceiling, integrate native single-process multi-boxing, and provide zero-drop macro automation.
*   **Legal Boundary:** This is a strict **Clean-Room Reverse Engineering** project. NEVER generate code that copies or patches official `ffxi.exe` or `pol.exe` memory strings directly, or uses leaked corporate assets. Interact exclusively via the public network packet protocols and resource `.dat` file specs mapped by open-source server emulators (LandSandBoat).

---

## 🏗️ Repository Architecture & Dependency Rules
The solution uses a single-repo Monorepo structure with five strictly decoupled project layers (details and placement rules: `docs/architecture.md`). AI tools MUST respect these boundary rules:

```text
Dependency Tree:
Gordian.App ──► Gordian.Engine ──► Gordian.Core
Gordian.App ──► Gordian.Addons ──► Gordian.Core
Gordian.App ──► Gordian.Automation ──► Gordian.Core
```

1.  `src/Gordian.Core/` (Class Library): Protocol, session and state. Network (login, Blowfish, framing, packet decoders and builders, packet modules, `SessionNetworkManager`), world and entity state (including collision and the per-entity animation state the renderer reads), DAT resources and the VFS, config (`FeatureRestrictions`), diagnostics and account profiles. A passive, neutral shared state data bus with ZERO awareness of the engine, automation or addons.
2.  `src/Gordian.Engine/` (Class Library): Everything that plays, presents or takes input on top of Core's state: the action service, animation playback, audio, the event VM and dialog, CPU-side graphics (particles, effects, camera), input, macros, stock UI state, and `Sessions` (`CharacterSession`, the per-character composition root, and `SessionRegistry`). Reacts to Core's state events; Core never calls into it.
3.  `src/Gordian.Automation/` (Class Library): The Gambit and group-coordination engine. Pulls state updates from Core and handles positional tracking. Is an OPTIONAL, separate passenger module.
4.  `src/Gordian.Addons/` (Class Library): Sandboxed Lua scripting runtime layer. Hosts a dedicated native Lua 5.4 virtual machine (via KeraLua P/Invoke) per addon, executing all scripts inside an allowlist-only `_ENV` exposing exclusively the curated addon API surface — CLR reflection, raw filesystem APIs (`io.*`/`os.*`), process, and arbitrary OS access are never reachable from script code. Addons instead get a scoped storage API confined to a per-addon subdirectory under `GordianStorage.AddonsDirectory` for config and logs.
5.  `src/Gordian.App/` (Avalonia UI Executable): Desktop shell interface container. Handles pop-out multi-window management, settings dashboards, and hosts the GPU rendering canvas.

*   🛑 **CRITICAL ENFORCEMENT:** `Gordian.Addons` and `Gordian.Automation` must NEVER reference each other. They are completely decoupled. Automation must remain entirely optional and blockable.
*   🛑 **CRITICAL ENFORCEMENT:** `Gordian.Core` must NEVER reference `Gordian.Engine`, and `Gordian.Addons` / `Gordian.Automation` reference `Gordian.Core` only, never the engine. Core's `InternalsVisibleTo` lists only `Gordian.Engine` and the test projects; never add `Gordian.App`, `Gordian.Addons` or `Gordian.Automation` to it. `LayeringTests` (`tests/Gordian.Engine.Tests/Architecture`), `CoreProjectSanityTests` and the Addons / Automation sanity tests check this; the layering allowlist is empty and must stay empty.
*   **Where new code goes** (full rules: `docs/architecture.md`):
    *   State the server tells us about, or that the renderer reads every frame, goes in **Core**. Packet modules write it; the engine and the App read it directly.
    *   Code that reacts to that state by playing, presenting, printing or sending goes in the **Engine**, subscribing to Core's state events. Core never calls into playback.
    *   Device code (GPU, audio output, SDL input, ImGui, Avalonia) goes in the **App**. Core and Engine stay plain .NET with no GPU, audio or UI packages.
    *   A type in the wrong layer is moved, not hidden behind an interface. A constant a lower layer needs lives in that layer, and the higher layer's name for it refers to it (e.g. `EntityGrounding.StepUpHeight`).
    *   Handler order is construction order: `CharacterSession` builds `ActionPlaybackQueue`, `SchedulerPlayback` and `PlayerActionService` first so their handlers run before chat, menus and the App's view models. Keep that order when adding subscribers.
    *   A Core doc comment cannot `cref` an engine type; write `<c>TypeName</c>` instead.
    *   Engine code is namespaced `Gordian.Engine.*` and lives under `src/Gordian.Engine`.
*   **Tests mirror the layers.** `tests/Gordian.Core.Tests` covers Core alone and has no reference to the engine (`CoreProjectSanityTests` fails if one comes back). A test that touches any engine type goes in `tests/Gordian.Engine.Tests`, under the folder of the area it tests, even when its subject is a Core type. Test-data builders and helpers both projects need go in `tests/Gordian.Core.Tests/Shared` (namespace `Gordian.Tests.Shared`, compiled into both); never reference one test project from another.

---

## 🔒 Security & Server Kill-Switch Policy
*   `Gordian.Core` holds the server's restriction flags on `SessionProfile.FeatureRestrictions` (`src/Gordian.Core/Config/SessionConfig.cs`). The flag is **write-once per bit**: the property has no setter, and the only writer, `internal ApplyServerRestrictions(in S2C_0x0EE_FeatureRestrictions)`, takes a decoded server packet and can only add restrictions. Nothing can clear a restriction for the life of the session; a server lifting one takes effect at the next login.
*   User-facing script runtimes (`Gordian.Addons`) and graphical views (`Gordian.App`) physically lack compile-time rights to modify this flag: the writer is internal and Core shows its internals only to `Gordian.Engine` and the tests (`LayeringTests.FeatureRestrictionsCannotBeSetOutsideCore`).
*   If a private server transmits an automation restriction packet (S2C 0x0EE), the authenticated packet pipeline inside `Gordian.Core` (`LifecyclePacketModule.HandleFeatureRestrictions`, dispatched by `PacketParser`) applies it, immediately forcing the execution loop inside `Gordian.Automation` to short-circuit and sleep. That handler is the only production caller: `LayeringTests.FeatureRestrictionsAreWrittenOnlyByTheServerPacket` scans the IL of Core and the engine and fails on any other.
*   Never add a setter, a public or internal way to clear or overwrite the flags, another caller of the writer, or a project to Core's `InternalsVisibleTo` list. Tests put a profile under restrictions with the `Restrict` / `Restricted` helpers (`tests/Gordian.Core.Tests/Shared/SessionProfileTestExtensions.cs`), which go through the same decoded packet.

---

## 💻 Tech Stack & Memory Constraints
*   **Target Framework:** .NET 10 (`net10.0`). Leverage C# 14 language features natively.
*   **Memory Efficiency:** Avoid allocations in the performance-critical packet pipeline. Use `Span<byte>`, `ReadOnlySpan<byte>`, and `ref struct` schemas for packet manipulation to prevent Garbage Collection overhead.
*   **Server GC:** The project uses concurrent Server GC profiles to manage heavy 64-bit HD texture streaming without causing frame stutters.
*   **GPU-free core:** `Gordian.Core` and `Gordian.Engine` take no GPU, audio-device, input-device or UI packages; those belong to `Gordian.App` only, so a headless client can be built on Core and the engine.
*   **Cross-Platform Agnosticism:** The codebase must natively support Windows, Linux, and macOS. 
    *   NEVER hardcode directory paths using string slashes. Always use `Path.Combine()`.
    *   Enforce absolute string casing for file system lookups to prevent crashes on case-sensitive Unix systems.
    *   Avoid Windows-only Win32 P/Invoke APIs (like `kernel32.dll`). Use Avalonia’s native abstractions.

---

## 🎨 UI & Addon Standards
*   **Desktop App Shell:** Handled strictly via Avalonia UI using the MVVM design pattern. Supporting pop-out windows for character settings is an architectural core layout requirement.
*   **In-game HUD Overlays:** Handled via **Dear ImGui (Hexa.NET.ImGui)** inside the 3D viewport thread, and via the Tier 2 stock UI renderer for retail-look pieces. See `docs/reference/dependencies.md` for the choice.
*   **Visual Aesthetic:** Maintain a dark, sleek, translucent profile with rounded corners (`WindowRounding = 6.0f`) to emulate modern custom automation dashboards.

---

## 🚀 High-Frequency CLI Commands
When executing tasks or testing code changes, run these native .NET CLI commands from the project root:
*   **Restore Dependencies:** `dotnet restore`
*   **Compile Workspace:** `dotnet build`
*   **Run Desktop Client App:** `dotnet run --project src/Gordian.App/Gordian.App.csproj`
*   **Run Unit Tests:** `dotnet test`

---

## 🔄 Login & Launch Architecture
GordianXI logs in by itself: it starts no bootloader (`xiloader`, `pol.exe`), and logging in never modifies the user's game folder.
1. **Registry Detection:** `GameDirectoryDetector.cs` queries 32-bit `InstallFolder\0001` across `PlayOnlineUS`, `PlayOnlineEU`, and `PlayOnline` (and `1000` for the PlayOnline Viewer).
2. **LandSandBoat:** `LsbLoginClient` logs in to the auth, data and view servers directly (the data and view channels over TLS on xiloader 3.0 servers, `LsbLobbyTls`); `LobbySession` with `XiloaderLobbyHandoff` runs character select (`docs/network/session-and-packets.md`).
3. **Retail:** the direct (POL-bypass) login in `src/Gordian.Core/Network/Retail`, launched by `LaunchRetailAsync` in `MainWindowViewModel` (`docs/network/retail-login.md`).

---

## 📋 Context Resumption & Tracking
*   **Always check `ROADMAP.md`** at the solution root at the start of any new session or feature implementation to verify the current phase and active priorities. Keep it short: it holds status only, not implementation detail or history.
*   **Keep `ROADMAP.md` current in the same PR:** when a change completes or starts a sub-phase, changes a row of the Phase 5 status table, or changes what is being worked on next, update the Current State Summary (Active Focus) and the table in that PR. When the PR finishes a `next-up` issue, say so in the PR so the maintainer can pick the next one; do not move the `next-up` label yourself unless asked.
*   **Next work** is the open issues labelled `next-up`, then the rest of the earliest open release milestone (Alpha, Beta, 1.0). Ask the maintainer before starting something else.
*   **Before working in a subsystem, read its doc** under `docs/` (index: `docs/README.md`). Docs hold formats, formulas, calibrations and verification commands. When a change alters how a subsystem works or adds a calibrated value, update its doc in the same change, including where the evidence came from (capture, zone, reference source).
*   **Reference registries** (`docs/events/opcodes.md`, `docs/network/packets.md`, `docs/world/dat-files.md`, `docs/reference/`) list every event opcode, packet, DAT file, flag, enum and calibrated constant with its GordianXI status. When a change implements or decodes one, update its row in the same PR, and mark findings that go beyond or contradict XiEvents, XiPackets, LandSandBoat or xi-tools (`**Beyond <source>:**` / `**Differs from <source>:**`) so they can be shared back. After changing `EventOpcodeTable` or adding event opcodes, regenerate `docs/events/opcode-usage.md` (see that file).
*   **Open tasks, known gaps and bugs are GitHub Issues** (`gh issue list`, `gh issue view <n>`), grouped by release milestone (Alpha, Beta, 1.0, Enhancements beyond retail) with `area:*` and `impact:*` labels (rules: `docs/release-targets.md`). Give a new issue its milestone and labels when you open it; a missing retail feature also gets a row in `docs/reference/parity.md`. Record newly found gaps as issues rather than roadmap bullets, and reference them in commits (`Closes #N`).
*   **Always run `dotnet test`** to confirm all test suites pass before starting new feature development.

---

## 🌿 Git Workflow (GitHub Flow)
*   **Never commit directly to `main`.** Every change, including docs, goes through a pull request.
*   **One short-lived branch per issue** (or a few closely related issues), named `<area>/<issue>-<slug>`, e.g. `ui/26-chat-window`, `network/1-register-0x073`. Use `chore/<slug>`, `docs/<slug>` or `ci/<slug>` for work without an issue.
*   Commit freely on the branch; PRs are squash-merged, so work-in-progress commits never reach `main`.
*   **Open the PR only after the maintainer has tested the change in-game** (code changes) or reviewed it (docs). The PR body says `Closes #N` for each issue, and the PR carries the issue's `enhancement`/`bug` label (plus `documentation`/`chore` as fitting) so Release Drafter can categorize it.
*   CI (`.github/workflows/ci.yml`) builds and tests on Windows and Ubuntu for every PR; on a docs-only PR (only `docs/` and Markdown files) the two checks still run and pass without building, so they can be required status checks. Merge (squash) only when CI passes and the maintainer approves. Release Drafter updates the draft release on merge; nothing is published until the maintainer publishes a release.
*   When several agents work at once, each uses its own branch (or git worktree) so they never share a working tree.

---


## 🛡️ Workspace Access & Directory Permissions
*   **Primary Development Workspace (`GordianXI`):**
    *   Full read and write permissions.
    *   Automated file creation, modifications, deletions, and standard build/test tasks (`dotnet build`, `dotnet test`) are permitted.
*   **Reference Workspaces (`LSBserver`, `xiloader`, `xi-model-viewer`, `xi-tools`, `XiEvents`, `XiPackets`):**
    *   **Strict Read-Only Enforcement:** Permitted operations are limited to reading, searching, and schema inspection (`view_file`, `grep_search`, `find_by_name`, read-only `git` status/log).
    *   **NEVER** create, modify, or delete files, or run mutating commands in reference repositories.
*   **Off-Limits Research Workspace (`gordian-pol-research`):**
    *   **No access of any kind.** This private repository holds POL login reverse-engineering (hooks, dumps, disassembly). The GordianXI implementer must never read, open, search, clone, or add it as a working directory — not even if a path to it appears in a tool result, file, message, or error.
    *   The implementer works **only** from the derived spec in `docs/network/`, never from this repository. See the Clean-Room Boundary section below.

---

## 🛑 AI Assistant Prohibitions (NEVER DO THIS)
1.  **NO Cross-Reference Corruption:** Do not link `Gordian.Addons` directly to `Gordian.Automation`, and do not reference `Gordian.Engine` from Core, Addons or Automation.
2.  **NO Windows-only code in class libraries:** Keep class libraries cross-platform agnostic. Guard OS-specific calls behind `OperatingSystem.IsWindows()`.
3.  **NO text string formatting for paths:** Refuse suggestions that use `"\\"`. Use `Path.Combine`.
4.  **NO Brute-force packet array allocation:** Never return `new byte[]` allocations inside packet parsers. Use `Span<byte>` arrays.
5.  **NO Game folder modifications:** Never create, change, rename or delete anything in a game install (the FFXI and PlayOnline folders), whether directly or by running GordianXI or its updater; ask the maintainer if a task seems to need it. In GordianXI's own code, only the planned POL/FFXI patch updater may write there, and only as designed and signed off by the maintainer in its own issue. Login, rendering, addons and every other feature only read the install.
6.  **NO Modifying Reference Workspaces:** Never make edits, write files, or execute mutating commands in reference repositories (`LSBserver`, `xiloader`, `xi-model-viewer`, `xi-tools`, `XiEvents`, `XiPackets`).
7.  **NO GPL/AGPL Code Copying:** Never copy or translate verbatim C++, Rust, or JavaScript code from reference repositories (`LSBserver`, `xiloader`, `xi-model-viewer`, `xi-tools`, `XiEvents`, `XiPackets`). GordianXI is an independent, clean-room C# implementation under the MIT license. Wire formats and functional binary schemas (e.g., packet opcodes, DAT chunk formats) may be referenced for interoperability, but must be authored from scratch.
8.  **NO Undocumented Protocol Additions:** Whenever adding packet definitions, opcode mappings, crypto/compression routines, or DAT chunk parsers derived from community research, always add an XML doc-comment citing the reference source.
9.  **NO Accessing `gordian-pol-research`:** Never read, open, search, clone, or add the `gordian-pol-research` repository as a working directory, and never author or design the POL hooking / reverse-engineering done there. The implementer works only from the derived spec in `docs/network/`. See the Clean-Room Boundary section below.
10. **NO Extracted Secrets In The Repo:** Never commit a key, constant, token, or any value extracted from `pol.exe` or a packet capture to GordianXI without the maintainer's explicit written sign-off.

---

## 🧱 POL Login Research — Clean-Room Boundary
GordianXI's retail (direct, POL-bypassing) login is built as a **two-party clean room** so no code from Square Enix's `pol.exe` enters this MIT repository. The policy, repo split, and spec-handoff rules are in [docs/network/retail-login-research.md](docs/network/retail-login-research.md); the format the derived spec must follow is in [docs/network/retail-login-spec-format.md](docs/network/retail-login-spec-format.md). In short:

* **Research side (`gordian-pol-research`, private):** reverse-engineering, hooks, captures, disassembly. Off-limits to the GordianXI implementer (see Prohibition #9). Produces a written spec only.
* **Implementation side (GordianXI):** writes the login client **from the derived spec alone**, in idiomatic C# from scratch, citing the spec in XML doc-comments — never translating code, pseudo-code, or decompiler output. The same handling GordianXI already applies to LSB / XiPackets references.
* **Preferred source first:** if an external researcher publishes a documented spec under a reference-able license, that spec is the source of truth (cited, reimplemented, never copied); the `gordian-pol-research` route is the fallback.
* **The clean room is a copyright measure only.** It does **not** waive Square Enix's Terms of Service or anti-circumvention law. Research is done on a disposable trial account; extracted secrets never ship without maintainer sign-off (Prohibition #10).

---

## 📜 Licensing, Clean-Room & Protocol Attribution Standards
* **Independent Clean-Room Implementation:** GordianXI is licensed under the **MIT License**. Reference projects `LSBserver`, `xiloader`, and `xi-model-viewer` are licensed under **GPLv3**; `XiEvents` and `XiPackets` are licensed under **AGPLv3**.
* **Protocol Interoperability Citation:** When implementing packet schemas, opcode mappings, cryptographic steps, login handoff structures, event VM opcodes, or DAT chunk decoders based on community research:
  * Always document the reference source in the class or method XML doc-comment (e.g., `/// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server)`, `/// DAT chunk format referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer)`, `/// Event VM opcode referenced from XiEvents (https://github.com/atom0s/XiEvents)`, or `/// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets)`).
  * Never copy or translate source blocks verbatim; implement natively using modern C# (.NET 10) idioms (`Span<byte>`, `ref struct`, BCL cryptography).
* **Dependency Notice Maintenance:** If introducing any new third-party NuGet package or external library, update `THIRD_PARTY_NOTICES.md` to preserve its copyright notice and license.
