// F2 (HY-0032): the release search's "large" flag lasts only for the search that set it.
using System;
using System.Collections;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        /// <summary>
        /// HY-0032. Same world: a sea of 90,000 sources is measured large, then a small pond's search reaches unloaded land;
        /// the pond is not remembered as large, and a break in it once the land loads lets its top layer out. Next world: a
        /// large flag set just before <c>ResetWorld</c> is gone after it, and the same pond drains there too.
        /// </summary>
        static void SearchResetCase()
        {
            H2Filling.Enabled = true;
            H2Filling.Vessels = false;
            HeldLevels.SupplyFactor = 2;
            PondRelease.Enabled = true;
            PondDrains.DrainRate = 1;
            EarthRiverQuery.Active = false;
            int fresh = F.Make(F.Water, F.Still, 7), salt = F.Make(F.Salt, F.Still, 7);
            var largeBodies = HiddenField<IList>(typeof(PondRelease), "largeBodies");
            var searchField = typeof(PondRelease).GetField("search", Hidden);
            bool SearchLarge()
            {
                var s = searchField.GetValue(null);
                return s != null && (bool)s.GetType().GetField("large").GetValue(s);
            }
            // the walled pond of PendingDrainRetryCase, 12 x 8 x 2, at z offset oz; its south bank opens onto a hollow
            int BuildPond(World w, int oz)
            {
                w.FillSolid(0, 0, oz, 69, 3, oz + 69);
                w.FillSolid(0, 4, oz, 69, 12, oz); w.FillSolid(0, 4, oz + 69, 69, 12, oz + 69);
                w.FillSolid(0, 4, oz, 0, 12, oz + 69); w.FillSolid(69, 4, oz, 69, 12, oz + 69);
                w.FillSolid(1, 4, oz + 1, 68, 7, oz + 32);
                int top = 0;
                for (int x = 26; x <= 37; x++) for (int z = oz + 24; z <= oz + 31; z++) for (int y = 6; y <= 7; y++)
                { w.SetSolid(x, y, z, false); w.SetFluid(x, y, z, fresh); if (y == 7) top++; }
                return top;
            }
            void BuildSea(World w)
            {
                w.FillSolid(0, 0, 0, 309, 4, 309);
                for (int x = 2; x <= 301; x++) for (int z = 2; z <= 301; z++) { w.SetSolid(x, 4, z, false); w.SetFluid(x, 4, z, salt); }
            }
            Sim NewSim(World w) => new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1"), 1);

            // same world: the sea, then the pond beyond it
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
            const int oz = 310;
            var w1 = new World(310, 14, oz + 70);
            BuildSea(w1);
            int top1 = BuildPond(w1, oz);
            var sim1 = NewSim(w1);
            var g1 = new GameWorld(sim1);
            g1.Config.Flooding = true;
            sim1.BreakBlock(302, 4, 100);
            Check(PondRelease.Opened(g1, new BlockPos(302, 4, 100)) == 0 && largeBodies.Count == 1, "search reset: the sea is found large and remembered");
            g1.Unloaded = q => q.Z >= oz && q.X < 32;
            sim1.BreakBlock(34, 7, oz + 32);
            Check(PondRelease.Opened(g1, new BlockPos(34, 7, oz + 32)) == 0, "search reset: the pond reaching unloaded land keeps its water");
            Check(largeBodies.Count == 1, $"search reset: after the sea, the pond's failed search is not remembered as large ({largeBodies.Count} bodies)");
            g1.Unloaded = null;
            sim1.BreakBlock(33, 7, oz + 32);
            int let1 = PondRelease.Opened(g1, new BlockPos(33, 7, oz + 32));
            Check(let1 == top1, $"search reset: once its land loads, a break in the pond lets its top layer out ({let1} of {top1})");
            PondDrains.RunAll(g1);

            // next world: a large flag set just before the world ends does not carry over
            sim1.Now += 31000;
            sim1.BreakBlock(302, 4, 101);
            PondRelease.Opened(g1, new BlockPos(302, 4, 101));
            Check(SearchLarge(), "search reset: the sea measured again sets the search's large flag");
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
            Check(!SearchLarge(), "search reset: the world's end drops the search with its large flag");
            var w2 = new World(70, 14, 70);
            int top2 = BuildPond(w2, 0);
            var sim2 = NewSim(w2);
            var g2 = new GameWorld(sim2);
            g2.Config.Flooding = true;
            g2.Unloaded = q => q.X < 32;
            sim2.BreakBlock(34, 7, 32);
            Check(PondRelease.Opened(g2, new BlockPos(34, 7, 32)) == 0 && largeBodies.Count == 0,
                $"search reset: in the next world the pond reaching unloaded land is not remembered as large ({largeBodies.Count} bodies)");
            g2.Unloaded = null;
            sim2.BreakBlock(33, 7, 32);
            int let2 = PondRelease.Opened(g2, new BlockPos(33, 7, 32));
            Check(let2 == top2, $"search reset: in the next world, once its land loads, the pond lets its top layer out ({let2} of {top2})");
            PondDrains.RunAll(g2);
            Console.WriteLine($"search reset: {let1} and {let2} let out of the pond after a large sea");
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
        }
    }
}
