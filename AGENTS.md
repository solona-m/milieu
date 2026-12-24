# Milieu

Guidance for AI coding agents working in this repository. This file
(`AGENTS.md`) is the canonical copy; `CLAUDE.md` imports it via `@AGENTS.md` so
Claude Code (and its sub-agents) load it. Keep it lean: deep detail belongs in
`docs/` (including `docs/adr/`) and the code. This file is the map.

## Rules — non-negotiable

These apply to **every** agent, the main agent and any sub-agents it invokes.

1. **Use the project's canonical commands.** Build, run and test only through
   the documented commands (see *Commands*). If a needed capability has no
   command, STOP and report the gap (Rule 2) rather than substituting raw shell.

2. **If a command or tool fails — or succeeds without doing what it should —
   STOP and report it; never silently work around it.** Give the exact step and
   its full output. Do not retry with different flags or skip the step.

3. **Feature work runs on its own branch off `test`.** Standing permission:
   create a feature branch from `test` at the start of a feature, before
   planning. Commit only there; never commit feature work directly onto `test`
   or `main`. At the end, after the review (Rule 4), merge the branch back into
   `test` locally.

4. **Get reviewed before merging; never push unless asked.** Work is merged into
   `test` only after a passing `code-critic` review of the current commit. Any
   commit made after the review needs a re-review. There is no pre-push hook.

5. **Every build meant for the game is loadable there.** Bump
   `Plugin.BuildNumber`, build Release, and make sure the output is at
   `E:\repos\Milieu\Milieu\bin\Release\win-x64` (the primary checkout's build
   output, the path the game dev-loads). From a worktree, copy the build there
   and check the copied `Milieu.dll` timestamp.

## Project Overview

Milieu is a Dalamud plugin for FFXIV (C# 14, .NET 10, x64, ImGui via Dalamud
bindings, Dalamud.NET.Sdk 15) that replaces the backdrop with an HDRI or
panorama image. The image is projected onto a sphere drawn as a game VFX
(`.avfx` model particle + `.atex` texture), either as a large outdoor sky dome
or a small dome for room interiors. The technique follows the "Pickles Venue"
mod: a unit-sphere model particle whose UV set scales U by 2, textured with an
8192x4096 BC7 equirectangular image.

**Before building features, read the product docs** in `docs/product-context/`.
Architecture decision records are in `docs/adr/`.

## Commands

- `dotnet build Milieu/Milieu.csproj -c Release` — build
- `dotnet test Milieu.Tests/Milieu.Tests.csproj -c Release` — run all tests (the full suite: before a release tag)
- `dotnet test Milieu.Tests/Milieu.Tests.csproj -c Release --filter "Speed!=Slow"` — the quick suite: before every push
- all checks: same as run all tests (the build treats warnings as errors)
- run: bump `Plugin.BuildNumber`, build, output at `E:\repos\Milieu\Milieu\bin\Release\win-x64` — the game dev-loads it (no app URL; verification is in game)
- stop: none — unload the plugin in game via `/xlplugins`
- single test: `dotnet test Milieu.Tests/Milieu.Tests.csproj -c Release --filter "FullyQualifiedName~PluginManifestTests"`
- reference-parity tests (run before code review): set `MILIEU_REFERENCE_AVFX` / `MILIEU_REFERENCE_ATEX` to an extracted "Pickles Venue" `ve0002.avfx` / `Sky1.atex` and `MILIEU_HDRI_SOURCE_DIR` to the source images (and optionally `MILIEU_EXR_SAMPLES_DIR` to a folder of real `.exr` HDRIs, with `<stem>.piz.exr`/`<stem>.zip.exr` pairs), then filter `FullyQualifiedName~Reference|FullyQualifiedName~WhenSourcePresent|FullyQualifiedName~BundledBackdropsTests|FullyQualifiedName~CancelInsideMip0`; report pass/skip counts
- prepare bundled backdrops (rarely): `dotnet run --project tools/PrepareBackdrops -c Release -- <source dir> Milieu/DefaultBackdrops` (a Radiance `.hdr` source is tone-mapped at the plugin defaults, ACES EV 0; check `git status` shows no change to existing scenes), then `-- atex Milieu/DefaultBackdrops artifacts/backdrops`, paste the printed pins into `Milieu/Assets/BackdropPins.cs` and bump its `Tag`, `-- verify artifacts/backdrops --tag <tag>`, `-- thumbs Milieu/DefaultBackdrops Milieu/Resources/Thumbs`, `-- rigs Milieu/DefaultBackdrops Milieu/Assets/BundledLightRigs.Data.cs` (the bundled light rigs, ADR 0010); publish (the owner): tag that commit, push the tag, `powershell -File tools/publish-backdrops.ps1 -Tag <tag>` (ADR 0005)
- light estimate versioning (ADR 0010): any change to an `LdrLightEstimator` or `LightExtractor` constant or algorithm means bumping its `Version` and regenerating the bundled light rigs (`-- rigs`, above); the brightness constants in `LightRigLayout` need neither
- release (ADR 0007): annotated tags only. Testing: `git tag -a testing-<n> -F notes.md` (a sequence; the mirror serves only that shape). Stable: run the full suite, merge `test` into `main`, then `git tag -a v<yyMM>.<git rev-list --count HEAD>.0.0 -F notes.md` in the same UTC month as the CI build. Pushing the tag builds and publishes; never reuse a tag
- default branch: `test` — reviews diff against it; work merges into it (`main` is the stable release branch)

