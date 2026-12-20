# Dependencies

> Scope: every third-party package GordianXI references or has chosen for later, with its version, the latest stable release, licence, maintenance state and the decision taken. Stable releases only, no previews. Checked against NuGet and GitHub on 2026-10-05 for [#263](https://github.com/GordianXI/GordianXI/issues/263). Licence notices live in [THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md).

## Referenced packages

"Before" is the version at the start of #263; "Now" is the version after its PRs.

| Package | Before | Now | Latest stable (date) | Licence | Maintenance | Decision |
|---|---|---|---|---|---|---|
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter | 12.1.2 | 12.1.3 | 12.1.3 | MIT | Active | **Updated** ([PR #273](https://github.com/GordianXI/GordianXI/pull/273)) |
| Avalonia.Wayland (+ NWayland 0.11.0) | not referenced | 12.2.0 | 12.2.0 | MIT | Active; the backend is new in Avalonia 12 | **Added** (App only) for the opt-in native Wayland shell and viewport, `GORDIAN_WAYLAND=1` ([#687](https://github.com/GordianXI/GordianXI/issues/687)). The viewport and the window icon reach the window's `wl_surface` and `xdg_toplevel` through its internals, and use NWayland's public bindings (NWayland is not referenced directly, so it follows Avalonia.Wayland), so a bump needs `AvaloniaWaylandHandlesTests` and a run on Wayland that checks the viewport and the window icon ([viewport-and-terrain.md](../rendering/viewport-and-terrain.md#linux-wayland-viewport-687)) |
| AvaloniaUI.DiagnosticsSupport | 2.2.3 | 2.2.3 | 2.2.3 (2026-06-21) | Not stated in the package; Debug builds only (excluded from Release output) | Active | Keep |
| Veldrid, Veldrid.SPIRV | 4.9.0 / 1.0.15 | NeoVeldrid, NeoVeldrid.SPIRV 1.2.1 | 1.2.1 (2026-08-09) | MIT | Veldrid unmaintained since 2023-02; NeoVeldrid active | **Replaced** with the maintained fork, same API; no Metal backend, so macOS uses Vulkan through MoltenVK ([#262](https://github.com/GordianXI/GordianXI/issues/262), [PR #274](https://github.com/GordianXI/GordianXI/pull/274)) |
| Veldrid.ImGui | 5.72.0 | removed | 5.72.0 | MIT | Tied to Veldrid | **Removed**: unused (the Tier 3 pass is a stub). See [ImGui](#hud-and-addon-ui-imgui-and-stock-ui-sprites) ([PR #274](https://github.com/GordianXI/GordianXI/pull/274)) |
| Silk.NET.SDL | 2.23.0 | ppy.SDL3-CS 2026.1002.1 | 2026.1002.1 (2026-10-02) | MIT (SDL3: zlib) | SDL2 maintenance-only; ppy.SDL3-CS actively released (used by osu!framework) | **Replaced**: gamepad driver on SDL3 ([#261](https://github.com/GordianXI/GordianXI/issues/261)) |
| Silk.NET.OpenAL | 2.23.0 | 2.23.0 | 2.23.0 (2026-01-23) | MIT | Active | Keep |
| Silk.NET.OpenAL.Soft.Native | 1.23.1 | 1.23.1 | 1.23.1 (2024-04-23) | LGPL-2.0-or-later (OpenAL Soft, loaded dynamically) | Packaging updated rarely | Keep |
| xunit | 2.9.3 | xunit.v3.mtp-off 4.0.1 | xunit.v3 4.0.1 (2026-09-12) | Apache-2.0 | v2 superseded by v3 | **Replaced** ([PR #275](https://github.com/GordianXI/GordianXI/pull/275)). The `mtp-off` variant keeps `dotnet test` on VSTest, so CI and coverlet.collector are unchanged; plain `xunit.v3` needs `dotnet test` in Microsoft Testing Platform mode on the .NET 10 SDK |
| xunit.runner.visualstudio | 3.1.4 | 4.0.0 | 4.0.0 (2026-08-15) | Apache-2.0 | Active | **Updated** with the v3 move ([PR #275](https://github.com/GordianXI/GordianXI/pull/275)) |
| Microsoft.NET.Test.Sdk | 17.14.1 | 18.10.1 | 18.10.1 | MIT | Active | **Updated** ([PR #275](https://github.com/GordianXI/GordianXI/pull/275)) |
| Hexa.NET.ImGui (+ HexaGen.Runtime 1.1.21) | not referenced | 2.2.9 | 2.2.9 (2025-10-10), wraps Dear ImGui 1.92.2b | MIT (native `cimgui`: Dear ImGui and cimgui, MIT) | Active, essentially one maintainer | **Added** for the Tier 3 overlays ([#30](https://github.com/GordianXI/GordianXI/issues/30)), as chosen below. 2.2.9 was still the latest stable on 2026-10-12 (a 2.2.10 prerelease exists); it covers everything the overlay needs, so the `dear_bindings` fallback was not taken. Bump when a newer stable lands |
| QRCoder | not referenced | 1.6.0 | 1.6.0 (2024-06-30) | MIT | Active | **Added** (App only) to draw the two-factor setup QR code in the LSB Accounts tab ([#652](https://github.com/GordianXI/GordianXI/issues/652)); pure managed, `PngByteQRCode` needs no System.Drawing, so it runs on every platform. **Held at 1.6.0** (2026-12-13, [#1266](https://github.com/GordianXI/GordianXI/pull/1266)): from 1.7.0 its `net6.0` build pulls System.Drawing.Common 6.0.0 and Microsoft.Win32.SystemEvents 6.0.0 onto every platform. Our code never loads them, but they are out-of-support .NET 6 packages. Dependabot ignores QRCoder >= 1.7.0; replacing it (preferably with a maintained package without stale dependencies) is [#1268](https://github.com/GordianXI/GordianXI/issues/1268) |
| coverlet.collector | 6.0.4 | 10.1.0 | 10.1.0 (2026-09-27) | MIT | Active | **Updated** and kept for coverage (`dotnet test --collect:"XPlat Code Coverage"`; not used by CI yet) ([PR #275](https://github.com/GordianXI/GordianXI/pull/275)) |

NeoVeldrid pulls in further Silk.NET 2.23.0 packages, including the native MoltenVK (macOS), shaderc and SPIRV-Cross libraries (Apache-2.0); see THIRD_PARTY_NOTICES.md.

## Algorithms ported from other projects

| Algorithm | Source | Licence | Used in | Notes |
|---|---|---|---|---|
| AMD FidelityFX CAS (Contrast Adaptive Sharpening) | [GPUOpen-Effects/FidelityFX-CAS](https://github.com/GPUOpen-Effects/FidelityFX-CAS) (`ffx_cas.h`) | MIT | `SceneScaler`'s resample shader, the Sharpness setting ([#742](https://github.com/GordianXI/GordianXI/issues/742)) | GLSL written from CAS's math, not translated from its source; GordianXI's changes are in the class comment and [viewport-and-terrain.md](../rendering/viewport-and-terrain.md#sharpness-742). No package or native library; notice in THIRD_PARTY_NOTICES.md. FSR's RCAS (#411) would reuse the setting |

## Chosen for later

| Package | Latest stable (date) | Licence | For | Decision |
|---|---|---|---|---|
| KeraLua | 1.4.10 (2026-09-12) | MIT | Phase 6 Lua 5.4 runtime | Actively released; keep as planned. Who builds and signs the native Lua binaries per OS is still open ([post-mvp.md](../design/post-mvp.md)) |
| ATRAC3 | n/a | n/a | Retail music and sound | Own clean-room decoder ([#38](https://github.com/GordianXI/GordianXI/issues/38)); no FFmpeg |

## HUD and addon UI: ImGui and stock UI sprites

Decided 2026-10-05 (maintainer), after comparing the .NET ImGui bindings for #263.

**The problem.** Dear ImGui itself is actively released upstream (1.92.x in 2026). The .NET wrappers lag: ImGui.NET's last release is 1.91.6.1 (2025-01-06, 2 commits in the six months to 2026-10), and `NeoVeldrid.ImGui` 1.2.1 is a renderer on top of that same ImGui.NET, so it carries the same lag. ImGui.NET also ships no linux-arm64 native library.

**Options compared** (NuGet and GitHub, 2026-10-05):

| | ImGui.NET | Hexa.NET.ImGui | NeoVeldrid.ImGui | Twizzle.ImGui-Bundle.NET |
|---|---|---|---|---|
| Latest stable | 1.91.6.1 (2025-01-06) | 2.2.9 (2025-10-10) | 1.2.1 (2026-08-09) | 1.91.5.2 (2025-03-07) |
| Dear ImGui version | 1.91.6 | 1.92.2b stable; 1.92.9 on its main branch | 1.91.6 (through ImGui.NET) | 1.91.5 |
| Native libraries | win x86/x64/arm64, linux-x64, osx universal; **no linux-arm64** | win x86/x64/arm64, linux x64/arm64, osx x64/arm64 | through ImGui.NET | win/linux/osx x64 and arm64 |
| Activity | Stalled | 18 commits in six months; essentially one maintainer | 93 commits in six months; mostly one maintainer | No commits since 2025-03 |
| Renderer for NeoVeldrid | none | none (write our own) | yes (`ImGuiRenderer`) | none |
| Extras | none | ImPlot, ImGuizmo, ImNodes, node editor | none | ImPlot, ImGuizmo |

**Decision.**
1. **Dear ImGui through Hexa.NET.ImGui**, pinned to its latest stable release. It tracks upstream most closely and covers every target platform. Its stable 2.2.9 wraps Dear ImGui 1.92.2b (about August 2025, so roughly a year behind upstream) against ImGui.NET's 1.91.6 (end of 2024), and its main branch already carries 1.92.9; a new Hexa stable release is the trigger to bump. If none arrives by the time Tier 3 work starts, weigh the `dear_bindings` fallback then. We write the NeoVeldrid renderer ourselves, clean-room from Dear ImGui's documented backend contract (estimate 600-800 lines plus the 1.92 dynamic-font / `ImTextureData` texture updates). Hexa's API differs from ImGui.NET's (generated, pointer-heavy), so nothing is written against ImGui.NET first. ImGui serves Gordian's Tier 3 overlays (performance overlay, debug windows), `gordian.imgui` for Gordian addons, and the Ashita flavor's `imgui` adapter.
2. **Fallback if Hexa stalls:** generate our own thin binding from Dear ImGui's `dear_bindings` (MIT, from the Dear ImGui project) and build the native library per OS in our CI. Keeping our renderer and `gordian.imgui` independent of Hexa's types where practical keeps that switch small.
3. **Stock UI sprites for Gordian addons:** Gordian addons also get an API onto the Tier 2 stock UI renderer (retail-look windows, frames, fonts and sprites from the UI DATs), so an addon can look like the stock interface. Only the Gordian flavor gets it; Windower and Ashita addons keep their own APIs. Built-in Gordian HUD pieces use the same renderer by default (legacy parity).
4. **Not chosen:** Avalonia rendered into the viewport (possible later for in-game settings panels, not per-frame HUD), RmlUi (no maintained .NET binding), Myra (built around MonoGame/FNA/Stride), NoesisGUI and Ultralight (proprietary), CEF (size), Nuklear/microui (same binding problem, less active upstream). These options were not checked in depth on 2026-10-05.

Design detail: [ui/stock-ui.md](../ui/stock-ui.md#tier-3-overlays-and-stock-ui-suppression) (Tier 3) and [design/post-mvp.md](../design/post-mvp.md) (`gordian.imgui`, `gordian.ui`).

## Build tools

| Tool | Version | Licence | Used for |
|---|---|---|---|
| CycloneDX .NET tool (`CycloneDX`) | 6.2.0, pinned in `package-release.yml` (`CYCLONEDX_VERSION`) | Apache-2.0 | Release SBOMs (#278). Not shipped, so not in THIRD_PARTY_NOTICES |
| `actions/attest` | v4 (Dependabot keeps it current) | MIT | Build provenance and SBOM attestations (#278) |

Each download's SBOM (CycloneDX 1.7) is in its signed attestation, not attached to the release (#1404): `gh attestation verify <file> -R GordianXI/GordianXI --predicate-type https://cyclonedx.org/bom --format json` prints it. Releases up to v0.0.5 also have it as a `.cdx.json` file, and their attestations are under the account that signed them (`--owner jimmy58663`). It lists every NuGet package of `Gordian.App` and its project references for that runtime, about 55 components. Native libraries appear as the packages that carry them (`Silk.NET.OpenAL.Soft.Native`, `ppy.SDL3-CS`, `Silk.NET.MoltenVK.Native`, `Silk.NET.Shaderc.Native`, `Silk.NET.SPIRV.Cross.Native`), not as separate files. The Debug-only `AvaloniaUI.DiagnosticsSupport` and the test packages are excluded. Bump `CYCLONEDX_VERSION` by hand: Dependabot does not see it.

## Staying current

Dependabot ([.github/dependabot.yml](../../.github/dependabot.yml)) checks NuGet and GitHub Actions every Monday. Each family arrives as one grouped PR: `avalonia`, `graphics` (NeoVeldrid), `silk-net`, `test-tooling` and `other` for NuGet, plus one PR for all actions. Each ecosystem has at most one Dependabot PR open, and the PRs carry the `chore` label for Release Drafter. A Dependabot PR is handled like any other: CI must pass, and an update that touches the app (Avalonia, graphics, Silk.NET) is tested in-game before it merges. Update this table when one lands. Dependabot only proposes stable releases while we are on stable ones; the "Chosen for later" rows are checked by hand when starting a phase.

Dependabot ignores new major versions of the .NET runtime packages (`System.*`, `Microsoft.Extensions.*`): they stay on the runtime's major version (10.x for `net10.0`) and still get its patch and minor releases. When the projects move to a new `TargetFramework`, bump these packages to the matching major in the same PR and change nothing in the ignore rule (decided 2026-12-13, [#1266](https://github.com/GordianXI/GordianXI/pull/1266)).

## Security scanning

Three workflows check the code and its dependencies. Actions are pinned by major version tag (`actions/checkout@v7`), or by exact version where the action has no major tag (`ossf/scorecard-action`); Dependabot proposes each new major. An action that needs tighter control can go to a `major.minor` tag, not a commit SHA (#441). Each workflow starts from `permissions: {}` and grants only what each job needs. How to report a vulnerability: [SECURITY.md](../../SECURITY.md).

| Workflow | Runs on | What it does |
|---|---|---|
| [dependency-review.yml](../../.github/workflows/dependency-review.yml) (#280) | Every PR to `main` | Fails the PR if it adds or updates a dependency (NuGet package or action) with a known vulnerability of moderate severity or higher, or with a licence outside the allowlist below. A docs-only PR skips the review and passes, like `ci.yml`, so it can be a required check |
| [codeql.yml](../../.github/workflows/codeql.yml) (#282) | PRs (forks included), pushes to `main`, Tuesdays | CodeQL for `csharp` (build mode `none`: no build needed; CodeQL supports C# 14, .NET 10 and `.slnx`) and `actions` (the workflows). The `c-cpp` job went with the proxy DLL. Results go to Security > Code scanning. This is advanced setup on purpose: the GordianXI organization's security configuration turns on default setup for its repositories, but default setup skips PRs from forks, where every outside contribution comes from (#965 had moved to it on 2026-12-09, and fork PRs went unscanned). The configuration lets repository admins choose, and this repository uses advanced setup. GitHub refuses this workflow's results while default setup is on, so it must stay off here |
| [scorecard.yml](../../.github/workflows/scorecard.yml) (#282) | Pushes to `main`, branch protection changes, Tuesdays | OpenSSF Scorecard: grades supply-chain practices and publishes the badge in README.md. Decisions on its findings are in the table below |

**Licence allowlist** (dependency review, SPDX ids). Anything else fails, so GPL and AGPL code cannot come in (the action cannot combine an allowlist with a denylist). A dependency whose licence GitHub cannot detect is reported but does not fail: check it by hand.

| Licence | Why it is allowed |
|---|---|
| MIT | Avalonia (including Avalonia.Wayland), NWayland, SkiaSharp, HarfBuzzSharp, Silk.NET, NeoVeldrid, ppy.SDL3-CS, the Microsoft packages, most actions |
| Apache-2.0 | xunit v3; the MoltenVK, shaderc and SPIRV-Cross natives; the Scorecard action |
| BSD-2-Clause, BSD-3-Clause | Permissive. ANGLE (`Avalonia.Angle.Windows.Natives`) is BSD-3-Clause |
| Zlib | SDL3, inside ppy.SDL3-CS |
| ISC | The Release Drafter action |
| LGPL-2.0-or-later, LGPL-2.1-or-later | OpenAL Soft (`Silk.NET.OpenAL.Soft.Native`), loaded dynamically. The package says LGPL-2.0-or-later; 2.1 is listed in case GitHub's licence data records it that way |

`AvaloniaUI.DiagnosticsSupport` declares no licence (Debug builds only), so the review reports it as unknown. Licences were read from each package's nuspec on 2026-10-05.

### Alert decisions

The open code scanning alerts were reviewed for #441 (2026-10-24). A new alert gets a row here when it is dismissed or accepted rather than fixed.

| Alert | Decision |
|---|---|
| CodeQL `cs/cleartext-storage-of-sensitive-information` (`GordianLog`) | **Fixed.** `LsbLoginClient` logged the LSB account id at login; it no longer does. Logs get attached to bug reports, so account ids, passwords and session hashes stay out of them |
| Scorecard Pinned-Dependencies | **Accepted** (maintainer, 2026-10-24). Scorecard only credits full commit SHAs, and keeping SHAs current means a Dependabot PR for every patch release. Major tags take minor and patch fixes without that churn. The risk accepted: an action's owner, or someone who takes over its repo, can move a tag. Each job's token is limited to what it needs (Token-Permissions below), which limits what a moved tag could do. Pinned-Dependencies weighs 5 of Scorecard's 100 points, so this costs at most 0.5 of the overall score |
| Scorecard Token-Permissions | **Fixed.** Top-level `permissions: {}` in every workflow; write scopes only on the jobs that use them: `checks: write` for the CI test report, `contents: write` for the release draft and the release uploads, and `id-token` / `attestations` / `artifact-metadata` for the release attestations. Scorecard may still note job-level `contents: write` in the two release workflows; that is what they are for |
| Scorecard Code-Review, Branch-Protection | **Accepted.** One maintainer: `Protect_Main` requires a PR, squash merge and both CI checks but no approving review, and the maintainer can bypass it. Scorecard scores that down by design |
| Scorecard Maintained | **Accepted.** Scorecard scores repositories younger than 90 days as 0; it clears on its own |
| Scorecard CII-Best-Practices | **Accepted for now.** An OpenSSF Best Practices badge is optional; revisit with the Phase 9 release work |
| Scorecard Fuzzing | **Accepted for now.** The packet decoders and DAT parsers read untrusted server and file input, so they are the candidates if fuzzing is added |
