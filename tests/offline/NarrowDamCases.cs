// HY-0052: a river one block wide (Norway), its wall broken again from the top down: the gap heals and the land is as before.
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
        const int NarrowZ = 50, NarrowX = 80, NarrowTop = 17;

        static int NarrowSurface(int x) => x <= 60 ? 12 : x <= 90 ? 11 : x <= 105 ? 10 : 9;

        /// <summary>Its bed one block under flush banks that rise away from it, one step above the dam and two below, then a sea.</summary>
        static (World w, Sim sim, GameWorld g) NarrowRiver()
        {
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
            int fresh = F.Make(F.Water, F.Still, 7);
            var w = new World(160, 24, 101);
            for (int x = 0; x < 160; x++)
                for (int z = 0; z < 101; z++)
                {
                    int off = Math.Abs(z - NarrowZ), ground = x == 0 ? 23 : x > 125 ? 3 : off == 0 ? NarrowSurface(x) - 1 : Math.Min(x < NarrowX ? 22 : NarrowSurface(x) + 3, NarrowSurface(x - 8) + (off + 1) / 3);
                    w.FillSolid(x, 0, z, x, ground, z);
                    if (x > 125) for (int y = 4; y <= 6; y++) w.SetFluid(x, y, z, fresh);
                    else if (x > 0 && off == 0) w.SetFluid(x, NarrowSurface(x), z, fresh);
                }
            EarthRiverQuery.Active = true;
            EarthRiverQuery.FlowAt = 2;
            EarthRiverQuery.Discharge = 60;
            EarthRiverQuery.IsRiver = q => q.X >= 1 && q.X <= 125 && q.Z == NarrowZ;
            EarthRiverQuery.Surface = q => NarrowSurface(q.X);
            EarthRiverQuery.Bed = null;
            var r = RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1");
            r.WakeOnNewSource = true;
            var sim = new Sim(w, r, 1);
            var g = new GameWorld(sim);
            g.Config.Flooding = true;
            sim.WakeAll();
            Check(sim.Settle(600_000, 3_000_000), "narrow river: settles");
            return (w, sim, g);
        }

        /// <summary>From below, its upstream side last.</summary>
        static List<BlockPos> NarrowWall(World w, int thick)
        {
            var wall = new List<BlockPos>();
            for (int y = 1; y <= NarrowTop; y++) for (int x = NarrowX + thick - 1; x >= NarrowX; x--) for (int z = NarrowZ - 22; z <= NarrowZ + 3; z++)
                if (!w.IsSolid(x, y, z)) wall.Add(new BlockPos(x, y, z));
            return wall;
        }

        static void NarrowDamCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            var (poolLog, clock, rate) = (H2DamPools.Log, HeldLevels.Clock, PondDrains.DrainRate);
            DamStreams.Log = lines.Add;
            H2DamPools.Log = l => lines.Add("P: " + l);
            PondDrains.DrainRate = 1;
            // the wall goes at 2 blocks a tick; asked: the stream looks at its dam that long after the last block, the gap still healing (a slow server)
            foreach (int thick in new[] { 1, 2, 3, H2DamPools.SameDam })
            foreach (string order in new[] { "from the top", "upstream side first", "downstream side first" })
            foreach (int asked in new[] { -1, 0, 50, 100, 200, 400 })
            {
                if (thick == 1 && order != "from the top") continue;
                string name = $"a narrow river, a wall {thick} thick, broken {order}{(asked < 0 ? "" : $", asked {asked} ms after")}";
                lines.Clear();
                var (w, sim, g) = NarrowRiver();
                HeldLevels.Clock = () => sim.Now;
                var before = (int[])w.Fluid.Clone();
                int due = 0;
                void Run(int ms)
                {
                    for (int t = 0; t < ms; t += 50)
                    {
                        sim.Run(50);
                        if ((due += 50) < 500) continue;
                        due = 0;
                        H2DamPools.Tick(g, 0.5f); PondDrains.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); HeldLevels.Retry(g);
                    }
                }
                var wall = NarrowWall(w, thick);
                foreach (var b in wall) { sim.PlaceStone(b.X, b.Y, b.Z); DamMarks.Placed(g, b); }
                Run(400_000);
                int lake = Enumerable.Range(1, NarrowX - 1).Sum(x => Enumerable.Range(0, 101).Count(z => F.IsSource(w.Get(x, NarrowSurface(NarrowX) + 1, z))));
                Check(lake > 50 && DamStreams.Count == 1 && DamStreams.Running == 0 && DamStreams.Cells > 0, $"{name}: a lake and a stream ({lake} sources, {DamStreams.Count} records, {DamStreams.Cells} cells; {string.Join(" | ", lines)})\n{StreamMap(w, 40, 130, 25, 75)}");
                lines.Clear();
                wall.Reverse();
                if (order != "from the top") wall = wall.OrderBy(b => order.StartsWith("up") ? b.X : -b.X).ToList();
                for (int i = 0; i < wall.Count; i++)
                {
                    var b = wall[i];
                    sim.BreakBlock(b.X, b.Y, b.Z);
                    PondRelease.Opened(g, b);
                    DamStreams.Broken(g, b);
                    if (i % 2 == 1 && i < wall.Count - 1) Run(50);
                }
                if (asked >= 0) { sim.Run(asked); DamStreams.RunAll(g, 60); }
                Run(400_000);
                int gap = Enumerable.Range(NarrowX, thick).Count(x => !F.IsSource(w.Get(x, NarrowSurface(x), NarrowZ)));
                // a source is the same whichever way it was last filled
                static int Water(int f) => F.IsSource(f) ? 1 : F.WithKind(f, F.Water);
                var differ = Enumerable.Range(0, before.Length).Where(i => Water(before[i]) != Water(w.Fluid[i])).ToList();
                Check(gap == 0 && DamStreams.Count == 0 && !lines.Any(l => l.Contains("runs round")), $"{name}, opened: the river closes its gap and no new stream is dug ({gap} cells open, {DamStreams.Count} records, {DamStreams.Cells} cells; {string.Join(" | ", lines)})\n{StreamMap(w, 40, 130, 25, 75)}");
                Check(differ.Count == 0, $"{name}, opened: the water as it was ({differ.Count} cells differ: {string.Join(" ", differ.Take(8).Select(i => { w.Pos(i, out int x, out int y, out int z); return $"{x},{y},{z} {F.Name(before[i])}>{F.Name(w.Fluid[i])}"; }))}; {string.Join(" | ", lines)})");
            }

            // the wall gone without a break the mod hears of (another mod, a command): the stream notices all the same
            {
                lines.Clear();
                var (w, sim, g) = NarrowRiver();
                HeldLevels.Clock = () => sim.Now;
                void Run(int ticks) { for (int t = 0; t < ticks; t++) { sim.Run(500); H2DamPools.Tick(g, 0.5f); PondDrains.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); } }
                var wall = NarrowWall(w, 3);
                foreach (var b in wall) { sim.PlaceStone(b.X, b.Y, b.Z); DamMarks.Placed(g, b); }
                Run(800);
                int cells = DamStreams.Cells;
                foreach (var b in wall) sim.BreakBlock(b.X, b.Y, b.Z);
                Run(240);
                Check(cells > 0 && DamStreams.Count == 0 && DamStreams.Cells == 0, $"a narrow river, the wall gone without a word: the stream dries up ({cells} cells before, {DamStreams.Cells} after, {DamStreams.Count} records; {string.Join(" | ", lines)})");
            }
            // a hole in the wall's upstream side only: it is a dam still
            {
                lines.Clear();
                var (w, sim, g) = NarrowRiver();
                HeldLevels.Clock = () => sim.Now;
                void Run(int ticks) { for (int t = 0; t < ticks; t++) { sim.Run(500); H2DamPools.Tick(g, 0.5f); PondDrains.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); } }
                foreach (var b in NarrowWall(w, 3)) { sim.PlaceStone(b.X, b.Y, b.Z); DamMarks.Placed(g, b); }
                Run(800);
                foreach (int x in new[] { NarrowX, NarrowX + 1 })
                {
                    var b = new BlockPos(x, NarrowSurface(x), NarrowZ);
                    sim.BreakBlock(b.X, b.Y, b.Z); PondRelease.Opened(g, b); DamStreams.Broken(g, b);
                }
                DamStreams.RunAll(g, 60);
                Run(400);
                Check(DamStreams.Count == 1 && DamStreams.Cells > 0, $"a narrow river, a hole not through its wall: the stream runs on ({DamStreams.Count} records, {DamStreams.Cells} cells; {string.Join(" | ", lines)})\n{StreamMap(w, 40, 130, 25, 75)}");
            }
            (H2DamPools.Log, HeldLevels.Clock, PondDrains.DrainRate) = (poolLog, clock, rate);
            DamStreams.Log = null;
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }
    }
}