## Architecture

```
Milieu/            the Dalamud plugin (Plugin.cs: services, events, /milieu, dispose order)
  Backdrop/        lifecycle controller, background converter, cache, config types, messages
  GameFiles/       AVFX chunk I/O, dome sphere mesh, dome .avfx builder, BC7 .atex writer
  Imaging/         header probes, decode budget, tone mapping, resampling, band fill, seam check, mips, BC7 (in-repo OpaqueBc7 for user images, ADR 0016; BCnEncoder reference)
    Exr/           in-repo OpenEXR decoder (header, channel selection, RLE/ZIP, PIZ), bounded by ExrLimits (ADR 0008)
  Interop/         native signatures, static VFX spawner + remove hook, game lights (LightInterop), environment-update hook (SunOffInterop), Penumbra IPC, game state, game data
  Lighting/        scene lighting (ADR 0009, 0010, 0011): radiance probe, light extraction, LDR light estimate, dome projection, rig planner/cache, dome VFX light planner, sentinel, lifecycle; night (0012); sun off (0013)
  Sync/            synced delivery (experimental): item targets, IMC parsing, Penumbra meta, planning, staging, lifecycle
  Assets/          bundled-backdrop downloads (pinned release assets, resilient downloader), bundled light rigs (generated table)
  Gui/             main window and its pure view models
  DefaultBackdrops/  committed source JPEGs of the bundled scenes (NOT shipped; pre-converted .atex are built into artifacts/backdrops and published with tools/publish-backdrops.ps1)
  Resources/Thumbs/  embedded 256x128 previews of the bundled scenes
Milieu.Tests/      xunit tests (Support/: fakes, synthetic images, reference-file facts)
tools/PrepareBackdrops/  offline tool that produces Milieu/DefaultBackdrops
tools/Bc7Golden/  standalone generator of the BC7 golden-block test literals (ADR 0016)
tools/check-package.ps1  the release workflows' package guards (size, root manifest, version, changelog)
tools/check-credits.ps1  the bundled-backdrop licence guard (CREDITS.md at the tag has no placeholder), run by publish-backdrops.ps1
tools/check-backdrops.ps1  the release workflows' guard that every pinned scene is published (ADR 0007)
.github/workflows/ test.yml (quick suite, read-only), testing-release.yml (testing-<n>), release.yml (v<version>)
docs/              ADRs (0002 Penumbra delivery, 0003 dome AVFX, 0004 bundled backdrops, 0005 pre-converted backdrops, 0006 synced delivery, 0007 releases and listing, 0008 OpenEXR decoder, 0009 scene lighting, 0010 estimated lighting, 0011 synced VFX lights, 0012 night while shown, 0013 sun off while shown, 0014 per-backdrop settings, 0015 half dome on the floor, 0016 in-repo BC7 encoder), agent guidance
```

## Testing

xunit in `Milieu.Tests/`, one `*Tests.cs` per unit, synthetic fixtures built in
code. Tests needing real game or user files must skip when the file is absent;
never hard-code a local path. Exception: product-asset tests (`BundledBackdropsTests`, `BundledLightRigsTests`, `Bc7QualityTests`, the pinned-folder test) read the committed `Milieu/DefaultBackdrops` images (ADR 0004). Exception: oracle fixtures generated by the official OpenEXR library may be committed as code literals (`Milieu.Tests/Support/ExrOracleFixtures.cs`, ADR 0008). While iterating run only targeted `--filter`
tests. A test that takes 5 s or more gets `[Trait("Speed", "Slow")]`.

## Sensitive Areas — the security surface

