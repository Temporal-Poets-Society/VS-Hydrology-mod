// HY-0031: a channel from a large lake down to a river. The play test of 17 December 2026 (the lake at 61.8155 N 8.9425 E)
// dug three; none carried its water past the third or fourth step.
using System;
using System.Collections.Generic;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        const int LakeLevel = 24, ChanZ0 = 45, ChanZ1 = 46, ShoreX = 62, RiverX = 236, RiverEnd = 300, RiverLevel = 9;

        /// <summary>The land's topmost block: flat by the lake, then down a block every ten, to the river's bank.</summary>
        static int LakeLand(int x) => x < 84 ? LakeLevel + 1 : Math.Max(RiverLevel, LakeLevel + 1 - (x - 74) / 10);

        /// <summary>The channel's water level per column from the shore: the lake's, then drops of <paramref name="drop"/> as soon
        /// as the land allows one, as a player would dig it.</summary>
        static int[] ChannelLevels(int drop)
        {
            var level = new int[RiverX];
            int now = LakeLevel;
            for (int x = ShoreX; x < RiverX; x++)
            {
                int low = Math.Min(LakeLand(x), Math.Min(LakeLand(x + 1), LakeLand(x + 2)));
                while (low < now) now -= drop;
                level[x] = now = Math.Max(now, RiverLevel);
            }
            return level;
        }

        /// <summary>
        /// Codex's review of HY-0031: a pond of 4 surface sources joined below the ground to a large lake one lower. A channel
        /// from the pond over the lake's shore stays flowing: the lake cannot feed water above itself.
        /// </summary>
        static void LowerLakeFeedsNothing()
        {
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
            EarthRiverQuery.IsRiver = _ => false;
            const int L = 6;
            int fresh = F.Make(F.Water, F.Still, 7);
            var w = new World(110, 12, 90);
            w.FillSolid(0, 0, 0, 109, L, 89);
            for (int x = 20; x < 109; x++) for (int z = 1; z < 89; z++) { w.SetSolid(x, L, z, false); w.SetSolid(x, L - 1, z, false); w.SetFluid(x, L - 1, z, fresh); }
            for (int x = 5; x <= 6; x++) for (int z = 40; z <= 41; z++) for (int y = L - 3; y <= L; y++) { w.SetSolid(x, y, z, false); w.SetFluid(x, y, z, fresh); }
            for (int x = 7; x < 20; x++) { w.SetSolid(x, L - 3, 40, false); w.SetFluid(x, L - 3, 40, fresh); }
            for (int y = L - 3; y < L; y++) { w.SetSolid(20, y, 40, false); w.SetFluid(20, y, 40, fresh); }
            for (int x = 7; x < 20; x++) for (int z = 40; z <= 41; z++) { w.SetSolid(x, L, z, false); w.SetFluid(x, L, z, F.Make(F.Water, F.E, 6)); }
            var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1"), 1);
            var g = new GameWorld(sim);
            g.Config.Flooding = true;
            var pos = new BlockPos(7, L, 40);
            bool held = HeldLevels.Held(g.BlockAccessor, pos, g.Fluid(pos));
            Check(!held, $"lake channel: a lower lake joined below the ground does not feed a pond's channel ({held})");
        }

        /// <summary>
        /// The play test's last reaches stayed dry though the rule held them when asked afresh: the water's last update fell in
        /// the 2 s a refusal is remembered. A channel whose lake is joined after the first refusal, asked once more inside the
        /// 2 s and never again by the water, fills by the retry; one that never gets a lake is asked 4 times and then left.
        /// </summary>
        static void AskedWhileRefused()
        {
            foreach (var shape in new[] { "joined", "never joined", "mouth narrowed" })
            {
                bool joined = shape == "joined", narrowed = shape == "mouth narrowed";
                PondDrains.ResetWorld();
                H2Filling.ResetWorld();
                EarthRiverQuery.IsRiver = _ => false;
                const int L = 6, cliff = 75;
                int fresh = F.Make(F.Water, F.Still, 7), flowing = F.Make(F.Water, F.E, 6);
                var w = new World(160, 10, 80);
                w.FillSolid(0, 0, 0, cliff, L, 79);
                w.FillSolid(cliff + 1, 0, 0, 159, 2, 79);
                for (int x = 2; x <= 65; x++) for (int z = 2; z <= 65; z++) { w.SetSolid(x, L, z, false); w.SetFluid(x, L, z, fresh); }
                if (!narrowed) w.FillSolid(64, L, 2, 64, L, 65);
                for (int x = 66; x <= cliff; x++) for (int z = 30; z <= 31; z++) { w.SetSolid(x, L, z, false); w.SetFluid(x, L, z, flowing); }
                // a mouth of 9 edges is refused without being asked again: only the refusal from memory can schedule it
                if (narrowed) for (int z = 26; z <= 34; z++) { w.SetSolid(cliff, L, z, false); w.SetFluid(cliff, L, z, flowing); }
                var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1);
                var g = new GameWorld(sim);
                g.Config.Flooding = true;
                var clock = HeldLevels.Clock;
                long now = 1_000_000;
                HeldLevels.Clock = () => now;
                var pos = new BlockPos(66, L, 30);
                bool first = HeldLevels.Held(g.BlockAccessor, pos, g.Fluid(pos));
                if (joined) for (int z = 2; z <= 65; z++) { w.SetSolid(64, L, z, false); w.SetFluid(64, L, z, fresh); }
                if (narrowed) w.SetSolid(cliff, L, 34, true);
                // many refusals in the 2 s are one question, not four tries
                for (int k = 0; k < 5; k++) { now += 200; HeldLevels.Held(g.BlockAccessor, pos, g.Fluid(pos)); }
                bool again = HeldLevels.Held(g.BlockAccessor, pos, g.Fluid(pos));
                int woken = 0;
                for (int s = 0; s < 400; s++)
                {
                    now += 500;
                    int before = sim.Pending;
                    HeldLevels.Retry(g);
                    if (sim.Pending == before) continue;
                    woken++;
                    sim.Settle();
                    // as H2's cases do, the cell is asked when its update runs
                    if (!F.IsSource(w.Get(66, L, 30))) HeldLevels.Held(g.BlockAccessor, pos, g.Fluid(pos));
                }
                string name = $"lake channel asked while refused, the lake {shape}";
                Console.WriteLine($"{name}: first {first}, in 2 s {again}, woken {woken}, source {F.IsSource(w.Get(66, L, 30))}");
                Check(!first && !again, $"{name}: refused, and refused again from memory");
                Check(shape == "never joined" ? woken == 4 : woken == 1 && F.IsSource(w.Get(66, L, 30)), $"{name}: {(shape == "never joined" ? "asked 4 times, then left" : "fills by the first retry")} ({woken})");
                HeldLevels.Clock = clock;
            }
        }

        /// <summary>
        /// A lake of 8,400 sources, a channel 2 wide dug to a river 174 blocks off and 15 lower, a block every 50 ms as a
        /// player's breaks: from the lake or from the river's end, in steps of 3 or of 1. Every reach must stand full of source
        /// water to the river, with rapids at each fall of 3 and no water standing above its reach or the river; the lake keeps its level. The
        /// river is larger than the rules' search, as a real one runs on (a small closed one is a basin and fills).
        /// </summary>
        static void LakeChannelCases()
        {
            DamCaseStart();
            PondDrains.DrainRate = 1;
            foreach (var (drop, fromLake) in new[] { (3, true), (3, false), (1, true), (1, false) })
            {
                PondDrains.ResetWorld();
                H2Filling.ResetWorld();
                int fresh = F.Make(F.Water, F.Still, 7);
                var w = new World(RiverEnd + 1, 32, 90);
                for (int x = 0; x <= RiverEnd; x++) w.FillSolid(x, 0, 0, x, LakeLand(x), 89);
                w.FillSolid(0, 0, 0, 0, 30, 89); w.FillSolid(RiverEnd, 0, 0, RiverEnd, 30, 89); w.FillSolid(0, 0, 0, RiverEnd, 30, 0); w.FillSolid(0, 0, 89, RiverEnd, 30, 89);
                for (int x = 2; x < ShoreX; x++) for (int z = 10; z < 80; z++)
                    for (int y = LakeLevel - 1; y <= LakeLand(x); y++) { w.SetSolid(x, y, z, false); if (y <= LakeLevel) w.SetFluid(x, y, z, fresh); }
                for (int x = RiverX; x < RiverEnd; x++) for (int z = 1; z < 89; z++)
                    for (int y = RiverLevel - 1; y <= RiverLevel; y++) { w.SetSolid(x, y, z, false); w.SetFluid(x, y, z, fresh); }
                EarthRiverQuery.Active = true;
                EarthRiverQuery.IsRiver = q => q.X >= RiverX;
                EarthRiverQuery.Surface = _ => RiverLevel;
                var r = RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1");
                r.WakeOnNewSource = true;
                var sim = new Sim(w, r, 1);
                var g = new GameWorld(sim);
                g.Config.Flooding = true;
                var clock = HeldLevels.Clock;
                HeldLevels.Clock = () => sim.Now;
                var faults = new FakeFaults();
                var driver = new ReleaseDriver(faults, faults, () => true, () => true, _ => { }, _ => { });
                var level = ChannelLevels(drop);
                var cells = new List<(int x, int y, int z)>();
                for (int i = ShoreX; i < RiverX; i++)
                {
                    int x = fromLake ? i : RiverX - 1 + ShoreX - i;
                    for (int z = ChanZ0; z <= ChanZ1; z++) for (int y = LakeLand(x); y >= level[x]; y--) cells.Add((x, y, z));
                }
                long tick = sim.Now;
                void Run(long ms) { for (long end = sim.Now + ms; sim.Now + Sim.TickMs <= end;) { sim.Run(Sim.TickMs); if (sim.Now - tick >= 500) { driver.OnTick(g, (sim.Now - tick) / 1000f); tick = sim.Now; } } }
                foreach (var (x, y, z) in cells) { sim.BreakBlock(x, y, z); driver.OnBreak(g, new BlockPos(x, y, z)); Run(50); }
                int Full() { int n = 0; for (int x = ShoreX; x < RiverX; x++) if (F.IsSource(w.Get(x, level[x], ChanZ0)) && F.IsSource(w.Get(x, level[x], ChanZ1))) n++; return n; }
                int dug = Full();
                long dugAt = sim.Now;
                do Run(10_000); while (!sim.Idle && sim.Now - dugAt < 400_000);
                int full = Full(), length = RiverX - ShoreX, steps = 0, rapid = 0, lake = 0, raised = 0, over = 0;
                for (int x = ShoreX + 1; x < RiverX; x++)
                    if (level[x] < level[x - 1])
                    {
                        steps++;
                        if (F.IsRapid(w.Get(x, level[x - 1], ChanZ0)) || F.IsRapid(w.Get(x, level[x - 1], ChanZ1))) rapid++;
                    }
                for (int x = 2; x < ShoreX; x++) for (int z = 10; z < 80; z++) if (F.IsSource(w.Get(x, LakeLevel, z))) lake++;
                for (int x = RiverX; x < RiverEnd; x++) for (int z = 1; z < 89; z++) for (int y = RiverLevel + 1; y < 30; y++) if (F.IsSource(w.Get(x, y, z))) raised++;
                for (int x = ShoreX; x < RiverX; x++) for (int y = level[x] + 1; y <= LakeLand(x); y++) for (int z = ChanZ0; z <= ChanZ1; z++) if (F.IsSource(w.Get(x, y, z))) over++;
                string name = $"lake channel, steps of {drop}, dug from the {(fromLake ? "lake" : "river")}";
                Console.WriteLine($"{name}: {full} of {length} rows full ({dug} when dug), rapids at {rapid} of {steps} steps, lake {lake} of 4200, {raised} raised over the river, {over} over the channel's levels, settled in {(sim.Now - dugAt) / 1000} s, faults {faults.faults}");
                Check(faults.faults == 0 && full == length, $"{name}: every reach stands full to the river ({full} of {length})");
                if (drop == 3) Check(rapid == steps, $"{name}: rapids at every step ({rapid} of {steps})");
                Check(lake == 4200, $"{name}: the lake keeps its level ({lake} of 4200)");
                Check(sim.Idle, $"{name}: the water comes to rest");
                Check(over == 0, $"{name}: no reach stands over its level ({over})");
                Check(raised == 0, $"{name}: the river keeps its level ({raised} raised)");
                HeldLevels.Clock = clock;
            }
            LowerLakeFeedsNothing();
            AskedWhileRefused();
            DamCaseEnd();
        }
    }
}
