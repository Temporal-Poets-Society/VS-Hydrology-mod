// HY-0068: how soon the water rises at a dam a player builds block by block, and what the player is told.
using System;
using System.Collections.Generic;
using System.Linq;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        /// <summary>A block every 300 ms as a player builds, over a minute in all; then the first raised water within a few seconds of the last
        /// block. It took 30 s, and 30 s more for a river longer than the loaded land.</summary>
        static void DamSoonCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            var (poolLog, clock) = (H2DamPools.Log, HeldLevels.Clock);
            var lakes = new List<int>();
            // the pause: with the river half open, or closed up to its own surface and no higher
            foreach (string land in new[] { "flat banks", "the river longer than the loaded land" })
            foreach (bool closed in new[] { false, true })
            {
                lines.Clear();
                var told = new List<string>();
                DamNews.ResetWorld();
                DamNews.Tell = (who, key) => told.Add(who + " " + key.Replace("hydrology:dam-", ""));
                var (w, sim, g) = StripRiver();
                HeldLevels.Clock = () => sim.Now;
                H2DamPools.Log = DamStreams.Log = l => lines.Add($"{sim.Now / 1000.0:0.0}: {l}");
                // the server loads a column a second after it is asked for
                var has = new HashSet<(int, int)>();
                var coming = new List<(long at, int cx, int cz, Action done)>();
                if (land != "flat banks")
                {
                    g.Unloaded = q => q.X < 8 && !has.Contains((q.X >> 5, q.Z >> 5));
                    LandLoader.ResetWorld();
                    LandLoader.Load = (cx, cz, done) => coming.Add((sim.Now + 1000, cx, cz, done));
                }
                void Tick()
                {
                    foreach (var c in coming.Where(c => c.at <= sim.Now).ToList()) { coming.Remove(c); has.Add((c.cx, c.cz)); c.done(); }
                    LandLoader.Tick(g);
                    RoundTicks(sim, g, 1);
                    DamNews.Tick(sim.Now);
                }
                var wall = new List<BlockPos>();
                for (int y = 7; y <= 13; y++) for (int z = StripZ0; z <= StripZ1; z++) if (!w.IsSolid(BlockedX, y, z)) wall.Add(new BlockPos(BlockedX, y, z));
                int placed = 0, early = 0;
                while (placed < wall.Count)
                {
                    // the player stops for a while with the wall half built
                    if (placed == (closed ? 26 : 12))
                    {
                        Check(told.Count == 0, $"a dam being built, {land}: nothing is said ({string.Join(", ", told)})");
                        for (int t = 0; t < 60; t++) Tick();
                        if (!closed) Check(told.SequenceEqual(new[] { "builder open" }), $"a dam left open, {land}: its builder is told once ({string.Join(", ", told)})");
                    }
                    var b = wall[placed++];
                    if (w.IsSolid(b.X, b.Y, b.Z)) continue;
                    sim.PlaceStone(b.X, b.Y, b.Z);
                    DamNews.Hand = "builder";
                    DamMarks.Placed(g, b);
                    DamNews.Hand = null;
                    if (placed % 2 == 0) Tick();
                }
                early = Standing(w, Lake, 1, BlockedX - 1);
                long last = sim.Now, first = -1;
                for (int t = 0; t < 240 && first < 0; t++)
                {
                    Tick();
                    if (Standing(w, Lake, BlockedX - 16, BlockedX - 1) > early) first = sim.Now - last;
                }
                for (int t = 0; t < 240; t++) Tick();
                Check(told.Count(k => k == "builder rises") == 1 && told.Count == told.Distinct().Count(), $"a dam closed, {land}: its builder is told once that the water rises ({string.Join(", ", told)})");
                Console.WriteLine($"told, {land}: {string.Join(", ", told)}");
                Console.WriteLine($"a dam built block by block, {land}: water {first / 1000.0:0.0} s after the last block; {string.Join(" | ", lines)}");
                lakes.Add(Standing(w, Lake, BlockedX - NearBox, BlockedX - 1));
                if (!closed) Check(first > 0 && first <= 8000, $"a dam built block by block, {land}: the water rises at it {first / 1000.0:0.0} s after the last block ({early} blocks before; {string.Join(" | ", lines)})");
            }
            Check(lakes[0] == lakes[1] && lakes[2] == lakes[3] && lakes[0] > 0, $"a dam that filled while it was built ends with the same water as one closed at once ({string.Join(", ", lakes)})");
            LandLoader.Load = null;
            LandLoader.ResetWorld();
            DamStreams.Log = null;
            DamNews.Tell = null;
            (H2DamPools.Log, HeldLevels.Clock) = (poolLog, clock);
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }
    }
}
