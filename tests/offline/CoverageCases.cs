// Gate K's coverage condition (plan 2026-12-11, section 2): before R3 names the numbers on these paths, a case reaches each
// one, so the probe or a check sees a change to them. The memo, cap and retry checks read H2's private state by name.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static;

        static T HiddenField<T>(Type t, string name) => (T)t.GetField(name, Hidden).GetValue(null);

        static Dictionary<(int, int, int, int), (long until, int gen, int search)> HeldMemo =>
            HiddenField<Dictionary<(int, int, int, int), (long, int, int)>>(typeof(HeldLevels), "heldMemo");

        static Dictionary<(int, int, int, int), (long until, int gen)> UnheldMemo =>
            HiddenField<Dictionary<(int, int, int, int), (long, int)>>(typeof(HeldLevels), "unheldMemo");

        static Dictionary<(int, int, int, int), (long at, int tries, long born)> Retries =>
            HiddenField<Dictionary<(int, int, int, int), (long, int, long)>>(typeof(HeldLevels), "retries");

        /// <summary>
        /// HeldLevels' fed channel (decision 0008). A lake of 4,096 sources on a plateau (level 6), a channel 2 wide dug from it
        /// that widens to 8 cells at a cliff over a large open lowland: Held's search overflows into the lowland and the
        /// channel search decides. 8 edge cells fill, 9 do not (MaxChannelEdges); a lake one source short of UnlimitedBody
        /// does not; over a hollow still filling the stretch on the ground fills, and a cell over the hollow's water asks again
        /// in 3 s. The held answer is
        /// remembered for 20 s and the refusal for 2 s; an expired answer is searched again.
        /// </summary>
        static void HeldFedChannelCase()
        {
            H2Filling.Enabled = true;
            H2Filling.Vessels = false;
            HeldLevels.SupplyFactor = 2;
            EarthRiverQuery.Active = false;
            EarthRiverQuery.IsRiver = _ => false;
            int fresh = F.Make(F.Water, F.Still, 7), flowing = F.Make(F.Water, F.E, 6);
            const int L = 6, cliff = 75;
            foreach (var shape in new[] { "8 edges", "9 edges", "lake 4095", "over water" })
            {
                var w = new World(160, 10, 80);
                w.FillSolid(0, 0, 0, cliff, L, 79);
                w.FillSolid(cliff + 1, 0, 0, 159, 2, 79);
                for (int x = 2; x <= 65; x++) for (int z = 2; z <= 65; z++) { w.SetSolid(x, L, z, false); w.SetFluid(x, L, z, fresh); }
                if (shape == "lake 4095") w.SetSolid(2, L, 2, true);
                void Channel(int x, int z) { w.SetSolid(x, L, z, false); w.SetFluid(x, L, z, flowing); }
                int lip = shape == "9 edges" ? 9 : 8;
                for (int x = 66; x <= cliff; x++) for (int z = 30; z <= 31; z++) Channel(x, z);
                for (int x = 73; x <= cliff; x++) for (int z = 28; z < 28 + lip; z++) Channel(x, z);
                if (shape == "over water")
                {
                    // a sunken stretch under x 69..71 holds sources, one of its cells still empty
                    for (int x = 69; x <= 71; x++) for (int z = 30; z <= 31; z++) { w.SetSolid(x, L - 1, z, false); w.SetFluid(x, L - 1, z, fresh); }
                    w.SetFluid(70, L - 1, 31, 0);
                }
                var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1);
                var g = new GameWorld(sim);
                g.Config.Flooding = true;
                var pos = new BlockPos(66, L, 30);
                string name = "fed channel " + shape;
                long fed0 = HydrologyStats.FedChannel;
                long t0 = Environment.TickCount64;
                bool filled = H2Filling.TryFill(g, pos, g.Fluid(pos));
                long t1 = Environment.TickCount64;
                bool fills = shape is "8 edges" or "over water";
                Check(filled == fills && F.IsSource(w.Get(66, L, 30)) == filled, name + $": {(fills ? "fills" : "stays flowing")} ({filled})");
                switch (shape)
                {
                    case "8 edges":
                    {
                        Check(HydrologyStats.FedChannel == fed0 + 1, name + ": decided by the channel search");
                        var memo = HeldMemo;
                        Check(memo.TryGetValue((0, 67, L, 30), out var m) && m.until >= t0 + 20000 && m.until <= t1 + 20000,
                            name + $": the channel's cells are held for 20 s ({m.until - t0} ms)");
                        // a 9th edge: a new search would refuse, the remembered answer still fills
                        Channel(cliff, 36);
                        bool hit = H2Filling.TryFill(g, new BlockPos(66, L, 31), g.Fluid(new BlockPos(66, L, 31)));
                        Check(hit && HydrologyStats.FedChannel == fed0 + 1, name + $": a remembered cell fills without a search ({hit})");
                        long now = Environment.TickCount64;
                        foreach (var key in memo.Keys.ToList()) { var e = memo[key]; memo[key] = (now - 1, e.gen, e.search); }
                        bool again = H2Filling.TryFill(g, new BlockPos(67, L, 30), g.Fluid(new BlockPos(67, L, 30)));
                        Check(!again, name + $": an expired answer is searched again, and the 9th edge refuses it ({again})");
                        break;
                    }
                    case "9 edges":
                    {
                        Check(UnheldMemo.TryGetValue((0, 66, L, 30), out var u) && u.until >= t0 + 2000 && u.until <= t1 + 2000,
                            name + $": the refusal is remembered for 2 s ({u.until - t0} ms)");
                        // the cap on remembered refusals: 131,072 kept, one more clears them
                        foreach (int dummies in new[] { 131072, 131073 })
                        {
                            var unheld = UnheldMemo;
                            unheld.Clear();
                            for (int i = 0; i < dummies; i++) unheld[(99, i, 0, 0)] = (long.MaxValue, 0);
                            H2Filling.TryFill(g, pos, g.Fluid(pos));
                            int expect = dummies == 131072 ? 131073 : 1;
                            Check(unheld.Count == expect, name + $": {dummies} remembered refusals, one more: {unheld.Count} kept (expected {expect})");
                        }
                        UnheldMemo.Clear();
                        break;
                    }
                    case "over water":
                    {
                        var over = new BlockPos(69, L, 30);
                        bool held = HeldLevels.Held(g.BlockAccessor, over, g.Fluid(over));
                        Check(!held && Retries.TryGetValue((0, 69, L, 30), out var r) && r.tries == 1 && r.at - r.born == 3000,
                            name + $": a cell over the hollow is asked again in 3 s");
                        break;
                    }
                }
                Console.WriteLine($"{name}: filled {filled}, channel searches {HydrologyStats.FedChannel - fed0}");
                H2Filling.ResetWorld();
            }
            UnheldMemo.Clear();
        }

        /// <summary>
        /// HeldLevels' supply (decision 0006): a closed trench of 9 cells at level 6 beside a body of sources is held only when
        /// the body has at least ceil(9 / SupplyFactor) = 5 sources; SupplyFactor 0 turns the test off. The refusal is
        /// remembered under the same cap as the open-space refusals.
        /// </summary>
        static void HeldSupplyCase()
        {
            H2Filling.Enabled = true;
            H2Filling.Vessels = false;
            EarthRiverQuery.Active = false;
            EarthRiverQuery.IsRiver = _ => false;
            int fresh = F.Make(F.Water, F.Still, 7), flowing = F.Make(F.Water, F.E, 6);
            const int L = 6;
            var body = new[] { (10, L, 10), (11, L, 9), (12, L, 9), (10, L, 9), (13, L, 9) };
            foreach (var (sources, factor) in new[] { (5, 2), (4, 2), (4, 0) })
            {
                HeldLevels.SupplyFactor = factor;
                var w = new World(30, 10, 20);
                w.FillSolid(0, 0, 0, 29, L, 19);
                for (int x = 11; x <= 19; x++) { w.SetSolid(x, L, 10, false); w.SetFluid(x, L, 10, flowing); }
                for (int i = 0; i < sources; i++) { var (x, y, z) = body[i]; w.SetSolid(x, y, z, false); w.SetFluid(x, y, z, fresh); }
                var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1);
                var g = new GameWorld(sim);
                g.Config.Flooding = true;
                var pos = new BlockPos(11, L, 10);
                bool expect = sources == 5 || factor == 0;
                bool filled = H2Filling.TryFill(g, pos, g.Fluid(pos));
                string name = $"supply {sources} sources for 9 cells, factor {factor}";
                Check(filled == expect, name + $": {(expect ? "fills" : "refused")} ({filled})");
                if (!expect)
                    foreach (int dummies in new[] { 131072, 131073 })
                    {
                        var unheld = UnheldMemo;
                        unheld.Clear();
                        for (int i = 0; i < dummies; i++) unheld[(99, i, 0, 0)] = (long.MaxValue, 0);
                        H2Filling.TryFill(g, pos, g.Fluid(pos));
                        int count = dummies == 131072 ? 131073 : 1;
                        Check(unheld.Count == count, name + $": {dummies} remembered refusals, one more: {unheld.Count} kept (expected {count})");
                    }
                Console.WriteLine($"{name}: filled {filled}");
                UnheldMemo.Clear();
                H2Filling.ResetWorld();
            }
            HeldLevels.SupplyFactor = 2;
        }

        /// <summary>HeldLevels' memo caps: the held answers are dropped past 131,072 cells or live searches, not at them.</summary>
        static void HeldMemoCapsCase()
        {
            H2Filling.ResetWorld();
            var remember = typeof(HeldLevels).GetMethod("RememberHeld", Hidden);
            var memo = HeldMemo;
            var live = HiddenField<HashSet<int>>(typeof(HeldLevels), "liveSearches");
            var cells = new CellSet();
            cells.Add(0, 5, 0);
            cells.Add(1, 5, 0);
            foreach (int dummies in new[] { 131070, 131071 })
            {
                memo.Clear(); live.Clear();
                for (int i = 0; i < dummies; i++) memo[(99, i, 0, 0)] = (0, 0, 0);
                remember.Invoke(null, new object[] { cells, 0, Liquids.WaterSource, long.MaxValue, 0 });
                int expect = dummies == 131070 ? 131072 : 2;
                Check(memo.Count == expect, $"memo caps: {dummies} remembered cells and 2 more: {memo.Count} kept (expected {expect})");
            }
            foreach (int dummies in new[] { 131071, 131072 })
            {
                memo.Clear(); live.Clear();
                for (int i = 0; i < dummies; i++) live.Add(-1 - i);
                remember.Invoke(null, new object[] { cells, 0, Liquids.WaterSource, long.MaxValue, 0 });
                int expect = dummies == 131071 ? 131072 : 1;
                Check(live.Count == expect, $"memo caps: {dummies} live searches and one more: {live.Count} live (expected {expect})");
            }
            // half of the cells ran out: the other half still counts, with its search and its links
            {
                var links = (System.Collections.IDictionary)typeof(HeldLevels).GetField("linked", Hidden).GetValue(null);
                var link = typeof(HeldLevels).GetMethod("Link", Hidden);
                int gen = HiddenField<int>(typeof(HeldLevels), "heldGeneration");
                memo.Clear(); live.Clear(); links.Clear();
                // -4 has no cell of its own left, and is all that links -1 to -2
                live.Add(-1); live.Add(-2); live.Add(-3); live.Add(-4);
                link.Invoke(null, new object[] { -1, -4 });
                link.Invoke(null, new object[] { -4, -2 });
                for (int i = 0; i < 131072; i++) memo[(99, i, 0, 0)] = i < 65536 ? (long.MaxValue, gen, i % 2 == 0 ? -1 : -2) : (0, gen, -3);
                remember.Invoke(null, new object[] { cells, 0, Liquids.WaterSource, long.MaxValue, gen });
                Check(memo.Count == 65538 && memo.ContainsKey((99, 0, 0, 0)) && !memo.ContainsKey((99, 65536, 0, 0)), $"memo caps: only the answers that ran out go ({memo.Count} kept)");
                Check(live.Count == 4 && live.Contains(-1) && live.Contains(-2) && !live.Contains(-3), $"memo caps: the searches that still count stay ({live.Count} live)");
                typeof(HeldLevels).GetMethod("Kill", Hidden).Invoke(null, new object[] { -2 });
                Check(!live.Contains(-1) && live.Count == 1, $"memo caps: a change beside one still ends the other, through a search without cells ({live.Count} live)");
                links.Clear();
            }
            memo.Clear(); live.Clear();
            H2Filling.ResetWorld();
        }

        /// <summary>HeldLevels' retries: asked again after 3, 6, 12 and 24 s, then left; at most 16,384 cells wait; a cell first
        /// asked over 120 s ago is dropped; a due cell is woken once, the longest due first, 32 a tick.</summary>
        static void HeldRetryCase()
        {
            H2Filling.ResetWorld();
            var ask = typeof(HeldLevels).GetMethod("AskAgainLater", Hidden);
            var retries = Retries;
            retries.Clear();
            var pos = new BlockPos(3, 6, 3);
            const long t = 1_000_000;
            ask.Invoke(null, new object[] { pos, t });
            Check(retries[(0, 3, 6, 3)] == (t + 3000, 1, t), $"retry: the first wait is 3 s ({retries[(0, 3, 6, 3)]})");
            ask.Invoke(null, new object[] { pos, t + 500 });
            Check(retries[(0, 3, 6, 3)] == (t + 3000, 1, t), "retry: refused again while it waits, it keeps its time and its tries");
            for (int k = 1; k < 4; k++)
            {
                var r = retries[(0, 3, 6, 3)];
                retries[(0, 3, 6, 3)] = (long.MaxValue, r.tries, r.born); // woken
                ask.Invoke(null, new object[] { pos, t + k });
            }
            Check(retries[(0, 3, 6, 3)] == (t + 3 + 24000, 4, t), $"retry: then 6, 12 and 24 s ({retries[(0, 3, 6, 3)]})");
            foreach (int dummies in new[] { 16383, 16384 })
            {
                retries.Clear();
                for (int i = 0; i < dummies; i++) retries[(9, i, 0, 0)] = (long.MaxValue, 1, t);
                ask.Invoke(null, new object[] { pos, t });
                bool added = retries.ContainsKey((0, 3, 6, 3));
                Check(retries.Count == 16384 && added == (dummies == 16383), $"retry: {dummies} waiting, a new cell {(added ? "waits" : "is left")} ({retries.Count})");
            }
            retries.Clear();
            var w = new World(8, 8, 8);
            w.FillSolid(0, 0, 0, 7, 5, 7);
            w.SetFluid(3, 6, 1, F.Make(F.Water, F.E, 6));
            var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1);
            var g = new GameWorld(sim);
            long now = Environment.TickCount64;
            retries[(0, 1, 6, 1)] = (now + 1_000_000_000, 1, now - 121_000);
            retries[(0, 2, 6, 1)] = (now + 1_000_000_000, 1, now - 119_000);
            retries[(0, 3, 6, 1)] = (now - 1, 1, now);
            retries[(0, 4, 6, 1)] = (now - 1, 4, now);
            int pending0 = sim.Pending;
            HeldLevels.Retry(g);
            Check(!retries.ContainsKey((0, 1, 6, 1)) && retries.ContainsKey((0, 2, 6, 1)), "retry: a cell first asked over 120 s ago is dropped, one asked 119 s ago waits");
            Check(retries.TryGetValue((0, 3, 6, 1), out var due) && due == (long.MaxValue, 1, now), $"retry: a due cell is asked and waits for its next refusal ({due})");
            Check(!retries.ContainsKey((0, 4, 6, 1)) && HiddenField<Dictionary<(int, int, int, int), long>>(typeof(HeldLevels), "spent").ContainsKey((0, 4, 6, 1)), "retry: a cell out of tries gives up its place and is remembered, so a new refusal does not start over");
            // forgotten after 120 s, also when no other cell waits
            var left = HiddenField<Dictionary<(int, int, int, int), long>>(typeof(HeldLevels), "spent");
            retries.Clear(); left.Clear();
            left[(0, 5, 6, 1)] = now - 121_000; left[(0, 6, 6, 1)] = now - 100_000;
            HeldLevels.Retry(g);
            Check(!left.ContainsKey((0, 5, 6, 1)) && left.ContainsKey((0, 6, 6, 1)), "retry: a cell out of tries may be asked again 120 s after its first refusal");
            // more due than a tick asks: the longest due go first
            retries.Clear();
            for (int i = 0; i < 40; i++) retries[(0, 100 + i, 6, 1)] = (now - 1 - i, 1, now);
            HeldLevels.Retry(g);
            Check(Enumerable.Range(0, 40).All(i => (retries[(0, 100 + i, 6, 1)].at == long.MaxValue) == (i >= 8)), "retry: of 40 due cells the 32 longest due are asked");
            Check(sim.Pending == pending0 + 1, $"retry: the due flowing cell is woken ({sim.Pending - pending0})");
            // a full queue on a slow server: a cell out of tries is asked again once a source appears beside it or under it
            // (the reach it waits for is still filling), and a place frees (coordinator's review, HY-0031)
            {
                var spent = HiddenField<Dictionary<(int, int, int, int), long>>(typeof(HeldLevels), "spent");
                retries.Clear(); spent.Clear();
                for (int i = 0; i < 16384; i++) retries[(9, i, 0, 0)] = (long.MaxValue, 1, now);
                spent[(0, 20, 6, 20)] = now; spent[(0, 30, 6, 30)] = now; spent[(0, 40, 7, 40)] = now;
                var cell = new BlockPos(20, 6, 20);
                ask.Invoke(null, new object[] { cell, now });
                bool waitedFull = !retries.ContainsKey((0, 20, 6, 20));
                HeldLevels.Progress(new BlockPos(21, 6, 20));
                HeldLevels.Progress(new BlockPos(40, 6, 40));
                bool freed = !spent.ContainsKey((0, 20, 6, 20)) && !spent.ContainsKey((0, 40, 7, 40)) && spent.ContainsKey((0, 30, 6, 30));
                ask.Invoke(null, new object[] { cell, now });
                bool stillFull = !retries.ContainsKey((0, 20, 6, 20));
                retries.Remove((9, 0, 0, 0));
                ask.Invoke(null, new object[] { cell, now });
                Check(waitedFull && freed && stillFull && retries.ContainsKey((0, 20, 6, 20)),
                    $"retry: with the queue full a cell out of tries is freed by a source beside or under it, and waits once a place frees ({waitedFull}, {freed}, {stillFull})");
                spent.Clear();
            }
            retries.Clear();
            H2Filling.ResetWorld();
        }

        static void RiverScene(out World w, out Sim sim, out GameWorld g, int z0, int z1, int surface, int bank)
        {
            w = new World(60, 16, 14);
            w.FillSolid(0, 0, 0, 59, bank, 13);
            for (int x = 1; x <= 40; x++) for (int z = z0; z <= z1; z++)
                for (int y = surface - 2; y <= bank; y++) { w.SetSolid(x, y, z, false); if (y <= surface) w.SetFluid(x, y, z, F.Make(F.Water, F.Still, 7)); }
            w.FillSolid(41, 3, 1, 58, bank, 12, false);
            var r = RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1");
            r.WakeOnNewSource = true;
            sim = new Sim(w, r, 1);
            g = new GameWorld(sim);
            g.Config.Flooding = true;
        }

        /// <summary>
        /// H2DamPools' rate (decision 0010): a dam 1 high across a calm river 4 wide fills its pool at discharge x
        /// FillPerCubic sources a second, at least 1 and at most FillMax: 5 m³/s fills 1, 300 fills 30 (below the clamp),
        /// 1,200 fills 64 (at it); half a second more adds half as many.
        /// </summary>
        static void DamPoolLowFlowCase()
        {
            H2Filling.Enabled = true;
            H2Filling.Vessels = true;
            HeldLevels.SupplyFactor = 2;
            PondRelease.Enabled = true;
            PondDrains.DrainRate = 0;
            const int z0 = 5, z1 = 8, damX = 30, surface = 9, crest = surface + 1;
            foreach (double discharge in new[] { 5.0, 300.0, 1200.0 })
            {
                PondDrains.ResetWorld();
                H2Filling.ResetWorld();
                EarthRiverQuery.Active = true;
                EarthRiverQuery.IsRiver = q => q.X >= 1 && q.X <= 40 && q.Z >= z0 && q.Z <= z1;
                EarthRiverQuery.Surface = _ => surface;
                EarthRiverQuery.Discharge = discharge;
                RiverScene(out var w, out var sim, out var g, z0, z1, surface, crest + 1);
                sim.WakeAll();
                Check(sim.Settle(600_000, 3_000_000), "dam pool rate: the river settles");
                for (int y = surface - 2; y <= crest; y++)
                    for (int z = z0; z <= z1; z++)
                    {
                        sim.PlaceStone(damX, y, z);
                        DamMarks.Placed(g, new BlockPos(damX, y, z));
                        sim.Run(100);
                    }
                int Layer() { int n = 0; for (int x = 0; x < w.SX; x++) for (int z = 0; z < w.SZ; z++) if (F.IsSource(w.Get(x, crest, z))) n++; return n; }
                string name = $"dam pool rate {discharge} m³/s";
                Check(H2DamPools.Running == 1, name + $": one pool fills ({H2DamPools.Running})");
                int rate = (int)Math.Clamp(discharge * H2DamPools.FillPerCubic, 1, H2DamPools.FillMax);
                int expect = discharge < 10 ? 1 : discharge < 1000 ? 30 : 64;
                int before = Layer();
                H2DamPools.Tick(g, 1f);
                int one = Layer() - before;
                H2DamPools.Tick(g, 0.5f);
                int half = Layer() - before - one;
                Check(rate == expect && one == expect && half == expect / 2, name + $": {one} sources in a second, {half} in half a second (expected {expect}, {expect / 2})");
                Console.WriteLine($"{name}: {one} in a second, {half} in half a second");
            }
            EarthRiverQuery.Discharge = 1200;
            EarthRiverQuery.Surface = null;
            EarthRiverQuery.IsRiver = _ => false;
            EarthRiverQuery.Active = false;
            H2Filling.Vessels = false;
            PondDrains.DrainRate = 1;
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
        }

        /// <summary>H2DamPools.Stop: an opened pond stops every river pool whose columns its body touches, in its dimension
        /// only, and no other.</summary>
        static void DamPoolStopCase()
        {
            int fresh = F.Make(F.Water, F.Still, 7);
            var w = new World(12, 12, 12);
            w.FillSolid(0, 0, 0, 11, 8, 11);
            w.SetSolid(1, 9, 1, false); w.SetFluid(1, 9, 1, fresh);
            w.SetSolid(5, 9, 5, false); w.SetFluid(5, 9, 5, fresh);
            var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1);
            var g = new GameWorld(sim);
            H2DamPools.Enabled = true;
            foreach (var (shape, dim, cells) in new[]
            {
                ("first", 0, new[] { (1, 9, 2) }), ("last", 0, new[] { (5, 9, 6) }), ("both", 0, new[] { (1, 9, 1), (5, 9, 5) }),
                ("other dimension", 1, new[] { (1, 9, 1), (5, 9, 5) }), ("neither", 0, new[] { (3, 9, 3) }),
            })
            {
                PondDrains.ResetWorld();
                H2DamPools.Dammed(g, new BlockPos(2, 10, 2), 9, new List<(int x, int z)> { (1, 1), (1, 2) }, new BlockPos(1, 9, 1));
                H2DamPools.Dammed(g, new BlockPos(6, 10, 6), 9, new List<(int x, int z)> { (5, 5), (5, 6) }, new BlockPos(5, 9, 5));
                Check(H2DamPools.Running == 2, $"dam pool stop {shape}: two pools fill ({H2DamPools.Running})");
                var body = new CellSet();
                foreach (var c in cells) body.Add(c);
                H2DamPools.Stop(dim, body);
                var save = Encoding.UTF8.GetString(PondDrains.Save());
                bool a = save.Contains("pool 0 2,10,2"), b = save.Contains("pool 0 6,10,6");
                bool expectA = shape != "first" && shape != "both", expectB = shape != "last" && shape != "both";
                Check(a == expectA && b == expectB && H2DamPools.Running == (expectA ? 1 : 0) + (expectB ? 1 : 0),
                    $"dam pool stop {shape}: first pool {(a ? "fills" : "stopped")}, second {(b ? "fills" : "stopped")}");
            }
            PondDrains.ResetWorld();
        }

        /// <summary>
        /// PondRelease's reach (decisions 0007, 0008): a pond's top layer (49 sources) opened through one cell onto land at its
        /// level whose edge is exactly MaxRun (8) blocks off falls over it and collects below; 9 blocks off it stays. The
        /// layer would take 49 s to let out through one cell 1 block deep: UnlimitedSeconds 49 lets it out, 48 keeps it.
        /// </summary>
        static void ReleaseReachCase()
        {
            H2Filling.Enabled = true;
            H2Filling.Vessels = false;
            HeldLevels.SupplyFactor = 2;
            PondRelease.Enabled = true;
            PondDrains.DrainRate = 1;
            EarthRiverQuery.Active = false;
            EarthRiverQuery.IsRiver = _ => false;
            int fresh = F.Make(F.Water, F.Still, 7);
            foreach (var (edge, limit) in new[] { (8, 2880), (9, 2880), (8, 49), (8, 48) })
            {
                PondRelease.UnlimitedSeconds = limit;
                PondDrains.ResetWorld();
                H2Filling.ResetWorld();
                var w = new World(50, 14, 30);
                w.FillSolid(0, 0, 0, 49, 3, 29);
                w.FillSolid(0, 4, 0, 49, 12, 0); w.FillSolid(0, 4, 29, 49, 12, 29);
                w.FillSolid(0, 4, 0, 0, 12, 29); w.FillSolid(49, 4, 0, 49, 12, 29);
                int x0 = 3, x1 = 11, z0 = 11, z1 = 19;
                w.FillSolid(1, 4, 1, x1 + edge - 1, 6, 28);
                w.FillSolid(x0, 4, z0, x1, 7, z1);
                int pond = 0, top = 0;
                for (int x = x0 + 1; x < x1; x++) for (int z = z0 + 1; z < z1; z++) for (int y = 6; y <= 7; y++)
                { w.SetSolid(x, y, z, false); w.SetFluid(x, y, z, fresh); pond++; if (y == 7) top++; }
                var r = RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1");
                r.WakeOnNewSource = true;
                var sim = new Sim(w, r, 1);
                var g = new GameWorld(sim);
                g.Config.Flooding = true;
                sim.BreakBlock(x1, 7, 15);
                int moved = PondRelease.Opened(g, new BlockPos(x1, 7, 15));
                PondDrains.RunAll(g);
                string name = $"release reach edge {edge} limit {limit} s";
                Check(sim.Settle(600_000, 3_000_000), name + ": settles");
                int inPond = 0, below = 0;
                for (int x = 1; x <= 48; x++) for (int z = 1; z <= 28; z++) for (int y = 4; y <= 8; y++)
                {
                    if (!F.IsSource(w.Get(x, y, z))) continue;
                    if (x > x0 && x < x1 && z > z0 && z < z1) inPond++; else if (y == 4 && x >= x1 + edge) below++;
                }
                bool drains = edge == 8 && limit >= 49;
                Check(drains ? moved == top && inPond == pond - top && below >= top : moved == 0 && inPond == pond && below == 0,
                    name + $": {(drains ? "the top layer falls and collects below" : "the pond keeps its water")} ({moved} moved, {inPond} stay, {below} below)");
                Console.WriteLine($"{name}: moved {moved}, {inPond} in the pond, {below} below");
            }
            PondRelease.UnlimitedSeconds = 2880;
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
        }

        /// <summary>
        /// PondDrains' saved drains on land still loading: asked again every 5 s (not at 4.999 s), 60 tries in all, then
        /// given up with a line; a pond whose land loads by the 60th try still drains.
        /// </summary>
        static void PendingDrainRetryCase()
        {
            H2Filling.Enabled = true;
            H2Filling.Vessels = false;
            HeldLevels.SupplyFactor = 2;
            PondRelease.Enabled = true;
            PondDrains.DrainRate = 1;
            EarthRiverQuery.Active = false;
            int fresh = F.Make(F.Water, F.Still, 7);
            foreach (var shape in new[] { "gives up", "last try" })
            {
                PondDrains.ResetWorld();
                H2Filling.ResetWorld();
                var w = new World(70, 14, 70);
                w.FillSolid(0, 0, 0, 69, 3, 69);
                w.FillSolid(0, 4, 0, 69, 12, 0); w.FillSolid(0, 4, 69, 69, 12, 69);
                w.FillSolid(0, 4, 0, 0, 12, 69); w.FillSolid(69, 4, 0, 69, 12, 69);
                w.FillSolid(1, 4, 1, 68, 7, 32);
                int pond = 0, top = 0;
                for (int x = 26; x <= 37; x++) for (int z = 24; z <= 31; z++) for (int y = 6; y <= 7; y++)
                { w.SetSolid(x, y, z, false); w.SetFluid(x, y, z, fresh); pond++; if (y == 7) top++; }
                var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1"), 1);
                var g = new GameWorld(sim);
                g.Config.Flooding = true;
                string name = "pending drain " + shape;
                sim.BreakBlock(34, 7, 32);
                Check(PondRelease.Opened(g, new BlockPos(34, 7, 32)) == top, name + ": the top layer drains");
                PondDrains.Load(PondDrains.Save());
                g.Unloaded = q => q.X < 32;
                var pending = (List<(int dim, string liquid, List<(int, int, int)> openings, int rounds, long notBefore, int tries)>)
                    typeof(PondDrains).GetField("pending", Hidden).GetValue(null);
                long t = sim.Now;
                PondDrains.Tick(g, 1f);
                Check(PondDrains.Pending == 1 && pending[0].notBefore == t + 5000 && pending[0].tries == 1,
                    name + $": the pond's land is unloaded, asked again in 5 s ({pending[0].notBefore - t} ms, try {pending[0].tries})");
                sim.Now = t + 4999;
                PondDrains.Tick(g, 1f);
                Check(pending[0].tries == 1, name + ": not asked before its 5 s are over");
                sim.Now = t + 5000;
                PondDrains.Tick(g, 1f);
                Check(pending[0].tries == 2 && pending[0].notBefore == t + 10000, name + $": asked at 5 s ({pending[0].tries} tries)");
                for (int k = 0; k < 100 && pending.Count == 1 && pending[0].tries < 59; k++) { sim.Now = pending[0].notBefore; PondDrains.Tick(g, 1f); }
                Check(PondDrains.Pending == 1 && pending[0].tries == 59, name + $": 59 tries made, still waiting ({PondDrains.Pending})");
                if (shape == "last try") g.Unloaded = null;
                string said = null;
                var logKept = PondRelease.LogKept;
                PondRelease.LogKept = l => said = l;
                if (pending.Count > 0) sim.Now = pending[0].notBefore;
                PondDrains.Tick(g, 1f);
                PondRelease.LogKept = logKept;
                if (shape == "gives up")
                    Check(PondDrains.Pending == 0 && PondDrains.Running == 0 && said != null && said.Contains("within 300 s"),
                        name + $": the 60th try gives up, said once ({said})");
                else
                {
                    Check(PondDrains.Pending == 0 && PondDrains.Running == 1, name + $": the land loads by the 60th try, the drain starts ({PondDrains.Running})");
                    PondDrains.RunAll(g);
                }
                g.Unloaded = null;
                sim.Settle(600_000, 3_000_000);
                int inPond = 0;
                for (int x = 26; x <= 37; x++) for (int z = 24; z <= 31; z++) for (int y = 6; y <= 7; y++) if (F.IsSource(w.Get(x, y, z))) inPond++;
                Check(inPond == (shape == "gives up" ? pond : pond - top), name + $": {inPond} of {pond} stay in the pond");
                Console.WriteLine($"{name}: {inPond} of {pond} in the pond");
            }
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
        }

        /// <summary>
        /// R5: the dam rule and the pond release both answer to the release switch. One scene, built twice: a trench with a
        /// dam one course high, its reach raised to y 5 and flowing water over it, the reach below at y 4 running out into a
        /// lowland. The dam's second course is placed, then broken. Release off: nothing is woken and nothing let out. On (the
        /// control): the flowing water is woken and the raised layer let out. Not a probe case: it runs after them.
        /// </summary>
        static void PlacedReleaseOffCase()
        {
            bool enabled = PondRelease.Enabled;
            double rate = PondDrains.DrainRate;
            H2Filling.Enabled = true;
            H2Filling.Vessels = false;
            HeldLevels.SupplyFactor = 2;
            PondDrains.DrainRate = 0;
            EarthRiverQuery.Active = false;
            int fresh = F.Make(F.Water, F.Still, 7), flowing = F.Make(F.Water, F.Still, 6);
            (int placed, int opened) Run(bool release)
            {
                PondRelease.Enabled = release;
                PondDrains.ResetWorld();
                H2Filling.ResetWorld();
                var w = new World(60, 12, 10);
                w.FillSolid(0, 0, 0, 59, 7, 9);
                for (int x = 1; x <= 38; x++) for (int z = 4; z <= 5; z++) for (int y = 4; y <= 7; y++) w.SetSolid(x, y, z, x == 20 && y == 4);
                for (int x = 39; x <= 58; x++) for (int z = 1; z <= 8; z++) for (int y = 2; y <= 7; y++) w.SetSolid(x, y, z, false);
                for (int x = 1; x <= 19; x++) for (int z = 4; z <= 5; z++) { w.SetFluid(x, 4, z, fresh); w.SetFluid(x, 5, z, fresh); w.SetFluid(x, 6, z, flowing); }
                for (int x = 21; x <= 38; x++) for (int z = 4; z <= 5; z++) w.SetFluid(x, 4, z, fresh);
                var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1"), 1);
                var g = new GameWorld(sim);
                g.Config.Flooding = true;
                sim.PlaceStone(20, 5, 4);
                int placed = DamMarks.Placed(g, new BlockPos(20, 5, 4));
                sim.BreakBlock(20, 5, 4);
                int opened = PondRelease.Opened(g, new BlockPos(20, 5, 4));
                return (placed, opened);
            }
            var off = Run(false);
            var on = Run(true);
            Check(off.placed == 0 && off.opened == 0, $"release off: the placed course wakes nothing and its break lets nothing out ({off.placed} woken, {off.opened} let out)");
            Check(on.placed > 0 && on.opened > 0, $"release on: the same scene wakes the reach and lets the raised layer out ({on.placed} woken, {on.opened} let out)");
            Console.WriteLine($"placed with release off: {off.placed} woken, {off.opened} let out; on: {on.placed} woken, {on.opened} let out");
            PondRelease.Enabled = enabled;
            PondDrains.DrainRate = rate;
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
        }
    }
}
