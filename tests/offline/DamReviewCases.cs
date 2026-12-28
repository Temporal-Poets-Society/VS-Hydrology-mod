// HY-0052: the cases of the second review: a wide river's wall opened far from the stream's own block, a hole there, the wall lowered, an
// outlet past the level laid near the dam, a level among many other waters, a block broken after a restart.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        const int WideZ0 = 25, WideZ1 = 48;

        /// <summary><see cref="StripRiver"/> with a river 24 wide in the same valley: one strip column at z 49, the wall's gap there.</summary>
        static (World w, Sim sim, GameWorld g) WideRiver()
        {
            var (w, sim, g) = BlockedRiver(lowRiver: false, hollow: false);
            for (int x = 1; x <= 140; x++) for (int z = WideZ0; z <= WideZ1; z++) for (int y = 7; y <= BlockedPlain; y++)
            {
                w.SetSolid(x, y, z, false);
                w.SetFluid(x, y, z, F.Make(F.Water, F.Still, 7));
            }
            w.FillSolid(1, Lake, 1, 140, Lake + 1, WideZ0 - 2);
            w.FillSolid(1, Lake, WideZ1 + 2, 140, Lake + 1, 74);
            w.FillSolid(0, Lake, 0, 0, Lake + 1, 74);
            EarthRiverQuery.IsRiver = q => q.X >= 1 && q.X <= 140 && q.Z >= WideZ0 && q.Z <= WideZ1;
            EarthRiverQuery.Surface = q => BlockedPlain;
            sim.WakeAll();
            Check(sim.Settle(600_000, 3_000_000), "wide river: settles");
            return (w, sim, g);
        }

        static List<BlockPos> WideWall(World w, int thick)
        {
            var wall = new List<BlockPos>();
            for (int y = 7; y <= 13; y++) for (int x = BlockedX + thick - 1; x >= BlockedX; x--) for (int z = WideZ0 - 1; z <= WideZ1; z++)
                if (!w.IsSolid(x, y, z)) wall.Add(new BlockPos(x, y, z));
            return wall;
        }

        /// <summary>The first stream's own block, wherever its search through the wall has put it.</summary>
        static (int x, int y, int z) StreamDam()
        {
            var s = ((System.Collections.IList)typeof(DamStreams).GetField("streams", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null))[0];
            int Of(string name) => (int)s.GetType().GetField(name).GetValue(s);
            return (Of("px"), Of("py"), Of("pz"));
        }

        /// <summary>HY-0065: a wall 3 thick begun in its middle. Its first block stands inside it, beside no water, when the pool is asked again:
        /// once land has loaded, or after a restart.</summary>
        static void BuriedDamCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            var poolLog = H2DamPools.Log;
            DamStreams.Log = lines.Add;
            H2DamPools.Log = l => lines.Add("P: " + l);
            foreach (string when in new[] { "land loads", "land loads after its lake", "restarted while it fills" })
            {
                lines.Clear();
                var (w, sim, g) = BlockedRiver(hollow: false);
                var wall = new List<BlockPos>();
                foreach (int x in new[] { BlockedX + 1, BlockedX, BlockedX + 2 }) for (int y = 7; y <= 13; y++) for (int z = 30; z <= 49; z++)
                    if (!w.IsSolid(x, y, z)) wall.Add(new BlockPos(x, y, z));
                wall = wall.OrderBy(b => b.Y).ToList();
                foreach (var b in wall) { sim.PlaceStone(b.X, b.Y, b.Z); DamMarks.Placed(g, b); }
                var first = wall[0];
                Check(H2DamPools.Running == 1, $"a wall begun in its middle, {when}: its pool fills");
                void Go(int ticks) { for (int t = 0; t < ticks; t++) { LandLoader.Tick(g); H2DamPools.Tick(g, 0.5f); PondDrains.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); HeldLevels.Retry(g); sim.Run(500); } }
                if (when.StartsWith("land"))
                {
                    // as LandLoader does when a column it asked for is there
                    if (when == "land loads") Go(4); else for (int t = 0; t < 2400 && H2DamPools.Running > 0; t++) Go(1);
                    H2DamPools.Again(g, 0, first.X, first.Y, first.Z);
                }
                else { Go(4); PondDrains.Load(PondDrains.Save()); }
                Go(2400);
                Check(DamStreams.Count == 1 && DamStreams.Cells > 10 && DamStreams.Running == 0 && !H2DamPools.HasPending,
                    $"a wall begun in its middle, {when}: the stream goes round it (first block {first.X},{first.Y},{first.Z}, {DamStreams.Count} records, {DamStreams.Cells} cells, waits {H2DamPools.HasPending}; {string.Join(" | ", lines)})");
            }
            H2DamPools.Log = poolLog;
        }

        static void DamReviewCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            var (poolLog, clock, most) = (H2DamPools.Log, HeldLevels.Clock, H2DamPools.MaxLayer);
            DamStreams.Log = lines.Add;
            H2DamPools.Log = l => lines.Add("P: " + l);
            string Said() => string.Join(" | ", lines);
            void Ticks(Sim sim, GameWorld g, int ticks, Action<int> each = null) => LakeTicks(sim, g, ticks, t => { HeldLevels.Retry(g); each?.Invoke(t); });
            void Break(Sim sim, GameWorld g, int x, int y, int z)
            {
                var b = new BlockPos(x, y, z);
                sim.BreakBlock(x, y, z); PondRelease.Opened(g, b); DamStreams.Broken(g, b);
            }

            // a breach far from the stream's own block in a river 24 wide: one column, from the crest or a hole under it
            foreach (int thick in new[] { 1, 3 })
            foreach (bool crest in new[] { true, false })
            foreach (int asked in new[] { -1, 0, 100, 400 })
            foreach (bool farEnd in new[] { true, false })
            {
                string name = $"a wide river, a wall {thick} thick, one column {(crest ? "from the crest down" : "under the crest")} at its {(farEnd ? "far" : "near")} end{(asked < 0 ? "" : $", asked {asked} ms after")}";
                lines.Clear();
                var (w, sim, g) = WideRiver();
                HeldLevels.Clock = () => sim.Now;
                foreach (var b in WideWall(w, thick)) { sim.PlaceStone(b.X, b.Y, b.Z); DamMarks.Placed(g, b); if (b.Z % 2 == 0) sim.Run(50); }
                Ticks(sim, g, 1200);
                Check(DamStreams.Count == 1 && DamStreams.Cells > 0 && DamStreams.Running == 0, $"{name}: a stream runs ({DamStreams.Count} records, {DamStreams.Cells} cells; {Said()})\n{StreamMap(w, 60, 110, 20, 54)}");
                if (DamStreams.Count == 0) continue;
                var dam = StreamDam();
                int hole = (dam.z - WideZ0 > WideZ1 - dam.z) == farEnd ? WideZ0 + 2 : WideZ1 - 2;
                lines.Clear();
                PondDrains.DrainRate = 1;
                for (int y = crest ? 13 : BlockedPlain; y >= 7; y--) for (int x = BlockedX + thick - 1; x >= BlockedX; x--) { Break(sim, g, x, y, hole); if (x % 2 == 0) sim.Run(50); }
                if (asked >= 0) { sim.Run(asked); DamStreams.RunAll(g, 60); }
                // a lake of 2,000 blocks runs out through one column, or stands behind the crest over the open river
                for (int i = 0; i < 12 && (i == 0 || PondDrains.Running > 0); i++) Ticks(sim, g, 400);
                Ticks(sim, g, 100);
                PondDrains.DrainRate = 0;
                int open = Enumerable.Range(BlockedX, thick).Sum(x => Enumerable.Range(7, 4).Count(y => !F.IsSource(w.Get(x, y, hole))));
                Check(open == 0 && DamStreams.Count == 0 && DamStreams.Cells == 0 && !lines.Any(l => l.Contains("runs round")),
                    $"{name}: the river is open and the stream dry (dam {dam}, hole z {hole}: {open} cells open, {DamStreams.Count} records, {DamStreams.Cells} cells; {Said()})\n{StreamMap(w, 60, 110, 20, 54)}");
            }

            // a hole in the upstream side only, at different distances from the stream's block: it is a dam still
            foreach (int off in new[] { 2, 10, 21 })
            foreach (bool atOnce in new[] { true, false })
            {
                lines.Clear();
                var (w, sim, g) = WideRiver();
                HeldLevels.Clock = () => sim.Now;
                foreach (var b in WideWall(w, 3)) { sim.PlaceStone(b.X, b.Y, b.Z); DamMarks.Placed(g, b); if (b.Z % 2 == 0) sim.Run(50); }
                Ticks(sim, g, 1200);
                int cells = DamStreams.Cells;
                var dam = StreamDam();
                int hole = dam.z + (dam.z - WideZ0 > WideZ1 - dam.z ? -off : off);
                lines.Clear();
                for (int x = BlockedX; x <= BlockedX + 1; x++) for (int y = BlockedPlain; y >= 9; y--) Break(sim, g, x, y, hole);
                if (atOnce) DamStreams.RunAll(g, 60);
                Ticks(sim, g, 400);
                Check(cells > 0 && DamStreams.Count == 1 && DamStreams.Cells == cells, $"a wide river, a hole not through its wall {off} blocks from the stream's own{(atOnce ? ", asked at once" : "")}: the stream runs on (dam {dam}, {DamStreams.Count} records, {DamStreams.Cells} of {cells} cells; {Said()})");
            }

            // a river that turns: back beside itself above the dam, or aside just below it; the wall holds, then its middle column goes
            foreach (string bend in new[] { "back beside itself above the dam", "aside just below the dam" })
            {
                lines.Clear();
                var (w, sim, g) = StripRiver(true);
                HeldLevels.Clock = () => sim.Now;
                bool back = bend.StartsWith("back");
                bool More(int x, int z) => back ? (x >= 1 && x <= 3 && z >= 23 && z <= 36) || (x >= 1 && x <= 120 && z >= 23 && z <= 28) : x >= 83 && x <= 86 && z >= 43 && z <= 74;
                int fresh = F.Make(F.Water, F.Still, 7);
                for (int x = 1; x <= 140; x++) for (int z = 20; z <= 74; z++)
                {
                    if (More(x, z)) for (int y = 7; y <= Lake + 1; y++) { w.SetSolid(x, y, z, false); if (y <= BlockedPlain) w.SetFluid(x, y, z, fresh); }
                    if (!back && x >= 87 && z >= BlockedZ0 && z <= BlockedZ1) for (int y = 7; y <= Lake + 1; y++) { w.SetFluid(x, y, z, 0); w.SetSolid(x, y, z, true); }
                }
                EarthRiverQuery.IsRiver = q => More(q.X, q.Z) || (q.X >= 1 && q.X <= (back ? 140 : 86) && q.Z >= BlockedZ0 && q.Z <= BlockedZ1);
                EarthRiverQuery.FlowOf = q => back ? (q.Z <= 28 ? 6 : 2) : q.X >= 83 ? 4 : 2;
                sim.WakeAll();
                sim.Settle(600_000, 3_000_000);
                for (int y = 7; y <= 13; y++) for (int z = StripZ0 + 1; z < StripZ1; z++)
                    if (!w.IsSolid(BlockedX, y, z)) { sim.PlaceStone(BlockedX, y, z); DamMarks.Placed(g, new BlockPos(BlockedX, y, z)); sim.Run(50); }
                Ticks(sim, g, 1200);
                int cells = DamStreams.Cells;
                string map = StreamMap(w, 60, 125, 20, 76);
                Check(cells > 0 && DamStreams.Count == 1 && DamStreams.Running == 0, $"a river that turns {bend}: the dam holds and a stream runs ({DamStreams.Count} records, {cells} cells; {Said()})\n{map}");
                lines.Clear();
                PondDrains.DrainRate = 1;
                for (int y = 13; y >= 7; y--) Break(sim, g, BlockedX, y, BlockedZ1 - 1);
                DamStreams.RunAll(g, 60);
                for (int i = 0; i < 12 && (i == 0 || PondDrains.Running > 0); i++) Ticks(sim, g, 400);
                PondDrains.DrainRate = 0;
                Check(DamStreams.Count == 0 && !lines.Any(l => l.Contains("runs round")), $"a river that turns {bend}, opened: the stream is dry ({DamStreams.Count} records, {DamStreams.Cells} cells; {Said()})\n{StreamMap(w, 60, 125, 20, 76)}");
                EarthRiverQuery.FlowOf = null;
            }

            // the stream's own block taken off the crest, the wall under it whole
            foreach (int thick in new[] { 1, 3 })
            foreach (bool bank in new[] { false, true })
            foreach (int down in new[] { 1, 2 })
            {
                lines.Clear();
                var (w, sim, g) = StripRiver(true);
                HeldLevels.Clock = () => sim.Now;
                int end = BlockedX + thick - 1;
                var last = new BlockPos(end, BlockedPlain + 2, bank ? StripZ0 + 1 : BlockedZ0 + 2);
                for (int y = 7; y <= last.Y; y++) for (int x = BlockedX; x <= end; x++) for (int z = StripZ0 + 1; z < StripZ1; z++)
                    if (!w.IsSolid(x, y, z) && !(x == last.X && y == last.Y && z == last.Z)) { sim.PlaceStone(x, y, z); if (bank) DamMarks.Placed(g, new BlockPos(x, y, z)); sim.Run(50); }
                sim.PlaceStone(last.X, last.Y, last.Z);
                DamMarks.Placed(g, last);
                Ticks(sim, g, 1200);
                int cells = DamStreams.Cells, lake = Standing(w, Lake, 1, BlockedX - 1);
                var dam = DamStreams.Count > 0 ? StreamDam() : default;
                string was = StreamMap(w, 60, 110, 28, 51);
                string name = $"a wall {thick} thick begun {(bank ? "from the bank" : "over the river")}, {(down == 1 ? "its own block taken off the crest" : "its own column down to the river")}";
                lines.Clear();
                PondDrains.DrainRate = 1;
                for (int d = 0; d < down; d++) { Break(sim, g, dam.x, dam.y - d, dam.z); Break(sim, g, last.X, last.Y - d, last.Z); }
                Ticks(sim, g, 400);
                PondDrains.DrainRate = 0;
                // a hole through the foot of a wall 1 thick opens the river (HY-0056)
                if (thick == 1 && dam.y <= BlockedPlain) Check(cells > 0 && DamStreams.Count == 0 && DamStreams.Cells == 0, $"{name}: a tunnel, the stream is dry (own block {dam}, {DamStreams.Count} records, {DamStreams.Cells} of {cells} cells; {Said()})");
                else Check(cells > 0 && DamStreams.Count == 1 && (down > 1 || DamStreams.Cells == cells), $"{name}: the stream stays (own block {dam}, placed {last.X},{last.Y},{last.Z}, {DamStreams.Count} records, {DamStreams.Cells} of {cells} cells, lake {Standing(w, Lake, 1, BlockedX - 1)} of {lake}, {Standing(w, Lake + 1, 1, BlockedX - 1)} above it; {Said()})\n{was}\n{StreamMap(w, 60, 110, 28, 51)}");
            }

            // the level laid near the dam only, its outlet past it
            {
                lines.Clear();
                H2DamPools.MaxLayer = 1300;
                var (w, sim, g) = StripRiver();
                HeldLevels.Clock = () => sim.Now;
                w.FillSolid(6, Lake, StripZ1 + 1, 7, Lake + 1, 74, false);
                for (int y = 7; y <= 13; y++) for (int z = StripZ0; z <= StripZ1; z++)
                    if (!w.IsSolid(BlockedX, y, z)) { sim.PlaceStone(BlockedX, y, z); DamMarks.Placed(g, new BlockPos(BlockedX, y, z)); sim.Run(50); }
                Ticks(sim, g, 2400);
                H2DamPools.MaxLayer = most;
                var all = (System.Collections.IDictionary)typeof(DamStreams).GetField("cells", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                var own = all.Keys.Cast<(int, int x, int y, int z)>().Select(c => (c.x, c.z)).ToHashSet();
                int apart = own.Count(c => c.x > 1 && !new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }.Any(d => own.Contains((c.x + d.Item1, c.z + d.Item2)) || F.IsSource(w.Get(c.x + d.Item1, Lake, c.z + d.Item2))));
                bool fromLake = own.Any(c => new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }.Any(d => F.IsSource(w.Get(c.x + d.Item1, Lake, c.z + d.Item2))));
                Check(own.Count > 0 && fromLake && apart == 0, $"an outlet past the level near the dam: the stream comes from the lake ({own.Count} columns, {DamStreams.Count} records, {DamStreams.Running} running, lake {Standing(w, Lake, 1, BlockedX)}, from the lake {fromLake}; {Said()})\n{StreamMap(w, 1, 82, 28, 80)}");
            }

            // side valleys of growing length, each ending at another river, in a level as large as one may be: every walk finds one more
            foreach (int cells in new[] { 700, 720, 760 })
            {
                lines.Clear();
                var (w, sim, g) = BlockedRiver(lowRiver: false, hollow: false);
                for (int x = 1; x <= 140; x++) for (int z = BlockedZ0; z <= BlockedZ1; z++) w.SetFluid(x, BlockedPlain, z, F.Make(F.Water, F.Still, 7));
                w.FillSolid(0, Lake, 1, 140, 14, BlockedZ0 - 1);
                w.FillSolid(0, Lake, BlockedZ1 + 1, 140, 14, 74);
                w.FillSolid(0, Lake, 0, 0, 14, 74);
                var ends = new List<(int x, int z)>();
                for (int i = 0; i < 6; i++)
                {
                    int x0 = 20 + 10 * i, length = 4 * (i + 1), z = BlockedZ1 + length;
                    w.FillSolid(x0, Lake, BlockedZ1 + 1, x0 + 4, 14, z + 3, false);
                    for (int x = x0; x < x0 + 5; x++) for (int k = 1; k <= 3; k++) { w.SetSolid(x, BlockedPlain, z + k, false); w.SetFluid(x, BlockedPlain, z + k, F.Make(F.Water, F.Still, 7)); }
                    ends.Add((x0, z));
                }
                EarthRiverQuery.IsRiver = q => q.X >= 1 && q.X <= 140 && (q.Z >= BlockedZ0 && q.Z <= BlockedZ1 || ends.Any(e => q.X >= e.x && q.X < e.x + 5 && q.Z > e.z && q.Z <= e.z + 3));
                EarthRiverQuery.Surface = q => BlockedPlain;
                sim.WakeAll();
                sim.Settle(600_000, 3_000_000);
                H2DamPools.MaxLayer = cells;
                for (int y = 7; y <= 14; y++) for (int z = BlockedZ0; z <= BlockedZ1; z++) if (!w.IsSolid(BlockedX, y, z)) { sim.PlaceStone(BlockedX, y, z); DamMarks.Placed(g, new BlockPos(BlockedX, y, z)); sim.Run(50); }
                Ticks(sim, g, 1200);
                H2DamPools.MaxLayer = most;
                // half-way to each: 64 x 6 of the river near the dam and 5 x (2 + 4 + .. + 12) of the valleys
                Check(!lines.Any(l => l.Contains("up to its outlet") && !l.Contains("(594 cells)")), $"a level among other rivers ({cells} cells at most): it ends half-way to each or is not laid ({Said()})");
            }

            // a level near the dam only, a restart, then a block broken beside the water: the stream stays where it is
            foreach (bool load in new[] { false, true })
            {
                lines.Clear();
                H2DamPools.MaxLayer = 1300;
                var (w, sim, g) = StripRiver();
                HeldLevels.Clock = () => sim.Now;
                BlockRiver(w, sim, g, StripZ0 + 1, StripZ1 - 1);
                Ticks(sim, g, 1200);
                int cells = DamStreams.Cells, lake = Standing(w, Lake, 1, BlockedX);
                string was = StreamMap(w, 1, 100, 28, 51);
                if (load)
                {
                    var save = PondDrains.Save();
                    H2DamPools.ResetWorld(); DamStreams.ResetWorld();
                    PondDrains.Load(save);
                }
                lines.Clear();
                int max = 0;
                sim.PlaceStone(BlockedX, 14, BlockedZ0);
                Break(sim, g, BlockedX - 10, BlockedPlain, StripZ0);
                Ticks(sim, g, 600, _ => max = Math.Max(max, Standing(w, Lake, 1, BlockedX)));
                H2DamPools.MaxLayer = most;
                Check(cells > 0 && DamStreams.Cells == cells && DamStreams.Running == 0 && DamStreams.StartsIn(q => q.X >= BlockedX && q.X <= BlockedX + 1), $"a level near the dam{(load ? ", restarted" : "")}, a block broken beside it: the stream stays ({cells} cells, then {DamStreams.Cells}, {DamStreams.Running} running, lake {lake}, then {Standing(w, Lake, 1, BlockedX)}; {Said()})\n{was}\n{StreamMap(w, 1, 100, 28, 51)}");
            }

            (H2DamPools.Log, HeldLevels.Clock) = (poolLog, clock);
            DamStreams.Log = null;
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }
    }
}
