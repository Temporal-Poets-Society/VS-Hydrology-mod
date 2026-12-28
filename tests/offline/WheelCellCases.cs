// P6 (1) (HY-0030): vanilla's rule at a wheel (WheelCells).
using System;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        static readonly BlockPos wheelAt = new(1, 1, 1);

        /// <summary>One wheel's touch; <paramref name="calmed"/>: the cell was rapid.</summary>
        static void Touch(int x, int y, int z, long now, bool calmed = false)
        {
            WheelCells.Turns(wheelAt, now);
            WheelCells.Touch(wheelAt, new BlockPos(x, y, z), calmed, now);
        }

        /// <summary>
        /// P6 (1). The set: a touched cell lasts 2 s, in its dimension only; a new world starts empty; expired cells go at the
        /// tick after 2 s; it never holds more than its cap; a look-up costs the same with 60,000 cells as with 10. The
        /// rules: H4's CheckSource and FollowFeeder, H2's TryFill and H7's TryRelax each act on a cell, leave the same cell
        /// alone while a wheel has touched it, and act again once the touch has lapsed. HY-0072: rapid water the wheel calmed is
        /// given back by the driver's tick once it lets go, three times at most while it turns and again when it stops.
        /// </summary>
        static void WheelCellsCase()
        {
            WheelCells.ResetWorld();
            var sim0 = new Sim(new World(4, 4, 4), Sweep.Recommended(), 1);
            var g0 = new GameWorld(sim0);
            var at = new BlockPos(5, 5, 5);
            sim0.Now = 1000;
            Touch(5, 5, 5, sim0.Now);
            bool now = WheelCells.Touched(g0, at);
            sim0.Now = 2999;
            bool late = WheelCells.Touched(g0, at);
            bool other = WheelCells.Touched(g0, new BlockPos(5, 5, 5, 1)) || WheelCells.Touched(g0, new BlockPos(5, 6, 5));
            sim0.Now = 3000;
            bool lapsed = WheelCells.Touched(g0, at);
            Check(now && late && !other && !lapsed, $"wheel cells: a touch lasts 2 s, at its cell and dimension only ({now}, {late}, {other}, {lapsed})");
            Touch(5, 5, 5, sim0.Now);
            WheelCells.ResetWorld();
            Check(WheelCells.Count == 0 && !WheelCells.Touched(g0, at), "wheel cells: a new world starts with none");
            for (int i = 0; i < 100; i++) Touch(i, 5, 5, 0);
            Touch(0, 9, 0, WheelCells.LifeMs + 500);
            sim0.Now = WheelCells.LifeMs + 500;
            WheelCells.GiveBack(g0);
            Check(WheelCells.Count == 1, $"wheel cells: the tick takes the lapsed cells out ({WheelCells.Count} left)");
            WheelCells.ResetWorld();
            for (int i = 0; i < WheelCells.MaxCells + 10; i++) Touch(i, 0, 0, 0);
            Check(WheelCells.Count <= WheelCells.MaxCells, $"wheel cells: never more than {WheelCells.MaxCells} ({WheelCells.Count})");

            // O(1): the same look-ups (hits and misses) with 10 and with 60,000 cells
            double Lookups(int cells)
            {
                WheelCells.ResetWorld();
                for (int i = 0; i < cells; i++) Touch(i % 250, i / 250, 7, 0);
                sim0.Now = 1;
                var p = new BlockPos(0);
                int hits = 0;
                for (int i = 0; i < 200_000; i++) { p.Set(i % 250, i % 300, 7); if (WheelCells.Touched(g0, p)) hits++; }
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 1_000_000; i++) { p.Set(i % 250, i % 300, 7); if (WheelCells.Touched(g0, p)) hits++; }
                return sw.Elapsed.TotalMilliseconds + (hits < 0 ? 1 : 0);
            }
            double small = Lookups(10), large = Lookups(60_000);
            Check(large < Math.Max(small, 5) * 4 && large < 1000, $"wheel cells: 1 M look-ups take {small:0.0} ms with 10 cells, {large:0.0} ms with 60,000 (O(1))");
            Console.WriteLine($"wheel cells: 1 M look-ups {small:0.0} ms with 10 cells, {large:0.0} ms with 60,000");
            WheelCells.ResetWorld();

            bool h4 = H4Rapids.Enabled, relax = H7Settling.LevelRelax, fill = H2Filling.Enabled;
            H4Rapids.Enabled = true;
            H7Settling.LevelRelax = true;
            H2Filling.Enabled = true;
            EarthRiverQuery.Active = false;
            int src = F.Make(F.Water, F.Still, 7), rapid = F.Make(F.Rapid, F.Still, 7);
            // each scene once untouched (the rule acts), once touched (left alone), once after the touch lapsed (acts)
            void Three(string rule, Func<(World w, Sim sim, GameWorld g)> scene, BlockPos pos, Action<GameWorld> act, Func<World, bool> acted)
            {
                var (w, sim, g) = scene();
                act(g);
                bool control = acted(w);
                (w, sim, g) = scene();
                sim.Now = 10_000;
                WheelCells.Touch(wheelAt, pos, false, sim.Now);
                act(g);
                bool left = !acted(w);
                sim.Now += WheelCells.LifeMs;
                act(g);
                bool again = acted(w);
                WheelCells.ResetWorld();
                Check(control && left && again, $"wheel cells: {rule} acts ({control}), leaves a touched cell alone ({left}), acts once it lapsed ({again})");
            }
            // H4 CheckSource: a source beside a 3-block drop (H4H7Cases' ledge) turns rapid
            var edge = new BlockPos(9, 7, 14);
            Three("H4 CheckSource", () =>
            {
                var w = new World(40, 14, 40);
                w.FillSolid(0, 0, 0, 39, 3, 39);
                w.FillSolid(0, 4, 0, 9, 6, 39);
                w.FillSolid(4, 7, 12, 4, 8, 17); w.FillSolid(5, 7, 12, 9, 8, 12); w.FillSolid(5, 7, 17, 9, 8, 17);
                for (int x = 5; x <= 9; x++) for (int z = 13; z <= 16; z++) w.SetFluid(x, 7, z, src);
                var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1);
                return (w, sim, new GameWorld(sim));
            }, edge, g => H4Rapids.CheckSource(g, edge, g.Fluid(edge)), w => w.Get(9, 7, 14) == rapid);
            // H4 FollowFeeder: ordinary flowing water fed by a rapid source turns rapid
            var fed = new BlockPos(11, 4, 10);
            (World, Sim, GameWorld) Floor(Action<World> water)
            {
                var w = new World(20, 10, 20);
                w.FillSolid(0, 0, 0, 19, 3, 19);
                water(w);
                var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1);
                return (w, sim, new GameWorld(sim));
            }
            Three("H4 FollowFeeder", () => Floor(w => { w.SetFluid(10, 4, 10, rapid); w.SetFluid(11, 4, 10, F.Make(F.Water, F.E, 6)); }),
                fed, g => H4Rapids.FollowFeeder(g, fed), w => F.IsRapid(w.Get(11, 4, 10)));
            // H2 TryFill: a flowing cell between two sources in a walled trough fills
            int salt = F.Make(F.Salt, F.Still, 7), saltFlow = F.Make(F.Salt, F.Still, 6);
            var trough = new BlockPos(5, 4, 5);
            Three("H2 TryFill", () => Floor(w =>
            {
                w.FillSolid(0, 4, 0, 19, 4, 19);
                for (int x = 4; x <= 6; x++) w.SetSolid(x, 4, 5, false);
                w.SetFluid(4, 4, 5, salt); w.SetFluid(6, 4, 5, salt); w.SetFluid(5, 4, 5, saltFlow);
            }), trough, g => { H2Filling.ResetWorld(); H2Filling.TryFill(g, trough, g.Fluid(trough)); }, w => w.Get(5, 4, 5) == salt);
            // H7 TryRelax: a flowing cell of height 3 beside one of 6 is raised to 5
            var low = new BlockPos(5, 4, 5);
            var beh = new Vintagestory.GameContent.BlockBehaviorFiniteSpreadingLiquid();
            Three("H7 TryRelax", () => Floor(w => { w.SetFluid(4, 4, 5, F.Make(F.Water, F.E, 6)); w.SetFluid(5, 4, 5, F.Make(F.Water, F.E, 3)); }),
                low, g => H7Settling.TryRelax(beh, g, low, g.Fluid(low), null), w => F.Level(w.Get(5, 4, 5)) == 5);
            // HY-0072: rapid water settled in a race one block wide, and one cell of it calmed as a wheel does
            int settled = 0;
            void Calm(World w, Sim sim)
            {
                w.SetFluid(11, 4, 10, F.WithKind(settled, F.Water));
                Touch(11, 4, 10, sim.Now, calmed: true);
            }
            (World w, Sim sim, GameWorld g, ReleaseDriver driver, FakeFaults faults) Calmed()
            {
                var (w, sim, g) = Floor(v =>
                {
                    v.FillSolid(0, 4, 0, 19, 4, 19);
                    for (int x = 10; x <= 14; x++) v.SetSolid(x, 4, 10, false);
                    v.SetFluid(10, 4, 10, rapid);
                });
                g.Config.Vessels = false; // a race runs out at its end; this closed one is a pocket, which flooding fills
                WheelCells.ResetWorld();
                sim.WakeAll();
                bool still = sim.Settle();
                settled = w.Get(11, 4, 10);
                Check(still && F.IsRapid(settled) && !F.IsSource(settled), $"wheel cells: the race's water is settled and rapid ({still}, {settled:x})");
                Calm(w, sim);
                var faults = new FakeFaults();
                return (w, sim, g, new ReleaseDriver(new FakeFaults(), new FakeFaults(), () => true, () => true, _ => { }, _ => { }, wheelCells: faults), faults);
            }
            // how often the cell is given back in the time; turns: the wheel goes on, over dry cells; again: and calms it again
            int Backs(World w, Sim sim, GameWorld g, ReleaseDriver driver, int halfSeconds, bool turns, bool again)
            {
                int n = 0;
                for (int i = 0; i < halfSeconds; i++)
                {
                    if (turns) WheelCells.Turns(wheelAt, sim.Now);
                    driver.OnTick(g, 0.5f);
                    sim.Run(500);
                    if (!F.IsRapid(w.Get(11, 4, 10))) continue;
                    n++;
                    if (!again) break;
                    Calm(w, sim);
                }
                return n;
            }
            {
                var (w, sim, g, driver, faults) = Calmed();
                sim.Run(10_000);
                Check(!F.IsRapid(w.Get(11, 4, 10)), "wheel cells: a calmed cell stays calm while nothing gives it back (the control)");
            }
            foreach (bool turns in new[] { true, false })
            {
                var (w, sim, g, driver, faults) = Calmed();
                int early = Backs(w, sim, g, driver, 3, turns, false), back = Backs(w, sim, g, driver, 6, turns, false);
                Check(early == 0 && back == 1 && w.Get(11, 4, 10) == settled && faults.faults == 0,
                    $"wheel cells: a calmed cell is again as it was soon after its wheel let it go, not before (turning {turns}: {early}, {back}, {w.Get(11, 4, 10):x})");
                sim.Run(WheelCells.LifeMs);
                driver.OnTick(g, 0.5f);
                Check(WheelCells.Count == 0, $"wheel cells: none is kept once the wheel has stopped ({WheelCells.Count})");
            }
            {
                var (w, sim, g, driver, faults) = Calmed();
                int backs = Backs(w, sim, g, driver, 600, true, true); // 5 minutes
                Check(backs == WheelCells.MaxReturns, $"wheel cells: a cell its turning wheel takes again each time becomes the wheel's own ({backs} times in 5 minutes)");
                int stopped = Backs(w, sim, g, driver, 10, false, false);
                Check(stopped == 1, $"wheel cells: it is given back when the wheel stops ({stopped})");
            }
            {
                var (w, sim, g, driver, faults) = Calmed();
                for (int i = 0; i < 40; i++) { Touch(11, 4, 10, sim.Now); driver.OnTick(g, 0.5f); sim.Run(500); }
                Check(!F.IsRapid(w.Get(11, 4, 10)), "wheel cells: a cell the wheel touches every second stays the wheel's");
            }
            {
                var (w, sim, g, driver, faults) = Calmed();
                WheelCells.ResetWorld();
                Touch(11, 4, 10, sim.Now); // ordinary when the wheel came
                Check(Backs(w, sim, g, driver, 10, false, false) == 0, "wheel cells: water that was ordinary before stays so");
            }
            {
                var (w, sim, g, driver, faults) = Calmed();
                faults.off = true;
                int back = Backs(w, sim, g, driver, 10, false, false);
                Check(back == 0, "wheel cells: with their breaker off the tick leaves them");
                w.SetFluid(11, 4, 10, 0);
                faults.off = false;
                driver.OnTick(g, 0.5f);
                Check(faults.faults == 0 && WheelCells.Count == 0 && w.Get(11, 4, 10) == 0, "wheel cells: a cell without water by then is let go");
            }
            {
                // the cell that drove the wheel on pre.5: a step's edge source in a rapids reach, rapid water running over it. H4
                // makes only the water's top rapid, so its own look leaves the calmed source ordinary
                var at2 = new BlockPos(5, 4, 5);
                var (w, sim, g) = Floor(v => { v.SetFluid(5, 4, 5, F.Make(F.Water, F.E, 7)); v.SetFluid(5, 5, 5, F.Make(F.Rapid, F.E, 4)); });
                WheelCells.ResetWorld();
                var river = EarthRiverQuery.IsRiver;
                var rapids = EarthRiverQuery.IsRapids;
                EarthRiverQuery.Active = true;
                EarthRiverQuery.IsRiver = EarthRiverQuery.IsRapids = _ => true;
                H4Rapids.CheckSource(g, at2, g.Fluid(at2));
                bool left = !F.IsRapid(w.Get(5, 4, 5));
                Touch(5, 4, 5, sim.Now, calmed: true);
                sim.Now += WheelCells.LifeMs;
                WheelCells.GiveBack(g);
                Check(left && w.Get(5, 4, 5) == F.Make(F.Rapid, F.E, 7), $"wheel cells: an edge source under running water is given back too ({left}, {w.Get(5, 4, 5):x})");
                H4Rapids.CheckSource(g, at2, g.Fluid(at2));
                Check(F.IsRapid(w.Get(5, 4, 5)), "wheel cells: and H4 leaves it rapid");
                EarthRiverQuery.Active = false;
                EarthRiverQuery.IsRiver = river;
                EarthRiverQuery.IsRapids = rapids;
            }
            WheelCells.ResetWorld();
            H4Rapids.Enabled = h4;
            H7Settling.LevelRelax = relax;
            H2Filling.Enabled = fill;
            H2Filling.ResetWorld();
        }
    }
}
