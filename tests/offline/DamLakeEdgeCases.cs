// HY-0052: thick walls, other water at the level, dams that share a pool, a dam opened or a server restarted meanwhile, digging.
using System;
using System.Collections.Generic;
using System.Linq;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        static void WallRow(World w, Sim sim, GameWorld g, int x, int z0, int z1)
        {
            for (int y = 7; y <= 13; y++)
                for (int z = z0; z <= z1; z++)
                    if (!w.IsSolid(x, y, z)) { sim.PlaceStone(x, y, z); DamMarks.Placed(g, new BlockPos(x, y, z)); sim.Run(50); }
        }

        static int StandingIn(World w, int y, int x0, int x1, int z0, int z1)
        {
            int n = 0;
            for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) if (F.IsSource(w.Get(x, y, z))) n++;
            return n;
        }

        static void DamLakeEdgeCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            var poolLog = H2DamPools.Log;
            DamStreams.Log = lines.Add;
            H2DamPools.Log = l => lines.Add("P: " + l);
            string Said() => string.Join(" | ", lines);
            int most = H2DamPools.MaxLayer, strip = (BlockedX - 1) * (StripZ1 - StripZ0 + 1);

            // the level's last cells are filled by the water beside them first (Poland): the pool stands at that level, not a layer lower
            {
                lines.Clear();
                var (w, sim, g) = StripRiver(true);
                BlockRiver(w, sim, g, StripZ0 + 1, StripZ1 - 1);
                int filled = 0;
                LakeTicks(sim, g, 1200, t =>
                {
                    if (filled > 0 || !lines.Any(l => l.Contains("up to its outlet"))) return;
                    for (int x = 1; x <= BlockedX; x++) foreach (int z in new[] { StripZ0, StripZ1 })
                        if (!F.IsSource(w.Get(x, Lake, z))) { w.SetFluid(x, Lake, z, F.Make(F.Water, F.Still, 7)); filled++; }
                });
                Check(filled > 0 && Standing(w, Lake, 1, BlockedX - 1) == strip && lines.Last(l => l.Contains("holds its pool")).Contains($"holds its pool at {Lake} ")
                    && !lines.Any(l => l.Contains("no cell of the next layer")), $"a level whose last cells were filled already: the pool holds at it ({filled} filled; {Said()})");
            }

            // walls 2 and 3 thick, built from below and from above
            foreach (int thick in new[] { 2, 3 })
            foreach (bool upLast in new[] { true, false })
            foreach (bool both in new[] { true, false })
            {
                string name = $"a wall {thick} thick, {(upLast ? "upstream" : "downstream")} side last, {(both ? "a gap at each end" : "a gap at one end")}";
                lines.Clear();
                var (w, sim, g) = StripRiver(true);
                int end = BlockedX + thick - 1;
                for (int i = 0; i < thick; i++) WallRow(w, sim, g, upLast ? end - i : BlockedX + i, both ? StripZ0 + 1 : StripZ0, StripZ1 - 1);
                int early = 0;
                LakeTicks(sim, g, 1200, t => { if (DamStreams.Cells > 0 && Standing(w, Lake, 1, BlockedX - 1) < strip) early++; });
                sim.Settle(600_000, 3_000_000);
                int lake = Standing(w, Lake, 1, BlockedX - 1), past = Standing(w, Lake, end + 1, 140), over = Standing(w, Lake + 1, 1, 140);
                string map = StreamMap(w, 60, 110, 28, 51);
                Check(lake == strip && past == 0 && over == 0, $"{name}: the lake ends at the wall ({lake} of {strip}, {past} past it, {over} above; {Said()})\n{map}");
                Check(early == 0 && DamStreams.Running == 0 && DamStreams.StartsIn(q => q.X >= BlockedX && q.X <= end + 1 && q.Y == Lake && (q.Z == StripZ1 || (both && q.Z == StripZ0)))
                    && DamStreams.EndsIn(q => q.X > end && q.X < end + 16 && q.Z >= BlockedZ0 - 1 && q.Z <= BlockedZ1 + 1), $"{name}: the stream runs from the gap to the river below ({early} ticks early, {DamStreams.Cells} cells; {Said()})\n{map}");
            }

            // a wide river's wall opened (Poland), whichever block goes last, and asked while its gap heals or after
            foreach (int thick in new[] { 1, 2, 3 })
            foreach (string order in new[] { "from the top", "upstream side first", "downstream side first" })
            foreach (int asked in new[] { -1, 0, 100, 400 })
            {
                if (thick == 1 && order != "from the top") continue;
                string name = $"a wide river, a wall {thick} thick opened {order}{(asked < 0 ? "" : $", asked {asked} ms after")}";
                lines.Clear();
                var (w, sim, g) = StripRiver(true);
                var before = (int[])w.Fluid.Clone();
                for (int i = thick - 1; i >= 0; i--) WallRow(w, sim, g, BlockedX + i, StripZ0 + 1, StripZ1 - 1);
                LakeTicks(sim, g, 1200);
                Check(DamStreams.Cells > 0 && DamStreams.Running == 0, $"{name}: a stream runs ({DamStreams.Cells} cells; {Said()})");
                lines.Clear();
                var wall = new List<BlockPos>();
                for (int y = 13; y >= 7; y--) for (int x = BlockedX; x < BlockedX + thick; x++) for (int z = StripZ1 - 2; z >= StripZ0 + 2; z--)
                    if (y > BlockedPlain || (z >= BlockedZ0 && z <= BlockedZ1)) wall.Add(new BlockPos(x, y, z));
                if (order != "from the top") wall = wall.OrderBy(b => order.StartsWith("up") ? b.X : -b.X).ToList();
                PondDrains.DrainRate = 1;
                int due = 0;
                for (int i = 0; i < wall.Count; i++)
                {
                    var b = wall[i];
                    sim.BreakBlock(b.X, b.Y, b.Z); PondRelease.Opened(g, b); DamStreams.Broken(g, b);
                    if (i % 2 == 0 || i >= wall.Count - 1) continue;
                    sim.Run(50);
                    if (++due % 10 == 0) { H2DamPools.Tick(g, 0.5f); PondDrains.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); }
                }
                if (asked >= 0) { sim.Run(asked); DamStreams.RunAll(g, 60); }
                // the lake runs out from when the wall is open right through (HY-0056)
                LakeTicks(sim, g, 320);
                PondDrains.DrainRate = 0;
                int gap = 0;
                for (int x = BlockedX; x < BlockedX + thick; x++) for (int z = BlockedZ0; z <= BlockedZ1; z++) for (int y = 7; y <= BlockedPlain; y++) if (!F.IsSource(w.Get(x, y, z))) gap++;
                int lake = Standing(w, Lake, 1, 140), differ = Enumerable.Range(0, before.Length).Count(i => F.IsSource(before[i]) != F.IsSource(w.Fluid[i]));
                Check(gap == 0 && lake == 0 && DamStreams.Count == 0 && DamStreams.Cells == 0 && !lines.Any(l => l.Contains("runs round")),
                    $"{name}: the river is open and the stream dry ({gap} cells of the gap open, {lake} above the river, {DamStreams.Count} records, {DamStreams.Cells} cells, {differ} differ; {Said()})\n{StreamMap(w, 60, 110, 28, 51)}");
                Check(differ == 0, $"{name}: the still water as it was ({differ} cells differ)");
            }

            // a pool that starts from a block above the river: the closing block near the crest, and a wall built column by column from a bank
            foreach (int thick in new[] { 1, 2, 3 })
            foreach (string built in new[] { "closed two blocks above the river", "closed two blocks above the river, upstream row lower", "column by column", "column by column, upstream row lower" })
            {
                if (thick == 1 && built.EndsWith("lower")) continue;
                string name = $"a wall {thick} thick, {built}";
                lines.Clear();
                var (w, sim, g) = StripRiver(true);
                int end = BlockedX + thick - 1;
                if (built.StartsWith("closed"))
                {
                    var last = new BlockPos(end, BlockedPlain + 2, BlockedZ0 + 2);
                    for (int y = 7; y <= 13; y++) for (int x = BlockedX; x <= end; x++) for (int z = StripZ0 + 1; z < StripZ1; z++)
                        if (!(x < end && y > 11 && built.EndsWith("lower")) && !w.IsSolid(x, y, z) && !(x == last.X && y == last.Y && z == last.Z)) { sim.PlaceStone(x, y, z); sim.Run(50); }
                    sim.PlaceStone(last.X, last.Y, last.Z);
                    DamMarks.Placed(g, last);
                }
                else
                    for (int z = StripZ0 + 1; z < StripZ1; z++) for (int x = end; x >= BlockedX; x--) for (int y = 7; y <= (x < end && built.EndsWith("lower") ? 11 : 13); y++)
                        if (!w.IsSolid(x, y, z)) { sim.PlaceStone(x, y, z); DamMarks.Placed(g, new BlockPos(x, y, z)); sim.Run(50); }
                int early = 0;
                LakeTicks(sim, g, 1200, t => { if (DamStreams.Cells > 0 && Standing(w, Lake, 1, BlockedX - 1) < strip) early++; });
                sim.Settle(600_000, 3_000_000);
                int lake = Standing(w, Lake, 1, BlockedX - 1), past = Standing(w, Lake, end + 1, 140), over = Standing(w, Lake + 1, 1, 140);
                Check(lake == strip && past == 0 && over == 0 && early == 0 && DamStreams.Count == 1 && DamStreams.Running == 0
                    && DamStreams.StartsIn(q => q.X >= BlockedX && q.X <= end + 1 && q.Y == Lake && (q.Z == StripZ0 || q.Z == StripZ1))
                    && DamStreams.EndsIn(q => q.X > end && q.X < end + 16 && q.Z >= BlockedZ0 - 1 && q.Z <= BlockedZ1 + 1),
                    $"{name}: a lake to the wall and a stream from the gap ({lake} of {strip}, {past} past it, {over} above, {early} ticks early, {DamStreams.Count} records, {DamStreams.Cells} cells; {Said()})\n{StreamMap(w, 60, 110, 28, 51)}");
            }

            // a thick wall on a river a block lower than its banks: the lake has risen a layer above the river below when it reaches the outlet
            {
                lines.Clear();
                var (w, sim, g) = BlockedRiver(hollow: false);
                for (int x = 1; x <= BlockedX + 1; x++) foreach (int z in new[] { 29, 50 }) w.FillSolid(x, Lake, z, x, Lake + 1, z);
                w.FillSolid(1, Lake, 29, 1, Lake + 1, 50);
                WallRow(w, sim, g, BlockedX, 30, 48);
                WallRow(w, sim, g, BlockedX + 1, 30, 48);
                int early = 0;
                LakeTicks(sim, g, 1200, t => { if (DamStreams.Cells > 0 && Standing(w, Lake, 1, BlockedX - 1) < 78 * 20) early++; });
                int lake = Standing(w, Lake, 1, BlockedX - 1), past = Standing(w, Lake, BlockedX + 2, 140), over = Standing(w, Lake + 1, 1, 140);
                Check(early == 0 && over == 0 && DamStreams.EndsIn(q => q.X > BlockedX + 1 && q.X < BlockedX + 17 && q.Z >= BlockedZ0 - 1 && q.Z <= BlockedZ1 + 1),
                    $"a thick wall on a lower river: the stream starts from the full lake and ends in the river below ({early} ticks early, {over} above; {Said()})\n{StreamMap(w, 1, 110, 25, 55)}");
                Check(lake == 78 * 20 && past == 0 && DamStreams.Running == 0 && DamStreams.StartsIn(q => q.X >= BlockedX && q.X <= BlockedX + 2 && q.Y == Lake && q.Z == 49),
                    $"a thick wall on a lower river: the lake ends at the wall ({lake} of {78 * 20}, {past} past it; {Said()})\n{StreamMap(w, 1, 110, 25, 55)}");
            }

            // land open to other water that stands level with the dammed river: another river, the same river's bend below its dam, a lake, a pond
            foreach (string water in new[] { "another river", "its own bend below the dam", "a lake", "a pond" })
            {
                lines.Clear();
                var (w, sim, g) = StripRiver(true);
                int still = F.Make(F.Water, F.Still, 7);
                int x0 = 41, wx0 = 41, wx1 = 79, wz0 = 15, wz1 = 18;
                if (water == "another river") wx1 = 140; // it runs on into the sea
                if (water == "its own bend below the dam") wx1 = 87;
                if (water == "a lake") { x0 = 60; wx0 = 1; wx1 = 139; wz0 = 1; }
                if (water == "a pond") { wx0 = 55; wx1 = 62; }
                for (int x = x0; x <= 79; x++) for (int z = wz1 + 1; z < StripZ0; z++) for (int y = Lake; y <= Lake + 1; y++) w.SetSolid(x, y, z, false);
                void Water(int x, int z) { for (int y = Lake; y <= Lake + 1; y++) w.SetSolid(x, y, z, false); w.SetSolid(x, BlockedPlain, z, false); w.SetFluid(x, BlockedPlain, z, still); }
                for (int x = wx0; x <= wx1; x++) for (int z = wz0; z <= wz1; z++) Water(x, z);
                if (wx1 == 87) for (int x = 84; x <= 87; x++) for (int z = wz1 + 1; z < BlockedZ0; z++) Water(x, z);
                var main = EarthRiverQuery.IsRiver;
                if (wx1 == 87 || water == "another river")
                    EarthRiverQuery.IsRiver = q => main(q) || (q.X >= wx0 && q.X <= wx1 && q.Z >= wz0 && q.Z <= wz1) || (wx1 == 87 && q.X >= 84 && q.X <= 87 && q.Z > wz1 && q.Z < BlockedZ0);
                sim.WakeAll();
                Check(sim.Settle(600_000, 3_000_000), water + ": settles");
                BlockRiver(w, sim, g, StripZ0, water == "a pond" ? StripZ1 - 1 : StripZ1);
                int early = 0;
                LakeTicks(sim, g, 1200, t => { if (DamStreams.Cells > 0 && StandingIn(w, Lake, 1, 79, StripZ0, StripZ1) < strip) early++; });
                sim.Settle(600_000, 3_000_000);
                int on = StandingIn(w, Lake, wx0, wx1, wz0, wz1), land = StandingIn(w, Lake, x0, 79, wz1 + 1, StripZ0 - 1), lake = StandingIn(w, Lake, 1, 79, StripZ0, StripZ1);
                string map = StreamMap(w, 35, 95, 0, 51);
                int over = Standing(w, Lake + 1, 1, 140);
                Check(early == 0 && over == 0, $"{water}: the stream starts from the full level ({early} ticks early, {over} above it)\n{map}");
                if (water == "a pond") Check(DamStreams.Running == 0 && DamStreams.Cells > 0 && DamStreams.StartsIn(q => q.X >= BlockedX && q.X <= BlockedX + 1 && q.Y == Lake && q.Z == StripZ1)
                    && DamStreams.EndsIn(q => q.X > BlockedX && q.X < BlockedX + 16 && q.Z >= BlockedZ0 - 1 && q.Z <= BlockedZ1 + 1), $"{water}: the stream runs from the gap to the river below ({DamStreams.Cells} cells)\n{map}");
                if (water == "a pond") Check(on == 32 && lake == strip && lines.Any(l => l.Contains($"up to its outlet ({strip + 1 + land + on} cells)")), $"{water}: the level covers it ({on} of 32, {lake} of {strip}; {Said()})\n{map}");
                else
                {
                    Check(on == 0 && land > 0 && lake == strip, $"{water}: the level ends before it ({on} on it, {land} on the land between, {lake} of {strip}; {Said()})\n{map}");
                    Check(DamStreams.Running == 0 && DamStreams.Cells > 0 && DamStreams.StartsIn(q => q.Y == Lake && q.X >= x0 && q.X <= 79 && q.Z > wz1 && q.Z < StripZ0) && DamStreams.EndsIn(q => q.Z <= wz1 + 1), $"{water}: the stream runs into it ({DamStreams.Cells} cells; {Said()})\n{map}");
                }
            }

            // the dam waits already under a place some blocks off; another dam's pool holds the same river
            foreach (string busy in new[] { "a waiting dam near by", "another dam's pool", "another dam's pool, a level laid near the dam" })
            {
                lines.Clear();
                bool clip = busy.EndsWith("near the dam"), other = busy.StartsWith("another");
                H2DamPools.MaxLayer = clip ? 1300 : most;
                int room = (clip ? NearBox * (StripZ1 - StripZ0 + 1) : strip) + 2;
                var (w, sim, g) = StripRiver(!clip);
                BlockRiver(w, sim, g, StripZ0 + 1, StripZ1 - 1);
                int early = 0;
                // its pool runs when the level is asked for
                if (other) DamMarks.Placed(g, new BlockPos(30, BlockedPlain, BlockedZ0 - 1));
                LakeTicks(sim, g, 1200, t =>
                {
                    if (DamStreams.Cells > 0 && Standing(w, Lake, 1, BlockedX) < room) early++;
                    if (t > 3) return;
                    if (other) DamMarks.Placed(g, new BlockPos(30, BlockedPlain, BlockedZ0 - 1));
                    else H2DamPools.WaitUnasked(g, new BlockPos(BlockedX, 9, BlockedZ1));
                });
                int lake = Standing(w, Lake, 1, BlockedX);
                H2DamPools.MaxLayer = most;
                Check(lake == room && early == 0 && DamStreams.Cells > 0 && DamStreams.Running == 0 && DamStreams.Count == 1, $"{busy}: the level is laid all the same ({lake} of {room}, {early} ticks early, {DamStreams.Count} records, {DamStreams.Cells} cells; {Said()})");
            }

            // the dam opened while its level waits to be laid
            foreach (int steps in new[] { 0, 1, 2 })
            {
                lines.Clear();
                var (w, sim, g) = StripRiver(true);
                BlockRiver(w, sim, g, StripZ0 + 1, StripZ1 - 1);
                int t = 0, laid = 0;
                for (; t < 400 && !DamStreams.WaitsForLevel; t++) { H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500); }
                Check(DamStreams.WaitsForLevel && Standing(w, Lake, 1, 140) == 0, $"opened while waiting: the level waits ({Said()})");
                for (int i = 0; i < steps; i++) DamStreams.Tick(g, 0.001f);
                lines.Clear();
                OpenDam(w, sim, g);
                LakeTicks(sim, g, 600, _ => laid = Math.Max(laid, Standing(w, Lake, 1, 140)));
                Check(laid == 0 && DamStreams.Count == 0 && !lines.Any(l => l.Contains("up to its outlet")), $"opened while waiting ({steps}): nothing is laid ({laid} laid, {DamStreams.Count} records; {Said()})");
            }

            // the dam opened once the pool has its level to lay and before it has placed any of it
            {
                lines.Clear();
                var (w, sim, g) = StripRiver(true);
                double was = EarthRiverQuery.Discharge;
                EarthRiverQuery.Discharge = 10;
                int laid = 0;
                BlockRiver(w, sim, g, StripZ0 + 1, StripZ1 - 1);
                for (int t = 0; t < 4000 && !H2DamPools.LaysLevel; t++) { H2DamPools.Tick(g, 0.1f); DamStreams.Tick(g, 0.1f); sim.Run(100); }
                Check(H2DamPools.LaysLevel && Standing(w, Lake, 1, 140) == 0, $"opened before the first block: the pool has its level ({Said()})");
                OpenDam(w, sim, g);
                LakeTicks(sim, g, 600, _ => laid = Math.Max(laid, Standing(w, Lake, 1, 140)));
                EarthRiverQuery.Discharge = was;
                Check(laid == 0 && DamStreams.Count == 0 && H2DamPools.Running == 0, $"opened before the first block: nothing is laid ({laid} laid, {DamStreams.Count} records; {Said()})");
            }

            // a level laid near the dam only, the server restarted meanwhile, and the whole level small enough to lay after it
            {
                lines.Clear();
                H2DamPools.MaxLayer = 1300;
                var (w, sim, g) = StripRiver();
                BlockRiver(w, sim, g, StripZ0 + 1, StripZ1 - 1);
                int half = 0, early = 0, room = NearBox * (StripZ1 - StripZ0 + 1) + 2;
                LakeTicks(sim, g, 1200, t =>
                {
                    if (DamStreams.Cells > 0 && Standing(w, Lake, 1, BlockedX) < room) early++;
                    if (t != 8) return;
                    half = Standing(w, Lake, 1, BlockedX);
                    var save = PondDrains.Save();
                    H2DamPools.ResetWorld(); DamStreams.ResetWorld();
                    PondDrains.Load(save);
                    H2DamPools.MaxLayer = most;
                });
                H2DamPools.MaxLayer = most;
                int lake = Standing(w, Lake, 1, BlockedX);
                Check(early == 0 && DamStreams.Running == 0 && DamStreams.Cells > 0 && DamStreams.StartsIn(q => q.X >= BlockedX && q.X <= BlockedX + 1 && q.Y == Lake && (q.Z == StripZ0 || q.Z == StripZ1))
                    && DamStreams.EndsIn(q => q.X > BlockedX && q.X < BlockedX + 16 && q.Z >= BlockedZ0 - 1 && q.Z <= BlockedZ1 + 1), $"a level near the dam, restarted: the stream runs from the gap to the river below ({early} ticks early, {DamStreams.Cells} cells)\n{StreamMap(w, 10, 100, 28, 51)}");
                Check(half > 0 && half < room && lake == room, $"a level near the dam, restarted: as far as without the restart ({half}, then {lake} of {room}; {Said()})");
            }

            // the filling of dams switched off with a stream saved that waits for its level
            {
                lines.Clear();
                var (w, sim, g) = StripRiver(true);
                BlockRiver(w, sim, g, StripZ0 + 1, StripZ1 - 1);
                for (int t = 0; t < 400 && !DamStreams.WaitsForLevel; t++) { H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500); }
                var save = PondDrains.Save();
                H2DamPools.ResetWorld(); DamStreams.ResetWorld();
                PondDrains.Load(save);
                bool waited = DamStreams.WaitsForLevel;
                H2DamPools.Enabled = false;
                try { LakeTicks(sim, g, 600); } finally { H2DamPools.Enabled = true; }
                Check(waited && DamStreams.Running == 0 && DamStreams.Cells > 0, $"dam filling off: the stream waits for no level ({waited}, {DamStreams.Running} running, {DamStreams.Cells} cells; {Said()})");
            }

            // digging beside the water of an open front for 5 minutes: the level is looked at once a minute at most; at a pace that always
            // meets a look not begun yet, once the digging ends
            foreach (var (far, pace) in new[] { (true, 14), (false, 14), (false, 12) })
            {
                lines.Clear();
                var (w, sim, g) = BlockedRiver(hollow: false);
                BlockRiver(w, sim, g, 30, 49);
                LakeTicks(sim, g, 200);
                int before = lines.Count(l => l.StartsWith("P: ") && l.Contains("holds its pool"));
                var dug = far ? new BlockPos(150, 4, 60) : new BlockPos(BlockedX - 10, BlockedPlain, BlockedZ0 - 1);
                LakeTicks(sim, g, 600, t => { if (t % pace == 0) DamStreams.Broken(g, dug); });
                int looks = lines.Count(l => l.StartsWith("P: ") && l.Contains("holds its pool")) - before;
                LakeTicks(sim, g, 200);
                int after = lines.Count(l => l.StartsWith("P: ") && l.Contains("holds its pool")) - before - looks;
                Check(far ? looks + after == 0 : looks <= 6 && looks + after > 0 && after <= 2, $"digging {(far ? "away from" : "beside")} the level, a block every {pace / 2} s: looked at {looks} times, {after} after it");
            }

            H2DamPools.Log = poolLog;
            DamStreams.Log = null;
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }
    }
}
