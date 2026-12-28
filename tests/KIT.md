# Proof kit (K)

Plan: `C:\VS mods\overview\proposals\2026-12-11-hydrology-restructure-and-1-23.md`, section 2. Run from the repository
root in PowerShell. Times measured on this PC, 11 December 2026, with a warm build server.

| Piece | Command | Time | Used by |
| --- | --- | --- | --- |
| K1 output probe | `.\tests\offline\run.ps1 -Probe <file>`, then `.\tests\offline\Compare-Probe.ps1 <a> <b>` | 5-6 s (build and 14,622 checks) | R2-R5 (probe equal), F1-F3 (only declared cases differ) |
| K2 byte identity | `.\tools\Compare-Build.ps1 -Base <rev> -Candidate <rev>` | about 3 s | R1 (each comment commit identical) |
| K3 size and cycle numbers | `.\tools\Run-DepGraph.ps1` | about 4 s | R3-R5 (K3 not worse, R5 targets), the closure count |

- **K1** writes `<case>\t<old>\t<extended>` for each of the 72 top-level cases in `Suite.Main` (scenario and parameters;
  an ordinal only breaks ties). The old hash covers every fake world the case made (size, solid and fluid cells after the
  case) and `PondDrains.Save()`. The extended hash (R5) covers the same, then the stub `HydrologyStats` counters after the
  case (by name, ordinal order) and every line written to `PondRelease.Log`, `PondRelease.LogKept` and `H2DamPools.Log`
  during it. `Compare-Probe.ps1` prints `DIFF <case> (<columns>)` and exits 1; it compares the extended column only when
  both files have it. A fix that adds cases declares them with `-Added <name,...>`: it then exits 0 only if the common
  cases are equal and the cases only in the new file are exactly those names. Two runs of one build give the same file, so `HeldLevels` keeps `TickCount64` (no clock seam).
  `SaveLoadCases` and `LinkedSearchCases` make no world and end with an empty save, so the old hash sees nothing of
  them; their checks still run. `PlacedReleaseOffCase` runs after the probed cases and is not probed (its checks run).
- **K2** builds `git archive` copies under `C:\VS mods\work\hy-kit` with `-c Debug -p:DebugType=none` and compares
  `Hydrology.dll`'s SHA-256: `IDENTICAL` exit 0, `DIFFERENT` exit 1, a failed build exit 2.
- **K3** runs Earth's `tools/DepGraph` from Earth `ec05cfd4` with `depgraph.config.json` and prints types over 800 lines,
  the largest cycle (types, lines), edges and lines in types beside `tests/depgraph-baseline.json`. It reports only (exit
  0); exit 2 when the tool fails or reports more `#if` blocks in a file than `expectedConditionals` allows (counted per
  file and directive, not by line). Output in `C:\VS mods\work\hy-kit\depgraph-out`. Every script exits 2 on a failure.
- The registry test covers the files the probe cannot see: `.\tests\registry\run.ps1 -Game <game folder>` builds the mod and
  the test against that install and runs it there (`dotnet run --project tests\registry` still works after a Debug build
  against the default game and names the folder it checks). Either stops with exit 2 when the game DLLs loaded are not
  that folder's, or the mod was built against another game's API.

## Registry: IL hashes per game version (P2)

`tests\registry\il-hashes.txt` holds, per game version, the SHA-256 of the IL of the 12 bodies Hydrology hooks or relies on:
the 6 liquid hooks, `CheckWater`, `ReplaceRapidWater` (P6, read in both versions: unchanged source), `WorldChunk.Pack`, `TryCommitPackAndFree`, `MarkModified` and C1's
`OnAsyncClientParticleTick`. A run fails on a body whose hash differs, is unknown for the running version, or has no IL. Read the
changed bodies in `devtools\vs-ref\decompiled\<version>` against the last version, note what changed below, then
`run.ps1 -Game <folder> -Record` writes that version's hashes. The hash covers raw IL, metadata tokens included, so a
new game build changes every hash even where the source is the same.

