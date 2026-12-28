// HY-0069: a block set in a river earlier (a pier, a first try, gone again or not) does not take the place of the dam built after it.
using System.Collections.Generic;
using System.Linq;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.MathTools;

namespace Issue20Tests
{
    public static partial class Suite
    {
        static void DamPierCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            var (poolLog, clock, rate) = (H2DamPools.Log, HeldLevels.Clock, PondDrains.DrainRate);
            int alone = 0;
            // the earlier dam stood and its lake ran out, or a block was set just before the wall: the old place may still be at work
            foreach (string before in new[] { "nothing", "a block just before", "a pier just before", "a pier in an older dam's lake, both gone", "a pier in an older dam's lake, the dam gone" })
            foreach (int away in before == "nothing" ? new[] { 0 } : new[] { -33, -12 })
            {
                lines.Clear();
                PondDrains.DrainRate = 0;
                var (w, sim, g) = StripRiver();
                HeldLevels.Clock = () => sim.Now;
                H2DamPools.Log = DamStreams.Log = PondRelease.Log = l => lines.Add($"{sim.Now / 1000.0:0.0}: {l}");
                bool older = before.Contains("older");
                var told = new List<string>();
                DamNews.ResetWorld();
                DamNews.Tell = (who, key) => told.Add(key.Replace("hydrology:dam-", ""));
                void Ticks(int n) { for (int i = 0; i < n; i++) { RoundTicks(sim, g, 1); DamNews.Tick(sim.Now); } }
                void Set(BlockPos b) { DamNews.Hand = "builder"; DamMarks.Placed(g, b); DamNews.Hand = null; }
                void Wall()
                {
                    for (int y = 7; y <= 13; y++) for (int z = StripZ0; z <= StripZ1; z++)
                        if (!w.IsSolid(BlockedX, y, z)) { sim.PlaceStone(BlockedX, y, z); Set(new BlockPos(BlockedX, y, z)); if (z % 2 == 0) Ticks(1); }
                }
                if (older) { Wall(); Ticks(600); }
                var pier = Enumerable.Range(38, before.Contains("pier") ? 3 : before == "nothing" ? 0 : 1).Select(z => new BlockPos(BlockedX + away, older ? Lake : BlockedPlain, z)).ToList();
                foreach (var c in pier) { sim.PlaceStone(c.X, c.Y, c.Z); Set(c); Ticks(1); }
                if (older)
                {
                    Ticks(30);
                    if (before.EndsWith("both gone")) foreach (var c in pier) { RoundBreak(sim, g, c); Ticks(1); }
                    PondDrains.DrainRate = 1;
                    for (int y = 13; y >= 7; y--) for (int z = BlockedZ0; z <= BlockedZ1; z++) RoundBreak(sim, g, new BlockPos(BlockedX, y, z));
                    for (int i = 0; i < 20 && (i == 0 || PondDrains.Running > 0); i++) Ticks(200);
                    lines.Add("the wall again");
                }
                told.Clear();
                Wall();
                Ticks(900);
                Check(!told.Contains("open") && (older || told.Contains("rises")), $"a dam {away} blocks from {before}: its builder is not told that the river runs past it ({string.Join(", ", told)})");
                int lake = Standing(w, Lake, 1, BlockedX - 1), own = pier.Count(c => c.Y == Lake && w.IsSolid(c.X, c.Y, c.Z));
                if (away == 0) alone = lake;
                Check(alone > 500 && lake >= alone - own && DamStreams.Cells > 0, $"a dam {away} blocks from {before}: its lake and stream come ({lake} of {alone}, {DamStreams.Cells} stream cells; {string.Join(" | ", lines)})");
            }
            PondRelease.Log = null;
            DamNews.Tell = null;
            DamNews.ResetWorld();
            PondDrains.DrainRate = rate;
            DamStreams.Log = null;
            (H2DamPools.Log, HeldLevels.Clock) = (poolLog, clock);
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }
    }
}