- Binary game-file writers (`.avfx`, `.atex`/`.tex` output) — a malformed VFX or texture can crash the game; the in-repo BC7 encoder (`Milieu/Imaging/Bc7Block.cs`, `OpaqueBc7.cs`, ADR 0016) writes the block content of every user texture (and synced partners receive it); `Plugin.FastConversionAvailable` is the kill switch; release gate: flip `FastConversionAvailable` off before a tag if the in-game visual check of converted user images fails
- Native interop: function signatures, hooks, unsafe struct access, VFX spawn/remove — a wrong signature or a dangling VFX pointer crashes the game
- Penumbra IPC: temporary mods/redirects (local), and mod-management calls on Milieu's own "Milieu Sync" mod only (synced; ReloadMod/AddMod, priority, enable, which write the user's collection settings) — removed or emptied on dispose, never touch the user's own mods (ADR 0006 amendment)
- Synced delivery (`Milieu/Sync/`, ADR 0006): writes the real "Milieu Sync" mod into Penumbra's mod directory (`_milieu_sync`: meta.json, default_mod.json, staged files), an IMC manipulation enabled in the player's collection (emptied at rest), and the user's image leaving the machine via PSync (notice first); offered on every build (`Plugin.SyncedAvailable` is the kill switch)
- The OpenEXR decoder (`Milieu/Imaging/Exr/`, ADR 0008) — parses untrusted binary files in the game process; every size and offset is checked against `ExrLimits` before use, and the offset table before the output is allocated
- Scene lighting: native light create/update/destroy (`Milieu/Interop/LightInterop.cs`), GPose-only, crash sentinel; `Plugin.LightingAvailable` is the kill switch (ADR 0009)
- Dome VFX lights, synced and local outside GPose (`Milieu/Lighting/VfxLightPlanner.cs`, the light chain in `DomeAvfxBuilder`, the local light lifecycle in `BackdropController`): effectors written into the synced dome that PSync pairs load, and into the "Only me" static dome outside GPose; `Plugin.SyncedLightsAvailable` and `Plugin.LocalLightsAvailable` are the kill switches (ADR 0011 and its local amendment); release gate: flip `LocalLightsAvailable` off before a tag if the in-game positive control fails
- Night while shown (`Milieu/Lighting/NightWhileShown.cs`, `Milieu/Interop/EnvTimeInterop.cs`): writes the game's local time of day (game memory) through ClientStructs static pointers; plausibility + clock cross-check before the first write, restore only if still ours, crash sentinel; `Plugin.NightAvailable` is the kill switch (ADR 0012)
- Sun off (`Milieu/Lighting/SunOff*.cs`, `Milieu/Interop/SunOffInterop.cs`, `Milieu/Interop/SunOffLayout.cs`, ADR 0013): a hook on the game's `UpdateEnvironment` (Brio's signature, exactly one match) that zeroes 24 bytes (sun and moon colour) of EnvManager's own state after the original, only once a plausibility sample passed; detour closure- and allocation-free on a volatile flag; crash sentinel; `Plugin.SunOffAvailable` is the kill switch; release gate: no tag ships it live and on by default until ADR 0013's UNVERIFIED 1, 2, 3 and 5 pass in game
- The half dome (`Milieu/GameFiles/DomeShape.cs`, `SphereMesh.BuildProjected`/`BuildOpenBottom`, ADR 0015): a mesh up to 12,610 vertices written into every dome, local and synced; `Plugin.HalfDomeAvailable` is the kill switch (false = the pre-0015 floor, byte-identical); release gate: no tag ships it true until the worst-case mesh has loaded in VFXEditor and shown in game, locally and for a PSync pair
- `Milieu/Configuration.cs` migrations — a mistake loses user settings; and the per-backdrop store (`Backdrops`, ADR 0014): `ImagePath` changes only inside `Configuration`, and a save stores the working copy into the selected entry
- Downloads (`Milieu/Assets/`), `tools/publish-backdrops.ps1` and `tools/check-credits.ps1` — outbound GETs that write into the config directory, downloaded textures handed to the game; pinned size + header + SHA-256 before use; the publish script's guards keep pins and release assets identical and refuse while CREDITS.md at the tag has a licence placeholder; release gate: no plugin tag ships pinning a `backdrops-vN` that is not yet published (the owner publishes it first; `tools/check-backdrops.ps1` fails the release workflows otherwise). `backdrops-v4` (farm, sunflowers) published 2026-12-12, after the owner confirmed the Adobe Stock licences in CREDITS.md; the owner checked both scenes in game after publishing, at the owner's request (ADR 0005 amendment 2026-12-12)
- `.github/workflows/`, `tools/check-package.ps1` and `tools/check-backdrops.ps1` — publish to every user and hold the plugins-repo dispatch secret; SHA-pinned actions, no disabled guards (ADR 0007, `WorkflowTests`)
- `README.md` and `Milieu/images/icon.png` on `test` — live: the dl.solona.info worker serves them from `test`, so a `test` push publishes them
- `.claude/settings.json` — loaded by every agent session in the repo

## Review & Planning Guidance

- Code review guidance: `docs/agent-rules/code-critic.md`
- Planning guidance: `docs/agent-rules/plan-critic.md`