**1.23.0-pre.3 against 1.22.7** (read 12 December 2026; all 11 hashes are new):
- `TrySpreadDownwards`, `RemoveOtherLowerNeighbours`, `OnDelayedWaterUpdateCheck`, `GetLiquidBlockId`,
  `GetMaxNeighbourLiquidLevel`, `updateOwnFlowDir`: the same source (`BlockBehaviorFiniteSpreadingLiquid`'s only change
  is decompiler noise in `carveRivulet`). H5's and H7's patches fit unchanged.
- `OnAsyncClientParticleTick`: `BlockWaterflowing` is the same source. C1's prefix fits.
- `WorldChunk.Pack`: the same source. `TryCommitPackAndFree` and `MarkModified`: `Environment.TickCount` became
  `TickCount64` (`lastReadOrWrite` was already a `long`); the commit still checks idle time only, so issue #10177 is
  open. P3 keeps `auto` on through 1.23.x (`EngineChunkPackFix.AutoThrough`) and takes the pack time from
  `TickCount64`; the registry's "chunk fix clock" cases try its idle check on the real chunk with both clocks, across
  the int wrap. To force the fix in a game run (G2), set `"ChunkPackFix"` in the server data folder's `ModConfig\hydrology.json` (read at start) to
  `"off"` (never applied) or `"on"` (always); the server log says `chunk pack fix applied` or `chunk pack fix off`.
- `CheckWater`: rewritten (P5 measures it, P6 (1) answers it). The wheel now turns rapid water ordinary in the driving
  cell's five non-up faces and along its downward paths, and fills empty cells there (server only); the direction is
  kept only while `flowRate > 0`; `GetTorque` adds resistance at `flowRate <= 0`. `flowRate` is still set last
  (`Math.Abs(num2 * 750f)`, 0 for an unfinished wheel), so H8's postfix, which raises only `flowRate > 0`, fits.

**1.23.0-pre.4 against pre.3** (read 16 December 2026; the decompiled source of all 12 bodies is the same):
- `BlockBehaviorFiniteSpreadingLiquid`, `BlockWaterflowing` and `WorldChunk`: the files are identical, so issue #10177 is
  still open. The liquid block types are identical too.
- `BEBehaviorMPWaterWheel`: new members only (the stored hubs, the shaft and material textures); `CheckWater`,
  `ReplaceRapidWater`, `flowRate` and `GetTorque` are unchanged. A wheel is now built by holding two hubs to a placed
  wooden axle (`BlockWaterWheel.TryBuildOnAxle`), which sets the same `waterwheel-3m-*` block with `SetBlock`, so no
  place event runs and `ReleaseDriver.OnPlace` does not see it. Harmless: the axle before it and the wheel displace no liquid. `wateraudit` sets the finished wheel directly, as before.

**1.23.0-pre.5 against pre.4** (read 26 December 2026; 11 of the 12 bodies have the same decompiled source):
- `BlockBehaviorFiniteSpreadingLiquid`, `BlockWaterflowing`, `BlockWater` and `WorldChunk`: the files are identical, so issue #10177 is still open.
- `BEBehaviorMPWaterWheel`: wheels have bodies now. `CheckWater` no longer looks for blocks in the wheel's circle and no longer returns with
  `flowRate` 0 for one: whether the wheel can turn is measured by its body elsewhere (`MechanicalRotor`), and `blocked` is set on the client only, for the
  message. How it reads the water, `ReplaceRapidWater` and `flowRate` as the last thing set are unchanged, so H8's two postfixes fit. A wheel standing against a
  block may have `flowRate` above 0 now and still not turn.
- `ServerSystemUnloadChunks` (`LandLoader` relies on it): only its clean-up of memory without players waits for queued columns.

Notes for whoever reads a result:
- HeldLevels' memos read the wall clock (`HeldLevels.cs:79, 112, 222`). On a `DIFF`, rerun both sides once before acting
  on it: a busy machine can flip a memo.
