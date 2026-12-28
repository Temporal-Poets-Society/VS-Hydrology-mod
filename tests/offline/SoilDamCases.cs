// HY-0031, decision 0012: soil dams wash out under water running over them; stone, a stone top course and natural ground hold.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        static readonly Block SoilBlock = new() { Barrier = 1f, SidesAndBase = true, Loose = true };

        /// <summary>A valley <paramref name="wide"/> broad, its floor flush with a river <paramref name="across"/> wide; the river drops from 8 to 7 at x 61.</summary>
        static (World w, Sim sim, GameWorld g) WideValley(int wide, int across = 2, bool steps = false)
        {
            // room enough below that the lowland is no basin the river fills
            int x0 = steps ? 1 : 30, deep = steps ? 100 : wide + 20;
            int Surface(int x) => steps ? StepSurface(x) : x <= StepDamX ? 8 : 7;
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
            int z0 = 10, z1 = z0 + wide - 1, r0 = z0 + wide / 2 - across / 2, r1 = r0 + across - 1;
            var w = new World(160, 24, deep);
            w.FillSolid(0, 0, 0, 159, 20, deep - 1);
            for (int x = x0; x <= 90; x++)
                for (int z = z0; z <= z1; z++)
                {
                    bool river = z >= r0 && z <= r1;
                    int s = Surface(x);
                    for (int y = s + (river ? 0 : 1); y <= 20; y++) w.SetSolid(x, y, z, false);
                    if (river) w.SetFluid(x, s, z, F.Make(F.Water, F.Still, 7));
                }
            w.FillSolid(91, 3, 1, 158, 20, deep - 2, false);
            EarthRiverQuery.Active = true;
            EarthRiverQuery.IsRiver = q => q.X >= x0 && q.X <= 90 && q.Z >= r0 && q.Z <= r1;
            EarthRiverQuery.Surface = q => Surface(q.X);
            var rules = RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1");
            rules.WakeOnNewSource = true;
            var sim = new Sim(w, rules, 1);
            var g = new GameWorld(sim);
            g.Config.Flooding = true;
            sim.WakeAll();
            Check(sim.Settle(600_000, 3_000_000), "wide valley: the river settles");
            return (w, sim, g);
        }

        static ReleaseDriver SoilDriver() => new(new QuietFaults(), new QuietFaults(), () => true, () => true, _ => { }, _ => { });

        sealed class QuietFaults : IFaults
        {
            public bool Off => false;
            public void Fault(Exception e) => Check(false, "soil dam: no fault (" + e + ")");
        }

        /// <summary>What a dam is made of at a cell: air, soil or stone; natural: soil no player placed.</summary>
        enum Make { None, Soil, Stone, Natural }

        static void BuildDam(World w, Sim sim, GameWorld g, ReleaseDriver driver, int x0, int x1, int y0, int y1, int z0, int z1, Func<int, int, int, Make> make)
        {
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    for (int z = z0; z <= z1; z++)
                    {
                        var m = make(x, y, z);
                        if (m == Make.None || w.IsSolid(x, y, z)) continue;
                        sim.PlaceStone(x, y, z);
                        if (m != Make.Stone) g.Placed[(x, y, z)] = SoilBlock;
                        if (m == Make.Natural) DamMarks.Placed(g, new BlockPos(x, y, z));
                        else driver.OnPlace(g, new BlockPos(x, y, z));
                        sim.Run(100);
                    }
        }

        static void Play(Sim sim, GameWorld g, ReleaseDriver driver, int seconds, Func<bool> until = null)
        {
            for (int i = 0; i < seconds * 2 && until?.Invoke() != true; i++) { driver.OnTick(g, 0.5f); sim.Run(500); }
        }

        static int Standing(World w, int x0, int x1, int y0, int y1, int z0, int z1)
        {
            int n = 0;
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) if (w.IsSolid(x, y, z)) n++;
            return n;
        }

        /// <summary>HY-0049: a wide soil dam on a river with steps above it washes out, and the raised water goes with it.</summary>
        static void SoilDamStepsCase()
        {
            DamCaseStart();
            var clock = HeldLevels.Clock;
            PondDrains.DrainRate = 1;
            foreach (var (wide, across) in new[] { (40, 2), (40, 12), (40, 28), (24, 2) })
            {
                DamWashout.Seconds = 180;
                var (w, sim, g) = WideValley(wide, across, true);
                HeldLevels.Clock = () => sim.Now;
                var driver = SoilDriver();
                var log = new List<string>();
                PondRelease.Log = PondRelease.LogKept = H2DamPools.Log = l => log.Add($"{sim.Now / 1000} {l}");
                int z0 = 10, z1 = z0 + wide - 1, r0 = z0 + wide / 2 - across / 2, r1 = r0 + across - 1;
                BuildDam(w, sim, g, driver, StepDamX, StepDamX, 8, 11, z0, z1, (x, y, z) => y == 11 && z >= r0 && z <= r1 ? Make.None : Make.Soil);
                List<(int x, int y, int z)> Raised() { var l = new List<(int, int, int)>(); for (int y = 1; y < w.SY; y++) for (int x = 1; x <= 90; x++) for (int z = z0; z <= z1; z++) if (y > StepSurface(x) && F.IsSource(w.Get(x, y, z))) l.Add((x, y, z)); return l; }
                int high = 0;
                for (int i = 0; i < 90; i++) { Play(sim, g, driver, 60); high = Math.Max(high, Raised().Count); }
                var left = Raised();
                Check(high > 500 && left.Count <= 4, $"a soil dam {wide} wide on a stepped river {across} wide: the pool drains to the river ({high} raised, {left.Count} left)");
            }
            (PondRelease.Log, PondRelease.LogKept, H2DamPools.Log, HeldLevels.Clock) = (null, null, null, clock);
            DamCaseEnd();
        }

        static void SoilDamCases()
        {
            DamCaseStart();
            PondDrains.DrainRate = 1;
            int bed = StepSurface(StepDamX), crest = bed + 3;
            bool Spillway(int y, int z) => y == crest && z >= StepZ0 && z <= StepZ1;
            var shapes = new (string name, int thick, bool goes, Func<int, int, int, Make> make)[]
            {
                ("soil", 1, true, (x, y, z) => Spillway(y, z) ? Make.None : Make.Soil),
                ("soil with a flat crest", 1, true, (x, y, z) => Make.Soil),
                ("soil 3 thick", 3, true, (x, y, z) => Spillway(y, z) ? Make.None : Make.Soil),
                ("stone", 1, false, (x, y, z) => Spillway(y, z) ? Make.None : Make.Stone),
                ("soil with a stone spillway", 1, false, (x, y, z) => Spillway(y, z) ? Make.None : y == crest - 1 && z >= StepZ0 && z <= StepZ1 ? Make.Stone : Make.Soil),
                ("soil with a stone top course", 1, false, (x, y, z) => y == crest ? Make.Stone : Make.Soil),
                ("soil behind stone", 2, false, (x, y, z) => Spillway(y, z) ? Make.None : x == StepDamX - 1 ? Make.Stone : Make.Soil),
                ("natural soil", 1, false, (x, y, z) => Spillway(y, z) ? Make.None : Make.Natural),
                ("soil, switched off", 1, false, (x, y, z) => Spillway(y, z) ? Make.None : Make.Soil),
            };
            foreach (var (name0, thick, goes, make) in shapes)
            {
                string name = "soil dam: " + name0;
                DamWashout.Seconds = name0.EndsWith("off") ? 0 : 180;
                var (w, sim, g) = SteppedStream();
                var driver = SoilDriver();
                int x0 = StepDamX - thick + 1;
                long washed0 = HydrologyStats.DamBlocksWashed;
                BuildDam(w, sim, g, driver, x0, StepDamX, bed, crest, StepValleyZ0, StepValleyZ1, make);
                int built = Standing(w, x0, StepDamX, bed, crest, StepValleyZ0, StepValleyZ1);
                int Raised() { int n = 0; for (int y = 1; y < w.SY; y++) n += StepRaised(w, 1, 90, y); return n; }
                // filled: water stands over the crest or the spillway
                int full = 0;
                bool Over() { for (int z = StepValleyZ0; z <= StepValleyZ1; z++) for (int y = crest; y <= crest + 1; y++) if (w.Get(StepDamX, y, z) != 0) return true; return false; }
                while (!Over() && full < 600) { Play(sim, g, driver, 1); full++; }
                Check(full < 600, name + ": the water runs over it");
                int high = Raised();
                Play(sim, g, driver, 120);
                Check(HydrologyStats.DamBlocksWashed == washed0, name + ": stands for the first two minutes of water over it");
                Play(sim, g, driver, 3600);
                long gone = HydrologyStats.DamBlocksWashed - washed0;
                int standing = Standing(w, x0, StepDamX, bed, crest, StepValleyZ0, StepValleyZ1), left = Raised();
                Check(goes ? gone > 0 : gone == 0 && standing == built, name + $": {(goes ? "washes out" : "holds")} ({gone} gone, {standing} of {built} stand)");
                Check(goes ? left <= 4 : left >= high, name + $": the pool {(goes ? "drains to the river" : "stays")} ({high} raised, {left} left)");
                if (goes) Check(standing > 0 || name0.Contains("flat"), name + ": what stood beside the breach stays");
                if (goes) Check(Standing(w, 1, 90, 1, StepSurface(90), StepZ0, StepZ1) == Standing(SteppedStream().w, 1, 90, 1, StepSurface(90), StepZ0, StepZ1), name + ": no natural ground goes");
                Console.WriteLine($"{name}: over it after {full} s, {gone} of {built} blocks gone, {left} of {high} raised left");
            }

            // the river's own course goes with the layer over it: the stream is not held back when the pool has run out
            {
                DamWashout.Seconds = 180;
                var (w, sim, g) = SteppedStream();
                var driver = SoilDriver();
                BuildDam(w, sim, g, driver, StepDamX, StepDamX, bed, crest, StepValleyZ0, StepValleyZ1, (x, y, z) => Spillway(y, z) ? Make.None : Make.Soil);
                int dry = 0, opened = -1;
                bool Gone(int y) { for (int z = StepZ0; z <= StepZ1; z++) if (w.IsSolid(StepDamX, y, z)) return false; return true; }
                for (int i = 0; i < 1200; i++)
                {
                    Play(sim, g, driver, 1);
                    if (opened < 0 && !w.IsSolid(StepDamX, bed + 1, StepZ0)) opened = i;
                    if (opened >= 0 && PondDrains.Running == 0 && !Gone(bed)) dry++;
                }
                Check(opened >= 0 && Gone(bed) && dry <= 4, $"soil dam: the stream runs on when its pool has run out (held back {dry} s)");
            }

            // a wide spillway: no block of the river's own course goes while a drain still runs out beside it
            foreach (int wide in new[] { 12, 24 })
            {
                DamWashout.Seconds = 180;
                var (w, sim, g) = WideValley(wide + 12, wide);
                var driver = SoilDriver();
                int z0 = 10, z1 = z0 + wide + 11, base0 = 8;
                BuildDam(w, sim, g, driver, StepDamX, StepDamX, base0, base0 + 3, z0, z1, (x, y, z) => y == base0 + 3 && z >= z0 + 6 && z <= z1 - 6 ? Make.None : Make.Soil);
                int early = 0, before = Standing(w, StepDamX, StepDamX, base0, base0, z0, z1), first = before;
                for (int i = 0; i < 2400; i++)
                {
                    bool runs = PondDrains.Running > 0;
                    Play(sim, g, driver, 1);
                    int now = Standing(w, StepDamX, StepDamX, base0, base0, z0, z1);
                    if (runs && PondDrains.Running > 0) early += before - now;
                    before = now;
                }
                Check(before < first && early == 0, $"soil dam, spillway {wide} wide: the river's course stands while the pool drains ({early} gone early, {first - before} in all)");
            }

            // a stone dam a player opens block by block: the drains share the pond, and the layer the last course held up over
            // the river goes with it
            foreach (int gap in new[] { 1, 60 })
            {
                DamWashout.Seconds = 180;
                var (w, sim, g) = SteppedStream();
                var driver = SoilDriver();
                BuildDam(w, sim, g, driver, StepDamX, StepDamX, bed, crest, StepValleyZ0, StepValleyZ1, (x, y, z) => Spillway(y, z) ? Make.None : Make.Stone);
                Play(sim, g, driver, 200);
                int most = 0;
                for (int y = crest - 1; y >= bed; y--)
                    for (int z = StepZ0; z <= StepZ1; z++)
                    {
                        sim.BreakBlock(StepDamX, y, z);
                        driver.OnBreak(g, new BlockPos(StepDamX, y, z));
                        most = Math.Max(most, PondDrains.Running);
                        Play(sim, g, driver, gap);
                    }
                Play(sim, g, driver, 900);
                int left = 0;
                for (int y = 1; y < w.SY; y++) left += StepRaised(w, 1, 90, y);
                Check(left <= 4 && most <= 1 && PondDrains.Running == 0, $"dam opened a block every {gap} s: the pool drains ({left} left, {most} drains at once)");
            }

            // saved half-way: the time water has run over it goes on after the load
            {
                DamWashout.Seconds = 180;
                var (w, sim, g) = SteppedStream();
                var driver = SoilDriver();
                BuildDam(w, sim, g, driver, StepDamX, StepDamX, bed, crest, StepValleyZ0, StepValleyZ1, (x, y, z) => Spillway(y, z) ? Make.None : Make.Soil);
                long washed0 = HydrologyStats.DamBlocksWashed;
                for (int i = 0; i < 600 && w.Get(StepDamX, crest, StepZ0) == 0; i++) Play(sim, g, driver, 1);
                Play(sim, g, driver, 120);
                byte[] saved = DamWashout.Save();
                int remembered = DamWashout.Remembered, washing = DamWashout.Washing;
                DamWashout.Load(saved);
                Check(remembered > 0 && washing > 0 && DamWashout.Remembered == remembered && DamWashout.Washing == washing, $"soil dam saved: {remembered} blocks and {washing} washing come back");
                Play(sim, g, driver, 110);
                Check(HydrologyStats.DamBlocksWashed > washed0, "soil dam saved: it goes on washing out where it was");
                DamWashout.Load(saved[..(saved.Length / 2)]);
                Check(DamWashout.Remembered > 0, "soil dam saved: a save cut short keeps what it read");
                DamWashout.Load(Array.Empty<byte>());
                Check(DamWashout.Remembered == 0, "soil dam saved: an empty save starts clean");
            }

            // a channel bed a player lined with soil, stepping down: water runs over it, but it holds nothing back
            {
                var (w, sim, g) = SteppedStream();
                var driver = SoilDriver();
                long washed0 = HydrologyStats.DamBlocksWashed;
                for (int x = 40; x <= StepDamX; x++)
                    for (int z = StepZ0; z <= StepZ1; z++)
                    {
                        int y = StepSurface(x) - 1;
                        g.Placed[(x, y, z)] = SoilBlock;
                        DamWashout.Placed(g, new BlockPos(x, y, z));
                    }
                int lined = DamWashout.Washing;
                Play(sim, g, driver, 1800);
                Check(lined > 0 && HydrologyStats.DamBlocksWashed == washed0, $"soil dam: a soil bed under a stream that steps down holds ({lined} under water)");
            }

            // a crest wider than H2DamPools.MaxSpillEdges: the pool stands brim-full and no water runs over it
            foreach (bool spillway in new[] { false, true })
            {
                const int wide = 90;
                string name = "soil dam 90 wide" + (spillway ? " with a stone spillway" : "");
                var (w, sim, g) = WideValley(wide);
                var driver = SoilDriver();
                long washed0 = HydrologyStats.DamBlocksWashed;
                int mid = 10 + wide / 2;
                // switched off while it is built and fills: the crest is marked all the same (Codex, 11ed302)
                DamWashout.Seconds = 0;
                BuildDam(w, sim, g, driver, StepDamX, StepDamX, 8, 10, 10, 9 + wide,
                    (x, y, z) => !spillway || z < mid || z > mid + 1 ? Make.Soil : y == 10 ? Make.None : Make.Stone);
                int Raised() { int n = 0; for (int x = 30; x <= StepDamX; x++) for (int y = 9; y <= 13; y++) for (int z = 10; z < 10 + wide; z++) if (F.IsSource(w.Get(x, y, z))) n++; return n; }
                for (int i = 0; i < 900 && H2DamPools.Running > 0; i++) Play(sim, g, driver, 1);
                int high = Raised();
                Check(H2DamPools.Running == 0 && high >= 2 * 30 * wide, name + $": fills to its crest ({high})");
                DamWashout.Seconds = 180;
                // a player breaks a bank beside the river below the dam: the crest still counts as brim-full (Codex, 11ed302)
                sim.BreakBlock(75, 7, mid - 2);
                driver.OnBreak(g, new BlockPos(75, 7, mid - 2));
                Play(sim, g, driver, 100);
                Check(HydrologyStats.DamBlocksWashed == washed0, name + ": stands at first");
                Play(sim, g, driver, 3 * 3600, () => spillway ? false : Raised() == 0);
                long gone = HydrologyStats.DamBlocksWashed - washed0;
                int left = Raised();
                Check(spillway ? gone == 0 && left == high : gone > 0 && left == 0, name + $": {(spillway ? "holds" : "washes out and drains")} ({gone} gone, {left} left)");
                Console.WriteLine($"{name}: {high} raised, {gone} blocks gone, {left} left");
            }
            // a dam built a block at a time while its pool fills, as on the server (play4): the pool plans over the unfinished
            // dam, and the blocks that finish it touch no river water; the pool still fills to its spillway. Then a block placed at
            // the finished dam starts no layer over the water already running over it
            {
                int Spill(World w) { int n = 0; for (int x = 1; x < StepDamX; x++) for (int z = StepValleyZ0; z <= StepValleyZ1; z++) if (F.IsSource(w.Get(x, crest + 1, z))) n++; return n; }
                (World w, int raised, bool over, string held) Build(bool stepwise)
                {
                    var (w, sim, g) = SteppedStream();
                    var driver = SoilDriver();
                    string held = null;
                    var log = H2DamPools.Log;
                    H2DamPools.Log = l => { if (l.Contains("holds its pool")) held = l; log?.Invoke(l); };
                    try
                    {
                        // each course from the stream out, as on the server: the stream's blocks reach the river and its pool, the
                        // bank's do not
                        for (int y = bed; y <= crest; y++)
                            foreach (int z in new[] { 49, 50, 48, 51, 47, 52, 46, 53, 45, 54 })
                            {
                                if (Spillway(y, z) || w.IsSolid(StepDamX, y, z)) continue;
                                sim.PlaceStone(StepDamX, y, z);
                                driver.OnPlace(g, new BlockPos(StepDamX, y, z));
                                if (stepwise) { driver.OnTick(g, 0.15f); sim.Run(150); }
                            }
                        Play(sim, g, driver, 300);
                    }
                    finally { H2DamPools.Log = log; }
                    int n = 0;
                    for (int y = 1; y < w.SY; y++) n += StepRaised(w, 1, StepDamX - 1, y);
                    return (w, n, w.Get(StepDamX, crest, StepZ0) != 0, held == null ? null : held.Substring(held.IndexOf("holds")).Split(',', '(')[0].Trim());
                }
                var atOnce = Build(false);
                var (sw, raised, over, held) = Build(true);
                Check(over && raised >= atOnce.raised && held != null && held == atOnce.held,
                    $"dam built a block at a time while it fills: its pool ends as one built at once ({held}; at once {atOnce.held}; {raised} raised, at once {atOnce.raised})");
                Check(Spill(sw) == 0 && Spill(atOnce.w) == 0, "dam built a block at a time: nothing stands over the crest");
            }
            {
                var (w, sim, g) = SteppedStream();
                var driver = SoilDriver();
                BuildDam(w, sim, g, driver, StepDamX, StepDamX, bed, crest, StepValleyZ0, StepValleyZ1, (x, y, z) => Spillway(y, z) ? Make.None : Make.Stone);
                Play(sim, g, driver, 300);
                int Count(int y) { int n = 0; for (int x = 1; x < StepDamX; x++) for (int z = StepValleyZ0; z <= StepValleyZ1; z++) if (F.IsSource(w.Get(x, y, z)) && y > StepSurface(x)) n++; return n; }
                int before = Count(crest), overBefore = Count(crest + 1);
                bool ended = H2DamPools.Running == 0 && !H2DamPools.HasPending;
                // a block far off starts nothing; one on the crest's bank end (it touches no river water) starts the pool again
                var started = new List<bool>();
                foreach (var (x, y, z) in new[] { (5, 20, StepValleyZ0), (StepDamX, crest + 1, StepValleyZ0), (StepDamX + 1, StepSurface(StepDamX + 1) + 1, StepValleyZ0) })
                {
                    sim.PlaceStone(x, y, z);
                    driver.OnPlace(g, new BlockPos(x, y, z));
                    driver.OnTick(g, 0.5f);
                    started.Add(H2DamPools.Running > 0);
                    Play(sim, g, driver, 120);
                }
                Check(ended && !started[0] && started[1], $"dam pool ended: a block placed at its dam starts it again, one far off does not ({ended}, {string.Join(", ", started)})");
                Check(before > 0 && Count(crest) == before && Count(crest + 1) == overBefore && H2DamPools.Running == 0,
                    $"dam already running over: a block placed at it raises nothing ({before} at the crest, {overBefore} over it; then {Count(crest)}, {Count(crest + 1)})");
            }
            // the next layer reads open at the plan because water still runs into a hollow under it (a pit filling beside the
            // stream): the pool looks again and fills when the hollow is full (coordinator's review, HY-0031)
            foreach (bool settles in new[] { true, false })
            {
                var (w, sim, g) = SteppedStream();
                var driver = SoilDriver();
                int px = StepDamX - 6, pz = StepValleyZ0;
                BuildDam(w, sim, g, driver, StepDamX, StepDamX, bed, crest, StepValleyZ0, StepValleyZ1, (x, y, z) => Spillway(y, z) ? Make.None : Make.Stone);
                // a hollow in the bank under the pool's next layer, with water running into it; it becomes still water only later
                w.SetSolid(px, bed, pz, false);
                w.SetFluid(px, bed, pz, F.Make(F.Water, F.E, 5));
                int ticks = 0;
                for (; ticks < 600 && H2DamPools.Running > 0; ticks++)
                {
                    driver.OnTick(g, 0.5f);
                    if (ticks == 30 && settles) w.SetFluid(px, bed, pz, F.Make(F.Water, F.Still, 7));
                    if (!settles && w.Get(px, bed, pz) != 0 && F.IsSource(w.Get(px, bed, pz))) w.SetFluid(px, bed, pz, F.Make(F.Water, F.E, 5));
                }
                Play(sim, g, driver, 120);
                bool over = w.Get(StepDamX, crest, StepZ0) != 0;
                Check(settles ? over : H2DamPools.Running == 0, settles
                    ? $"dam pool: a layer open while a hollow under it fills is planned again and fills ({ticks} ticks)"
                    : $"dam pool: a layer that stays open ends the pool after its looks ({ticks} ticks)");
            }
            // the brim marks only the lip, where the water would go over, and goes when the pool does (coordinator's review)
            {
                const int wide = 90;
                var (w, sim, g) = WideValley(wide);
                var driver = SoilDriver();
                int mid = 10 + wide / 2;
                DamWashout.Seconds = 180;
                // an island of soil on a stone foot in the pool, at the crest's height: water all round it, no drop beside it
                sim.PlaceStone(50, 9, mid + 20); driver.OnPlace(g, new BlockPos(50, 9, mid + 20));
                sim.PlaceStone(50, 10, mid + 20); g.Placed[(50, 10, mid + 20)] = SoilBlock; driver.OnPlace(g, new BlockPos(50, 10, mid + 20));
                BuildDam(w, sim, g, driver, StepDamX, StepDamX, 8, 10, 10, 9 + wide, (x, y, z) => Make.Soil);
                for (int i = 0; i < 900 && H2DamPools.Running > 0; i++) Play(sim, g, driver, 1);
                var wet = (System.Collections.IDictionary)typeof(DamWashout).GetField("wet", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                bool Brim((int, int, int) c) => wet.Contains(c) && (bool)wet[c].GetType().GetField("brim").GetValue(wet[c]);
                int Brims() { int n = 0; foreach (var v in wet.Values) if ((bool)v.GetType().GetField("brim").GetValue(v)) n++; return n; }
                bool crestBrim = Brim((StepDamX, 10, mid)), islandBrim = Brim((50, 10, mid + 20));
                Check(crestBrim && !islandBrim, $"soil dam brim: the crest is marked, an island in the pool is not ({crestBrim}, {islandBrim})");
                Play(sim, g, driver, 3 * 3600, () => H2DamPools.Running == 0 && PondDrains.Running == 0 && Brims() == 0);
                Check(Brims() == 0, $"soil dam brim: when the pool is gone no mark is left ({Brims()})");
            }
            // sand or gravel a player placed falls and slides as an entity: the place it comes to rest is remembered instead
            {
                var (w, sim, g) = SteppedStream();
                g.Placed[(30, 15, 47)] = SoilBlock;
                sim.PlaceStone(30, 15, 47);
                DamWashout.Placed(g, new BlockPos(30, 15, 47));
                sim.BreakBlock(30, 15, 47);
                g.Placed.Remove((30, 15, 47));
                sim.PlaceStone(31, 11, 47);
                g.Placed[(31, 11, 47)] = SoilBlock;
                bool fell = DamWashout.Falls(new BlockPos(30, 15, 47));
                DamWashout.Fell(g, new BlockPos(30, 15, 47), new BlockPos(31, 11, 47));
                Check(fell && !DamWashout.Falls(new BlockPos(30, 15, 47)) && DamWashout.Falls(new BlockPos(31, 11, 47)) && DamWashout.Remembered == 1,
                    "soil dam: a placed block that fell is remembered where it came to rest");
                // HY-0044: another one is put in its old place before it lands
                void Put(int x, int y) { sim.PlaceStone(x, y, 47); g.Placed[(x, y, 47)] = SoilBlock; }
                Put(30, 15);
                DamWashout.Placed(g, new BlockPos(30, 15, 47));
                sim.BreakBlock(30, 15, 47);
                Put(30, 15);
                DamWashout.Placed(g, new BlockPos(30, 15, 47));
                Put(32, 11);
                DamWashout.Fell(g, new BlockPos(30, 15, 47), new BlockPos(32, 11, 47));
                Check(DamWashout.Falls(new BlockPos(30, 15, 47)) && DamWashout.Falls(new BlockPos(32, 11, 47)) && DamWashout.Remembered == 3,
                    "soil dam: a block put back where one fell from is remembered too");
            }

            // at the cap every second block is forgotten, wet or not, and the cap holds (Codex, 11ed302)
            {
                var (w, sim, g) = SteppedStream();
                for (int i = 0; i < DamWashout.MaxPlaced; i++)
                {
                    int x = 1 + i % 90, z = StepZ0 + i / 90 % 2, y = 30 + i / 180;
                    g.Placed[(x, y, z)] = SoilBlock;
                    DamWashout.Placed(g, new BlockPos(x, y, z));
                    if (i % 2 == 0) DamWashout.WaterAt(new BlockPos(x, y + 1, z));
                }
                int full = DamWashout.Remembered, wetFull = DamWashout.Washing;
                g.Placed[(5, 20, 45)] = SoilBlock;
                DamWashout.Placed(g, new BlockPos(5, 20, 45));
                Check(full == DamWashout.MaxPlaced && wetFull == DamWashout.MaxPlaced / 2 && DamWashout.Remembered <= DamWashout.MaxPlaced / 2 + 1
                    && DamWashout.Washing <= DamWashout.Remembered, $"soil dam: the cap halves what is remembered, wet ones too ({full}, {wetFull} wet; then {DamWashout.Remembered}, {DamWashout.Washing} wet)");
                g.Placed.Clear();
            }
            DamWashout.Seconds = 180;
            DamWashout.ResetWorld();
            DamCaseEnd();
        }
    }
}
