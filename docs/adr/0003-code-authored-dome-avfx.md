# ADR 0003: The dome VFX is authored in code, modelled on the reference mod

## Status

Accepted. The UV-mapping and lifetime questions below are open until the in-game checks are done.

## Context

The "Pickles Venue" mod shows a 360° panorama by drawing a model particle: a unit lat-long sphere (97x49 vertices,
normals inward) textured with an 8192x4096 BC7 equirectangular image. Its UV set 0 scales U by 2 and V by 1 (the
"UV doubling"); the particle is scaled to about 20000 x 10000 and raised 400 units. Milieu needs the same rendering
with any image and any dome size.

Embedding the reference's VFX elements would redistribute a third party's work; VFXEditor's blank template is only
a scheduler; patching a vanilla game VFX at runtime is unproven.

## Decision

`DomeAvfxBuilder` writes a minimal AVFX in code: one scheduler item → one timeline → one emitter → one model
particle → one texture and one model. Chunk tags and order follow VFXEditor's reader (AGPL-3.0; no code copied) and
every value mirrors the reference element chain (`Schd`, `TmLn#2`, `Emit#5`, `Ptcl#11`, `Modl#7`), except:

- Root clip-box culling off (`bCBC 0`, `bCul 0`): the reference's 25-unit box would cull a dome thousands of units
  across.
- Particle scale X/Z = radius, Y = radius × vertical scale; position and rotation are applied at runtime instead.
- Brightness defaults to 1.0 (reference 0.798).
- UV set 0 scale X = ±horizontal repeat (default 2.0, negative when flipped), Y = vertical repeat (default 1.0).
- Unused texture slots point nowhere (`TxNo -1`); the colour slot uses `TLst` (a byte list) as the reference does.
- Ground projection (on by default for both domes) builds a half dome standing on the floor (ADR 0015): with an image
  floor its rows, V values, indices and positions differ from model 7 (columns, U, normals, tangents and winding keep its
  formulas); an open bottom is a byte prefix of model 7. The pre-0015 floor (vertices pulled along their rays onto the
  floor plane, `SphereMesh.BuildLegacyFloor`) remains as the kill-switch path. With projection off the mesh is the
  reference layout exactly.

The sphere is generated to the reference layout exactly (tested against model 7: positions and UVs to half precision, normal and tangent bytes within 1), so the seam,
U direction, poles and winding are the proven ones. Every generated file is parsed back before it is written.
Parity tests compare the structure with the reference when `MILIEU_REFERENCE_AVFX` is set.

BC7 encoding uses BCnEncoder.Net per mip; its `EncodeToRawBytesAsync` observes the cancellation token inside a mip
(`Bc7Tests.CancelInsideMip0_ReturnsPromptly`), so no strip-encoding fallback was needed.
Amendment (2026-11-21, ADR 0016): user images are now encoded by the in-repo `OpaqueBc7` (cancellation between block
rows); BCnEncoder remains the reference encoder for the bundled textures and the kill-switch fallback.

Experiment result (testing builds 3-5, 2026-11-09..16; the `/milieu vfxlight` command is removed, issue #1): VFX
effector lights were tested in game. **Point lights (EfVT 0) linked from the dome emitter light the character and cast
shadows from a synced dome** with the game's own recipe (Attn 2, shadow flags 1/1/1/0, near 0.5 / far 15, brightness as
Bri); character shadows need bMvS 1 and reach only a few units from the light (ADR 0011). Directional effectors (EfVT 1) never lit anything, and static (local) VFX never run effectors (superseded: see ADR 0011's
local amendment, 2026-11-17). Synced scene lighting
uses them (ADR 0011): point-light effectors linked from the dome emitter (the key), and from particle-less emitters for fills, which ship off.

## Open questions (to record after in-game checks)

- **UV mapping:** if the game maps model UV −0.5..0.5 to the whole texture, U×2 shows the panorama twice and the
  right horizontal repeat is 1.0; if it maps UV as −1..1, U×2 is one wrap and the vertical repeat should be 2.0.
  Compare top/bottom coverage at U2/V1 against U2/V2 and record the answer here.
- **Lifetime:** the emitter lives 60 frames and the particle forever, as in the reference. If the game removes the
  dome on its own, Milieu's guard stops re-showing it after three early removals (`GameEndedVfx`).

Synced delivery (ADR 0006) is the one exception to runtime placement: there the game places the item's VFX, so height
and yaw are baked into the particle's Pos/Rot Y curves and the emitter uses `DomeAvfxBuilder.SyncedAttach` ItPr flags;
local delivery stays runtime-placed with the reference's flags, byte-identical.

## Consequences

Easier: any image, any size, no third-party VFX shipped, and the structure is tested.
Harder: a wrong chunk crashes the client without a managed exception, so the builder's tests and self-check are the
safety net, and a game patch that changes the AVFX format needs this file revisited.

## Amendment 2026-12-13: Screen draw mode indoors

The owner asked for Screen draw mode for indoor backdrops. The particle's draw mode (`Ptcl` `RMT`, VFXEditor's "Draw
Mode") is Screen (4) when the dome is a Room dome, or when the player is inside a housing interior
(`HousingManager.IsInside`, as Brio reads it). That covers a house, an apartment, a private chamber or a company
workshop. Otherwise it stays the reference's Opacity (8). This applies to local and synced domes alike. Each build
records the mode it used. After a zone change, a local dome whose indoor state changed is rebuilt rather than
respawned, and a synced dome is rebuilt once the game is ready. Screen is a valid value used by vanilla VFX; with the
flag off, the output is byte-identical to before (the golden matrix).

UNVERIFIED in game: how a Screen dome looks, locally and to a PSync pair. Dark parts of the image let the scene show
through, and bright parts wash out. Inns and other indoor zones that aren't housing still use Opacity.

## Amendment 2026-12-23: Room domes are opaque again

Narrows the 2026-12-13 amendment. In game, every backdrop looked semi-transparent in Room mode: Screen adds the image to
the scene behind it, so the room shows through wherever the image isn't bright. A Room dome, local or synced, now always
draws in the reference's Opacity (8), indoors or out. By the owner's decision a Sky dome keeps Screen (4) inside a housing
interior and Opacity elsewhere, with the same rebuild when that changes. That rebuild waits while the loaded image isn't
the selected backdrop's (a failed or blocked switch), so one backdrop's settings are never applied to another's image.

UNVERIFIED in game: that a Room dome now looks solid inside a house, locally and to a PSync pair (build 69).
