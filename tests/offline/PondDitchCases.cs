using System;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        /// <summary>A pond 2 deep on a shelf, opened by a ditch 1 wide as deep as the pond, dug a block at a time from the slope to
        /// the pond: the ditch carries both layers out, also when it is longer than the 8 blocks water runs over open land,
        /// and exactly the pond's water stands below.</summary>
        static void PondDitchCase()
        {
            DamCaseStart();
            EarthRiverQuery.Active = false;
            PondRelease.Enabled = true;
            PondRelease.UnlimitedSeconds = 2880;
            PondDrains.DrainRate = 1;
            const int Floor = 20, Z0 = 12;
            foreach (bool topFirst in new[] { true, false })
            foreach (int Side in new[] { 3, 4, 5, 6, 7, 8 })
            foreach (int length in new[] { 5, 12, 20, 30, 40, 60 })
            {
                int edge = 30, x0 = edge + length;
                var (w, g) = DitchPond(Side, length);
                using var tap = new LogTap();
                for (int x = edge; x < x0; x++) for (int i = 0; i < 4; i++)
                {
                    int y = topFirst ? Floor + 3 - i : Floor + i;
                    g.Sim.BreakBlock(x, y, Z0 + 1);
                    PondRelease.Opened(g, new BlockPos(x, y, Z0 + 1));
                    DitchRun(g, 0.1);
                }
                DitchRun(g, 240);
                int left = 0, below = 0, ditch = 0;
                for (int x = edge; x < x0 + Side; x++) for (int z = Z0; z < Z0 + Side; z++) for (int y = Floor; y <= Floor + 1; y++) if (F.IsSource(w.Get(x, y, z))) { if (x < x0) ditch++; else left++; }
                for (int x = 1; x < edge; x++) for (int z = 1; z < 31; z++) for (int y = 4; y < Floor; y++) if (F.IsSource(w.Get(x, y, z))) below++;
                Check(left + ditch == 0 && below == 2 * Side * Side, $"pond {Side} x {Side} x 2, ditch {length} long, {(topFirst ? "top" : "bottom")} first: {left} stay, {ditch} in the ditch, {below} below ({string.Join("; ", tap.Lines)})");
            }
            // saved while it drains: after the load the ditch's end is there 3 s after the pond
            {
                var (w, g) = DitchPond(8, 40);
                for (int x = 30; x < 70; x++) for (int y = 23; y >= 20; y--) { g.Sim.BreakBlock(x, y, 13); PondRelease.Opened(g, new BlockPos(x, y, 13)); DitchRun(g, 0.1); }
                DitchRun(g, 45);
                var saved = PondDrains.Save();
                PondDrains.Load(saved);
                g.Unloaded = q => q.X < 45;
                DitchRun(g, 3);
                g.Unloaded = null;
                DitchRun(g, 300);
                int left = 0;
                for (int x = 70; x < 78; x++) for (int z = 12; z < 20; z++) for (int y = 20; y <= 21; y++) if (F.IsSource(w.Get(x, y, z))) left++;
                Check(saved.Length > 0 && left == 0, $"pond ditch: a drain saved part-way goes on when the ditch's end loads later ({left} stay)");
            }

            // a level canal to a large water at the pond's own height carries nothing away
            foreach (int length in new[] { 10, 20, 40 })
            {
                var (w, g) = DitchPond(10, length, 21);
                g.Config.Flooding = false;
                H2Filling.Vessels = false;
                for (int x = 30; x < 30 + length; x++) for (int y = 23; y >= 21; y--) { g.Sim.BreakBlock(x, y, 13); PondRelease.Opened(g, new BlockPos(x, y, 13)); DitchRun(g, 0.1); }
                DitchRun(g, 200);
                int left = 0;
                for (int x = 30 + length; x < 40 + length; x++) for (int z = 12; z < 22; z++) for (int y = 20; y <= 21; y++) if (F.IsSource(w.Get(x, y, z))) left++;
                Check(left == 200, $"pond ditch: a level canal {length} long to the sea leaves the pond full ({left} of 200)");
            }
            PondDrains.ResetWorld();
            DamCaseEnd();
        }

        /// <summary>A pond 2 deep (y 20, 21) on a shelf that ends at x 30; below it a walled lowland, or the sea up to <paramref name="sea"/>.</summary>
        static (World w, GameWorld g) DitchPond(int side, int length, int sea = 0)
        {
            PondDrains.ResetWorld();
            int edge = 30, x0 = edge + length, width = x0 + side + 3;
            var w = new World(width, 28, 32);
            w.FillSolid(0, 0, 0, width - 1, 3, 31);
            w.FillSolid(0, 4, 0, width - 1, 23, 0); w.FillSolid(0, 4, 31, width - 1, 23, 31);
            w.FillSolid(0, 4, 0, 0, 23, 31);
            w.FillSolid(edge, 4, 1, width - 1, 23, 30);
            for (int x = 1; x < edge; x++) for (int z = 1; z < 31; z++) for (int y = 4; y <= sea; y++) w.SetFluid(x, y, z, F.Make(F.Water, F.Still, 7));
            for (int x = x0; x < x0 + side; x++) for (int z = 12; z < 12 + side; z++) for (int y = 20; y <= 23; y++)
            {
                w.SetSolid(x, y, z, false);
                if (y <= 21) w.SetFluid(x, y, z, F.Make(F.Water, F.Still, 7));
            }
            var g = new GameWorld(new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1"), 1));
            g.Config.Flooding = true;
            return (w, g);
        }

        static void DitchRun(GameWorld g, double seconds) { for (int i = 0; i < seconds * 10; i++) { g.Sim.Run(100); PondDrains.Tick(g, 0.1f); } }
    }
}
