// HY-0052 (decision 0013): a dammed river covers a level up to its outlet before its water leaves there.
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
        const int Lake = BlockedPlain + 1, StripZ0 = 31, StripZ1 = 48, NearBox = 64;

        /// <summary>Poland's shape (HY-0052): the river runs full to its banks, a strip of land level with it on both sides, then banks two
        /// blocks high; the strip goes on upstream past the land that rises near a dam.</summary>
        static (World w, Sim sim, GameWorld g) StripRiver(bool closed = false)
        {
            var (w, sim, g) = BlockedRiver(lowRiver: false, hollow: false);
            for (int x = 1; x <= 140; x++) for (int z = BlockedZ0; z <= BlockedZ1; z++) w.SetFluid(x, BlockedPlain, z, F.Make(F.Water, F.Still, 7));
            w.FillSolid(1, Lake, 1, 140, Lake + 1, StripZ0 - 1);
            w.FillSolid(1, Lake, StripZ1 + 1, 140, Lake + 1, 74);
            if (closed) w.FillSolid(0, Lake, 0, 0, Lake + 1, 74);
            EarthRiverQuery.Surface = q => BlockedPlain;
            sim.WakeAll();
            Check(sim.Settle(600_000, 3_000_000), "strip river: settles");
            return (w, sim, g);
        }

        static void LakeTicks(Sim sim, GameWorld g, int ticks, Action<int> each = null)
        {
            for (int t = 0; t < ticks; t++)
            {
                H2DamPools.Tick(g, 0.5f); PondDrains.Tick(g, 0.5f); DamStreams.Tick(g, 0.5f); sim.Run(500);
                each?.Invoke(t);
            }
        }

        static int Standing(World w, int y, int x0, int x1)
        {
            int n = 0;
            for (int x = x0; x <= x1; x++) for (int z = 1; z <= 118; z++) if (F.IsSource(w.Get(x, y, z))) n++;
            return n;
        }

        static void OpenDam(World w, Sim sim, GameWorld g)
        {
            for (int y = 13; y >= 7; y--)
                for (int z = BlockedZ0; z <= BlockedZ1; z++)
                {
                    sim.BreakBlock(BlockedX, y, z);
                    PondRelease.Opened(g, new BlockPos(BlockedX, y, z));
                    DamStreams.Broken(g, new BlockPos(BlockedX, y, z));
                }
        }

        static void DamLakeCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            var poolLog = H2DamPools.Log;
            DamStreams.Log = lines.Add;
            H2DamPools.Log = l => lines.Add("P: " + l);
            int most = H2DamPools.MaxLayer;
            foreach (var (name, z0, z1, clip) in new[]
            {
                ("a gap at each end", StripZ0 + 1, StripZ1 - 1, false), ("a gap at one end", StripZ0, StripZ1 - 1, false),
                ("a level too big, a gap at each end", StripZ0 + 1, StripZ1 - 1, true),
            })
            {
                H2DamPools.MaxLayer = clip ? 1300 : most;
                lines.Clear();
                var (w, sim, g) = StripRiver(!clip);
                var before = (int[])w.Fluid.Clone();
                BlockRiver(w, sim, g, z0, z1);
                int gaps = StripZ1 - StripZ0 + 1 - (z1 - z0 + 1), room = (clip ? NearBox : BlockedX - 1) * (StripZ1 - StripZ0 + 1) + gaps, early = 0, half = 0;
                // saved and loaded on the way: while the lake fills, and with the stream running
                LakeTicks(sim, g, 1200, t =>
                {
                    if (DamStreams.Cells > 0 && Standing(w, Lake, 1, BlockedX) < room) early++;
                    if (t == 8)
                    {
                        // the server restarts while the lake fills: the pools are gone, the streams come from the save
                        half = Standing(w, Lake, 1, BlockedX);
                        var save = PondDrains.Save();
                        H2DamPools.ResetWorld();
                        DamStreams.ResetWorld();
                        PondDrains.Load(save);
                    }
                    else if (t % 37 == 36) PondDrains.Load(PondDrains.Save());
                });
                Check(half > 0 && half < room, $"{name}: the restart comes while the lake fills ({half} of {room})");
                sim.Settle(600_000, 3_000_000);
                string map = StreamMap(w, 10, 100, 28, 51), log = string.Join(" | ", lines);
                int lake = Standing(w, Lake, 1, BlockedX), past = Standing(w, Lake, BlockedX + 1, 140), over = Standing(w, Lake + 1, 1, 140);
                Check(lake == room, $"{name}: the water covers its level up to the outlet ({lake} of {room}; {log})\n{map}");
                Check(past == 0 && over == 0, $"{name}: no lake past the wall ({past}) or above the outlet ({over})");
                Check(DamStreams.Running == 0 && DamStreams.Cells > 0 && DamStreams.EndsIn(q => q.X > BlockedX && q.X < BlockedX + 16 && q.Y == Lake && q.Z >= BlockedZ0 - 1 && q.Z <= BlockedZ1 + 1),
                    $"{name}: a stream from the gap to the river below ({DamStreams.Cells} cells; {log})\n{map}");
                Check(DamStreams.StartsIn(q => q.X >= BlockedX && q.X <= BlockedX + 1 && q.Y == Lake && (q.Z < z0 || q.Z > z1)), $"{name}: the stream starts at the outlet\n{map}");
                Check(early == 0, $"{name}: the level fills before the stream starts ({early} ticks early)");
                Console.WriteLine(name + "\n" + map);

                // a block put on the wall later starts its pool again: nothing changes
                int cells = DamStreams.Cells;
                H2DamPools.Touched(g, new BlockPos(BlockedX, 13, BlockedZ0));
                LakeTicks(sim, g, 200);
                Check(Standing(w, Lake, 1, BlockedX) == room && Standing(w, Lake + 1, 1, 140) == 0 && DamStreams.Cells == cells,
                    $"{name}: stays when its dam is touched ({Standing(w, Lake, 1, BlockedX)} of {room}, {DamStreams.Cells} of {cells} stream cells)");

                OpenDam(w, sim, g);
                PondDrains.RunAll(g);
                LakeTicks(sim, g, 800);
                sim.Settle(600_000, 3_000_000);
                int changed = Enumerable.Range(0, before.Length).Count(i => before[i] != w.Fluid[i]
                    && !(i % w.SX == BlockedX && i / w.SX / w.SZ <= BlockedPlain && w.Fluid[i] != 0)); // where the wall stood, the river runs in again
                Check(changed == 0 && DamStreams.Count == 0, $"{name}, opened: the water as it was ({changed} cells differ, {DamStreams.Count} records)\n{StreamMap(w, 10, 100, 28, 51)}");
            }

            H2DamPools.MaxLayer = most;

            // the gaps closed later: the water rises on, over the whole closed valley
            {
                lines.Clear();
                var (w, sim, g) = StripRiver(true);
                BlockRiver(w, sim, g, StripZ0 + 1, StripZ1 - 1);
                LakeTicks(sim, g, 1200);
                foreach (int z in new[] { StripZ0, StripZ1 })
                    for (int y = Lake; y <= 13; y++) { sim.PlaceStone(BlockedX, y, z); DamMarks.Placed(g, new BlockPos(BlockedX, y, z)); H2DamPools.Touched(g, new BlockPos(BlockedX, y, z)); sim.Run(50); }
                LakeTicks(sim, g, 2400);
                int second = Standing(w, Lake + 1, 1, BlockedX - 1);
                Check(second >= 48 * (StripZ1 - StripZ0 + 1), $"gaps closed later: the water rises on ({second} on the second layer; {string.Join(" | ", lines)})");
            }

            // a wall that ends on open flat land: open along a wide front, the level is not laid and the water leaves as a stream
            {
                lines.Clear();
                var (w, sim, g) = BlockedRiver(hollow: false);
                BlockRiver(w, sim, g, 30, 49);
                LakeTicks(sim, g, 1200);
                int lake = Standing(w, Lake, 1, 140);
                Check(lake == 0 && DamStreams.Cells > 10 && DamStreams.Running == 0, $"a wide open front: no lake over the plain ({lake}), a stream ({DamStreams.Cells} cells; {string.Join(" | ", lines)})");
            }

            // that open front closed later but for a gap at the wall's end: the level is asked for again and laid
            foreach (bool broken in new[] { false, true })
            {
                lines.Clear();
                var (w, sim, g) = BlockedRiver(hollow: false);
                BlockRiver(w, sim, g, 30, 48);
                LakeTicks(sim, g, 200);
                int open = Standing(w, Lake, 1, 140);
                void Wall(int x, int z) { for (int y = Lake; y <= Lake + 1; y++) { if (w.Get(x, y, z) != 0) w.SetFluid(x, y, z, 0); sim.PlaceStone(x, y, z); } }
                for (int x = 1; x <= BlockedX; x++) { Wall(x, 29); Wall(x, 50); }
                for (int z = 29; z <= 50; z++) Wall(1, z);
                Wall(BlockedX, 30 - 1);
                var end = new BlockPos(BlockedX, 13, BlockedZ1);
                if (broken) DamStreams.Broken(g, new BlockPos(BlockedX - 1, Lake, BlockedZ0)); else H2DamPools.Touched(g, end);
                int room = 78 * 20 + 1, early = 0;
                // the old stream, from the river's own height, runs on until the level is full
                LakeTicks(sim, g, 1200, t => { if (DamStreams.RunsFrom(Lake) && Standing(w, Lake, 1, 140) < room) early++; });
                int lake = Standing(w, Lake, 1, 140);
                Check(early == 0 && DamStreams.Running == 0 && DamStreams.Cells > 0 && DamStreams.RunsFrom(Lake) && DamStreams.StartsIn(q => q.X >= BlockedX && q.X <= BlockedX + 1 && q.Y == Lake && q.Z == 49)
                    && DamStreams.EndsIn(q => q.X > BlockedX && q.X < BlockedX + 16 && q.Z >= BlockedZ0 - 1 && q.Z <= BlockedZ1 + 1),
                    $"an open front closed to a gap, {(broken ? "a block broken" : "a block placed")}: the stream starts from the filled level at the gap ({early} ticks early, {DamStreams.Cells} cells)\n{StreamMap(w, 1, 100, 25, 55)}");
                Check(open == 0 && lake == room, $"an open front closed to a gap, {(broken ? "a block broken" : "a block placed")}: the level is laid now ({open}, then {lake} of {room}; {string.Join(" | ", lines)})\n{StreamMap(w, 1, 100, 25, 55)}");
            }

            // the way out falls to a lower flat plain with no river: the lake at the outlet is its shallow lake, and no layer is laid on it
            {
                lines.Clear();
                int flatReach = WaySearch.FlatReach;
                WaySearch.FlatReach = 16;
                var (w, sim, g) = StripRiver(true);
                for (int x = 1; x <= 139; x++) for (int z = 2; z <= 26; z++) for (int y = Lake - 2; y <= Lake + 1; y++) w.SetSolid(x, y, z, false);
                for (int z = 27; z <= 30; z++) for (int y = Lake; y <= Lake + 1; y++) w.SetSolid(40, y, z, false);
                try { BlockRiver(w, sim, g, StripZ0, StripZ1); LakeTicks(sim, g, 2400); }
                finally { WaySearch.FlatReach = flatReach; }
                int lake = Standing(w, Lake, 1, BlockedX - 1), over = Standing(w, Lake + 1, 1, 140);
                int outside = StandingIn(w, Lake, 1, 140, 1, 26), plain = StreamWet(w, 2, 26, false);
                Check(outside == 0 && plain > 0 && DamStreams.Running == 0, $"a lower flat plain past the outlet: only the stream runs down to it ({outside} standing there at the level, {plain} flowing)");
                Check(lake == 79 * 18 + 4 && StandingIn(w, Lake, 1, BlockedX - 1, StripZ0, StripZ1) == 79 * 18 && over == 0 && lines.Any(l => l.Contains("shallow lake")), $"a lower flat plain past the outlet: the lake stays one layer ({lake}, {over} above it; {string.Join(" | ", lines)})\n{StreamMap(w, 10, 100, 0, 51)}");
            }
            H2DamPools.Log = poolLog;
            DamStreams.Log = null;
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }
    }
}
