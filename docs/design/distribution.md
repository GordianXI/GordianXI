# Distribution, Docs Site & Registries

> Preliminary plan for how GordianXI reaches users: the public docs site, client auto-updates, the addon registry, and patch-diff tracking. Except for [Making a release](#making-a-release), which describes how it works today, nothing here is started or final; each section records the preferred route and the questions to settle when the work begins. The client updater and addon registry belong to Phases 9 and 6 ([post-mvp.md](post-mvp.md)); the docs site and patch diffs can start whenever there is time.

## Domains

Both domains are registered through Cloudflare; `gordianxi.com` redirects to `gordianxi.org`.

| Host | Purpose |
|---|---|
| `gordianxi.org` | Landing page (can later redirect to or link the docs) |
| `docs.gordianxi.org` | Public docs site |
| `addons.gordianxi.org` *(optional)* | Cached copy of the addon registry index, if raw GitHub URLs are not enough |
| `patches.gordianxi.org` *(optional)* | Patch-diff reports, kept apart from the docs (see [Patch diffs](#patch-diffs)) |

## Public docs site

**Audience:** players and addon/automation authors. `docs/` stays what it is today, internal technical notes (protocol specs, calibrations, reverse-engineering findings), and is **not** published.

**Tooling:** DocFX (a .NET tool, no Node.js toolchain to maintain) builds the site in GitHub Actions; the output is uploaded to Cloudflare as a static site. Uploading a prebuilt site means Cloudflare's own build limits do not apply.

**Source layout** (proposed folder `site/`, next to `docs/`):

```text
site/
  docfx.json
  index.md
  user/          install, first launch, account profiles, settings, troubleshooting
  addons/        getting started, manifest and permissions, API reference (generated), publishing to the registry
  automation/    gambit profiles, conditions/targets/actions, multi-box coordination, server restrictions
```

**Addon API reference.** DocFX's built-in API docs render C# signatures (`public void Send(string text)`), which is not what an addon author calls. The addon API is implemented in C# and injected into each addon's Lua environment, so there is no Lua source for a Lua doc tool such as LDoc to read either. Preferred route: mark each Lua-exposed member in `Gordian.Addons` with an attribute carrying its Lua name (e.g. `gordian.chat.send`), keep the description in its XML doc comment, and add a small generator that emits:

1. **Markdown pages** for `site/addons/api/`, showing Lua call syntax, parameters, return values, required manifest capability and an example; DocFX renders them like any other page.
2. **A Lua Language Server stub file** (`---@meta` annotations), shipped to addon authors so VS Code and other editors autocomplete and type-check the `gordian.*` API.

Both come from the same attributes, so the reference and the editor hints cannot drift. Once the stub file exists, LDoc could document it, but the generator already produces the Markdown, so LDoc adds a toolchain (Lua, LuaRocks) for no gain.

**Automation reference.** Gambit condition/target/action types can use the same attribute-and-generator approach when Phase 7 defines them.

**Open questions**
- Cloudflare Pages vs Workers static assets: Cloudflare has been steering new static sites to Workers. Check the current recommendation and free-tier limits when setting this up; the deploy step is either `cloudflare/wrangler-action` (runs Wrangler, an npm tool, on the CI runner only) or the Cloudflare REST API.
- Publish on merge to `main` only, or also versioned docs per client release?
- Publish the reference registries ([docs/README.md](../README.md#reference-registries): event opcodes, packets, DAT files, flags) as a protocol reference section for other client, server and tool authors? They are written to stand alone, cite their sources, and mark findings beyond the public references.
- The Cloudflare API token is stored as a GitHub Actions secret, limited to the one Pages/Workers project.

## Making a release

The release workflow ([package-release.yml](../../.github/workflows/package-release.yml), #1404) goes draft, build, attach, publish. Nothing builds on a merge, and publishing a release by hand builds nothing: every file must be on the draft first.

1. **Draft.** Release Drafter keeps one draft up to date on every merge. Its version is the next patch, or the next minor when a merged PR carries `release: minor` ([release-targets.md](../release-targets.md#version-numbers)). Each PR is listed once, under the first category in [release-drafter.yml](../../.github/release-drafter.yml) that has one of its labels: an enhancement that also fixes a bug is under Features. Hold other merges until the release is out: the notes list every merged PR, including ones merged after the build started.
2. **Build and attach.** Actions > Package Release > Run workflow on `main`, with the draft's tag (`v0.1.0`) and *publish* unticked. It stops before building if the tag exists or has no draft. Each platform is built, started once from its unpacked archive, and attested. Only when all four succeed does the draft get the files, and the notes their checksums. Running it again replaces both.
3. **Check** the downloads from the draft: start each from a clean folder and log in. The links in the notes' table work only once the release is published; use the files under Assets.
4. **Publish** with the command in the run's summary, not from the web page. It publishes only if the notes still hold this build's checksums, and it puts the tag on the commit that was built (Release Drafter sets the draft's target back to `main` on every merge).
   - *No checksums:* a merge made Release Drafter rewrite the notes. In the same run, rerun only the job "Attach to the draft and publish": it takes the files already built (kept for 30 days), puts the section back, and needs no new build. Then publish.

Ticking *publish* in step 2 does steps 2 and 4 in one run, with no check between; it writes the checksums again in the same call that publishes. If a workflow file changed on `main` during that run, GitHub refuses the publish (403, the job's token may not tag such a commit) and leaves the draft complete: publish it with the command.

**Trial.** The same workflow with no tag, on any branch, runs everything except the attestations (public and permanent) and the publish. Its files go to a draft of its own named "Trial build N (do not publish)", with the notes a release would have. The draft is marked as a prerelease because Release Drafter, as configured here, only updates a draft that is not one. Delete it when done. Command: `gh workflow run package-release.yml --ref <branch>`. Only maintainers see a draft, so outside testers download the run's artifacts instead.

| Download (`GordianXI-<tag>-...`) | Build | Contents |
|---|---|---|
| `Windows.zip` | `win-x64` on Windows | A portable `GordianXI` folder: the single-file executable, its native libraries, empty data folders, `LICENSE` and `THIRD_PARTY_NOTICES.md` |
| `Linux.tar.gz` | `linux-x64` on Ubuntu | The same |
| `macOS-AppleSilicon.zip` | `osx-arm64` on macOS (Apple silicon) | `GordianXI.app`, from [build-app.sh](../../packaging/macos/build-app.sh), with the two licence files in `Contents/Resources` |
| `macOS-Intel.zip` | `osx-x64` on macOS 15 (Intel) | The same |

**Licence files (#1451).** Each build job unpacks its finished archive and fails if `LICENSE` or `THIRD_PARTY_NOTICES.md` is missing from it or differs from the built commit's. The notices cover what ships, not only the direct package references: the .NET runtime is inside the executable, and several native libraries have others compiled in (`cimgui` has FreeType, libpng, zlib, bzip2 and Brotli; `shaderc` has glslang and SPIRV-Tools). Section 3 of the notices holds the long texts as the packages ship them. Compare it with the package's own file when the .NET runtime, Avalonia, SkiaSharp or Silk.NET changes version.

**Only those four are attached**, so a player has one file to choose. What was attached beside them up to v0.0.5 is elsewhere:
- **Checksums** are in the notes, in the collapsed "Verify your download" section that [release_notes.py](../../packaging/release_notes.py) writes between two comment markers. A rerun replaces what is between the markers and leaves the rest of the notes alone. After the upload, the workflow compares the SHA-256 GitHub reports for each file with the one its build runner computed.
- **SBOMs** (CycloneDX) are in the signed attestations, whole: `gh attestation verify <file> -R GordianXI/GordianXI --predicate-type https://cyclonedx.org/bom --format json`. Attestations stay under the account that signed them, so releases made before the move to the organization (up to v0.0.5) are found with `--owner jimmy58663` instead of `-R`. `-R jimmy58663/GordianXI` does not work: GitHub redirects it to the organization's repository.

The table in the notes comes from [release-drafter.yml](../../.github/release-drafter.yml); its names, the workflow's and the README's must match.

The version goes into the binaries with `-p:Version`; the first log line and the files' properties show it, followed by the commit. A local build is `0.0.0-dev`.

**The macOS bundle.**
- The executable and every `.dylib` are in `Contents/MacOS`, because the OpenAL and ImGui loaders look next to the executable. codesign wants every file there to be signed code, so nothing else goes in it. `LICENSE` and `THIRD_PARTY_NOTICES.md` are in `Contents/Resources`, copied before signing.
- It is signed ad hoc, which Apple silicon needs to run it at all. That is not a Developer ID: Gatekeeper blocks the first start ([README](../../README.md#-downloads)), and since each build has another signature, macOS treats every version as a new app and can ask again about the Keychain item.
- `LSMinimumSystemVersion` is 15.0, the highest minimum among the native libraries (`cimgui.dylib`).
- The Intel build is built and started on a `macos-15-intel` runner, but nobody has played on it. macOS 26 is the last macOS for Intel Macs, and GitHub ends its Intel runners in 2027; `macos-latest` can cross-build `osx-x64`, without the native start check.

## Client auto-updater

**Behaviour:** check for a new version at startup and from a "Check for updates" button; if one exists, show the changelog, download it, and apply it on restart.

**Preferred route:** [Velopack](https://github.com/velopack/velopack) (MIT). It covers Windows, macOS and Linux, uses GitHub Releases as the update source, and handles the parts that are hard to build ourselves: replacing a running app, restart, rollback and delta downloads. Its release tooling (`vpk`) runs in the release workflow and attaches packages and a release manifest to each GitHub Release. Add it to `THIRD_PARTY_NOTICES.md` when adopted.

**Constraints**
- Never apply an update while a game session is active.
- Update downloads are integrity-checked (Velopack's manifest carries hashes). The update check must not use the GitHub REST API, which limits unauthenticated clients to 60 requests/hour per IP; `releases/latest/download/...` asset URLs are not subject to that limit.

**Open questions**
- Code signing: without a certificate, Windows SmartScreen warns on first run and macOS Gatekeeper blocks unsigned apps unless notarized. Certificates cost money. Alpha ships unsigned on Windows (#279) and signed ad hoc on macOS (#1404); decide for Beta.
- Release channels (stable / prerelease)?
- Packaging per OS (Windows installer, macOS `.app`, Linux AppImage) comes with Velopack; see Phase 9 in [post-mvp.md](post-mvp.md).

## Addon registry

**Purpose:** the in-client Addon Browser lists available addons, installs them, and keeps them updated. Addons live in their authors' own repositories; the registry only describes them.

**Repository:** a separate repo (e.g. `GordianXI/addon-registry`) so authors can submit or update their entries by PR without touching the client repo. One file per addon:

```jsonc
// addons/<addon-id>.json  (illustrative)
{
  "id": "autotranslate-plus",
  "name": "AutoTranslate+",
  "author": "someone",
  "repo": "https://github.com/someone/autotranslate-plus",
  "description": "...",
  "versions": [
    {
      "version": "1.2.0",
      "tag": "v1.2.0",
      "url": "https://github.com/someone/autotranslate-plus/releases/download/v1.2.0/autotranslate-plus.zip",
      "sha256": "…",
      "minClientVersion": "0.9.0",
      "capabilities": ["chat.read", "ui.draw"]
    }
  ]
}
```

CI on the registry repo validates every PR (schema, the release URL downloads, the hash matches the download, the capabilities are known) and, on merge, builds a single `index.json` that the client fetches (from raw GitHub or a Cloudflare-cached copy).

**Trust model:** every installable version is pinned by tag and SHA-256 in the registry, so nothing reaches users that did not pass review; the client refuses any download whose hash does not match. Installing from branch archives (`/archive/refs/heads/main.zip`) is not supported for registry addons, because a branch can change after review. Removing or yanking a version from the registry stops new installs of it. The post-MVP plan also calls for signed registry packages, which would add a check against a compromised registry host.

**Open questions**
- Does an auto-update install silently, or ask when the new version requests more capabilities than the installed one? (Proposed: silent unless capabilities grow.)
- Review load: every addon update is a PR the maintainer merges. If that becomes a bottleneck, consider trusted authors whose PRs auto-merge once CI passes.
- Dependencies between addons, and addons that are not in the registry (local development, private-server addons): see "Custom Source Support" in [post-mvp.md](post-mvp.md).

## Patch diffs

**Goal:** publish what changed in each retail FFXI patch (items, text, other game content) faster than existing sites such as BG-Wiki and FFXIAH.

**Status: needs more discussion before building, mainly on the legal side.**

**Legal considerations**
- Diff reports of game content reproduce Square Enix's copyrighted data. Fan sites have done this for years and it is broadly tolerated, but publishing it on the GordianXI site ties a replacement-client project to data mining, which makes both a more visible target. Keep patch reports on their own host (e.g. `patches.gordianxi.org`) and possibly their own repo, so a takedown of one never affects the client, docs or registry.
- Downloading patches with an unofficial tool, or on third-party infrastructure (GitHub-hosted runners), goes further than using the official updater on a machine you own. Avoid both.
- Consider publishing structured change summaries (what changed and in which file) rather than dumping whole files.

**Route**
1. **Now (manual):** after patching normally with the official updater, run a local diff tool that compares a snapshot of the DAT files from before the patch with the patched files, decodes changed content with the existing Phase 4 decoders, writes Markdown, and publishes it to the reports site.
2. **Later (automated):** a scheduled job on a machine you own that notices a new patch (for example, a changed version file in the installed game), runs the official updater, then the diff tool, then publishes. How to detect and apply patches without someone at the machine is the main research item; driving the official updater unattended may not be practical.

A side benefit: the same diff shows which file formats a patch touched, which tells us when a GordianXI decoder may need updating.
