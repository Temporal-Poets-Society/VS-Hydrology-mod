# Hydrology changelog

Newest first. Verification for each release is in its release notes and server test reports under `docs/`.

## 0.7.0 (unreleased)

- **For game 1.23** (HY-0030, from 0.7.0-pre.1): built against 1.23.0-pre.5; the mod asks for game 1.23.0-pre.5 or newer.
  Every hook binds there unchanged; the registry test now checks each game version's hooked bodies (12 of them, with the wheel's `ReplaceRapidWater`).
- **The world setting has a plainer name and place** (SU-0025): "Water flooding" is now "Canals and basins fill with water", in the Survival
  challenges tab, as it works in every world and not only on Earth. Worlds keep what they have; servers set `hydrologyFlooding` as before.
- **Water wheels on game 1.23** (HY-0030): 1.23's wheel calms the rapid water it pushes on and just below it, and
  Hydrology's rapids turned it back, about twice a second at a wheel in a mill race. Now the game's rule holds at a
  turning wheel: Hydrology leaves the cells the wheel touched alone while it turns, and takes them back 2 s after it
  stops. Rapids everywhere else are unchanged.
- **Water wheels keep their full strength** (HY-0072): on game 1.23.0-pre.5 a wheel in a mill race could stay about 30 % weaker, because
  it calmed one of the cells driving it while the water arrived and that cell stayed calm. It turns rapid again a few seconds later.
- **Building on rapids** (HY-0030): game 1.23 keeps a rapid water source inside a block placed on it, so a dam on
  rapids leaked. A full block a player places on a rapid source now removes the water, as in 1.22; a slab or a fence
  keeps it, as in 1.22. This includes the rapid sources Earth draws. World generation and other mods keep 1.23's rule.
