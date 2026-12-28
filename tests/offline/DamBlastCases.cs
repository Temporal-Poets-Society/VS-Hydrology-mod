// HY-0070: many blocks broken in one instant in a dam's lake (another mod; the game's own explosions raise no break event) are a hole in the lake,
// not a way out of it.
using System.Collections.Generic;
using System.Linq;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.MathTools;

namespace Issue20Tests
{
    public static partial class Suite
    {
        static void DamBlastCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            var (poolLog, clock, rate) = (H2DamPools.Log, HeldLevels.Clock, PondDrains.DrainRate);
            // blocks set in the lake, x0..x1, y0..y1, z0..z1; the last three open the wall itself
            foreach (var (name, x0, x1, y0, y1, z0, z1, stays) in new[]
            {
                ("a pier across under the surface", 60, 60, Lake - 1, Lake - 1, StripZ0, StripZ0 + 11, true),
                ("a pier across at the surface", 60, 60, Lake, Lake, StripZ0, StripZ0 + 11, true),
                ("a pier along the river", 50, 65, Lake - 1, Lake, 39, 39, true),
                ("a pier along the river down to its bed", 50, 65, 7, Lake, 39, 39, true),
                ("a platform 8 blocks deep beside the wall", BlockedX - 8, BlockedX - 1, Lake - 1, Lake, 34, 44, true),
                ("the wall, a hole through its middle", BlockedX, BlockedX, Lake - 1, Lake, 39, 40, false),
                ("the wall, all of it down to the river", BlockedX, BlockedX, Lake - 1, 13, StripZ0, StripZ1, false),
                ("the wall and a pier behind it", BlockedX - 12, BlockedX, Lake - 1, Lake, 39, 40, false),
            })
            {
                lines.Clear();
                PondDrains.DrainRate = 0;
                var (w, sim, g) = StripRiver(true);
                HeldLevels.Clock = () => sim.Now;
                H2DamPools.Log = DamStreams.Log = PondRelease.Log = l => lines.Add($"{sim.Now / 1000.0:0.0}: {l}");
                BlockRiver(w, sim, g, StripZ0 + 1, StripZ1);
                RoundTicks(sim, g, 1200);
                var blast = new List<BlockPos>();
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++)
                {
                    if (!w.IsSolid(x, y, z)) { if (x == BlockedX) continue; sim.PlaceStone(x, y, z); DamMarks.Placed(g, new BlockPos(x, y, z)); }
                    if (x == BlockedX || w.IsSolid(x, y, z)) blast.Add(new BlockPos(x, y, z));
                }
                RoundTicks(sim, g, 1200);
                int lake = Standing(w, Lake, 1, BlockedX - 1), cells = DamStreams.Cells;
                PondDrains.DrainRate = 1;
                lines.Add("the blast");
                foreach (var b in blast) sim.BreakBlock(b.X, b.Y, b.Z);
                foreach (var b in blast) { PondRelease.Opened(g, b); DamStreams.Broken(g, b); }
                for (int i = 0; i < 10 && (i == 0 || PondDrains.Running > 0); i++) RoundTicks(sim, g, 600);
                int left = Standing(w, Lake, 1, BlockedX - 1);
                Check(lake > 500 && cells > 0 && (stays ? left >= lake && DamStreams.Count > 0 && DamStreams.Cells > 0 : left == 0 && DamStreams.Count == 0),
                    $"a blast, {name}: the lake {(stays ? "stays" : "runs out")} ({lake}, then {left}; {cells} stream cells, then {DamStreams.Cells}; {string.Join(" | ", lines)})");
            }
            PondRelease.Log = null;
            DamStreams.Log = null;
            (H2DamPools.Log, HeldLevels.Clock, PondDrains.DrainRate) = (poolLog, clock, rate);
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }

        /// <summary>HY-0071: the blocks a bomb takes at once (<see cref="ReleaseDriver.OnBlast"/>) do to the lake and the stream what a player does
        /// who breaks them one by one.</summary>
        static void DamBombCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            var (poolLog, clock, rate) = (H2DamPools.Log, HeldLevels.Clock, PondDrains.DrainRate);
            foreach (var (name, x0, x1, y0, y1, z0, z1, ticks, lakeLeft) in new[]
            {
                ("the wall, all of it down to the river", BlockedX, BlockedX, Lake - 1, 13, StripZ0, StripZ1, 1200, false),
                ("the wall, all of it down to the bed", BlockedX, BlockedX, 7, 13, StripZ0, StripZ1, 1200, false),
                ("a hole through the wall's middle", BlockedX, BlockedX, Lake - 1, Lake, 39, 40, 1200, false),
                ("a hole down to the river's bed", BlockedX, BlockedX, 7, Lake, 39, 41, 1200, false),
                ("the wall's top course", BlockedX, BlockedX, Lake, 13, StripZ0, StripZ1, 1200, false),
                ("the wall's top and a pocket in the bank, as the game's bomb leaves it", BlockedX - 1, BlockedX + 2, Lake, 13, 44, StripZ1 + 1, 1200, false),
                ("the same while the lake still settles", BlockedX - 1, BlockedX + 2, Lake, 13, 44, StripZ1 + 1, 50, false),
                ("a hole in the bank that leads nowhere", 70, 72, Lake, Lake, StripZ1 + 1, StripZ1 + 3, 1200, true),
            })
            {
                var ends = new List<(int lake, int streams, int cells)>();
                int lake = 0;
                foreach (bool bomb in new[] { false, true })
                {
                    lines.Clear();
                    PondDrains.DrainRate = 0;
                    var (w, sim, g) = StripRiver(true);
                    var driver = new ReleaseDriver(new FakeFaults(), new FakeFaults(), () => true, () => true, _ => { }, _ => { });
                    HeldLevels.Clock = () => sim.Now;
                    H2DamPools.Log = DamStreams.Log = PondRelease.Log = l => lines.Add($"{sim.Now / 1000.0:0.0}: {l}");
                    BlockRiver(w, sim, g, StripZ0 + 1, StripZ1);
                    RoundTicks(sim, g, ticks);
                    lake = Standing(w, Lake, 1, BlockedX - 1);
                    PondDrains.DrainRate = 1;
                    lines.Add($"the blast at {sim.Now / 1000.0:0.0}");
                    var blast = new List<BlockPos>();
                    for (int y = y1; y >= y0; y--) for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) if (w.IsSolid(x, y, z)) blast.Add(new BlockPos(x, y, z));
                    if (bomb) { foreach (var b in blast) sim.BreakBlock(b.X, b.Y, b.Z); driver.OnBlast(g, blast); }
                    else foreach (var b in blast) { sim.BreakBlock(b.X, b.Y, b.Z); driver.OnBreak(g, b); }
                    RoundTicks(sim, g, 1200);
                    ends.Add((Standing(w, Lake, 1, BlockedX - 1), DamStreams.Count, DamStreams.Cells));
                }
                Check(lake > 500 && ends[0] == ends[1] && (lakeLeft ? ends[1].lake >= lake && ends[1].streams == 1 : ends[1].lake == 0),
                    $"a bomb, {name}: the lake {(lakeLeft ? "stays" : "runs out")} as after a player's breaks ({lake}, then {ends[0]}, by a bomb {ends[1]}; {string.Join(" | ", lines)})");
            }
            PondRelease.Log = null;
            DamStreams.Log = null;
            (H2DamPools.Log, HeldLevels.Clock, PondDrains.DrainRate) = (poolLog, clock, rate);
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }
    }
}