- K1 hashes end state, counters and log lines (not timing or rate), and rule statics and the stub counters carry from one
  case to the next, so in F steps a difference may show in a later case than the one that caused it.
- K2 compares only `Hydrology.dll` built in Debug: it is for comment-only steps.

## Server lab per game version (P4)

- `.\tests\server\build.ps1 -Game <game folder> -Tag <tag>` builds the helpers against that game into
  `<helper>\bin\<tag>\mod`; `mkrun.py` with `GAME=<game folder>` and `GAME_TAG=<tag>` runs that game with those builds.
  Without them both work as before (`%APPDATA%\Vintagestory-1.23.0-pre.5`, `bin\mod`). Hydrology itself: `HYDRO_MOD=<a build>`.
- `WaterAudit.Place` sets the block as a player's placement does and leaves the fluid to the game: 1.22.7 clears it
  under a block that displaces liquids, 1.23 keeps a `rapidwater-*-7` source. Before P4 it also cleared the fluid. Every
  lab places cobblestone or muddy gravel into water or air, which 1.22.7 already clears, so no lab changes on 1.22.7 and
  none sets the per-lab `ClearFluidOnPlace` (the old way). `places.json` lists every placement that kept a fluid.
- A player's placement (`PlayerPlace`) runs Hydrology's `ReleaseDriver.OnPlace`, the handler of the server's
  `DidPlaceBlock`, so a rule added there shows in the lab (P6 (2)). Before, the lab called the forget and the dam rule
  directly; the handler adds only `ForgetLargeBodyNear`, a memo of bodies over 65,536 cells that no lab reaches, and
  gates both on the config as the game does, so the labs are unchanged with the default config.
- Around each wheel (a box 13 x 9 x 13 at the axle) `wheelcells.json` counts, per cell, fluid block changes (read every
  tick), water/rapid flips, vanilla's delayed liquid updates, the wheel's `ReplaceRapidWater` calls, and the cells its
  `CheckWater` turned from rapid to ordinary or filled from empty (Harmony prefixes and a postfix), and logs each
  wheel's `flowRate` and the totals every second. `analyze.py` prints both files.
- `scenarios-g3.json` (G3, with `FAKE_QUERY`): a wheel in an H4 rapids chute and its calm control, and a player's block
  on an H4 rapid source (`PlaceOnSourceAtSec`, `PlaceCell`) and on an ordinary one. The labs sit at offsets 480-560,
  clear of G0's labs. The rapid labs are built of rapid water (`RapidWater`). Without Hydrology that water does not run down
  the chute, so `scenarios-g3-vanilla.json` (the vanilla reference) also puts `rapidwater-e-7` sources in the wheel's lower
  rim (`WheelSources`); the Hydrology runs' labs are unchanged.
- `WA_MANY_DAMS='[[lat,lon],...]'` (an Earth world; `[x,z,0]` for a place by its blocks; HY-0067) walls those rivers and opens the walls 4 minutes later, by a player's breaks, or with
  `WA_DAMS_BOMB=1` by the game's explosions (HY-0071). The log has the land kept and the raised water at each wall every 10 s.
- `scenarios-dam-bomb.json` (HY-0071, with `FAKE_QUERY=3`, `WA_DUMPS=10,300`): one small river four times, its dam opened by a player's break,
  by the game's explosion, not at all, and by an explosion while its lake still fills. The raised water should stay at the third only.
- `scenarios-wheel-running.json` (HY-0072, with `FAKE_QUERY`, `WORLD_ATTRS='{"hydrologyFlooding": false}'`, as the labs are
  closed pits, which flooding fills; `WA_DUMPS=10,60,150` is long enough): the same rapids chute and two
  drops of 2 and 3 blocks, each with its wheel there before the water and again with the wheel set into the running water
  (`WheelAtSec`). Each pair should end at the same `flowRate`, and nothing should flip
  in the last minute.