- The chunk pack fix (`ChunkPackFix`, game bug #10177, still open in 1.23) now also applies on game 1.23 under `auto`, and
  reads 1.23's 64-bit chunk clock; it stays right on 1.22.7 and across the clock's 24.8-day wrap.
- **Servers with many players** (HY-0045): the water rules search several times faster and remember enough for players spread
  over a hundred places. Up to 32 river pools behind dams fill at once on the whole server, 8 before. The planning of their
  layers is spread over the ticks, and together they take the water of eight full ones at most (512 blocks a second).
- Removed parts nothing used (no change in play): the `QueryNoVessels` config key, which could only log a warning (no
  vessels in natural river water stays always on with Earth's river query); an older `hydrology.json` that has it loads
  as before and loses the key when the server writes the file back. Also the `hydrology-world-settings` network channel,
  which sent the server's Water flooding value to clients that never read it: 1.22 and 1.23 games cannot join each
  other's servers, so no older client expects it. The Water flooding world setting and saves are unchanged.
- **Dams no longer lost when Earth doesn't answer** (HY-0035). A dam waiting to fill its river pool, or one saved with
  the world, used to be dropped without a word when Earth's river query did not answer: a height tile not ready yet, a
  column resting after an error, the query switched off after repeated errors, or the session's 2^20 marked river
  columns reached. It now waits, stays in the save, and starts when Earth answers or after a restart. A filling pool
  that loses its answers mid-fill waits where it is instead of ending or running on at the wrong level; after about 2
  minutes of that it gives its place to another dam and waits in the list.
- **A blocked river finds its way** (HY-0050). Where your dam is higher than the land beside the river, the water now leaves the pool at
  the nearest low place, fills the hollows it meets to their rims, and runs on as a stream until it joins a river, a lake or the sea.
  Before, it stopped at the top of the banks. The lake first covers the whole level it leaves at (HY-0052), so the stream comes out of raised
  water; over open land it leaves as a stream at once. The dam may be any
  thickness. Open the dam and the stream dries up. It can flood low fields and houses. Only in worlds
  with Water flooding on; `DamStreams` switches it off.
- **A dam answers within seconds, and says what it does** (HY-0068). The water behind a finished dam rose only half a minute after its last
  block, and every block placed began that wait anew; where the river's level reached land not loaded, it could take minutes. Now the water rises
  about 5 seconds after the river is closed, also while you still build, and a search that waited for land goes on as soon as the land is there.
  The chat tells the player who built the dam when the river still runs past it, when the water rises, when it has found its way out, when it
  spreads over flat land and when it waits for land nobody has loaded.
- **A dam works where other blocks stand in the river** (HY-0069). A block set in the same river a little earlier and more than 8 blocks away, a
  pier or a first try, was taken for the dam: the real one built after it got neither lake nor stream, also when the block was gone again.
- **Waterfalls come to rest** (HY-0041, HY-0043). Under a fall two or more blocks wide onto flat land, two streams could take away and put back
  the same water for ever. Water that another stream feeds now stays.
- **Any number of dams get their lake and stream** (HY-0067). Land that a dam's water reaches and nobody has loaded is loaded for it, 64 pieces at most, and
  those stayed in memory until the server restarted: after the first few dams with far water a later one got neither. Now a dam gives its land
  back a minute after its water has come to rest, and it is loaded once more when the dam is opened.
- **A hole dug into a dam no longer empties its lake** (HY-0056) unless it goes right through; a tunnel through the foot of the wall does.
- **Many blocks broken at once in a dam's lake no longer empty it** (HY-0070), as with a mod that takes a whole row in one go: the water took the gap for a
  way out. A gap through the dam itself lets the lake out as before.
- **A dam blown up lets its lake out** (HY-0071), and a pond its water, as when a player breaks the same blocks. The game reports no broken blocks for an
  explosion, so the lake stood and ran through the gap for ever until a player broke a block there.
- **A dam taken down lets its river go** (HY-0058, HY-0055). While you broke a wall down, a new stream could start round it and leave
  water behind; and a layer of a few blocks could stay over the river in the gap.
- **Pools behind dams fill whole** (HY-0036, HY-0038, HY-0053). A pool could stop a layer low when the river itself filled that layer first,
  a dam waiting to fill was forgotten when you broke the one block you began it with, and after a restart a lake near its dam could rise farther than it would have.
- **A soil dam mended with sand or gravel** (HY-0044) washes out as a new one does, also where a block had just fallen.
- **The same dam gives the same lake** (HY-0057) however much land is loaded round it.
- **Soil dams wash out** (HY-0031). Water running over a player's dam of soil, sand or gravel for about three minutes
  opens a gap that grows down to the river's level, and the pool drains. Stone, brick, wood and built earth hold; a
  spillway or a top course of them saves a soil dam. `DamWashSeconds` sets the time (0: never).
- **A pond drains through a long ditch** (HY-0031). A ditch as deep as the pond and more than 8 blocks long let out the top
  layer only; now a narrow one carries all of it, up to about 64 blocks. Over open land the limit is still 8 blocks.
- **A drained pond keeps its volume** (HY-0031). The water that collected below could be one block more than the pond held.
  The game filled a gap the drain had left in the puddle.
- **The stream runs on after a soil dam breaks** (HY-0031). The dam's last course held the river back for most of a minute.
- **A dam opened block by block drains** (HY-0031). Digging a dam away slowly left a layer of water standing over the
  valley: each block started its own drain, and the layer over the river stayed when the last course went.
- **A dam built a block at a time fills to its spillway** (HY-0031). A pool planned while the dam was half built took the
  unfinished crest for its overflow and stopped a layer short, as the blocks that finished it touched no river water. A
  block placed at a dam now plans its pool again (and starts one that ended in the last 10 minutes), and a layer that
  reads as open or over the crest is looked at again three times (1 s apart; 10 s where the water may not look for its way), before the pool ends: water still running
  into a hollow under it, or at the foot of a step, has settled by then. Raised water that already runs off is the
  overflow, so the pool never climbs over its own spill.
- **Reaches still filling on a slow server are asked again** (HY-0031). A cell that ran out of its four tries was left
  for two minutes, also while the water it waited for was still coming; a new source beside it or under it now lets it
  be asked again.
- **Channels from lakes reach the river** (HY-0031). A channel dug from a large lake carried its water only past the first
  falls. Rapid water at the foot of a fall and the falling water undid each other for ever; the search for the lake gave
  up after a few steps; the last reach, one block above a river, stayed dry; and a reach refused while the water above
  it was still filling was not asked again. The cells that are asked again now stop after four tries. Now every reach fills, with rapids at
  each fall, and the water comes to rest.
- **Dams on stepped rivers** (HY-0031). A dam's pool stopped at the river's next step upstream, so a 4-block dam on a
  mountain stream raised one layer, and a dam standing right above a step never overflowed. Both took a river reach the
  pool had not marked for the river running on below. Now the pool rises over the steps to the dam's spillway and one
  layer runs over it and falls as rapids.
- **One 20-minute limit per dam** (HY-0029). A dam spends its 20 minutes only on answers about its own river and land:
  Earth saying there is no river beside it, or its pool waiting for unloaded land. A dam at the edge of the loaded land
  no longer cycles for ever between waiting and filling, holding one of the 8 pool places; it stops after 20 minutes,
  with a line in the server log. A dam waiting behind 8 filling pools or a draining pond waits for a free place
  without a limit. A restart starts every dam's 20 minutes again (the save format is unchanged).
- At most 256 dams wait, as before; a new dam is refused while 256 wait, but a pool going back to the list never is.
  A save keeps at most 264 dams.
- Earth's "not ready yet" memory (HY-0033): a column Earth calls not ready again long after its last wait starts a new
  one-minute wait instead of skipping the river rules at once, and columns that stopped waiting are dropped once a few
  thousand are kept. A second world in the same session logs the dam-mark cap again.
- Pond release: after a large lake had been measured, a small pond whose search failed (for example on unloaded land)
  was taken for a large body for 30 s, so breaks in it let no water out; the flag also carried into the next world
  (HY-0032).

## 0.6.2 (14 November 2026)

Calm rivers for Earth 2.0, and water that stays where it belongs.

- **Earth's calm rivers** (Earth decision 0046). Hydrology reads Earth's river query version 3: every natural river
  column keeps the river's flow label, so a block placed in a calm river leaves no still water around it, and calm
  river surfaces throw no white specks. Earth 2.0 gives new worlds this river layout (11) only with Hydrology 0.6.2.
  The river rules apply only in the river's own water (a channel on a bridge over a river stays ordinary water); calm
  pool sources past a steep river's ramps stay calm at 1:10; a water wheel takes a river's power only where its rim
  reaches the river. Where Earth's answer for a spot is not ready yet (a height tile still to come), the water there
  waits, unchanged, for a minute at most.
- **Water flooding** (H2's vessels case, the world's setting, logged once when the game starts). Enclosed pockets fill:
  a basin dug into a river's edge where it overlaps the river, or a 1-wide nook or ditch enclosed by water. Long canals
  dug out whole fill, and a canal joining a river to the sea fills from each end.
- **Water stands only where it is held** (decision 0005). A trench, a canal or a
  walled basin fills to the level of the water it is dug from; water poured above the sea, a lake with an outflow or
  open shores, a pool spilling over a cliff into the sea, and sources placed on open flat land raise or flood nothing.
  (0.6.1 let a spill make the sea climb to it and cover the land.)
- **A space fills only from water that could fill it** (decision 0006, config
  `SupplyFactor`). The water bounding a space, counted from its floor up, must be at least half the space, unless it is
  a natural river. A canal dug from a lake, a pool, the sea or a river fills; a bucket emptied over a closed pond does
  not raise it.
- **An opened pond lets its water out** (decision 0007, config `PondRelease`).
  When a player breaks a pond's rim or bank, the water above the opening runs downhill and collects where it comes to
  rest, the same amount of water; the sea, rivers and large lakes take it without rising. With no lower land within 8
  blocks of the opening, the pond keeps it. A small pond broken on high ground no longer floods the land below it. The
  water goes over time (decision 0008, config `PondDrainRate`): one
  source a second per block of the breach's width and per block of water over the opening, so the stream is seen; a
  body whose top layer would take longer than a game day (`PondUnlimitedSeconds`) keeps its water, as a lake (a 7 x 7
  pond's top layer goes in under a minute, a 41 x 41 lake's through a 2-wide breach in about 14 minutes, an 81 x 81
  lake holds). Drains are kept with the world.
- **Channels from lakes and rivers run on** (decision 0008). A channel dug from a large lake or a river carries the
  water to where it falls, and the reach below a drop fills to its banks, fed from the water above the fall (before,
  the water stopped a few blocks from the lake, and nothing filled below a 3-block drop). A pond's channel stays
  flowing water.
- **Dams** (decision 0008). A block placed across a fed reach raises it to the dam's top; a lake or river feeding it
  spills over the crest, where the falling water makes rapids for a wheel. Taking the dam away lets the raised water
  drain, back to the reach's natural level. A dam built a block at a time by hand works as one placed at once.
- **Basins, valleys and river dams** (decision 0009). A pond whose
  water falls into a closed basin too small for all of it lets out the whole layers the basin holds and keeps the rest;
  a pond's water that runs down an open valley beyond the loaded land runs off there (lakes that feed a channel keep
  their water). A dam across one of Earth's natural rivers may back its pool up above the river's generated surface,
  as high as the water that feeds it (the next step up), and the raised water drains when the dam's top course is
  taken away; a river with no step near the dam does not rise yet, and the river below a dam keeps its water. A placed
  or broken block next to water no longer allocates new search sets each time. A dam's water over a river drains even
  where it also fills bank strips beside the river.
- **A river fills the pool behind a dam** (decision 0010, config
  `DamFill`, `DamFillPerCubic`, `DamFillMax`). A dam a player builds across one of Earth's rivers makes the river
  fill the pool behind it from its own flow (Earth's discharge: 0.1 sources a second per m³/s, 1 to 64), layer by layer
  up to the crest, then one layer runs over the crest and falls past the dam as rapid water, for a wheel. No step is
  needed; the reach must be enclosed (a dam as high as the banks would flood the plain, so it raises nothing). The pool
  rises over holes in the river's own water, waits while the land it reaches is unloaded or a drain runs in its columns,
  and says in the log why it stops below a crest. Opening the dam drains it back.
- **Robust drains, dams and pools** (the code review of 14 November, `docs/code-review-2026-11-14.md`). Drains, dams and
  river pools stop when the water rules they rely on are off (the waiting ones stay saved), and their errors switch them
  off after 50 in a minute instead of filling the log; a pond is measured only on loaded land, so a saved drain or pool
  waits for its land after a restart; a remembered "held" answer is forgotten when a player opens or closes the space
  (an opened trench no longer keeps filling); Earth's river query failures rest and, if they keep coming, unbind the
  query; the query's answers are kept per chunk. A block broken along a sea's shore no longer measures the whole sea each
  time, and H4 merges the wakes of a basin's rim (fewer updates when a basin fills). The drains' save starts with a
  format version.
- **Water flooding shown in every world** (decision 0011). A world
  without the setting (a save from before 0.6.0, or a new world a dedicated server created without it) gets it written
  at its first start with the value it already had, so it shows in the world settings and can be changed there
  (`/worldconfig hydrologyFlooding true` on a server). Nothing changes in how the water behaves.
- **Fixes.** Water behind a liquid-tight face (a waterlogged stair's back) no longer feeds a fill, and a pocket is not
  enclosed where a block lets water through; a source poured onto lake ice no longer drains, and water spreading over
  ice no longer updates for ever; no white water on a calm step beside an unloaded chunk; lava's updates no longer wake
  the water beside them; `Rapids` or `QueryRapids` set to false no longer drop the calm rivers' labels; filling a big
  basin searches it once, not again for every cell.
- **Game updates.** Every game patch goes through one registry: if an update changes a target, Hydrology logs it and
  switches off only that feature. A hook that throws is logged and lets vanilla run; errors are counted per minute
  before a feature switches off. A world started after another in the same game applies its patches afresh.

See the release notes and decision 0004.

## 0.6.1 (1 November 2026)

Is required on clients as well as the server. Earth 1.0.x is client-required and
depends on Hydrology for its rivers, so a client without Hydrology was refused when joining an Earth server and the
game's automatic download skipped Hydrology. Marking it client-required lets joining players download it. No water
rule, world format or setting changes. Manifest author is "Andris", as in the other suite mods.

## 0.6.0 (31 October 2026)

Is the first public development release, based on the 0.1.13 candidate. It keeps
the per-world **Water flooding** option and removes Hydrology's bucket-source default override. Bucket source
transport now relies entirely on vanilla's setting. **Strongly recommended:** enable **Prevent liquid source
transport by buckets** under **Survival challenges** when creating a world. Hydrology does not enable it for you
or change existing worlds' choices. See release notes and verification and
the release decision.

## 0.1.13 (31 October 2026)

The Earth tab offers **Water flooding** (`hydrologyFlooding`, on by default for new
worlds). It controls communicating vessels, with the server's effective value sent to modded clients. Worlds without
the key keep their existing mod-config and Earth saved-flag behavior. Build, offline tests and runtime verification of
the original candidate are recorded in its decision; current checks are
recorded in the 0.6.0 release notes.

## 0.1.12 (30 October 2026)

With vessels enabled, wide salt-water sheets and fresh-water sheets outside Earth's
natural river columns fill across uneven canal beds. New sources made by vanilla also wake adjacent water, so filling
can continue on the support they provide (issue #20 report,
decision). The original report records passing offline regressions and
blocked game-DLL access. The full mod now builds as 0.6.0; the exact Suez replay remains pending.

## 0.1.11 (26 October 2026)

On the client, rapid water throws less foam (sources a fifth, flowing water half of
vanilla's), so Earth's wide rapids no longer overrun the particle pool and pulse while you stand by them
(report).

## 0.1.10 (25 October 2026)

In Earth's rapids reaches a source keeps the river's flow label that Earth's pool layout 9 gives it, so whole rapids
look like and push as running water even after the water is disturbed (report).

## 0.1.4 to 0.1.9

See the server test reports in `docs/` (`server-test-0.1.4.md` to `server-test-0.1.9.md`).

## 0.1.3 (23 October 2026)

No water standing in the air: stones put into a waterfall and taken out again left columns of still water there
(report).

## 0.1.2

The rapids window fits Earth 0.16.4's chutes, whose steps are 3 blocks apart (report).

## 0.1.1

Rapids are judged by the fall over a short distance, so chutes of 1-block steps stay rapid
(report).

## 0.1.0

The version 1 rules, tested on dedicated servers (report). Earlier reports retain their
original version labels and verification limits.
