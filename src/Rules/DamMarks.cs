using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>H2 release: dams. A block a player places wakes the reach it may close, and beside one of Earth's rivers
    /// marks the columns a dam can back up (decision 0009) and starts H2DamPools (decision 0010).</summary>
    public static class DamMarks
    {
        static readonly BlockFacing[] H = BlockFacing.HORIZONTALS;

        static BlockPos placeN, placeA, markC;

        /// <summary>River columns a player's block has touched (decision 0009): only there may water stand above Earth's
        /// generated river surface, and only where it is held. Kept for the session (bounded): a placed block marks its reach
        /// again after a restart; water raised before stays where it stands.</summary>
        static readonly HashSet<(int, int, int)> dammed = new();

        const int MaxDammed = 1 << 20;

        public static bool Dammed(BlockPos pos) => dammed.Count > 0 && dammed.Contains((pos.dimension, pos.X, pos.Z));

        internal static void ResetWorld() { dammed.Clear(); markCapLogged = false; }

        static bool markCapLogged;

        [System.ThreadStatic] static BlockReader reader;

        static readonly CellSet placeBody = new(), placeWoken = new();

        static readonly List<BlockPos> placeWake = new();

        const int MaxReach = 4096;

        /// <summary>Blocks below a placed block where the reach it closes may lie: a dam is built up from the bed.</summary>
        internal const int DamDepth = 4;

        /// <summary>
        /// Dams (decision 0008): wakes the flowing water over and beside the reaches a placed block may close (the sources
        /// beside it and below it, a dam being built up from the bed), so H2 asks about them again: a closed reach fills to
        /// the dam's top (decision 0006), and one more layer spills over the crest when a lake or river feeds it, so H4 makes
        /// rapids there. Removing the dam is a pond's opening (<see cref="PondRelease.Opened(IWorldAccessor, BlockPos)"/>). Returns the
        /// cells woken.
        /// </summary>
        public static int Placed(IWorldAccessor world, BlockPos pos)
        {
            if (!PondRelease.Enabled || !H2Filling.Enabled || pos.Y < 1) return 0;
            H2DamPools.Touched(world, pos);
            var ba = world.BlockAccessor;
            // scratch reused: every block a player places comes here, nearly all of them away from water
            var body = placeBody;
            var woken = placeWoken;
            var wake = placeWake;
            body.Clear(); woken.Clear(); wake.Clear();
            var n = placeN ??= new BlockPos(0);
            n.dimension = pos.dimension;
            for (int d = 0; d <= DamDepth && pos.Y - d >= 1; d++)
                for (int i = 0; i < H.Length; i++)
                {
                    n.Set(pos.X, pos.Y - d, pos.Z).Add(H[i]);
                    var f = Liquids.Fluid(ba, n);
                    if (Liquids.Handles(f) && Liquids.IsSource(f)) body.Add(n.X, n.Y, n.Z);
                }
            if (body.Count == 0) return 0;
            var a = placeA ??= new BlockPos(0);
            a.dimension = pos.dimension;
            // while unbound no river is read at all: a world without Earth is never bound, and its placements make no entries
            if (EarthRiverQuery.Active && pos.dimension == 0)
            {
                var mark = MarkDammed(ba, pos, a);
                if (mark != Mark.NoRiver) DamNews.Placed(pos.dimension, pos.X, pos.Z, world.ElapsedMilliseconds);
                if (mark == Mark.Marked) H2DamPools.Dammed(world, pos, markTop, markCols, markRiver);
                else if (mark == Mark.CannotAsk) H2DamPools.WaitUnasked(world, pos);
            }
            var r = (reader ??= new BlockReader()).Start(ba);
            for (int next = 0; next < body.Count; next++)
            {
                var (x, y, z) = body[next];
                a.Set(x, y, z);
                var solid = r.Solid(a, out var src); // read once for the five faces
                foreach (var face in BlockFacing.ALLFACES)
                {
                    if (face == BlockFacing.DOWN) continue;
                    n.Set(a).Add(face);
                    if (body.Contains(n.X, n.Y, n.Z) || !r.Passes(solid, a, n, face, out var f)) continue;
                    if (!Liquids.Same(f, src)) continue;
                    if (Liquids.IsSource(f))
                    {
                        if (body.Count >= MaxReach) continue;
                        body.Add(n.X, n.Y, n.Z);
                        continue;
                    }
                    if (woken.Add(n.X, n.Y, n.Z)) wake.Add(n.Copy());
                }
            }
            if (wake.Count == 0) return 0;
            // a dam is built a block at a time: the first block's wake is refused while the dam is open and that refusal is
            // remembered, so without forgetting it here the last block's wake got the old answer and nothing rose
            var box = HeldLevels.BoxAt(pos.X, pos.Y, pos.Z);
            foreach (var w in wake) HeldLevels.Grow(ref box, w.X, w.Y, w.Z);
            HeldLevels.ForgetHeldNear(pos.dimension, box, 1);
            int count = wake.Count;
            // copied out first, so nothing a liquid update starts can change the list under the loop
            var cells = wake.ToArray();
            wake.Clear();
            foreach (var w in cells) Liquids.Fluid(ba, w).OnNeighbourBlockChange(world, w, w.Copy());
            HydrologyStats.DamsWoken++;
            return count;
        }

        const int MaxMarkWalk = 16384;

        /// <summary>Columns: their cells have no height.</summary>
        static readonly CellSet markSeen = new();

        /// <summary>Columns the last mark walked.</summary>
        internal static int Walked => markSeen.Count;

        // MarkDammed walks the river surface beside the block across the columns whose own water reaches that height (the
        // pool and the pools upstream); pools downstream stand lower and stay unmarked, so a river ending in a closed hollow
        // below the dam is not raised by it. markCols: the columns walked; markRiver: a river source beside the block.
        static readonly List<(int x, int z)> markCols = new();

        static readonly BlockPos markRiver = new(0);

        /// <summary>The surface the last <see cref="MarkDammed"/> found beside the block.</summary>
        static int markTop;

        /// <summary>What a mark found. CannotAsk: a read got no answer, or the session's cap is reached; the dam then waits
        /// without spending its 20 minutes (the columns already marked stay marked).</summary>
        internal enum Mark { NoRiver, CannotAsk, Marked }

        /// <summary>A waiting dam asked again. Asked: the mark was answered and H2DamPools.Dammed ran.</summary>
        internal enum DamRetry { CannotAsk, Unbound, RulesOff, NoRiver, Asked }

        /// <summary>A waiting dam asked again: the columns are marked and the pool started, without the rest of
        /// <see cref="Placed"/> (its wake and forgetting ran when the block was placed).</summary>
        internal static DamRetry RetryDam(IWorldAccessor world, BlockPos pos)
        {
            markSeen.Clear();
            // the rules switched off or the query unbound: nothing can be asked, so the dam keeps waiting
            if (!PondRelease.Enabled || !H2Filling.Enabled) return DamRetry.RulesOff;
            if (!EarthRiverQuery.Active) return DamRetry.Unbound;
            if (pos.dimension != 0) return DamRetry.NoRiver;
            var a = placeA ??= new BlockPos(0);
            a.dimension = pos.dimension;
            var mark = MarkDammed(world.BlockAccessor, pos, a);
            if (mark == Mark.NoRiver) return DamRetry.NoRiver;
            if (mark == Mark.Marked)
            {
                H2DamPools.Retrying = true;
                try { if (H2DamPools.Dammed(world, pos, markTop, markCols, markRiver) != H2DamPools.Start.CannotAsk) return DamRetry.Asked; }
                finally { H2DamPools.Retrying = false; }
            }
            // a read that tripped the breaker unbound the query: the dam waits for a restart, not for an answer
            return EarthRiverQuery.Active ? DamRetry.CannotAsk : DamRetry.Unbound;
        }

        /// <summary>The river beside a dam's block, marked as <see cref="MarkDammed"/> does: its surface, its columns and its flow (0..7
        /// from north by east, -1 not known).</summary>
        /// <param name="look">The river may be the one below the dam: its columns are not kept as dammed.</param>
        internal static Mark RiverAt(IBlockAccessor ba, BlockPos pos, bool look, out int top, out List<(int x, int z)> cols, out int flow)
        {
            cols = markCols;
            top = 0;
            flow = -1;
            var mark = MarkDammed(ba, pos, new BlockPos(pos.dimension), look);
            if (mark != Mark.Marked) return mark;
            top = markTop;
            return RiverFlow(pos, top, out flow) ? mark : Mark.CannotAsk;
        }

        /// <summary>Columns beside the dam the river's way is read from: one at its edge may point into the bank.</summary>
        const int FlowColumns = 64, FlowNear = 16;

        static bool RiverFlow(BlockPos pos, int top, out int flow)
        {
            flow = -1;
            double east = 0, south = 0;
            var p = new BlockPos(pos.dimension);
            for (int i = 0, read = 0; i < markCols.Count && read < FlowColumns; i++)
            {
                var (x, z) = markCols[i];
                if (System.Math.Abs(x - pos.X) > FlowNear || System.Math.Abs(z - pos.Z) > FlowNear) continue;
                read++;
                EarthRiverQuery.At(p.Set(x, top, z), out _, out _, out _, out int way, out bool answered);
                if (!answered) return false;
                if (way < 0) continue;
                east += System.Math.Sin(way * System.Math.PI / 4);
                south -= System.Math.Cos(way * System.Math.PI / 4);
            }
            if (east * east + south * south > 0.01) flow = (int)System.Math.Round(System.Math.Atan2(east, -south) * 4 / System.Math.PI + 8) % 8;
            return true;
        }

        /// <summary>Set by <see cref="RiverSource"/> when a read got no answer.</summary>
        static bool markUnasked;

        static bool RiverSource(IBlockAccessor ba, BlockPos a)
        {
            if (!Liquids.IsSource(Liquids.Fluid(ba, a))) return false;
            bool river = EarthRiverQuery.RiverWater(a, out bool answered);
            if (!answered) markUnasked = true;
            return river;
        }

        static Mark MarkDammed(IBlockAccessor ba, BlockPos pos, BlockPos a, bool look = false)
        {
            markCols.Clear();
            markSeen.Clear();
            markUnasked = false;
            int top = int.MinValue;
            for (int i = 0; i < H.Length; i++)
            {
                a.Set(pos.X, pos.Y, pos.Z).Add(H[i]);
                for (int d = 0; d <= DamDepth && a.Y >= 1 && !RiverSource(ba, a) && !markUnasked; d++) a.Y--;
                if (markUnasked) return Mark.CannotAsk;
                if (!RiverSource(ba, a)) { if (markUnasked) return Mark.CannotAsk; continue; }
                do a.Y++; while (RiverSource(ba, a));
                // an unanswered height in the ascent would set the surface too low
                if (markUnasked) return Mark.CannotAsk;
                if (a.Y - 1 > top) { top = a.Y - 1; markRiver.dimension = pos.dimension; markRiver.Set(a.X, a.Y - 1, a.Z); }
            }
            if (top == int.MinValue) return Mark.NoRiver;
            // at the cap only a block beside a river waits (cannot ask); one beside other water is no dam
            if (dammed.Count >= MaxDammed)
            {
                if (!markCapLogged) { markCapLogged = true; PondRelease.Log?.Invoke($"Hydrology: {MaxDammed} river columns are marked for dams this session; no more are marked until the world restarts"); }
                return Mark.CannotAsk;
            }
            markTop = top;
            for (int i = 0; i < H.Length; i++)
            {
                a.Set(pos.X, top, pos.Z).Add(H[i]);
                if (Liquids.IsSource(Liquids.Fluid(ba, a))) markSeen.Add(a.X, 0, a.Z);
            }
            var c = markC ??= new BlockPos(0);
            c.dimension = pos.dimension;
            var r = (reader ??= new BlockReader()).Start(ba);
            for (int next = 0; next < markSeen.Count; next++)
            {
                var (x, _, z) = markSeen[next];
                a.Set(x, top, z);
                // an unanswered column would end the walk there and start a pool short of the river
                if (!EarthRiverQuery.RiverWater(a, out bool answered)) { if (!answered) return Mark.CannotAsk; continue; }
                if (!look) dammed.Add((pos.dimension, x, z));
                markCols.Add((x, z));
                if (dammed.Count >= MaxDammed) return Mark.CannotAsk;
                var solid = r.Solid(a); // read once for the four sides
                for (int i = 0; i < H.Length; i++)
                {
                    c.Set(a).Add(H[i]);
                    if (markSeen.Count >= MaxMarkWalk || markSeen.Contains(c.X, 0, c.Z)) continue;
                    if (!r.Loaded(c)) continue; // the pool's own layer walk waits for that land
                    if (!r.Passes(solid, a, c, H[i], out var f) || !Liquids.IsSource(f)) continue;
                    markSeen.Add(c.X, 0, c.Z);
                }
            }
            // a river found beside the block but no column of it walked: Earth's answer changed between the reads
            return markCols.Count == 0 ? Mark.CannotAsk : Mark.Marked;
        }
    }
}
