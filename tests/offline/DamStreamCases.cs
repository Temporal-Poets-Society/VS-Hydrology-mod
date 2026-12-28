// HY-0050 (decision 0013): a river blocked by a dam runs round it to lower water and fills the hollows on its way.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        const int MaxWidthTest = H2DamPools.MaxWidth;
        const int BlockedX = 80, BlockedZ0 = 37, BlockedZ1 = 42, BlockedSurface = 9, BlockedPlain = 10, LowFloor = 4, LowRiverZ = 100;

        /// <summary>A river along x running east (surface 9) in a plain whose ground is 10; a hollow 3 deep at x 50..61, z 52..59; from z 75 on lower
        /// land (ground 3) with a river of its own at z 100..103.</summary>
        static (World w, Sim sim, GameWorld g) BlockedRiver(bool lowRiver = true, bool hollow = true)
        {
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
            int fresh = F.Make(F.Water, F.Still, 7);
            var w = new World(160, 24, 120);
            w.FillSolid(0, 0, 0, 159, BlockedPlain, 119);
            w.FillSolid(1, LowFloor, 75, 158, 23, 118, false);
            if (hollow) w.FillSolid(50, 8, 52, 61, BlockedPlain, 59, false);
            w.FillSolid(141, LowFloor, 1, 158, 23, 118, false);
            for (int x = 141; x <= 158; x++) for (int z = 1; z <= 118; z++) for (int y = 2; y <= 3; y++) { w.SetSolid(x, y, z, false); w.SetFluid(x, y, z, fresh); }
            for (int x = 1; x <= 158; x++)
            {
                for (int z = BlockedZ0; x <= 140 && z <= BlockedZ1; z++)
                    for (int y = 7; y <= BlockedPlain; y++) { w.SetSolid(x, y, z, false); if (y <= BlockedSurface) w.SetFluid(x, y, z, fresh); }
                for (int z = LowRiverZ; lowRiver && z <= LowRiverZ + 3; z++)
                    for (int y = 2; y <= 3; y++) { w.SetSolid(x, y, z, false); w.SetFluid(x, y, z, fresh); }
            }
            EarthRiverQuery.Active = true;
            EarthRiverQuery.FlowAt = 2;
            EarthRiverQuery.IsRiver = q => q.X >= 1 && q.X <= 158 && ((q.X <= 140 && q.Z >= BlockedZ0 && q.Z <= BlockedZ1) || (lowRiver && q.Z >= LowRiverZ && q.Z <= LowRiverZ + 3));
            EarthRiverQuery.Surface = q => q.Z >= LowRiverZ ? 3 : BlockedSurface;
            EarthRiverQuery.Bed = null;
            var r = RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1");
            r.WakeOnNewSource = true;
            var sim = new Sim(w, r, 1);
            var g = new GameWorld(sim);
            g.Config.Flooding = true;
            sim.WakeAll();
            Check(sim.Settle(600_000, 3_000_000), "blocked river: settles");
            return (w, sim, g);
        }

        static void BlockRiver(World w, Sim sim, GameWorld g, int z0, int z1)
        {
            for (int y = 7; y <= 13; y++)
                for (int z = z0; z <= z1; z++)
                    if (!w.IsSolid(BlockedX, y, z)) { sim.PlaceStone(BlockedX, y, z); DamMarks.Placed(g, new BlockPos(BlockedX, y, z)); sim.Run(50); }
            H2DamPools.RunAll(g);
        }

        static int StreamWet(World w, int z0, int z1, bool sources)
        {
            int n = 0;
            for (int x = 1; x < 140; x++) for (int z = z0; z <= z1; z++) for (int y = LowFloor; y < 24; y++)
            {
                int f = w.Get(x, y, z);
                if (f != 0 && F.IsSource(f) == sources) n++;
            }
            return n;
        }

        /// <summary>The land from above: S sources, w flowing, r rapid, # higher than the plain.</summary>
        static string StreamMap(World w, int x0, int x1, int z0, int z1)
        {
            var sb = new StringBuilder();
            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    char c = '.';
                    for (int y = 23; y >= 1; y--)
                    {
                        int f = w.Get(x, y, z);
                        if (f != 0) { c = F.IsSource(f) ? 'S' : F.IsRapid(f) ? 'r' : F.Flow(f) == F.D ? 'd' : 'w'; break; }
                        if (w.IsSolid(x, y, z)) { c = y > BlockedPlain ? '#' : y < BlockedPlain ? ',' : '.'; break; }
                    }
                    sb.Append(c);
                }
                sb.Append('\n');
            }
            return sb.ToString();
        }

        static void DamStreamEnd(World w, Sim sim, GameWorld g, string name)
        {
            DamStreams.RunAll(g);
            Check(DamStreams.Running == 0, name + ": the stream comes to its end");
            Check(sim.Settle(600_000, 3_000_000), name + ": settles");
        }

        /// <summary>Cases of a pool that waits for its land: with streams it rises near its dam instead.</summary>
        static void WithoutStreams(Action run)
        {
            DamStreams.Enabled = false;
            try { run(); } finally { DamStreams.Enabled = true; }
        }

        static void DamStreamCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            DamStreams.Log = lines.Add;

            // a dam over the channel and 7 blocks of each bank: the water goes round its end, back into its own river
            var (w, sim, g) = BlockedRiver(hollow: false);
            BlockRiver(w, sim, g, 30, 49);
            DamStreamEnd(w, sim, g, "round the dam");
            Check(lines.Count == 1 && lines[0].Contains("joins other water"), $"round the dam: joins the river below ({string.Join(" | ", lines)})");
            int low = StreamWet(w, 75, 99, false), below = 0;
            for (int x = BlockedX + 1; x < 159; x++) for (int z = BlockedZ0; z <= BlockedZ1; z++) if (F.IsSource(w.Get(x, BlockedSurface + 1, z))) below++;
            Check(low == 0 && DamStreams.Cells > 10, $"round the dam: {DamStreams.Cells} cells, {low} in the lower land");
            Console.WriteLine(lines.LastOrDefault() + "\n" + StreamMap(w, 60, 100, 28, 52));

            // the same with a low strip of land beside the river upstream, a block below the plain, going on into land not loaded: the
            // land is loaded, and the water goes round the dam
            lines.Clear();
            var loadedLand = new HashSet<(int, int)>();
            LandLoader.Load = (cx, cz, done) => { loadedLand.Add((cx, cz)); done(); };
            (w, sim, g) = BlockedRiver(hollow: false);
            w.FillSolid(1, BlockedPlain, BlockedZ1 + 1, BlockedX - 1, BlockedPlain, BlockedZ1 + 3, false);
            g.Unloaded = q => q.X < 8 && !loadedLand.Contains((q.X >> 5, q.Z >> 5));
            BlockRiver(w, sim, g, 30, 49);
            for (int t = 0; t < 2400; t++) { H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); LandLoader.Tick(g); sim.Run(500); }
            DamStreamEnd(w, sim, g, "low land into unloaded land");
            g.Unloaded = null;
            LandLoader.Load = null;
            Check(loadedLand.Count > 0 && lines.Count >= 1 && lines[^1].Contains("joins other water"),
                $"low land into unloaded land: it is loaded, and the water goes round the dam ({loadedLand.Count} chunks; {string.Join(" | ", lines)})");

            // a dam loads at most MaxPerDam chunk columns, one at a time
            LandLoader.ResetWorld();
            int asks = 0;
            Action pendingDone = null;
            LandLoader.Load = (cx, cz, done) => { asks++; pendingDone = done; };
            bool second = LandLoader.Ask(g, 0, 1, 2, 3, 0, 0) && LandLoader.Ask(g, 0, 1, 2, 3, 64, 0);
            for (int i = 1; i < 40; i++) { pendingDone?.Invoke(); pendingDone = null; LandLoader.Ask(g, 0, 1, 2, 3, 64 * i, 0); }
            LandLoader.Load = null;
            LandLoader.ResetWorld();
            Check(!second && asks == LandLoader.MaxPerDam, $"land for a dam: one chunk column at a time, at most {LandLoader.MaxPerDam} ({asks} asked)");

            // flat land at the pool's next layer running on into land never loaded (Latvia): past its reach the water stands as a
            // shallow lake instead of waiting for that land
            lines.Clear();
            int flatReach = WaySearch.FlatReach;
            WaySearch.FlatReach = 16;
            (w, sim, g) = BlockedRiver(hollow: false);
            g.Unloaded = q => q.Z >= BlockedZ1 + 30;
            // the river runs full to its banks (Latvia): the lake's layer lies right over it, below the dam too
            EarthRiverQuery.Surface = q => q.Z >= LowRiverZ ? 3 : BlockedPlain;
            for (int x = 1; x <= 140; x++) for (int z = BlockedZ0; z <= BlockedZ1; z++) w.SetFluid(x, BlockedPlain, z, F.Make(F.Water, F.Still, 7));
            // a one-cell cup over the river below the dam, a layer above the lake (Latvia's side river, streams34)
            { int px = BlockedX + 10, pz = BlockedZ0 + 2, py = BlockedPlain + 2;
              w.SetSolid(px, py - 1, pz, true); w.SetSolid(px + 1, py, pz, true); w.SetSolid(px - 1, py, pz, true); w.SetSolid(px, py, pz + 1, true); w.SetSolid(px, py, pz - 1, true); }
            var poolLog = H2DamPools.Log; H2DamPools.Log = l => lines.Add("P: " + l);
            try
            {
                BlockRiver(w, sim, g, 1, 74);
                for (int t = 0; t < 600; t++) { H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500); }
                for (int k = 0; k < 4; k++) { H2DamPools.RunAll(g); DamStreams.RunAll(g); sim.Settle(600_000, 3_000_000); }
                DamStreamEnd(w, sim, g, "flat land");
            }
            finally { g.Unloaded = null; WaySearch.FlatReach = flatReach; H2DamPools.Log = poolLog; }
            Check(lines.Count >= 1 && lines[^1].Contains("shallow lake") && !lines.Exists(l => l.Contains("waits")),
                $"flat land: the water stands as a shallow lake, waiting for no land ({string.Join(" | ", lines)})");
            int lakeNear = 0, lakeFar = 0;
            for (int x = 1; x < BlockedX; x++) for (int z = 1; z <= 74; z++)
                if (z < BlockedZ0 || z > BlockedZ1)
                    if (F.IsSource(w.Get(x, BlockedPlain + 1, z))) { if (x > BlockedX - 16 && System.Math.Abs(z - BlockedZ0) < 16) lakeNear++; else lakeFar++; }
            Check(lakeNear >= 15 * 20 && lakeFar == 0, $"flat land: a lake one block deep over the land within reach of the dam, none past it ({lakeNear} near, {lakeFar} far; {string.Join(" | ", lines)})\n{StreamMap(w, 40, 100, 15, 60)}");
            int lakeBelow = 0;
            for (int x = BlockedX + 1; x <= 140; x++) for (int z = 1; z <= 74; z++) if (F.IsSource(w.Get(x, BlockedPlain + 1, z))) lakeBelow++;
            // the dam closes the river from bank to world's edge: none of the lake gets past it, though its pool began with the river below
            // a dam 6 blocks off on another river: the lake of this one is not its ceiling
            H2DamPools.Dammed(g, new BlockPos(BlockedX + 3, 7, BlockedZ0 - 6), 9, new List<(int x, int z)> { (BlockedX + 4, BlockedZ0 - 6), (BlockedX + 4, BlockedZ0 - 7) }, new BlockPos(BlockedX + 4, 9, BlockedZ0 - 6));
            int otherLayer = H2DamPools.FlatLayerOf(BlockedX + 3, 7, BlockedZ0 - 6);
            Check(otherLayer == 0, $"flat land: a dam near by on another river takes no lake from this one's stream (its lake layer {otherLayer})");
            int overLake = 0;
            for (int x = 1; x <= 140; x++) for (int z = 1; z <= 74; z++) for (int y = BlockedPlain + 2; y < 20; y++) if (F.IsSource(w.Get(x, y, z))) overLake++;
            Check(overLake == 0, $"flat land: the pool rises no higher than its shallow lake ({overLake} sources above it)");
            Check(lakeBelow == 0, $"flat land: no lake below a dam that holds ({lakeBelow})\n{StreamMap(w, 60, 120, 15, 60)}");

            // a flat plain wider than a lake may be beside its river: the shallow lake is laid over all of it within reach
            lines.Clear();
            WaySearch.FlatReach = 56;
            (w, sim, g) = BlockedRiver(lowRiver: false, hollow: false);
            w.FillSolid(1, LowFloor, 75, 140, BlockedPlain, 118);
            sim.Settle(600_000, 3_000_000);
            try
            {
                BlockRiver(w, sim, g, 0, 119);
                for (int t = 0; t < 600; t++) { H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500); }
                for (int k = 0; k < 4; k++) { H2DamPools.RunAll(g); DamStreams.RunAll(g); sim.Settle(600_000, 3_000_000); }
                DamStreamEnd(w, sim, g, "wide flat land");
            }
            finally { WaySearch.FlatReach = flatReach; }
            int wideFar = 0, wideOut = 0;
            for (int x = 1; x < BlockedX; x++) for (int z = 1; z <= 118; z++)
                if (F.IsSource(w.Get(x, BlockedPlain + 1, z))) { if (x <= BlockedX - 56) wideOut++; else if (z > BlockedZ1 + H2DamPools.MaxWidth) wideFar++; }
            Check(wideFar > 0 && wideOut == 0, $"wide flat land: the lake reaches past the width limit within the reach, not past the reach ({wideFar} past the width, {wideOut} past the reach; {string.Join(" | ", lines)})");

            // the same counted in blocks walked from the lake, not from a box round its river: a winding river's box may reach that land
            (w, sim, g) = BlockedRiver(hollow: false);
            var lake = new List<(int x, int z)> { (1, 110) };
            for (int x = 1; x < BlockedX; x++) for (int z = BlockedZ0; z <= BlockedZ1; z++) { w.SetFluid(x, BlockedPlain, z, F.Make(F.Water, F.Still, 7)); lake.Add((x, z)); }
            WaySearch.FlatReach = 16;
            g.Unloaded = q => q.Z >= BlockedZ1 + 30;
            WaySearch.Found flatEnd;
            try { int all = int.MaxValue; var ws = new WaySearch(); ws.FromPool(0, lake, BlockedPlain, g, BlockedX, BlockedZ0); flatEnd = ws.Run(g, ref all); }
            finally { g.Unloaded = null; WaySearch.FlatReach = flatReach; }
            Check(flatEnd == WaySearch.Found.Flat, $"flat land, winding river: blocks walked from the lake, not from its river's box ({flatEnd})");

            // a lake longer than the loaded land (Latvia): it leaves only near its dam, and its far end waits for no land
            (w, sim, g) = BlockedRiver(hollow: false);
            lake.Clear();
            for (int x = 1; x < BlockedX; x++) for (int z = BlockedZ0; z <= BlockedZ1; z++) { w.SetFluid(x, BlockedPlain, z, F.Make(F.Water, F.Still, 7)); lake.Add((x, z)); }
            WaySearch.FlatReach = 16;
            g.Unloaded = q => q.X < 4;
            try { int all = int.MaxValue; var ws = new WaySearch(); ws.FromPool(0, lake, BlockedPlain, g, BlockedX, BlockedZ0); flatEnd = ws.Run(g, ref all); }
            finally { g.Unloaded = null; WaySearch.FlatReach = flatReach; }
            Check(flatEnd == WaySearch.Found.Flat, $"long lake: it leaves only near its dam, not from its far end in land not loaded ({flatEnd})");

            // the same among reeds and flowers that close both banks
            lines.Clear();
            (w, sim, g) = BlockedRiver(hollow: false);
            Liquids.Plants = q => q.Y == BlockedPlain + 1 && (q.Z == BlockedZ0 - 2 || q.Z == BlockedZ1 + 2);
            BlockRiver(w, sim, g, 30, 49);
            DamStreamEnd(w, sim, g, "among plants");
            Liquids.Plants = _ => false;
            Check(lines.Count == 1 && lines[0].Contains("joins other water"), $"among plants: joins the river below ({string.Join(" | ", lines)})");
            int overBank = 0;
            for (int x = 1; x < BlockedX; x++) for (int z = BlockedZ0 - 1; z <= BlockedZ1 + 1; z++) if (F.IsSource(w.Get(x, BlockedPlain + 1, z))) overBank++;
            Check(overBank == 0, $"among plants: the pool rises no higher than the bank ({overBank} sources over it)");

            // the same where the river's edge points into its bank
            lines.Clear();
            EarthRiverQuery.FlowOf = q => q.Z == BlockedZ0 || q.Z == BlockedZ1 ? 4 : 2;
            (w, sim, g) = BlockedRiver(hollow: false);
            BlockRiver(w, sim, g, 30, 49);
            DamStreamEnd(w, sim, g, "flow into the bank");
            EarthRiverQuery.FlowOf = null;
            Check(lines.Count == 1 && lines[0].Contains("joins other water"), $"flow into the bank: joins the river below ({string.Join(" | ", lines)})");
            lines.Clear();

            // at a bend the river's way points aside of the dam's line
            foreach (int way in new[] { 1, 3 })
            {
                EarthRiverQuery.FlowAt = way;
                (w, sim, g) = BlockedRiver(hollow: false);
                EarthRiverQuery.FlowAt = way;
                BlockRiver(w, sim, g, 30, 49);
                DamStreamEnd(w, sim, g, $"bend {way}");
                Check(lines.Count == 1 && lines[0].Contains("joins other water"), $"bend {way}: joins the river below ({string.Join(" | ", lines)})");
                lines.Clear();
            }

            // its river upstream stands a block higher on a higher bed, one step over the shore from the raised pool: no way out
            foreach (var (step, raised) in new[] { (70, false), (10, false), (70, true) })
            {
                (w, sim, g) = BlockedRiver(hollow: false);
                for (int x = 1; x < step; x++) for (int z = BlockedZ0; z <= BlockedZ1; z++)
                {
                    for (int y = 7; y <= BlockedSurface; y++) { w.SetFluid(x, y, z, 0); w.SetSolid(x, y, z, true); }
                    w.SetFluid(x, BlockedPlain, z, F.Make(F.Water, F.Still, 7));
                }
                EarthRiverQuery.Surface = q => q.Z >= LowRiverZ ? 3 : q.X < step ? BlockedPlain : BlockedSurface;
                if (raised)
                {
                    foreach (int z in new[] { BlockedZ0 - 1, BlockedZ1 + 1 }) w.FillSolid(60, BlockedPlain + 1, z, 69, BlockedPlain + 1, z);
                    for (int x = 60; x <= 69; x++) for (int z = BlockedZ0; z <= BlockedZ1; z++) w.SetFluid(x, BlockedPlain + 1, z, F.Make(F.Water, F.Still, 7));
                }
                BlockRiver(w, sim, g, 30, step == 10 ? 49 : 60);
                DamStreamEnd(w, sim, g, "higher upstream");
                Check(lines.Count == 1 && lines[0].Contains("joins other water") && !DamStreams.EndsIn(q => q.X < BlockedX && q.Z >= BlockedZ0 - 1 && q.Z <= BlockedZ1 + 1),
                    $"higher upstream from {step}{(raised ? ", raised" : "")}: goes round the dam ({string.Join(" | ", lines)})");
                Console.WriteLine(StreamMap(w, 50, 100, 25, 64));
                lines.Clear();
            }

            // a long river in a wide flat valley closed all round, dammed from side to side: the lake rises over the whole valley; also
            // where the river climbs past the loaded land, its bed there higher than the dammed water
            foreach (bool climbs in new[] { false, true })
            {
            lines.Clear();
            (w, sim, g) = BlockedRiver(hollow: false);
            if (climbs)
            {
                EarthRiverQuery.Surface = q => q.Z >= LowRiverZ ? 3 : q.X < 8 ? BlockedPlain + 2 : BlockedSurface;
                EarthRiverQuery.Bed = q => q.X < 8 ? BlockedPlain + 1 : 0;
            }
            w.FillSolid(1, BlockedPlain + 1, 1, 140, 22, 30);
            w.FillSolid(0, BlockedPlain, 0, 0, 22, 119);
            w.FillSolid(1, BlockedPlain + 1, 55, 140, 22, 74);
            foreach (int z in new[] { 31, BlockedZ1 + 1 }) w.FillSolid(1, BlockedPlain + 1, z, 10, 22, z == 31 ? BlockedZ0 - 1 : 54);
            g.Unloaded = q => q.X < 8;
            BlockRiver(w, sim, g, 31, 54);
            for (int t = 0; t < 4800; t++) { H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500); }
            g.Unloaded = null;
            Check(F.IsSource(w.Get(12, 13, 33)) && F.IsSource(w.Get(70, 13, 52)) && DamStreams.Running == 0 && DamStreams.EndsIn(q => q.X > BlockedX),
                $"closed valley{(climbs ? ", river climbing" : "")}: the lake rises over it, then runs over the dam ({string.Join(" | ", lines)})");
            }
            Console.WriteLine(StreamMap(w, 1, 100, 28, 57));
            lines.Clear();

            // the same river upstream, a higher reach above a frozen one: it links down onto the ice and under it to the dammed reach
            (w, sim, g) = BlockedRiver(hollow: false);
            var reach = new List<(int x, int z)>();
            for (int x = 1; x < 80; x++) for (int z = BlockedZ0; z <= BlockedZ1; z++)
            {
                if (x >= 70) { reach.Add((x, z)); continue; }
                for (int y = 7; y <= BlockedPlain; y++) { w.SetFluid(x, y, z, 0); w.SetSolid(x, y, z, true); }
                if (x >= 60) { w.SetSolid(x, BlockedSurface, z, false); w.SetSolid(x, BlockedPlain, z, false); w.SetFluid(x, BlockedSurface, z, F.Make(F.Water, F.Still, 7)); w.SetFluid(x, BlockedPlain, z, F.Make(F.Water, F.Still, 7)); }
                else { w.SetSolid(x, BlockedPlain + 1, z, false); w.SetFluid(x, BlockedPlain + 1, z, F.Make(F.Water, F.Still, 7)); }
            }
            w.FillSolid(1, BlockedPlain + 1, BlockedZ0 - 1, 59, BlockedPlain + 1, BlockedZ0 - 1);
            w.FillSolid(1, BlockedPlain + 1, BlockedZ1 + 1, 59, BlockedPlain + 1, BlockedZ1 + 1);
            EarthRiverQuery.Surface = q => q.Z >= LowRiverZ ? 3 : q.X < 60 ? BlockedPlain + 1 : q.X < 70 ? BlockedPlain : BlockedSurface;
            Liquids.Ice = q => q.Y == BlockedPlain && q.X >= 60 && q.X < 70;
            bool frozenOwn = new WaySearch().OwnRiver(g, 0, reach, 50, BlockedPlain + 1, BlockedZ0 + 2);
            Liquids.Ice = _ => false;
            bool openOwn = new WaySearch().OwnRiver(g, 0, reach, 50, BlockedPlain + 1, BlockedZ0 + 2);
            Check(frozenOwn && openOwn, $"frozen reach: the river above it is still the dammed one (frozen {frozenOwn}, open {openOwn})");

            // the same valley, its upstream land loaded only after the lake stopped there: the lake rises on, then runs over the dam
            lines.Clear();
            (w, sim, g) = BlockedRiver(hollow: false);
            w.FillSolid(1, BlockedPlain + 1, 1, 140, 22, 30);
            w.FillSolid(0, BlockedPlain, 0, 0, 22, 119);
            w.FillSolid(1, BlockedPlain + 1, 55, 140, 22, 74);
            foreach (int z in new[] { 31, BlockedZ1 + 1 }) w.FillSolid(1, BlockedPlain + 1, z, 10, 22, z == 31 ? BlockedZ0 - 1 : 54);
            // a plateau a block high upstream, its far end not loaded yet: the lake turns wide before it reaches that end
            for (int z = 31; z <= 54; z++) if (z < BlockedZ0 || z > BlockedZ1) w.FillSolid(11, BlockedPlain + 1, z, 19, BlockedPlain + 1, z);
            bool early = true;
            g.Unloaded = q => q.X < (early ? 15 : 8);
            BlockRiver(w, sim, g, 31, 54);
            for (int t = 0; t < 4800; t++) { if (t == 2400) early = false; H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500); }
            g.Unloaded = null;
            Check(F.IsSource(w.Get(12, 13, 33)) && F.IsSource(w.Get(70, 13, 52)) && DamStreams.Running == 0 && DamStreams.EndsIn(q => q.X > BlockedX),
                $"closed valley loaded late: the lake rises on once the land loads ({string.Join(" | ", lines)})");
            lines.Clear();

            // a valley 60 blocks wide beside the river, its way out at the far side: the lake goes no wider than 48 blocks from the river,
            // the water runs across the plain as a stream
            lines.Clear();
            (w, sim, g) = BlockedRiver(lowRiver: false, hollow: false);
            w.FillSolid(1, LowFloor, 75, 140, BlockedPlain, 100);
            w.FillSolid(1, BlockedPlain + 1, 1, 140, 22, 30);
            w.FillSolid(0, BlockedPlain, 0, 0, 22, 119);
            w.FillSolid(1, BlockedPlain + 1, 101, 140, 22, 101);
            w.FillSolid(20, BlockedPlain + 1, 101, 22, 22, 101, false);
            BlockRiver(w, sim, g, 31, 100);
            for (int t = 0; t < 2400; t++) { H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500); }
            DamStreamEnd(w, sim, g, "wide plain");
            int farOut = 0;
            for (int x = 1; x < BlockedX; x++) for (int z = BlockedZ1 + MaxWidthTest + 1; z <= 100; z++) if (F.IsSource(w.Get(x, BlockedPlain + 1, z))) farOut++;
            Check(farOut < 40 && lines.Count >= 1 && lines[^1].Contains("joins other water"),
                $"wide plain: no lake past 48 blocks from the river ({farOut} sources there; {string.Join(" | ", lines)})");
            Console.WriteLine(StreamMap(w, 1, 100, 28, 104));

            // the same valley, its upstream land never loaded by a player: it is loaded for the lake, which rises on and runs over the dam
            lines.Clear();
            loadedLand.Clear();
            LandLoader.Load = (cx, cz, done) => { loadedLand.Add((cx, cz)); done(); };
            (w, sim, g) = BlockedRiver(hollow: false);
            w.FillSolid(1, BlockedPlain + 1, 1, 140, 22, 30);
            w.FillSolid(0, BlockedPlain, 0, 0, 22, 119);
            w.FillSolid(1, BlockedPlain + 1, 55, 140, 22, 74);
            foreach (int z in new[] { 31, BlockedZ1 + 1 }) w.FillSolid(1, BlockedPlain + 1, z, 10, 22, z == 31 ? BlockedZ0 - 1 : 54);
            for (int z = 31; z <= 54; z++) if (z < BlockedZ0 || z > BlockedZ1) w.FillSolid(11, BlockedPlain + 1, z, 19, BlockedPlain + 1, z);
            g.Unloaded = q => q.X < 15 && !loadedLand.Contains((q.X >> 5, q.Z >> 5));
            BlockRiver(w, sim, g, 31, 54);
            for (int t = 0; t < 4800; t++) { H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); LandLoader.Tick(g); sim.Run(500); }
            g.Unloaded = null;
            LandLoader.Load = null;
            Check(loadedLand.Count > 0 && F.IsSource(w.Get(12, 13, 33)) && F.IsSource(w.Get(70, 13, 52)) && DamStreams.Running == 0 && DamStreams.EndsIn(q => q.X > BlockedX),
                $"closed valley never loaded: its land is loaded, the lake rises on ({loadedLand.Count} chunks; {string.Join(" | ", lines)})");
            lines.Clear();

            // the same valley with its way out a block higher, into land not loaded: the lake stops rising there and waits for the land;
            // also where another, lower river runs there
            foreach (bool tributary in new[] { false, true })
            {
            lines.Clear();
            (w, sim, g) = BlockedRiver(hollow: false);
            if (tributary)
            {
                var main = EarthRiverQuery.IsRiver;
                EarthRiverQuery.IsRiver = q => main(q) || (q.Z >= 70 && q.X >= 40 && q.X <= 42);
                EarthRiverQuery.Surface = q => q.Z >= 70 ? 3 : BlockedSurface;
            }
            w.FillSolid(1, BlockedPlain + 1, 1, 140, 22, 30);
            w.FillSolid(0, BlockedPlain, 0, 0, 22, 119);
            w.FillSolid(1, BlockedPlain + 1, 55, 140, 22, 74);
            w.FillSolid(40, BlockedPlain + 2, 55, 42, 22, 74, false);
            foreach (int z in new[] { 31, BlockedZ1 + 1 }) w.FillSolid(1, BlockedPlain + 1, z, 10, 22, z == 31 ? BlockedZ0 - 1 : 54);
            g.Unloaded = q => q.X < 8 || (q.Z >= 70 && q.X < BlockedX);
            BlockRiver(w, sim, g, 31, 54);
            for (int t = 0; t < 4800; t++) { H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500); }
            g.Unloaded = null;
            int against = 0;
            for (int x = 12; x < BlockedX; x++) for (int z = 31; z <= 54; z++) if (F.IsSource(w.Get(x, BlockedPlain + 2, z))) against++;
            Check(F.IsSource(w.Get(30, BlockedPlain + 1, 33)) && against == 0,
                $"valley open to unloaded {(tributary ? "river" : "land")}: rises to its way out and no higher ({against} sources above it; {string.Join(" | ", lines)})");
            lines.Clear();
            }

            // the nearest hollow lies on one bank, in a plain closed but for land not loaded: full, it sends the water to the other bank
            lines.Clear();
            (w, sim, g) = BlockedRiver();
            w.FillSolid(1, BlockedPlain + 1, 70, 140, 22, 70);
            BlockRiver(w, sim, g, 30, 70);
            g.Unloaded = q => q.X < 10 && q.Z > BlockedZ1;
            for (int t = 0; t < 1200 && (DamStreams.Running > 0 || t < 10); t++) { H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500); }
            g.Unloaded = null;
            Check(StreamWet(w, 52, 59, true) == 12 * 8 * 3 && DamStreams.Running == 0 && DamStreams.EndsIn(q => q.X > BlockedX && q.Z >= BlockedZ0 && q.Z <= BlockedZ1),
                $"other bank: goes round the dam there ({string.Join(" | ", lines)})");
            Console.WriteLine(StreamMap(w, 40, 100, 25, 72));
            lines.Clear();

            // a steep valley with a basin beside it: the basin fills, then the river rises on and runs over the dam
            (w, sim, g) = BlockedRiver(hollow: false);
            w.FillSolid(1, BlockedPlain, 1, 140, 22, BlockedZ0 - 1);
            w.FillSolid(0, BlockedPlain, 0, 0, 22, 119);
            w.FillSolid(1, BlockedPlain, BlockedZ1 + 1, 140, 22, 74);
            w.FillSolid(50, 8, 44, 61, 22, 52, false);
            w.FillSolid(55, BlockedPlain, 43, 55, 22, 43, false);
            BlockRiver(w, sim, g, BlockedZ0, BlockedZ1);
            for (int t = 0; t < 2400; t++) { H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500); }
            Check(StreamWet(w, 44, 52, true) >= 12 * 9 * 2 && F.IsSource(w.Get(70, 12, 40)) && DamStreams.Running == 0 && DamStreams.EndsIn(q => q.X > BlockedX),
                $"side basin: fills, then the river rises over the dam ({StreamWet(w, 44, 52, true)} in the basin, {string.Join(" | ", lines)})");
            Console.WriteLine(StreamMap(w, 40, 100, 34, 55));
            lines.Clear();

            // a wall across the whole land: the hollow fills to its rim, then the water runs to the lower river
            lines.Clear();
            (w, sim, g) = BlockedRiver();
            BlockRiver(w, sim, g, 1, 95);
            DamStreamEnd(w, sim, g, "over the land");
            int hollow = 0;
            for (int x = 50; x <= 61; x++) for (int z = 52; z <= 59; z++) for (int y = 8; y <= BlockedPlain; y++) if (F.IsSource(w.Get(x, y, z))) hollow++;
            Check(hollow == 12 * 8 * 3, $"over the land: the hollow fills to its rim ({hollow} of {12 * 8 * 3})");
            Check(lines.Count == 1 && lines[0].Contains("joins other water"), $"over the land: joins the lower river ({string.Join(" | ", lines)})");
            Check(StreamWet(w, 75, 99, false) >= 20, $"over the land: runs through the lower land ({StreamWet(w, 75, 99, false)} cells)");
            Check(StreamWet(w, 43, 51, true) + StreamWet(w, 60, 99, true) == 0, "over the land: no source stands outside the hollow");
            Console.WriteLine(lines.LastOrDefault() + "\n" + StreamMap(w, 40, 90, 35, 106));

            // the stream holds when everything is woken, and after a save
            int cells = DamStreams.Cells, wet = StreamWet(w, 43, 99, false);
            sim.WakeAll();
            Check(sim.Settle(600_000, 3_000_000) && DamStreams.Cells == cells && StreamWet(w, 43, 99, false) == wet, $"over the land: stays when woken ({wet} to {StreamWet(w, 43, 99, false)})");
            var save = PondDrains.Save();
            PondDrains.Load(save);
            Check(DamStreams.Cells == cells && DamStreams.Count >= 1, $"over the land: the save keeps it ({DamStreams.Cells} of {cells} cells, {save.Length} bytes)");
            sim.WakeAll();
            sim.Settle(600_000, 3_000_000);
            Check(StreamWet(w, 43, 99, false) == wet, "over the land: stays after a load");

            // a block put into it: it goes round; the block taken away: nothing is left standing dry
            var at = Enumerable.Range(76, 20).SelectMany(z => Enumerable.Range(1, 158).Select(x => (x, z))).Where(c => w.Get(c.x, LowFloor, c.z) != 0 && c.z == 88).Skip(2).First();
            sim.PlaceStone(at.x, LowFloor, at.z);
            sim.Run(3000);
            DamStreamEnd(w, sim, g, "a block in the stream");
            Check(lines.Count(l => l.Contains("joins other water")) == 2, $"a block in the stream: it finds its way again ({string.Join(" | ", lines)})");

            // the wall opened at the river: the stream dries, the hollow keeps its water
            for (int y = 13; y >= 7; y--)
                for (int z = BlockedZ0; z <= BlockedZ1; z++)
                {
                    sim.BreakBlock(BlockedX, y, z);
                    PondRelease.Opened(g, new BlockPos(BlockedX, y, z));
                    DamStreams.Broken(g, new BlockPos(BlockedX, y, z));
                }
            PondDrains.RunAll(g);
            sim.Settle(600_000, 3_000_000);
            DamStreamEnd(w, sim, g, "opened");
            Check(DamStreams.Count == 0 && DamStreams.Cells == 0, $"opened: no record left ({DamStreams.Count}, {DamStreams.Cells} cells)");
            Check(StreamWet(w, 43, 99, false) == 0, $"opened: the stream is dry ({StreamWet(w, 43, 99, false)} cells)");
            Console.WriteLine(StreamMap(w, 40, 90, 35, 106));

            // the same over the server's time, saved and loaded on the way
            lines.Clear();
            (w, sim, g) = BlockedRiver();
            BlockRiver(w, sim, g, 1, 95);
            double longest = 0;
            for (int t = 0; t < 2400 && (DamStreams.Running > 0 || t < 10); t++)
            {
                H2DamPools.Tick(g, 0.5f);
                // the lower land not loaded for a minute: the stream waits at its edge
                g.Unloaded = t < 120 ? q => q.Z >= 64 : null;
                if (t == 119) Check(StreamWet(w, 64, 99, false) == 0 && DamStreams.Running > 0, "over time: waits for the land to load");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                DamStreams.Tick(g, 0.5f);
                longest = Math.Max(longest, watch.Elapsed.TotalMilliseconds);
                sim.Run(500);
                if (t % 37 == 36) PondDrains.Load(PondDrains.Save());
            }
            Check(StreamWet(w, 43, 99, false) == wet && DamStreams.Cells == cells, $"over time: the same stream ({StreamWet(w, 43, 99, false)} of {wet} cells, {DamStreams.Cells} of {cells} held)");

            Console.WriteLine($"over time: longest tick {longest:0.0} ms");

            // a river longer than the loaded land: the water still leaves over the bank near the dam
            lines.Clear();
            (w, sim, g) = BlockedRiver();
            w.FillSolid(70, BlockedPlain, 43, 70, BlockedPlain, 74, false);
            g.Unloaded = q => q.X < 34;
            for (int y = 7; y <= 13; y++)
                for (int z = 1; z <= 95; z++)
                    if (!w.IsSolid(BlockedX, y, z)) { sim.PlaceStone(BlockedX, y, z); DamMarks.Placed(g, new BlockPos(BlockedX, y, z)); sim.Run(50); }
            for (int t = 0; t < 2400; t++)
            {
                H2DamPools.Tick(g, 0.5f);
                DamStreams.Tick(g, 0.5f);
                sim.Run(500);
            }
            Check(lines.Count == 1 && lines[0].Contains("joins other water") && DamStreams.Running == 0, $"long river: runs over its bank ({string.Join(" | ", lines)})");
            g.Unloaded = null;

            // the same between banks two blocks higher: the water rises near the dam, sloping upstream, and leaves over them
            foreach (bool unloaded in new[] { true, false })
            {
                lines.Clear();
                (w, sim, g) = BlockedRiver();
                for (int z = 30; z <= 49; z++)
                    if (z < BlockedZ0 || z > BlockedZ1) w.FillSolid(1, BlockedPlain + 1, z, 140, BlockedPlain + 2, z);
                w.FillSolid(1, BlockedPlain + 1, 1, 140, BlockedPlain + 2, 29);
                if (unloaded) g.Unloaded = q => q.X < 12;
                for (int y = 7; y <= 15; y++)
                    for (int z = 1; z <= 95; z++)
                        if (!w.IsSolid(BlockedX, y, z)) { sim.PlaceStone(BlockedX, y, z); DamMarks.Placed(g, new BlockPos(BlockedX, y, z)); sim.Run(50); }
                for (int t = 0; t < 2400; t++)
                {
                    H2DamPools.Tick(g, 0.5f);
                    DamStreams.Tick(g, 0.5f);
                    sim.Run(500);
                }
                g.Unloaded = null;
                sim.Settle(600_000, 3_000_000);
                int Raised(int y, int x0, int x1) { int n = 0; for (int x = x0; x <= x1; x++) for (int z = BlockedZ0; z <= BlockedZ1; z++) if (F.IsSource(w.Get(x, y, z))) n++; return n; }
                string name = unloaded ? "long river, high banks" : "whole river, high banks";
                int near = Raised(BlockedSurface + 1, 1, BlockedX - 1), top = Raised(BlockedSurface + 3, 1, BlockedX - 1);
                Check(lines.Count == 1 && lines[0].Contains("joins other water") && DamStreams.Running == 0, $"{name}: rises and leaves over them ({near} and {top} raised; {string.Join(" | ", lines)})");
                if (unloaded) Check(near >= 64 * 6 && top == 48 * 6, $"{name}: slopes upstream ({near} in the first layer, {top} in the third)");
                else Check(near == 79 * 6, $"{name}: rises whole ({near})");
                var sideways = new StringBuilder();
                for (int y = 14; y >= 8; y--) { for (int x = 1; x <= 84; x++) { int f = w.Get(x, y, 40); sideways.Append(w.IsSolid(x, y, 40) ? '#' : f == 0 ? '.' : F.IsSource(f) ? 'S' : F.Flow(f) == F.D ? 'd' : (char)('0' + F.Level(f))); } sideways.Append('\n'); }
                Console.WriteLine(sideways.ToString());
                for (int y = 15; y >= 7; y--)
                    for (int z = BlockedZ0; z <= BlockedZ1; z++)
                    {
                        sim.BreakBlock(BlockedX, y, z);
                        PondRelease.Opened(g, new BlockPos(BlockedX, y, z));
                        DamStreams.Broken(g, new BlockPos(BlockedX, y, z));
                    }
                PondDrains.RunAll(g);
                for (int t = 0; t < 800 && DamStreams.Count > 0; t++) { PondDrains.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500); }
                sim.Settle(600_000, 3_000_000);
                Check(Raised(BlockedSurface + 1, 1, 139) == 0 && DamStreams.Count == 0, $"{name}: opened, back to its own height ({Raised(BlockedSurface + 1, 1, 139)} raised, {DamStreams.Count} records)");
            }

            // no river near: the lower land, closed by a ridge, fills to its rim and runs over into the water beyond
            lines.Clear();
            (w, sim, g) = BlockedRiver(false);
            w.FillSolid(125, LowFloor, 75, 125, BlockedPlain - 1, 118);
            BlockRiver(w, sim, g, 1, 118);
            DamStreamEnd(w, sim, g, "closed land");
            int filled = StreamWet(w, 75, 118, true), room = 0;
            for (int x = 1; x < 125; x++) for (int z = 75; z <= 118; z++) for (int y = LowFloor; y < BlockedPlain; y++) if (!w.IsSolid(x, y, z)) room++;
            Check(filled == room && lines.Count == 1 && lines[0].Contains("joins other water"), $"closed land: fills to its rim and runs over ({filled} of {room}; {string.Join(" | ", lines)})");

            // the rim higher than the pool: it fills to the pool's height, then the water leaves on the other side
            lines.Clear();
            (w, sim, g) = BlockedRiver(false);
            w.FillSolid(79, LowFloor, 43, 79, 22, 118);
            w.FillSolid(0, LowFloor, 43, 0, 22, 118);
            w.FillSolid(1, LowFloor, 95, 124, 22, 95);
            BlockRiver(w, sim, g, 1, 95);
            DamStreamEnd(w, sim, g, "high rim");
            Check(StreamWet(w, 75, 94, true) == 7 * 20 * 78 && lines.Count == 1 && lines[0].Contains("joins other water") && StreamWet(w, 1, 36, false) > 20,
                $"high rim: fills as high as the pool, then leaves elsewhere ({StreamWet(w, 75, 94, true)} sources; {string.Join(" | ", lines)})");

            // the same basin, deeper than one hollow may be: filled once to that, and no more
            lines.Clear();
            int most = DamStreams.MaxHollow;
            DamStreams.MaxHollow = 5000;
            (w, sim, g) = BlockedRiver(false);
            w.FillSolid(79, LowFloor, 43, 79, 22, 118);
            w.FillSolid(0, LowFloor, 43, 0, 22, 118);
            w.FillSolid(1, LowFloor, 95, 124, 22, 95);
            BlockRiver(w, sim, g, 1, 95);
            DamStreamEnd(w, sim, g, "too deep");
            DamStreams.MaxHollow = most;
            Check(StreamWet(w, 75, 94, true) <= 5000 && lines.Count == 1 && lines[0].Contains("too deep"), $"too deep: filled once ({StreamWet(w, 75, 94, true)} sources; {string.Join(" | ", lines)})");

            // the high rim, saved and loaded again and again once the basin is full: the pool is still asked for its other way
            lines.Clear();
            EarthRiverQuery.Discharge = 1200;
            (w, sim, g) = BlockedRiver(false);
            w.FillSolid(79, LowFloor, 43, 79, 22, 118);
            w.FillSolid(0, LowFloor, 43, 0, 22, 118);
            w.FillSolid(1, LowFloor, 95, 124, 22, 95);
            BlockRiver(w, sim, g, 1, 95);
            for (int t = 0; t < 1200 && (DamStreams.Running > 0 || t < 10); t++)
            {
                H2DamPools.Tick(g, 0.5f);
                DamStreams.Tick(g, 0.5f);
                sim.Run(500);
                if (t % 4 == 3 && StreamWet(w, 75, 94, true) > 7 * 20 * 78 - 100) PondDrains.Load(PondDrains.Save());
            }
            Check(lines.Count > 0 && lines[^1].Contains("joins other water") && StreamWet(w, 1, 36, false) > 20, $"high rim, loaded: leaves elsewhere ({string.Join(" | ", lines)})");

            // a way back into its own river far upstream of the raised water: no way out
            lines.Clear();
            (w, sim, g) = BlockedRiver(false);
            for (int z = 30; z <= 49; z++)
                if (z < BlockedZ0 || z > BlockedZ1) w.FillSolid(1, BlockedPlain + 1, z, 140, BlockedPlain + 2, z);
            w.FillSolid(1, BlockedPlain + 1, 1, 140, BlockedPlain + 2, 29);
            w.FillSolid(70, BlockedPlain + 1, 43, 70, BlockedPlain + 2, 49, false);
            w.FillSolid(13, BlockedPlain + 1, 43, 13, BlockedPlain + 2, 49, false);
            // a low bridge keeps the raised water off there
            w.FillSolid(16, BlockedPlain, BlockedZ0, 20, BlockedPlain + 2, BlockedZ1);
            w.FillSolid(79, LowFloor, 43, 79, 22, 118);
            w.FillSolid(0, LowFloor, 43, 0, 22, 118);
            w.FillSolid(1, LowFloor, 95, 124, 22, 95);
            g.Unloaded = q => q.X < 12;
            for (int y = 7; y <= 15; y++)
                for (int z = 1; z <= 95; z++)
                    if (!w.IsSolid(BlockedX, y, z)) { sim.PlaceStone(BlockedX, y, z); DamMarks.Placed(g, new BlockPos(BlockedX, y, z)); sim.Run(50); }
            for (int t = 0; t < 1200; t++) { if (t == 200) g.Unloaded = null; H2DamPools.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500); }
            Console.WriteLine(string.Join(" | ", lines) + "\n" + StreamMap(w, 1, 90, 28, 96));
            Check(!DamStreams.EndsIn(q => q.X < BlockedX && q.Z >= BlockedZ0 && q.Z <= BlockedZ1), $"back into its own river: not taken ({string.Join(" | ", lines)})");
            EarthRiverQuery.Discharge = 5;

            // saved and loaded all the time, then a wide stream: ground dug away under its side, Earth's answers gone, opened and
            // saved while it dries
            foreach (bool wide in new[] { false, true })
            {
                string name = wide ? "wide, loaded often" : "narrow, loaded often";
                EarthRiverQuery.Discharge = wide ? 1200 : 5;
                (w, sim, g) = BlockedRiver();
                BlockRiver(w, sim, g, 1, 95);
                for (int t = 0; t < 2400 && (DamStreams.Running > 0 || t < 10); t++)
                {
                    H2DamPools.Tick(g, 0.5f);
                    DamStreams.Tick(g, 0.5f);
                    sim.Run(500);
                    if (t % 5 == 4) PondDrains.Load(PondDrains.Save());
                }
                Check(DamStreams.Running == 0 && (wide ? DamStreams.Cells > cells * 3 / 4 && DamStreams.Cells < cells * 5 / 4 : DamStreams.Cells < cells / 2) && StreamWet(w, 52, 59, true) == 12 * 8 * 3, $"{name}: runs to its end ({DamStreams.Cells} cells, {cells} when wide and not loaded)");
            }
            Console.WriteLine(StreamMap(w, 40, 90, 35, 106));
            var edge = Enumerable.Range(1, 139).Where(x => w.Get(x, LowFloor, 90) != 0 && w.Get(x - 1, LowFloor, 90) == 0).First();
            sim.BreakBlock(edge, LowFloor - 1, 90);
            sim.Run(3000);
            DamStreamEnd(w, sim, g, "dug under its side");
            Check(F.IsSource(w.Get(edge, LowFloor - 1, 90)) || w.Get(edge, LowFloor, 90) == 0, "dug under its side: no water left hanging");
            for (int y = 13; y >= 7; y--)
                for (int z = BlockedZ0; z <= BlockedZ1; z++)
                {
                    sim.BreakBlock(BlockedX, y, z);
                    PondRelease.Opened(g, new BlockPos(BlockedX, y, z));
                    DamStreams.Broken(g, new BlockPos(BlockedX, y, z));
                }
            PondDrains.RunAll(g);
            for (int t = 0; t < 400 && DamStreams.Count > 0; t++) { DamStreams.Tick(g, 0.5f); sim.Run(500); PondDrains.Load(PondDrains.Save()); }
            sim.Settle(600_000, 3_000_000);
            Check(DamStreams.Count == 0 && StreamWet(w, 43, 99, false) == 0, $"wide, opened: dry, no record left ({DamStreams.Count}, {StreamWet(w, 43, 99, false)} cells)");

            // Water flooding off: the streams go
            (w, sim, g) = BlockedRiver();
            BlockRiver(w, sim, g, 1, 95);
            DamStreamEnd(w, sim, g, "flooding");
            g.Config.Flooding = false;
            for (int i = 0; i < 40; i++) DamStreams.Tick(g, 0.5f);
            sim.Settle(600_000, 3_000_000);
            Check(DamStreams.Count == 0 && StreamWet(w, 43, 99, false) == 0, $"Water flooding off: the stream is gone ({DamStreams.Count} records, {StreamWet(w, 43, 99, false)} cells)");

            DamStreams.Log = null;
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }
    }
}
