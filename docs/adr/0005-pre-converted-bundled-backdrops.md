# ADR 0005: Bundled scenes ship pre-converted, published by a guarded local script

## Status

Accepted. Partly supersedes ADR 0004 (what is published and how; the pinned, on-demand download pattern stays).
The workflow facts (Actions enabled, but no workflow ever registered) and the plugin release workflows are in ADR 0007;
`MilieuAssets.MirrorBase` is now set, so downloads go mirror first.

## Context

Converting an 8K JPEG to BC7 with the managed encoder takes minutes on the player's machine (about 2.5 minutes per
scene on the build PC). Seen in game: picking a bundled scene felt broken while it converted. The textures are the
same for everyone, so converting them once, ahead of time, is strictly better for players.

A BC7 8192x4096 texture with 11 mips is 44,739,312 bytes, so the 8 bundled scenes are 341.3 MiB, versus about 55 MB
of JPEGs. The tag-triggered `upload-backdrops.yml` workflow never ran for `backdrops-v1`: GitHub registered no
workflow for the repository. The cause is unknown.

## Decision

- `tools/PrepareBackdrops atex` converts the committed JPEGs to `.atex` with `TextureConversion`, the same code the
  plugin uses for user images, so the published bytes are exactly what the plugin would produce. Same-machine runs are
  byte-identical (`TextureConversionTests.Deterministic_ConvertToAtexTwice`; the opt-in Slow
  `BundledAtexTests.RegeneratedFromCommittedJpegs_MatchesPins`).
- The `.atex` files are **not committed** (git-ignored `artifacts/backdrops`). Release assets are the store of record,
  pinned by size and SHA-256 in `Milieu/Assets/BackdropPins.cs` with the tag (`backdrops-v2`).
  - Rejected: Git LFS (341 MiB per version against the free LFS quota, and LFS bandwidth on every checkout).
  - Rejected: regenerating in CI (byte identity across CPUs is unproven: float/SIMD paths in the encoder).
- `tools/publish-backdrops.ps1 -Tag <tag>` replaces the workflow. It refuses unless the tag is well formed, points at
  the checked-out HEAD, `BackdropPins.cs` has no local changes, the tag is on origin, no release exists yet, and
  `PrepareBackdrops verify` confirms exactly the pinned files at their size, header and SHA-256. It uploads only
  `*.atex`, with `--verify-tag --latest=false`. `PublishBackdropsScriptTests` pins these guards.
- The plugin downloads a scene **only when its tile is clicked** (or "Download all"), one at a time, into
  `<config>/DefaultBackdrops/<stem>.atex`, and uses it **as-is**: no decode, no encode. Before registering it with
  Penumbra it checks the pinned size, the exact header and (once per session per file version) the SHA-256; a damaged
  file is deleted and downloaded again. Texture size and HDR settings don't apply to bundled scenes.
- The grid's bundled previews are 256x128 JPEGs (`PrepareBackdrops thumbs`) embedded in the plugin, so they show
  before anything is downloaded.
