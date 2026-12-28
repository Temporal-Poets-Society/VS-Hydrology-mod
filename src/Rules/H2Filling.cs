using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>H2: filling (rules in docs/design.md). Only on solid ground: Earth's river steps have no lip, so a cell over
    /// a lower pool looks like a 2-deep trench's top layer, and filling on water flooded steps and falls. The vessels, uneven
    /// basin and pocket cases need the world's Water flooding; every fill but refill and the pocket needs its level held and
    /// fed (HeldLevels).</summary>
    public static class H2Filling
    {
        public static bool Enabled = HydrologyConfig.Defaults.Fill;

        /// <summary>Communicating vessels. Off by default: on steps without a sill the ramp below a step looks like a canal and
        /// the step floods.</summary>
        public static bool Vessels = HydrologyConfig.Defaults.FillVessels;

        /// <summary>A broken sill under a step's edge let the lower pool rise ramp cell by ramp cell over its flush banks: a
        /// canal fills from deeper water and is held by its walls, while the hole is shallower and the banks are dry ledges.</summary>
        public static bool VesselsDepth = HydrologyConfig.Defaults.VesselsDepth, VesselsContained = HydrologyConfig.Defaults.VesselsContained;

        // no vessels fill in natural river water (Earth decision 0027: layout 8 steps have no sills), whatever the config says

        public static bool WorldMayFillVessels = HydrologyConfig.Defaults.WorldMayFillVessels;

        /// <summary>Vanilla's own rule (3) applies only with no downward path near, so a lip cell knocked out beside a fall never
        /// came back.</summary>
        public static int RefillOnSource = HydrologyConfig.Defaults.RefillOnSource;

        public const string WorldVesselsKey = "hydrologyFillVessels";

        /// <summary>Counts only where Earth's query answers (steps without sills), so a Hydrology that does not know it keeps
        /// vessels off there.</summary>
        public const string WorldVesselsWithQueryKey = "hydrologyFillVesselsWithRiverQuery";

        /// <summary>User-facing per-world override. Missing means the complete legacy vessels policy applies.</summary>
        public const string FloodingKey = "hydrologyFlooding";

        static bool worldVessels;

        static long worldVesselsCheckedMs = long.MinValue;

        const int VesselsRecheckMs = 1000;

        /// <summary>Earth sets its attribute after Hydrology has started, so it is read lazily, once per second until found.</summary>
        public static bool VesselsActive(IWorldAccessor world)
        {
            // Check presence, not a default of true: old saves must retain their config and Earth safety gates.
            // An explicit false must also win over both the mod config and a cached legacy true.
            if (world.Config?.HasAttribute(FloodingKey) == true)
            {
                // vessels only with the river query: off while the query is not bound, or they would flood the steps
                bool on = world.Config.GetAsBool(FloodingKey, false);
                if (on && !EarthRiverQuery.Active && world.Config.GetAsBool(WorldVesselsWithQueryKey, false)) return false;
                return on;
            }
            if (Vessels || worldVessels) return true;
            if (!WorldMayFillVessels) return false;
            long now = world.ElapsedMilliseconds;
            // the first call always reads (the sentinel would overflow the subtraction)
            if (worldVesselsCheckedMs != long.MinValue && now - worldVesselsCheckedMs < VesselsRecheckMs) return false;
            worldVesselsCheckedMs = now;
            worldVessels = (world.Config?.GetAsBool(WorldVesselsKey, false) ?? false)
                || (EarthRiverQuery.Active && (world.Config?.GetAsBool(WorldVesselsWithQueryKey, false) ?? false));
            return worldVessels;
        }

        /// <summary>Decision 0011: a world without <see cref="FloodingKey"/> gets it written with the legacy answer, so the
        /// setting shows in the world settings and nothing changes. Returns the value written, or null.</summary>
        public static bool? WriteMissingFlooding(IWorldAccessor world)
        {
            var config = world.Config;
            if (config == null || config.HasAttribute(FloodingKey)) return null;
            // a world that asks for vessels only with the query, at a start where it failed to bind, would get "off" for good
            if (!EarthRiverQuery.Active && config.GetAsBool(WorldVesselsWithQueryKey, false)) return null;
            ForgetWorldVessels();
            bool legacy = VesselsActive(world);
            config.SetBool(FloodingKey, legacy);
            return legacy;
        }

        /// <summary>Only two field writes, safe inside a liquid update.</summary>
        public static void ForgetWorldVessels()
        {
            worldVessels = false;
            worldVesselsCheckedMs = long.MinValue;
        }

        public static void ResetWorld()
        {
            worldVessels = false;
            worldVesselsCheckedMs = long.MinValue;
            HeldLevels.ResetWorld();
        }

        static readonly BlockFacing[] H = BlockFacing.HORIZONTALS;

        public static bool TryFill(IWorldAccessor world, BlockPos pos, Block b)
        {
            if (!Enabled || Liquids.IsSource(b) || !Liquids.Handles(b)) return false;
            if (PondDrains.Draining(pos) || WheelCells.Touched(world, pos)) return false;
            var ba = world.BlockAccessor;
            if (!Liquids.GroundBelow(ba, pos))
            {
                if (TryRefill(world, ba, pos, b)) return true;
                if (!VesselsActive(world)) return false;
                // the vessels case tries the pocket on each of its refusals: only there is the cell known to rest on a source
                if (TryFillVessel(world, ba, pos, b) || TryFillUnevenBasin(world, ba, pos, b)) return true;
                WakePocketBelow(world, ba, pos, b);
                return false;
            }

            // water behind a liquid-tight face, such as a waterlogged stair's back, feeds nothing
            int src = 0, wet = 0;
            int sources = 0;
            var n = Liquids.Side2(pos);
            for (int i = 0; i < H.Length; i++)
            {
                n.Set(pos).Add(H[i]);
                var nb = Liquids.Fluid(ba, n);
                if (!Liquids.Same(nb, b) || !Liquids.Passes(ba, pos, n, H[i])) continue;
                wet |= 1 << i;
                if (Liquids.IsSource(nb)) { src |= 1 << i; sources++; }
            }

            bool fill = sources >= 2;
            // HORIZONTALS run N, E, S, W: consecutive entries are at right angles and share a diagonal corner
            for (int i = 0; i < H.Length && !fill; i++)
            {
                int j = (i + 1) % H.Length;
                bool srcI = (src >> i & 1) != 0, srcJ = (src >> j & 1) != 0, wetI = (wet >> i & 1) != 0, wetJ = (wet >> j & 1) != 0;
                if (!(srcI && wetJ) && !(srcJ && wetI)) continue;
                n.Set(pos).Add(H[i]).Add(H[j]);
                var db = Liquids.Fluid(ba, n);
                fill = Liquids.IsSource(db) && Liquids.Same(db, b) && DiagonalJoins(ba, pos, n, i, j);
            }
            if (!fill) return VesselsActive(world) && (TryFillUnevenBasin(world, ba, pos, b) || TryFillPocket(world, ba, pos, b));
            // not held: the basin and pocket cases fill this cell at this level and would be refused too (a pocket is held by
            // its own test)
            if (!HeldLevels.Held(ba, pos, b)) return false;

            Fill(world, pos, b);
            return true;
        }

        [System.ThreadStatic] static BlockPos sideI, sideJ;

        static bool DiagonalJoins(IBlockAccessor ba, BlockPos pos, BlockPos d, int i, int j)
        {
            var si = sideI ??= new BlockPos(0);
            var sj = sideJ ??= new BlockPos(0);
            si.Set(pos); si.dimension = pos.dimension; si.Add(H[i]);
            sj.Set(pos); sj.dimension = pos.dimension; sj.Add(H[j]);
            return Liquids.Passes(ba, si, d, H[j]) || Liquids.Passes(ba, sj, d, H[i]);
        }

        static void Fill(IWorldAccessor world, BlockPos pos, Block b)
        {
            var source = Liquids.SourceOf(b);
            Liquids.SetAndWake(world, pos, source.Id);
            HydrologyStats.Filled++;
            H4Rapids.WakeEdgesOnNewSource(world, pos);
        }

        static bool TryRefill(IWorldAccessor world, IBlockAccessor ba, BlockPos pos, Block b)
        {
            if (RefillOnSource <= 0) return false;
            var below = Liquids.Fluid(ba, Liquids.Below(pos));
            if (!Liquids.IsSource(below) || !Liquids.Same(below, b)) return false;
            int sources = 0;
            var n = Liquids.Side2(pos);
            for (int i = 0; i < H.Length; i++)
            {
                var f = Liquids.Fluid(ba, n.Set(pos).Add(H[i]));
                if (Liquids.IsSource(f) && Liquids.Same(f, b) && Liquids.Passes(ba, pos, n, H[i])) sources++;
            }
            if (sources < RefillOnSource) return false;
            Fill(world, pos, b);
            HydrologyStats.Refilled++;
            return true;
        }

        static bool TryFillVessel(IWorldAccessor world, IBlockAccessor ba, BlockPos pos, Block b)
        {
            var below = Liquids.Fluid(ba, Liquids.Below(pos));
            if (!Liquids.IsSource(below) || !Liquids.Same(below, b)) return false;
            if (EarthRiverQuery.Active && EarthRiverQuery.River(pos))
            {
                if (TryFillPocket(world, ba, pos, b)) return true;
                HydrologyStats.VesselsInRiverRefused++;
                return false;
            }
            if (VesselsContained && !Contained(ba, pos, b)) return TryFillPocket(world, ba, pos, b);
            int depth = -1;
            var n = Liquids.Side2(pos);
            for (int i = 0; i < H.Length; i++)
            {
                n.Set(pos).Add(H[i]);
                var side = Liquids.Fluid(ba, n);
                if (!Liquids.IsSource(side) || !Liquids.Same(side, b) || !Liquids.Passes(ba, pos, n, H[i])) continue;
                var sideBelow = Liquids.Fluid(ba, n.Down());
                if (!Liquids.IsSource(sideBelow) || !Liquids.Same(sideBelow, b)) continue;
                if (VesselsDepth)
                {
                    if (depth < 0) depth = SourceDepth(ba, pos.X, pos.Y - 1, pos.Z, pos.dimension, b);
                    if (SourceDepth(ba, n.X, n.Y, n.Z, pos.dimension, b) < depth) continue;
                }
                if (!HeldLevels.Held(ba, pos, b)) return false;
                Fill(world, pos, b);
                HydrologyStats.FilledVessels++;
                return true;
            }
            if (depth >= 0) HydrologyStats.VesselsRefused++;
            return TryFillPocket(world, ba, pos, b);
        }

        /// <summary>An enclosed pocket fills, in river water too: otherwise a basin dug into a river's columns kept flowing
        /// water whose bank sources stayed rapid edges.</summary>
        public static bool Pockets = HydrologyConfig.Defaults.FillPockets;

        /// <summary>A pocket fills from its lowest layer up, so a change at the surface wakes the layer below. Narrowing this to
        /// cells that can fill left rapid tongues on deep canal floors unsettled.</summary>
        static void WakePocketBelow(IWorldAccessor world, IBlockAccessor ba, BlockPos pos, Block b)
        {
            if (!Pockets) return;
            var below = wakeScratch ??= new BlockPos(0);
            below.Set(pos); below.dimension = pos.dimension; below.Down();
            var f = Liquids.Fluid(ba, below);
            if (!Liquids.Same(f, b) || Liquids.IsSource(f) || !Liquids.Passes(ba, pos, below, BlockFacing.DOWN)
                || !SourceBeside(ba, pos, b)) return;
            f.OnNeighbourBlockChange(world, below.Copy(), pos);
        }

        [System.ThreadStatic] static BlockPos wakeScratch;

        /// <summary>The caller has made sure the cell rests on a source or the ground, as <see cref="Pocket"/> requires of every
        /// other cell: called elsewhere it would fill water H7 then drains.</summary>
        static bool TryFillPocket(IWorldAccessor world, IBlockAccessor ba, BlockPos pos, Block b)
        {
            if (!Pockets || !SourceBeside(ba, pos, b) || !Pocket(ba, pos, b)) return false;
            Fill(world, pos, b);
            HydrologyStats.FilledPockets++;
            return true;
        }

        [System.ThreadStatic] static BlockPos besideN, pocketP, pocketN, basinP, basinSide, basinAcross, basinDiagonal, basinPrevious, depthP, containedN;

        static BlockPos Scratch(ref BlockPos s, BlockPos pos) { s ??= new BlockPos(0); s.dimension = pos.dimension; s.Set(pos); return s; }

        static bool SourceBeside(IBlockAccessor ba, BlockPos pos, Block b)
        {
            var n = Scratch(ref besideN, pos);
            for (int i = 0; i < H.Length; i++)
            {
                var side = Liquids.Fluid(ba, n.Set(pos).Add(H[i]));
                if (Liquids.IsSource(side) && Liquids.Same(side, b) && Liquids.Passes(ba, pos, n, H[i])) return true;
            }
            return false;
        }

        const int MaxPocket = 128;

        [System.ThreadStatic] static HashSet<(int, int)> pocketSeen;

        [System.ThreadStatic] static Queue<(int x, int z)> pocketQueue;

        /// <summary>A river step's ramp is never a pocket (its pool runs on to the next drop and over flush banks); a dry cell on
        /// the ground is land, even where walls close it in.</summary>
        static bool Pocket(IBlockAccessor ba, BlockPos pos, Block b)
        {
            var seen = pocketSeen ??= new HashSet<(int, int)>();
            var queue = pocketQueue ??= new Queue<(int x, int z)>();
            seen.Clear();
            queue.Clear();
            seen.Add((pos.X, pos.Z));
            queue.Enqueue((pos.X, pos.Z));
            var p = Scratch(ref pocketP, pos);
            var n = Scratch(ref pocketN, pos);
            while (queue.Count > 0)
            {
                var (x, z) = queue.Dequeue();
                for (int i = 0; i < H.Length; i++)
                {
                    p.Set(x, pos.Y, z);
                    n.Set(p).Add(H[i]);
                    if (seen.Contains((n.X, n.Z)) || !Liquids.Passes(ba, p, n, H[i])) continue;
                    var f = Liquids.Fluid(ba, n);
                    if (Liquids.Same(f, b) && Liquids.IsSource(f)) continue;
                    // a block water passes into (a fence, a slab): the water leaks through it, as vanilla spreads into it
                    if (!Liquids.Open(ba, n)) return false;
                    if (f.Id != 0 && !Liquids.Same(f, b) || seen.Count >= MaxPocket) return false;
                    var below = Liquids.Fluid(ba, Liquids.Below(n));
                    if (!(Liquids.IsSource(below) && Liquids.Same(below, b)) && !(f.Id != 0 && Liquids.GroundBelow(ba, n))) return false;
                    seen.Add((n.X, n.Z));
                    queue.Enqueue((n.X, n.Z));
                }
            }
            return true;
        }

        const int MaxDepthScan = 16;

        /// <summary>Decision 0001: a two-wide sheet falling past a bed step has no sources at its landing level, so
        /// the lower layer is seeded from a source square above it. Fresh water needs Earth's query to spare river columns.</summary>
        static bool TryFillUnevenBasin(IWorldAccessor world, IBlockAccessor ba, BlockPos pos, Block b)
        {
            if (!Liquids.IsSalt(b) && (!EarthRiverQuery.Active || pos.dimension != 0)) return false;
            // over a dammed river a level the dam holds above the river's own water fills like any held level (decision 0009)
            if (EarthRiverQuery.Active && EarthRiverQuery.River(pos) && !(DamMarks.Dammed(pos) && !EarthRiverQuery.RiverWater(pos))) return false;
            var below = Liquids.Fluid(ba, Liquids.Below(pos));
            if (!Liquids.GroundBelow(ba, pos) && !(Liquids.IsSource(below) && Liquids.Same(below, b))) return false;

            var p = Scratch(ref basinP, pos);
            var side = Scratch(ref basinSide, pos);
            var across = Scratch(ref basinAcross, pos);
            var diagonal = Scratch(ref basinDiagonal, pos);
            var previous = Scratch(ref basinPrevious, pos);
            for (int d = 0; d < MaxDepthScan; d++, p.Y++)
            {
                if (!Liquids.Open(ba, p) || !Liquids.Same(Liquids.Fluid(ba, p), b)) break;
                if (d > 0 && !Liquids.Passes(ba, previous.Set(p).Down(), p, BlockFacing.UP)) break;
                // a full 2 x 2 wet square with the far side made of sources: no source is invented from a single falling stream
                for (int i = 0; i < H.Length; i++)
                {
                    int j = (i + 1) % H.Length;
                    side.Set(p).Add(H[i]);
                    across.Set(p).Add(H[j]);
                    diagonal.Set(side).Add(H[j]);
                    var s = Liquids.Fluid(ba, side);
                    var a = Liquids.Fluid(ba, across);
                    var ds = Liquids.Fluid(ba, diagonal);
                    if (!Liquids.Same(s, b) || !Liquids.Same(a, b)
                        || !(Liquids.IsSource(s) || Liquids.IsSource(a))
                        || !Liquids.IsSource(ds) || !Liquids.Same(ds, b)) continue;
                    if (!Liquids.Passes(ba, p, side, H[i]) || !Liquids.Passes(ba, p, across, H[j])
                        || !Liquids.Passes(ba, side, diagonal, H[j]) || !Liquids.Passes(ba, across, diagonal, H[i])) continue;
                    // the landing's level must hold the water (a fall into the open sea does not)
                    if (!HeldLevels.Held(ba, pos, b)) return false;
                    Fill(world, pos, b);
                    return true;
                }
            }
            return false;
        }

        static int SourceDepth(IBlockAccessor ba, int x, int y, int z, int dim, Block b)
        {
            var p = depthP ??= new BlockPos(0);
            p.dimension = dim;
            p.Set(x, y, z);
            int d = 0;
            for (; d < MaxDepthScan; d++, p.Y--)
            {
                var f = Liquids.Fluid(ba, p);
                if (!Liquids.IsSource(f) || !Liquids.Same(f, b)) break;
            }
            return d;
        }

        static bool Contained(IBlockAccessor ba, BlockPos pos, Block b)
        {
            var n = Scratch(ref containedN, pos);
            for (int i = 0; i < H.Length; i++)
            {
                n.Set(pos).Add(H[i]);
                if (!Liquids.Open(ba, n) || Liquids.Same(Liquids.Fluid(ba, n), b)) continue;
                n.Y--;
                if (!Liquids.Same(Liquids.Fluid(ba, n), b)) return false;
            }
            return true;
        }
    }
}
