# Release Targets and Issue Triage

> What goes into each release, and how an issue gets its milestone and labels. Status: [ROADMAP.md](../ROADMAP.md). The list of retail features with their status: [reference/parity.md](reference/parity.md).

## Releases

Every open issue has exactly one of these milestones. An issue with no milestone has not been triaged yet.

| Milestone | Done when | Takes |
|---|---|---|
| **Alpha (MVP)** | The [Alpha checklist](#alpha-checklist) holds on a LandSandBoat server: a player can use GordianXI as their everyday client for the core game loop without going back to the retail client. | `impact:blocker` issues, and `impact:missing` / `impact:wrong` issues that stop a checklist activity. Flaky tests and anything else that slows every PR. The release itself: downloads for Windows, Linux and macOS (#1404). |
| **Beta** | Every retail feature exists (no `missing` row in the parity inventory), nothing plays wrong, and the reasons to switch are in. | The other `impact:missing` and `impact:wrong` issues; `impact:cosmetic` issues seen in everyday play (every warp, every sword swing). Phase 6 (addons), the Phase 8 essentials, Phase 9 (installers, updates, signing). |
| **1.0** | Full retail parity, and the automation engine. | The other `impact:cosmetic` issues: looks, sounds and timing only a side-by-side shows. Phase 7 (automation, with the `FeatureRestrictions` kill switch), the rest of Phase 8. |
| **Enhancements beyond retail** | No release gate. | Opt-in improvements over retail: upscaling and anti-aliasing, HD assets, graphics presets, custom fonts, developer tools; Phase 10. Never a change to the default look (see "legacy parity first" in [AGENTS.md](../AGENTS.md)). |

### Version numbers

| Release | Version | Fixes |
|---|---|---|
| **Alpha** | v0.1.0 | v0.1.x |
| **Beta** | v0.2.0 | v0.2.x |
| **1.0** | v1.0.0, the official release | v1.0.x |

Release Drafter proposes the next patch version unless a merged PR since the last release carries the `release: minor` label, so put that label on one PR that ships in Alpha, and again in Beta.

### Alpha checklist

Each line is an activity a player does in an ordinary week. Alpha is reached when each works start to finish on LandSandBoat, over a session of several hours, with no crash, desync or lost state. How it looks next to retail does not count here. The full run before the release is tracked in #1405.

- **Start:** log in (LandSandBoat and retail), create, select and delete a character, zone in.
- **Getting around:** movement, camera and collision, zone lines, home points and survival guides, ships, airships and chocobos, elevators and doors.
- **Fighting:** targeting and the sub-target, melee, ranged attacks, magic, job abilities, weapon skills, pets and Trusts, status effects, being KO'd, raised or sent home.
- **Grouping:** party and alliance (invite, join, leave, level sync), the treasure pool and lots, the experience and loot that come from it.
- **Talking:** every chat mode, tells, linkshells, chat filters (battle included), auto-translate in chat, macros.
- **Items:** inventory and every bag, equipment and equipment sets, using items, trading, NPC shops, the Auction House, the Delivery Box, Mog House storage.
- **Story:** NPC dialog, quests and missions, events and cutscenes that play to the end, key items.
- **Crafting:** synthesis.
- **Settings:** key bindings, gamepad, the retail config options that change play.

A missing feature outside this list (fishing, bazaars, Chocobo racing) is Beta, however visible.

### The Phase 8 essentials in Beta

Logging in several characters and switching between them works today. Beta adds:

- **Sending commands to the other characters**, the way Windower's `send` addon does: a typed or macro command run by one named character, a group, or all of them.
- **Following:** retail's `/follow` (#1061), and a character following another of the player's characters across the zone.

Where sending lives is still to decide: it is input broadcasting in the desktop shell (Phase 8), not the automation engine, but whether a server's `FeatureRestrictions` may turn it off needs the maintainer's call before it is built.

## Labels

- **`area:*`** says where the work is. Every issue has at least one, except CI and release work, which is labelled `chore`.
- **`impact:*`** says what kind of gap it is, measured against retail. Every bug and every enhancement that copies retail has exactly one; chores, tests and enhancements beyond retail have none.

| Label | Meaning | Example |
|---|---|---|
| `impact:blocker` | A crash, a hang, a desync, lost state, or a core activity that cannot be done at all. | A black viewport after zoning |
| `impact:missing` | A retail feature, window or command that does not exist yet. | No bazaar; `/follow` not recognised |
| `impact:wrong` | It exists but plays differently: logic, data shown, broken text, timing that changes play. | Knockback a quarter as far; a list sorted differently |
| `impact:cosmetic` | It works and plays the same, but looks, sounds or times differently. | A button a shade darker; an effect 0.2 s early |

- **`next-up`** marks the issues chosen for the current wave. It does not replace the milestone.
- **`research`** and **`retail-verification`** are unchanged: the issue needs a format answer or a retail capture before it can be built.

## Triage

When an issue is opened, or found with no milestone:

1. Add its `area:*` label and its `impact:*` label.
2. Pick the milestone from the table above. When in doubt between two, take the later one; the issue can move up when a wave picks it.
3. A missing feature that has no row in the [parity inventory](reference/parity.md) gets one, with the issue linked.

A wave picks its `next-up` issues from the earliest open milestone first.