- The mirror route `dl.solona.info/milieu/` exists (the Proteus repo's worker); downloads go through it once
  `MilieuAssets.MirrorBase` is set (the release feature), with GitHub as the fallback. Until then: GitHub only.

Amendment (2026-11-21, ADR 0016): the plugin now encodes user images with the in-repo `OpaqueBc7` (about 6 s for an 8K
image), so "takes minutes on the player's machine" above no longer holds for user images. `PrepareBackdrops atex` keeps
the reference encoder (`new Bc7()`, BCnEncoder), so the published textures and pins are unchanged and need no re-publish.
"Exactly what the plugin would produce" now means the same pipeline (resample, band fill, mips, writer) with the block
encoder chosen by the caller (`BundledAtexTests.PrepareBackdropsAtex_UsesReferenceEncoder`).

Amendment (2026-11-24, `backdrops-v3`): four scenes added (autumn, christmasstudio, christmasstudio2, snow), so 12
scenes, 536,871,744 bytes (512.0 MiB) per set. Two have Radiance `.hdr` sources: `PrepareBackdrops` decodes them as the
plugin does and tone-maps them at the plugin defaults (ACES, EV 0) into the committed JPEG, so they are LDR scenes like
the rest (estimated lighting, ADR 0010). Determinism: the same-machine `atex` run of 2026-11-24 reproduced all 8
`backdrops-v2` pins byte for byte, so the v3 set is one run and the opt-in
`BundledAtexTests.RegeneratedFromCommittedJpegs_MatchesPins` holds for all 12. The old 8 keep their pins, so players who
downloaded them under v2 keep their files. Release gate: `backdrops-v3` must be tagged and published by the owner
(`publish-backdrops.ps1`) before any plugin tag that pins it ships; until then every scene not already on disk shows
"Not published yet".

Amendment (2026-12-12, `backdrops-v4`): two scenes added (farm, sunflowers, both Adobe Stock images the owner supplied),
so 14 scenes, 626,350,368 bytes (597.3 MiB) per set.
- Sizing: `BackdropSizing.TargetSize` now commits every near-2:1 ("Full") panorama at exactly 8192x4096, copying it
  only when it already is that size; Sunflowers (8000x4000) is upscaled instead of committed at its own size. Every
  existing scene's outcome is unchanged (lodge and the 8192x4096 Christmas sources still copy; the rest were larger).
- Farm (12000x4160, not 360°) is a strip like Sunset: scaled to 4096x1420, mirror-tiled, with hf 0.521, the sky/ground
  line at the source's centre (blueness B - (R+G)/2 over centre columns), placed at eye level. Its horizon curves:
  about 0.55-0.575 at the edges, so it sits about 3° low at the seams. Where clouds touch the source's top edge the band
  fill above the strip streaks them upward.
- Determinism: the same-machine `atex` run of 2026-12-12 reproduced all 12 `backdrops-v3` pins byte for byte.
- Licence guard restored: the CREDITS placeholder check of the retired upload workflow (ADR 0004) was lost with it;
  `tools/check-credits.ps1` now runs from `publish-backdrops.ps1` on CREDITS.md as committed at the tag, and fails
  closed (git error, empty file or a placeholder).
- Two gates, new: the committed source JPEGs are gated on the licence: committed on the feature branch only, not
  merged into `test` and not pushed (the repository is public, and automated runs push `test`) until the owner
  confirms the licence in CREDITS.md. The published `.atex` are
  gated on that confirmation (`check-credits.ps1`) and on the owner's in-game check of both scenes from local copies
  before tagging, because assets are immutable per tag. Risks to look at: Farm's mirrored dirt track at the seams, its
  curved horizon, its horizon placement and the streaked cloud fill above the strip; Sunflowers' stitched nadir and
  upscale. Then `test` is pushed, `backdrops-v4` tagged and published, and only then may a plugin tag pin it; until
  then a v4 build shows every scene not already on disk as "Not published yet". The owner confirmed the licence on
  2026-12-12 (the same as the other scenes) and had the branch merged into `test` and pushed; the in-game check still
  comes before the tag. `backdrops-v4` was tagged at that merge and published on 2026-12-12, 14 assets matching the
  pins; at the owner's request the in-game check came after publishing, and the owner found both scenes good.

Amendment (2026-12-23, issue #6): "publish the backdrops before a plugin tag pins them" is now enforced:
`tools/check-backdrops.ps1` fails both release workflows while a pinned scene isn't published (ADR 0007).

## Consequences

Easier: a bundled scene shows within a couple of seconds of downloading; players never wait for BC7.
Harder: a new or changed scene means regenerating the textures on one machine, pasting the new pins, tagging a new
`backdrops-vN` at that commit and running the publish script from that checkout. A full set is 341 MiB per version
on GitHub (per-scene downloads keep what each player fetches small). A changed scene image or pin also means
regenerating the bundled light rigs with `PrepareBackdrops rigs` (ADR 0010); the tests fail until it is done.
