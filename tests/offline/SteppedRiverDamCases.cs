// HY-0031: a dam on a stepped stream. The play test of 17 December 2026 (the stream at 61.8155 N 8.9425 E, one block deep,
// a step every few blocks) raised a dam's pool by one layer: the stream's next reach upstream counted as the river running on.
using System;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        const int StepZ0 = 49, StepZ1 = 50, StepDamX = 60, StepValleyZ0 = 45, StepValleyZ1 = 54;

        /// <summary>The stream's surface: 14 above a fall of 4, then 10, 9 and 8 up to the dam's column; 7 below it, 6 farther on.</summary>
        static int StepSurface(int x) => x <= 20 ? 14 : x <= 32 ? 10 : x <= 46 ? 9 : x <= StepDamX ? 8 : x <= 74 ? 7 : 6;

        /// <summary>A valley 10 wide whose floor is flush with a stream 2 wide and 1 deep; it runs out into an
        /// open lowland beyond x 90 (a small one would be a basin that fills).</summary>
        static (World w, Sim sim, GameWorld g) SteppedStream()
        {
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
            int fresh = F.Make(F.Water, F.Still, 7);
            var w = new World(160, 24, 100);
            w.FillSolid(0, 0, 0, 159, 20, 99);
            for (int x = 1; x <= 90; x++)
                for (int z = StepValleyZ0; z <= StepValleyZ1; z++)
                {
                    bool stream = z >= StepZ0 && z <= StepZ1;
                    for (int y = StepSurface(x) + (stream ? 0 : 1); y <= 20; y++) w.SetSolid(x, y, z, false);
                    if (stream) w.SetFluid(x, StepSurface(x), z, fresh);
                }
            w.FillSolid(91, 3, 1, 158, 20, 98, false);
            EarthRiverQuery.Active = true;
            EarthRiverQuery.IsRiver = q => q.X >= 1 && q.X <= 90 && q.Z >= StepZ0 && q.Z <= StepZ1;
            EarthRiverQuery.Surface = q => StepSurface(q.X);
            var r = RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1");
            r.WakeOnNewSource = true;
            var sim = new Sim(w, r, 1);
            var g = new GameWorld(sim);
            g.Config.Flooding = true;
            sim.WakeAll();
            Check(sim.Settle(600_000, 3_000_000), "stepped dam: the stream settles");
            return (w, sim, g);
        }

        /// <summary>Sources at <paramref name="y"/> over the stream's own surface.</summary>
        static int StepRaised(World w, int x0, int x1, int y)
        {
            int n = 0;
            for (int x = x0; x <= x1; x++) for (int z = StepValleyZ0; z <= StepValleyZ1; z++) if (y > StepSurface(x) && F.IsSource(w.Get(x, y, z))) n++;
            return n;
        }

        /// <summary>The valley's cells at <paramref name="y"/> behind the dam that are over the stream's own surface.</summary>
        static int StepRoom(int y)
        {
            int n = 0;
            for (int x = 1; x < StepDamX; x++) if (y > StepSurface(x)) n += StepValleyZ1 - StepValleyZ0 + 1;
            return n;
        }

        /// <summary>
        /// A dam across the valley on the last column of a reach (the stream below it is a block lower), its spillway 2 wide and
        /// one lower than its crest: the pool rises past the two steps upstream to the spillway, one layer runs over it and
        /// falls past the dam as rapids, nothing rises below; opened to its bed, the raised water drains.
        /// </summary>
        static void SteppedRiverDamCases()
        {
            DamCaseStart();
            foreach (int high in new[] { 2, 4 })
            {
                var (w, sim, g) = SteppedStream();
                int crest = StepSurface(StepDamX) + high, sill = crest - 1;
                for (int y = StepSurface(StepDamX); y <= crest; y++)
                    for (int z = StepValleyZ0; z <= StepValleyZ1; z++)
                    {
                        bool stream = z >= StepZ0 && z <= StepZ1;
                        if ((!stream && y == StepSurface(StepDamX)) || (stream && y == crest)) continue;
                        sim.PlaceStone(StepDamX, y, z);
                        DamMarks.Placed(g, new BlockPos(StepDamX, y, z));
                        sim.Run(100);
                    }
                H2DamPools.RunAll(g);
                string name = $"stepped dam {high} high";
                Check(sim.Settle(600_000, 3_000_000), name + ": settles");
                for (int y = StepSurface(StepDamX) + 1; y <= sill; y++)
                    Check(StepRaised(w, 1, StepDamX - 1, y) == StepRoom(y), name + $": layer {y} fills the valley behind it ({StepRaised(w, 1, StepDamX - 1, y)} of {StepRoom(y)})");
                int over = StepRaised(w, 1, StepDamX, crest), above = StepRaised(w, 1, StepDamX, crest + 1), down = 0;
                for (int y = 1; y <= crest + 1; y++) down += StepRaised(w, StepDamX + 1, 90, y);
                Check(over == StepRoom(crest) + 2 && above == 0, name + $": one layer stands over the spillway ({over} of {StepRoom(crest) + 2}, {above} above it)");
                Check(down == 0, name + $": the stream below keeps its level ({down} raised)");
                int rapid = 0;
                for (int x = StepDamX; x <= StepDamX + 2; x++) for (int y = StepSurface(StepDamX); y <= crest; y++) for (int z = StepZ0; z <= StepZ1; z++) if (F.IsRapid(w.Get(x, y, z))) rapid++;
                Check(rapid > 0, name + $": the water over the spillway falls as rapids ({rapid} rapid cells)");
                int moved = 0;
                for (int y = sill; y >= StepSurface(StepDamX); y--)
                    for (int z = StepZ0; z <= StepZ1; z++)
                    {
                        sim.BreakBlock(StepDamX, y, z);
                        moved += PondRelease.Opened(g, new BlockPos(StepDamX, y, z));
                    }
                PondDrains.RunAll(g);
                H2DamPools.RunAll(g);
                Check(sim.Settle(600_000, 3_000_000), name + ": settles after it is opened");
                int left = 0;
                for (int y = 1; y < w.SY; y++) left += StepRaised(w, 1, 90, y);
                Check(moved > 0 && left == 0, name + $": opened to its bed, the pool drains ({moved} let out, {left} left)");
                Console.WriteLine($"{name}: {over} over the spillway, {rapid} rapid cells, {down} below; opened: {moved} let out, {left} left");
            }
            // an open end: the dam stops a block short of the valley's side, so the stream below stands beside the pool
            {
                var (w, sim, g) = SteppedStream();
                int crest = StepSurface(StepDamX) + 2;
                for (int y = StepSurface(StepDamX); y <= crest; y++)
                    for (int z = StepValleyZ0; z < StepValleyZ1; z++)
                    {
                        if ((z < StepZ0 || z > StepZ1) && y == StepSurface(StepDamX)) continue;
                        sim.PlaceStone(StepDamX, y, z);
                        DamMarks.Placed(g, new BlockPos(StepDamX, y, z));
                    }
                H2DamPools.RunAll(g);
                Check(sim.Settle(600_000, 3_000_000), "stepped dam with an open end: settles");
                int second = StepRaised(w, 1, 90, StepSurface(StepDamX) + 2), down = 0;
                for (int y = 1; y < w.SY; y++) down += StepRaised(w, StepDamX + 1, 90, y);
                Check(second == 0 && down == 0, $"stepped dam with an open end: the water goes round it, no second layer ({second}, {down} below)");
            }
            DamCaseEnd();
        }
    }
}
