// P6 (2) (HY-0030): a player's block on a rapid source (RapidSources).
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
        /// <summary>
        /// P6 (2), through the place handler as the game's place event runs it. 1.23 keeps a rapid source under a placed block
        /// (the scene writes it back under the solid cell): a full block clears it, also a flowing-labelled rapid source; a slab
        /// and a fence (no SidesAndBase) keep it, as 1.22 did; an ordinary source and flowing rapid water are vanilla's to keep
        /// or clear. With H2's fill and its release off it still clears; with its own breaker off it does not. A block set
        /// without the place event (world generation, another mod) keeps the source, also through the driver's ticks and the
        /// liquid updates.
        /// </summary>
        static void RapidPlaceCase()
        {
            int rapid = F.Make(F.Rapid, F.Still, 7), rapidE = F.Make(F.Rapid, F.E, 7), src = F.Make(F.Water, F.Still, 7), rapid6 = F.Make(F.Rapid, F.E, 6);
            var release = new FakeFaults();
            var rapidFaults = new FakeFaults();
            bool fill = true;
            var driver = new ReleaseDriver(release, new FakeFaults(), () => fill, () => true, _ => { }, _ => { }, rapidFaults);
            var w = new World(30, 10, 10);
            w.FillSolid(0, 0, 0, 29, 3, 9);
            var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1);
            var g = new GameWorld(sim);
            var slab = new Block { Barrier = 0.5f, SidesAndBase = false };
            var fence = new Block { Barrier = 0f, SidesAndBase = false };
            // a placed block: full ones are solid cells with the fluid 1.23 kept; shaped ones stay open cells
            int Place(int x, int fluid, Block shaped = null, bool player = true)
            {
                if (shaped == null) w.SetSolid(x, 4, 5, true);
                else g.Placed[(x, 4, 5)] = shaped;
                w.SetFluid(x, 4, 5, fluid);
                if (player) driver.OnPlace(g, new BlockPos(x, 4, 5));
                return w.Get(x, 4, 5);
            }
            Check(Place(2, rapid) == 0, "rapid sources: a full block on a rapid source clears it");
            Check(Place(4, rapidE) == 0, "rapid sources: a full block on a flowing-labelled rapid source (rapidwater-e-7) clears it");
            Check(Place(6, rapid, slab) == rapid, "rapid sources: a slab keeps the rapid source");
            Check(Place(8, rapid, fence) == rapid, "rapid sources: a fence keeps the rapid source");
            Check(Place(10, src) == src, "rapid sources: an ordinary source is vanilla's to clear, not this rule's");
            Check(Place(12, rapid6) == rapid6, "rapid sources: flowing rapid water is vanilla's to clear, not this rule's");
            fill = false;
            release.off = true;
            Check(Place(14, rapid) == 0 && rapidFaults.faults == 0, "rapid sources: cleared with H2's fill and its release off");
            fill = true;
            release.off = false;
            rapidFaults.off = true;
            Check(Place(16, rapid) == rapid, "rapid sources: its own breaker off, the source stays");
            rapidFaults.off = false;
            Check(Place(18, rapid, player: false) == rapid, "rapid sources: a block set without the place event keeps the source");
            for (int i = 0; i < 4; i++) { driver.OnTick(g, 0.5f); sim.Run(500); }
            sim.WakeAll();
            sim.Run(2000);
            Check(w.Get(18, 4, 5) == rapid, $"rapid sources: still there after ticks and liquid updates ({F.Name(w.Get(18, 4, 5))})");
        }
    }
}
