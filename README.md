<p align="center">
  <img src="resources/assets/gordian_readme_banner.png" alt="GordianXI: a modern 64-bit client for Final Fantasy XI. Open source, cross-platform, native multi-boxing." width="100%">
</p>

# GordianXI

[![Target Framework](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/platform-Avalonia-8A2BE2)](https://avaloniatechnologies.com/)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/GordianXI/GordianXI/badge)](https://scorecard.dev/viewer/?uri=github.com/GordianXI/GordianXI)
[![OpenSSF Best Practices](https://www.bestpractices.dev/projects/15890/badge)](https://www.bestpractices.dev/projects/15890)

**GordianXI** is a next-generation, open-source custom client architecture for Final Fantasy XI built from scratch in modern **C# (.NET 10)**. 

By replacing the legacy 2002 executable entirely, GordianXI cuts through decades of technical debt, shifts multi-boxing from a brittle hacking exercise into a native design feature, and permanently shatters the structural memory constraints of the original client.

> ⚠️ **Disclaimer & Legal Boundary:** GordianXI is an independent, clean-room software preservation project. It does **not** contain, host, or distribute any copyrighted assets, 3D models, textures, or proprietary code belonging to Square Enix. Users must possess a legally installed, official retail copy of Final Fantasy XI. GordianXI functions purely as an alternative execution runtime that reads local resource data files directly from the user's hard drive. For comprehensive legal terms, trademark disclaimers, and reverse-engineering statutory protections, see [LEGAL.md](LEGAL.md).

---

https://github.com/user-attachments/assets/19340a71-254d-4f30-97d4-415d25863078
<p align="center"><sub><b>GordianXI in action</b> · 1080p, 30 fps, no audio</sub></p>

---

## 📸 Screenshots

Every scene below is rendered by GordianXI itself from the retail `.dat` files of a local Final Fantasy XI installation.

<!-- Gallery: add images to docs/images/ and a <td> cell per screenshot, two cells per row. -->
<table>
  <tr>
    <td align="center" colspan="2">
      <a href="docs/images/southern_sandoria_ah.jpg"><img src="docs/images/southern_sandoria_ah.jpg" alt="Southern San d'Oria auction house plaza rendered in GordianXI" width="100%"></a>
      <br><sub><b>Southern San d'Oria</b> · auction house plaza with player and NPC models</sub>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <a href="docs/images/render_scale_southern_sandoria.jpg"><img src="docs/images/render_scale_southern_sandoria.jpg" alt="The same Southern San d'Oria view at render scale 0.5x, 1.0x and 2.0x" width="100%"></a>
      <br><sub><b>Render scale</b> · the scene drawn at 0.5x, 1.0x and 2.0x the window resolution; higher scales smooth jagged edges on fences, stairs and leaves</sub>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <a href="docs/images/sharpness_southern_sandoria.jpg"><img src="docs/images/sharpness_southern_sandoria.jpg" alt="The Southern San d'Oria castle gate with sharpness Off, 0.5 and 1.0" width="100%"></a>
      <br><sub><b>Sharpness</b> · Off, 0.5 and 1.0 at 1.5x render scale; brings back detail in stonework and carvings that upscaling or supersampling softens</sub>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <a href="docs/images/mipmaps_west_ronfaure.jpg"><img src="docs/images/mipmaps_west_ronfaure.jpg" alt="West Ronfaure trees with mipmaps Off and Full" width="100%"></a>
      <br><sub><b>Mipmaps</b> · Off (the default, as in retail) and Full; Full smooths the grain in distant leaves and stops textures shimmering as the camera moves</sub>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <a href="docs/images/draw_distance_konschtat.jpg"><img src="docs/images/draw_distance_konschtat.jpg" alt="Konschtat Highlands at draw distance Minimum, Low, Retail and Extended" width="100%"></a>
      <br><sub><b>Draw distance</b> · Minimum, Low, Retail and Extended in Konschtat Highlands; Extended brings in the Crag of Dem and the far ridges</sub>
    </td>
  </tr>
</table>

---

## ✨ Core Pillars & Architectural Features

*   **⚡ Permanent 64-Bit Memory Scaling:** Compiling natively as an `x64` application completely eliminates the legacy 32-bit 4 GB RAM ceiling. GordianXI can stream extensive community high-definition texture packages and heavy zone geometries directly into memory simultaneously without encountering allocation crashes.
*   **👥 Native Single-Process Multi-Boxing:** Bypasses all unstable Windows IPC methods (`//send`) entirely. All characters exist as native entities in a single, unified memory block. While your active viewport gets full 3D rendering, background characters are transitioned into a highly efficient **"headless" state**—processing only their packet streams, positioning, and script logic to minimize hardware overhead.
*   **🤖 Integrated Group Coordinator:** Eliminates dropped macros and action synchronization lag by embedding core coordination parameters directly into a dedicated engine subsystem. Background character entities read a shared team data array instantaneously, executing synchronized actions down to the exact millisecond.
*   **🛑 Server-Authoritative Kill-Switch:** Built with a fully decoupled, optional design. Private server administrators can transmit a feature flag payload to remotely lock down or completely disable the automation engine at runtime. The client natively honors server-enforced rules without breaking core game functionality.
*   **🧩 Sandboxed Lua Scripting & Dear ImGui:** Houses a secure, allowlist-sandboxed Lua 5.4 (KeraLua P/Invoke) scripting runtime with a native Gordian addon API, plus a clearly separated compatibility layer for existing `GearSwap` profiles and Windower/Ashita-style addons — addon scripts execute inside a restricted environment exposing only a deliberately curated API surface, with no path to the .NET CLR, raw filesystem APIs, or OS process control. Addons instead get a scoped, quota-bound storage API confined to their own data directory for config and logs. It includes a native **Dear ImGui** layer (Hexa.NET.ImGui) to render modern, rounded, translucent HUD overlays with zero Garbage Collection allocation overhead.

---

## 📈 Six Characters on One PC

How GordianXI compares with six Windower clients, measured on retail with six characters standing in Port Jeuno.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/performance-six-characters-dark.svg">
  <img alt="Six characters on one PC: GordianXI uses 2.1 GB of memory against Windower's 5.0 GB, 0.5 CPU cores against 4.1, 0.36 GB of graphics memory against 0.96 GB, 29% graphics card load against 50%, and changes zone in 3.1 s against 15 s." src="docs/images/performance-six-characters-light.svg">
</picture>

- **Memory:** six characters in GordianXI use about as much memory as two and a half Windower clients (2.1 GB against 5.0 GB).
- **Processor:** about an eighth of the work, half a CPU core instead of four.
- **Graphics card:** about 40% less load and a third of the video memory, while drawing more than twice the frames.
- **Zone changes:** about 3 seconds instead of 6 to 15.

<sub>Development build, December 2026; Intel i5-12600K, RTX 3070 Ti, 64 GB. GordianXI drew one 1440p view at 144 FPS; Windower drew six windows (one 1440p, five 1080p) at 60 FPS. Method, running and uncapped figures, and caveats: [#394](https://github.com/GordianXI/GordianXI/issues/394).</sub>

---

## 🏗️ Repository Architecture

GordianXI is organized as a monorepo of five layered .NET 10 assemblies. Each layer references only the ones below it, and tests enforce the boundaries (see [docs/architecture.md](docs/architecture.md)):

```text
Gordian.App ──► Gordian.Engine ──► Gordian.Core
Gordian.App ──► Gordian.Addons ──► Gordian.Core
Gordian.App ──► Gordian.Automation ──► Gordian.Core
```

```text
GordianXI/
├── GordianXI.slnx          # Solution
├── src/
│   ├── Gordian.Core/       # Class Library: protocol, session, world and entity state, DAT resources, config, diagnostics
│   ├── Gordian.Engine/     # Class Library: playback, events, audio, input, macros, stock UI state, per-character sessions
│   ├── Gordian.Automation/ # Class Library: optional automation (Gambits, pathing, target sync)
│   ├── Gordian.Addons/     # Class Library: sandboxed Lua 5.4 addon runtime
│   └── Gordian.App/        # Avalonia UI app: desktop shell, GPU renderer, audio output, input devices, ImGui
├── tests/                  # One test project per assembly (Core, Engine, Automation, Addons, App)
└── docs/                   # How each subsystem works (index: docs/README.md)
```

*   **`Gordian.Core`:** The backbone of the application, and plain .NET with no GPU, audio or UI packages. Manages the network streams, Blowfish, UDP framing and the zero-allocation packet decoders (`Span<byte>`), and holds the neutral shared state everything else reads: world and entity state (including collision and per-entity animation state), DAT resources and the VFS, and config, including the server's `FeatureRestrictions` kill-switch. It knows nothing about the layers above it.
*   **`Gordian.Engine`:** Everything that plays, presents or takes input on top of Core's state: action and animation playback, the event VM and NPC dialog, retail sound decoding, CPU-side particles and effects, the camera, input and macros, the stock UI's state and text, and `CharacterSession`, which builds and wires one character's client. Still no GPU, audio or UI packages, so it runs headless.
*   **`Gordian.Automation`:** The tactical logic engine. Houses the FFXII-style Gambit queues, positional multi-box tracking loops, and automation threads. It reads `Gordian.Core` state as an optional passenger module and never references the engine or the addon runtime.
*   **`Gordian.Addons`:** The extension ecosystem sandbox. Isolates community-built scripts and modules, ensuring that an error or infinite loop inside a user script can never freeze the main client loop or crash the engine. Like Automation, it references `Gordian.Core` only.
*   **`Gordian.App`:** The graphical user interface built with **Avalonia UI**. Handles desktop windows and pop-out layouts for background characters, and hosts the device-facing pieces: the GPU renderer (NeoVeldrid on Direct3D 11 / Vulkan), OpenAL output, SDL gamepad input and the Dear ImGui overlay.

---

## 🗺️ Roadmap & Phase Strategy

Development follows a minimum viable product (MVP) lifecycle. Live status is in **[ROADMAP.md](ROADMAP.md)**, and open work is in [GitHub Issues](https://github.com/GordianXI/GordianXI/issues), grouped by milestone.

*   **Phases 1-4 (done):** the foundation and desktop shell, direct LandSandBoat login, the full packet engine with zone transitions, and world state with the DAT resource pipeline and VFS.
*   **Phase 5 (current focus, MVP):** the 3D viewport (zone terrain, sky and weather, entity models, skeletal and combat animation), collision, the character lobby, audio, and the retail stock UI, the last of which is still being finished.
*   **Phases 6-10 (post-MVP):** the sandboxed Lua addon runtime, the Gambit automation engine with the server kill-switch, multi-instance shell features, self-updating cross-platform packaging, and the GordianXI MCP server.

---

## 🛠️ Local Development Pre-requisites

To open, compile, and run this solution locally, you require:
1.  **[.NET 10.0 SDK](https://microsoft.com)** or newer (Targeting Long-Term Support)
2.  **[VS Code](https://visualstudio.com)** with the following extensions installed:
    *   `C# Dev Kit` (Microsoft)
    *   `Avalonia for VS Code` (AvaloniaUI)
    *   `Lua` (sumneko)

### Getting Started

Clone the repository, then build, test and run it with the .NET CLI:

```bash
git clone https://github.com/GordianXI/GordianXI.git
cd GordianXI
dotnet build
dotnet test
dotnet run --project src/Gordian.App/Gordian.App.csproj
```

Some tests read the local game data and are skipped when no Final Fantasy XI install is found; set `GORDIAN_FFXI_DIR` to your `FINAL FANTASY XI` folder if it is not found on its own (see [CONTRIBUTING.md](CONTRIBUTING.md)).

---

## 📦 Downloads

Published versions are on the [Releases page](https://github.com/GordianXI/GordianXI/releases). Releases before v0.1.0 (Alpha) have Windows and Linux files only; from v0.1.0 on, each release has these four (the "Source code" files GitHub adds are not the app):

| System | File | Start it |
|---|---|---|
| Windows (x64) | `GordianXI-<version>-Windows.zip` | Unzip it to its own folder and run `GordianXI.exe` |
| Linux (x64) | `GordianXI-<version>-Linux.tar.gz` | Unpack it to its own folder and run `./GordianXI` |
| macOS 15 or later, Apple silicon | `GordianXI-<version>-macOS-AppleSilicon.zip` | Unzip it, move `GordianXI.app` to Applications, then see below |
| macOS 15 or later, Intel (**untested**: nobody has played on one yet) | `GordianXI-<version>-macOS-Intel.zip` | As above |

Nothing else needs installing except the game itself. Windows and Linux copies keep their profiles, settings and logs in their own folder; on a Mac they are in `~/Library/Application Support/GordianXI`, so replacing the app keeps them.

**First start on a Mac.** The app is not notarized by Apple yet, so macOS says it can't check it for malicious software and doesn't open it. To allow it once:
1. Open `GordianXI.app` and close the warning (**Done**, not **Move to Trash**).
2. Open **System Settings > Privacy & Security**, scroll down to the message about GordianXI and click **Open Anyway**.
3. Confirm with your password or Touch ID.

A new version asks again. macOS may also ask whether GordianXI can use its Keychain item (the key your saved passwords are encrypted with) and reach your local network (needed for a server at home).

**First start on Windows.** SmartScreen warns because the program is not code-signed yet (#279): choose **More info > Run anyway**.

### Verifying a Release Download
From v0.1.0 on, the release notes end with a **Verify your download** section that lists each file's SHA-256. Every download also has signed build provenance, so you can check with the [GitHub CLI](https://cli.github.com/) that it was built from this repository:
```bash
gh attestation verify GordianXI-<version>-Windows.zip -R GordianXI/GordianXI
```
Add `--predicate-type https://cyclonedx.org/bom --format json` to verify and print the signed SBOM (CycloneDX: every package inside) instead.

Attestations stay under the account that signed them. Releases up to v0.0.5 were made before the repository moved to the GordianXI organization, so look those up with `--owner jimmy58663` in place of `-R GordianXI/GordianXI`.

## 📊 Performance & Telemetry Reference

GordianXI is engineered with a zero-allocation packet and simulation pipeline. For detailed metrics definitions, operational thresholds (Good 🟢, Warning 🟡, Bad 🔴), and troubleshooting runbooks, see **[docs/PERFORMANCE_TELEMETRY.md](docs/PERFORMANCE_TELEMETRY.md)**.

---

## 🤝 Contributing

Contributions from systems engineers, reverse-engineers, and community script creators are incredibly welcome. Please ensure that all contributions strictly practice **Clean-Room Reverse Engineering methodologies**. Do not reference or commit leaked material, internal company data briefs, or copyrighted binary fragments. How to report bugs, send a change, and the test policy are in **[CONTRIBUTING.md](CONTRIBUTING.md)**.

## 📄 License & Legal

* **License:** GordianXI is licensed under the [MIT License](LICENSE).
* **Credits & Acknowledgements:** We gratefully acknowledge the community research and tooling that made this possible — see [CREDITS.md](CREDITS.md).
* **Third-Party Notices:** For licenses of bundled libraries and clean-room reference project specifications, see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
* **Security:** To report a vulnerability privately, see [SECURITY.md](SECURITY.md).
* **Legal Disclaimers:** For clean-room reverse engineering protections, trademark notices, and asset policies, see [LEGAL.md](LEGAL.md).

## 🤖 AI Assistance

This project is being developed largely with the use of AI agents. All architectural decisions, code modifications, and security reviews are guided and verified by human authors.
