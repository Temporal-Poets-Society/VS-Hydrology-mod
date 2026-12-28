// The backlog round of December 2026: one case per item.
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
        static void RoundTicks(Sim sim, GameWorld g, int ticks) => LakeTicks(sim, g, ticks, _ => HeldLevels.Retry(g));

        static void RoundBreak(Sim sim, GameWorld g, BlockPos b)
        {
            sim.BreakBlock(b.X, b.Y, b.Z);
            PondRelease.Opened(g, b);
            DamStreams.Broken(g, b);
        }

        /// <summary>HY-0056: a hole dug into a thick wall from the lake, down to the river's height and not through, keeps the lake; the same hole
        /// dug through lets it out.</summary>
        static void DamHoleCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            var (poolLog, clock, rate) = (H2DamPools.Log, HeldLevels.Clock, PondDrains.DrainRate);
            foreach (bool wide in new[] { false, true })
            foreach (string dig in new[] { "from the river's height", "from the top", "at the river's height only" })
            foreach (int deep in new[] { 1, 2, 3 })
            {
                string name = $"a {(wide ? "wide" : "narrow")} river, a wall 3 thick, {deep} of its blocks dug from the lake's side, {dig}";
                lines.Clear();
                PondDrains.DrainRate = 0;
                var (w, sim, g) = wide ? WideRiver() : NarrowRiver();
                HeldLevels.Clock = () => sim.Now;
                PondRelease.Log = PondRelease.LogKept = DamStreams.Log = lines.Add;
                foreach (var b in wide ? WideWall(w, 3) : NarrowWall(w, 3)) { sim.PlaceStone(b.X, b.Y, b.Z); DamMarks.Placed(g, b); if (b.Z % 2 == 0) sim.Run(50); }
                RoundTicks(sim, g, 1200);
                int river = wide ? BlockedPlain : NarrowSurface(NarrowX), z = wide ? 36 : NarrowZ, x0 = wide ? BlockedX : NarrowX, end = x0 + 2;
                int Lake() { int n = 0; for (int x = 1; x < x0; x++) for (int k = 1; k < w.SZ; k++) for (int y = river + 1; y <= river + 4; y++) if (F.IsSource(w.Get(x, y, k)) && (wide || y > NarrowSurface(x))) n++; return n; }
                int lake = Lake(), cells = DamStreams.Cells;
                PondDrains.DrainRate = 1;
                lines.Clear();
                var ys = dig.EndsWith("only") ? new[] { river } : dig.EndsWith("top") ? new[] { river + 1, river } : new[] { river, river + 1 };
                foreach (int y in ys) for (int x = x0; x < x0 + deep; x++) { RoundBreak(sim, g, new BlockPos(x, y, z)); RoundTicks(sim, g, 2); }
                for (int i = 0; i < 10 && (i == 0 || PondDrains.Running > 0); i++) RoundTicks(sim, g, 600);
                int left = Lake();
                Check(lake > 50 && (deep < 3 ? left >= lake && DamStreams.Count == 1 && DamStreams.Cells == cells : left == 0 && DamStreams.Count == 0),
                    $"{name}: the lake {(deep < 3 ? "stays" : "runs out")} ({lake}, then {left}; {cells} stream cells, then {DamStreams.Cells}; {string.Join(" | ", lines)})");
            }
            (PondRelease.Log, PondRelease.LogKept, DamStreams.Log) = (null, null, null);
            (H2DamPools.Log, HeldLevels.Clock, PondDrains.DrainRate) = (poolLog, clock, rate);
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }

        /// <summary>HY-0057: a level open along a long front far up the river is laid near the dam, whether that far land is loaded or not.</summary>
        static void DamFarFrontCase()
        {
            DamCaseStart();
            var lines = new List<string>();
            var (poolLog, clock) = (H2DamPools.Log, HeldLevels.Clock);
            H2DamPools.Log = DamStreams.Log = lines.Add;
            var lakes = new List<int>();
            foreach (bool loaded in new[] { true, false })
            {
                lines.Clear();
                var (w, sim, g) = StripRiver(true);
                HeldLevels.Clock = () => sim.Now;
                // over 80 blocks of front in all, 50 of them within 64 blocks of the dam
                foreach (int side in new[] { -1, 1 })
                {
                    int shelf = side < 0 ? StripZ0 - 1 : StripZ1 + 1, pit = shelf + side;
                    w.FillSolid(1, Lake, shelf, 40, Lake + 1, shelf, false);
                    w.FillSolid(1, 5, pit, 40, Lake + 1, pit, false);
                }
                if (!loaded) g.Unloaded = q => q.X < 8;
                BlockRiver(w, sim, g, StripZ0 + 1, StripZ1);
                RoundTicks(sim, g, 2400);
                lakes.Add(Standing(w, Lake, BlockedX - NearBox, BlockedX - 1));
                Check(lakes[^1] >= NearBox * (StripZ1 - StripZ0 + 1) && DamStreams.Count == 1 && DamStreams.Running == 0 && DamStreams.StartsIn(q => q.X >= BlockedX && q.X <= BlockedX + 1),
                    $"a long front far from the dam{(loaded ? "" : ", not loaded")}: the level is laid near it and the stream leaves at the wall ({lakes[^1]} blocks, {DamStreams.Cells} cells; {string.Join(" | ", lines)})\n{StreamMap(w, 1, 100, 25, 55)}");
            }
            Check(lakes[0] == lakes[1], $"a long front far from the dam: the same lake with that land loaded or not ({lakes[0]} and {lakes[1]})");
            (H2DamPools.Log, HeldLevels.Clock, DamStreams.Log) = (poolLog, clock, null);
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }

        /// <summary>HY-0064: a column that is slow to load holds up only its own dam, and tells that dam when it comes.</summary>
        static void LandLoaderCases()
        {
            DamCaseStart();
            var (_, sim, g) = BlockedRiver();
            var done = new Dictionary<(int, int), Action>();
            LandLoader.ResetWorld();
            LandLoader.Load = (cx, cz, loaded) => done[(cx, cz)] = loaded;
            string Waiting() { LandLoader.Tick(g); var sb = new System.Text.StringBuilder(); H2DamPools.Save(sb); return sb.ToString().Trim().Replace("\n", " | "); }
            bool first = LandLoader.Ask(g, 0, 10, 9, 10, 0, 0), more = LandLoader.Ask(g, 0, 10, 9, 10, 64, 0), other = LandLoader.Ask(g, 0, 100, 9, 10, 128, 0);
            Check(first && !more && other, $"land for two dams: one column each at a time ({first}, {more}, {other})");
            Check(LandLoader.Ask(g, 0, 200, 9, 10, 0, 0) && done.Count == 2, $"land for two dams: a third waits for the first one's column ({done.Count} asked)");
            bool fourth = LandLoader.Ask(g, 0, 300, 9, 10, 192, 0) && LandLoader.Ask(g, 0, 400, 9, 10, 256, 0), fifth = LandLoader.Ask(g, 0, 500, 9, 10, 320, 0);
            Check(fourth && !fifth, $"land for many dams: {LandLoader.MaxLoading} columns at once ({fourth}, {fifth})");
            sim.Run(31000);
            Check(LandLoader.Ask(g, 0, 500, 9, 10, 320, 0), "land for many dams: columns that take over 30 s hold up nobody");
            done[(0, 0)]();
            string told = Waiting();
            Check(told == "pool 0 10,9,10 | pool 0 200,9,10", $"a late column tells the dams that asked for it ({told})");
            var late = done[(4, 0)];
            LandLoader.ResetWorld(); H2DamPools.ResetWorld();
            late();
            Check(Waiting() == "", $"a column of an older world tells nobody ({Waiting()})");
            LandLoader.Load = null;
            LandLoader.ResetWorld();
            DamCaseEnd();
        }

        /// <summary>HY-0054: a level walked again and again, as other water is found beside it, goes on in the next tick and ends the same.</summary>
        static void DamLakeTicksCase()
        {
            DamCaseStart();
            var budget = typeof(H2DamPools).GetField("PlanColumnsPerTick", Hidden);
            int usual = (int)budget.GetValue(null);
            var clock = HeldLevels.Clock;
            var poolLog = H2DamPools.Log;
            string laid = null;
            H2DamPools.Log = l => { if (l.Contains("up to its outlet")) laid = l; };
            var ends = new List<(string laid, int most)>();
            foreach (int perTick in new[] { usual, 1000 })
            {
                budget.SetValue(null, perTick);
                var (w, sim, g) = StripRiver(true);
                HeldLevels.Clock = () => sim.Now;
                // pools of the river beside the level, each a block lower than the last: each is found on a walk of its own
                for (int i = 0; i < 6; i++) for (int x = 20 + 8 * i; x < 23 + 8 * i; x++) for (int z = StripZ1 - 3; z < StripZ1; z++)
                {
                    w.SetSolid(x, Lake - 1, z, false);
                    w.SetFluid(x, Lake - 1, z, F.Make(F.Water, F.Still, 7));
                }
                var surface = EarthRiverQuery.IsRiver;
                EarthRiverQuery.IsRiver = q => surface(q) || (q.X >= 20 && q.X < 68 && (q.X - 20) % 8 < 3 && q.Z >= StripZ1 - 3 && q.Z < StripZ1);
                int most = 0;
                BlockRiver(w, sim, g, StripZ0 + 1, StripZ1 - 1);
                for (int t = 0; t < 1200; t++)
                {
                    H2DamPools.Tick(g, 0.5f);
                    most = Math.Max(most, H2DamPools.Walked);
                    PondDrains.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500);
                }
                ends.Add((laid, most));
                laid = null;
                Check(ends[^1].laid != null && Standing(w, Lake, 1, BlockedX - 1) > 1000 && DamStreams.Running == 0, $"a level among other rivers, {perTick} columns a tick: laid ({ends[^1]})");
            }
            budget.SetValue(null, usual);
            Check(ends[0].laid == ends[1].laid && ends[1].most < ends[0].most * 2 / 3, $"a level among other rivers: the same over several ticks, with less work in each ({string.Join(" / ", ends)})");
            (HeldLevels.Clock, H2DamPools.Log) = (clock, poolLog);
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }

        /// <summary>HY-0041, HY-0043: rapid water leaves the lower water another stream feeds, and removes the rest.</summary>
        static void RapidRemovalCases()
        {
            foreach (var (wide, across) in new[] { (80, 4), (86, 5), (88, 6), (90, 4), (100, 2) })
            {
                var (w, sim, _) = WideValley(wide, across);
                long before = sim.Updates;
                sim.Run(60000);
                Check(sim.Updates == before, $"a fall {across} wide onto a plain {wide + 20} wide comes to rest ({sim.Updates - before} updates in a minute)");
            }
            {
                var w = new World(16, 12, 16);
                w.FillSolid(0, 0, 0, 15, 3, 15);
                var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1);
                var g = new GameWorld(sim);
                int Rapid(int flow, int level) => F.Make(F.Rapid, flow, level);
                w.SetFluid(8, 4, 8, Rapid(F.E, 5));
                w.SetFluid(9, 4, 8, Rapid(F.E, 4));
                // north: the foot of a fall; west: fed by higher water beside it; south: an old way nothing feeds
                w.SetFluid(8, 4, 7, Rapid(F.E, 4)); w.SetFluid(8, 5, 7, Rapid(F.D, 6));
                w.SetFluid(7, 4, 8, Rapid(F.E, 3)); w.SetFluid(6, 4, 8, Rapid(F.E, 4));
                w.SetFluid(8, 4, 9, Rapid(F.E, 4));
                var at = new BlockPos(8, 4, 8);
                bool own = H1SourcesStay.RemovesUnfed(g, Liquids.Fluid(g.BlockAccessor, at), at, BlockFacing.HORIZONTALS[1]);
                Check(own && w.Get(8, 4, 7) != 0 && w.Get(7, 4, 8) != 0 && w.Get(9, 4, 8) != 0, "rapid water leaves the foot of a fall and the water another stream feeds");
                Check(w.Get(8, 4, 9) == 0, "and removes its older way on another side");
                w.SetFluid(8, 4, 7, 0); w.SetFluid(8, 5, 7, 0); w.SetFluid(7, 4, 8, 0); w.SetFluid(6, 4, 8, 0); w.SetFluid(8, 4, 9, Rapid(F.E, 4));
                Check(!H1SourcesStay.RemovesUnfed(g, Liquids.Fluid(g.BlockAccessor, at), at, BlockFacing.HORIZONTALS[1]) && w.Get(8, 4, 9) != 0, "nothing to keep: the game removes it");
            }
        }

        /// <summary>HY-0053: a pool that rises near its dam only does so after a restart.</summary>
        static void DamNearRestartCase()
        {
            DamCaseStart();
            var (poolLog, clock, most) = (H2DamPools.Log, HeldLevels.Clock, H2DamPools.MaxLayer);
            var lines = new List<string>();
            H2DamPools.Log = DamStreams.Log = lines.Add;
            var ends = new List<string>();
            foreach (bool restart in new[] { false, true })
            {
                lines.Clear();
                H2DamPools.MaxLayer = 300;
                var (w, sim, g) = BlockedRiver();
                HeldLevels.Clock = () => sim.Now;
                w.FillSolid(1, BlockedPlain + 1, 1, 140, BlockedPlain + 2, 74);
                for (int x = 1; x <= 140; x++) for (int z = BlockedZ0; z <= BlockedZ1; z++) for (int y = BlockedPlain + 1; y <= BlockedPlain + 2; y++) w.SetSolid(x, y, z, false);
                for (int y = 7; y <= 14; y++) for (int z = BlockedZ0; z <= BlockedZ1; z++) { sim.PlaceStone(BlockedX, y, z); DamMarks.Placed(g, new BlockPos(BlockedX, y, z)); }
                for (int t = 0; t < 400 && !lines.Exists(l => l.Contains("rises near the dam only")); t++) RoundTicks(sim, g, 1);
                RoundTicks(sim, g, 4);
                H2DamPools.MaxLayer = most;
                if (restart)
                {
                    var save = PondDrains.Save();
                    H2DamPools.ResetWorld(); DamStreams.ResetWorld();
                    PondDrains.Load(save);
                    Check(System.Text.Encoding.UTF8.GetString(PondDrains.Save()).Contains(" near\n"), "a pool near its dam: saved as such");
                }
                RoundTicks(sim, g, 60);
                ends.Add(StreamMap(w, 1, 100, 28, 50));
            }
            Check(ends[0] == ends[1], $"a pool near its dam, restarted: it rises as far as without the restart\n{ends[0]}\n{ends[1]}");
            (H2DamPools.Log, HeldLevels.Clock, DamStreams.Log, H2DamPools.MaxLayer) = (poolLog, clock, null, most);
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }

        /// <summary>HY-0058: a wall taken down slowly gets no new stream while it goes, so none fills hollows whose water would stay.</summary>
        static void DamTakenDownCase()
        {
            DamCaseStart();
            var lines = new List<string>();
            var (clock, rate) = (HeldLevels.Clock, PondDrains.DrainRate);
            const int thick = 3;
            foreach (var (scene, order) in new[] { ("strip", "yzx"), ("wide", "yzx"), ("wide", "xyz"), ("wide", "xzy") })
            {
                lines.Clear();
                var (w, sim, g) = scene == "wide" ? WideRiver() : StripRiver();
                HeldLevels.Clock = () => sim.Now;
                DamStreams.Log = lines.Add;
                var wall = new List<BlockPos>();
                int z0 = scene == "wide" ? WideZ0 - 1 : StripZ0 - 1, z1 = scene == "wide" ? WideZ1 + 1 : StripZ1 + 1;
                for (int y = 7; y <= 13; y++) for (int x = BlockedX; x < BlockedX + thick; x++) for (int z = z0; z <= z1; z++)
                    if (!w.IsSolid(x, y, z)) { var b = new BlockPos(x, y, z); wall.Add(b); sim.PlaceStone(x, y, z); DamMarks.Placed(g, b); sim.Run(50); }
                RoundTicks(sim, g, 1200);
                int cells = DamStreams.Cells;
                lines.Clear();
                PondDrains.DrainRate = 1;
                int Key(BlockPos b, char c) => c == 'x' ? b.X : c == 'z' ? b.Z : -b.Y;
                foreach (var b in wall.OrderBy(b => Key(b, order[0])).ThenBy(b => Key(b, order[1])).ThenBy(b => Key(b, order[2]))) { RoundBreak(sim, g, b); RoundTicks(sim, g, 4); }
                RoundTicks(sim, g, 1200);
                PondDrains.DrainRate = 0;
                Check(cells > 0 && DamStreams.Cells == 0 && !lines.Exists(l => l.Contains("runs round")), $"a {scene} river, a wall {thick} thick taken down slowly (order {order}): no new stream ({cells} stream cells, then {DamStreams.Cells}; {string.Join(" | ", lines)})");
            }
            (HeldLevels.Clock, DamStreams.Log, PondDrains.DrainRate) = (clock, null, rate);
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }

        /// <summary>A wall set on the lip of a step, over the lower reach's water: the river's bed is no way through, so the dam holds and its
        /// stream runs.</summary>
        static void DamOnStepCase()
        {
            DamCaseStart();
            var clock = HeldLevels.Clock;
            var (w, sim, g) = NarrowRiver();
            HeldLevels.Clock = () => sim.Now;
            for (int y = 11; y <= NarrowTop; y++) for (int z = NarrowZ - 22; z <= NarrowZ + 3; z++)
                if (!w.IsSolid(91, y, z)) { sim.PlaceStone(91, y, z); DamMarks.Placed(g, new BlockPos(91, y, z)); }
            RoundTicks(sim, g, 1200);
            Check(F.IsSource(w.Get(91, 10, NarrowZ)) && DamStreams.Count > 0 && DamStreams.Cells > 0, $"a wall on the lip of a step: its stream runs ({DamStreams.Count} records, {DamStreams.Cells} cells)");
            HeldLevels.Clock = clock;
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }

        /// <summary>HY-0055: thin water still running off fills a cell of an opened pond again and again for some seconds; the drain
        /// does not use up its rounds on single blocks before that ends.</summary>
        static void DrainRefillCase()
        {
            foreach (int seconds in new[] { 4, 10, 20 })
            {
                DamCaseStart();
                PondDrains.ResetWorld();
                PondDrains.DrainRate = 1;
                H2Filling.ResetWorld();
                EarthRiverQuery.Active = false;
                var w = new World(70, 14, 70);
                w.FillSolid(0, 0, 0, 69, 3, 69);
                w.FillSolid(1, 4, 1, 68, 7, 32);
                int fresh = F.Make(F.Water, F.Still, 7);
                for (int x = 32; x <= 35; x++) for (int z = 28; z <= 31; z++) { w.SetSolid(x, 7, z, false); w.SetFluid(x, 7, z, fresh); }
                var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1);
                var g = new GameWorld(sim);
                sim.BreakBlock(34, 7, 32);
                PondRelease.Opened(g, new BlockPos(34, 7, 32));
                int Left() { int n = 0; for (int x = 32; x <= 35; x++) for (int z = 28; z <= 31; z++) if (F.IsSource(w.Get(x, 7, z))) n++; return n; }
                int refilled = 0;
                long end = 0;
                var log = PondRelease.Log;
                // as a round ends, before it looks for water left
                PondRelease.Log = l =>
                {
                    if (!l.Contains("has let out")) return;
                    if (end == 0) end = sim.Now + seconds * 1000;
                    if (sim.Now <= end) { sim.SetDirect(33, 7, 29, fresh); refilled++; }
                };
                for (int t = 0; t < 240; t++) { PondDrains.Tick(g, 0.5f); sim.Run(500); }
                PondRelease.Log = log;
                Check(refilled > 0 && Left() == 0, $"drain refill: a cell filled again for {seconds} s ({refilled} times) is let out in the end ({Left()} left)");
            }
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
            DamCaseEnd();
        }

        /// <summary>HY-0038: a layer whose last cell, or all of it, other water fills first is a full layer: the pool rises on over it.</summary>
        static void DamFilledFirstCase()
        {
            DamCaseStart();
            var poolLog = H2DamPools.Log;
            foreach (bool span in new[] { true, false })
            {
                int[] control = null;
                foreach (string which in new[] { "none", "the last cell", "every cell" })
                {
                    var (w, sim, g) = DamRiver();
                    if (!span) EarthRiverQuery.Surface = null;
                    LoadDams((DamX, 9, DamZ0));
                    int early = 0;
                    H2DamPools.Log = l =>
                    {
                        if (which == "none" || early > 0 || !l.Contains("fills layer")) return;
                        var pool = ((System.Collections.IList)typeof(H2DamPools).GetField("pools", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null))[0];
                        var layer = (List<(int x, int y, int z)>)pool.GetType().GetField("layer").GetValue(pool);
                        foreach (var c in which == "every cell" ? layer : layer.GetRange(layer.Count - 1, 1)) { sim.SetDirect(c.x, c.y, c.z, F.Make(F.Water, F.Still, 7)); early++; }
                    };
                    for (int t = 0; t < 200; t++) { sim.Now += 500; H2DamPools.Tick(g, 0.5f); }
                    control ??= (int[])w.Fluid.Clone();
                    Check((early > 0 || which == "none") && DamRaised(w) > 0 && w.Fluid.SequenceEqual(control), $"other water fills {which} of a layer first, {(span ? "with" : "without")} the river's span: the pool rises as without it ({DamRaised(w)} raised)");
                }
            }
            H2DamPools.Log = poolLog;
            DamCaseEnd();
        }
    }
}
