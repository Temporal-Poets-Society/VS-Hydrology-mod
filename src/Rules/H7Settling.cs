using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hydrology.Rules
{
    /// <summary>
    /// H7: settling rules from the water rules study in docs/. Local and event-driven, each reads at most a cell's
    /// neighbours. Together they keep water from standing in the air after blocks are put into and taken out of a fall,
    /// and make the shape water settles to independent of the order of updates.
    /// </summary>
    public static class H7Settling
    {
        public static bool Survival = HydrologyConfig.Defaults.Survival;
        public static bool FallLabel = HydrologyConfig.Defaults.FallLabel;
        public static bool NoSideFeedFromFalling = HydrologyConfig.Defaults.NoSideFeedFromFalling;
        public static bool WakeOnFallLabel = HydrologyConfig.Defaults.WakeOnFallLabel;
        public static bool LevelRelax = HydrologyConfig.Defaults.LevelRelax;

        static readonly BlockFacing[] H = BlockFacing.HORIZONTALS;

        /// <summary>The highest flowing water, one below a source.</summary>
        const int TopFlowingLevel = Liquids.SourceLevel - 1;

        /// <summary>A source's height as a share of a block is level / FullLevel.</summary>
        const float FullLevel = Liquids.SourceLevel;

        [ThreadStatic] static BlockReader reader;

        static BlockReader Read(IBlockAccessor ba) => (reader ??= new BlockReader()).Start(ba);

        static bool Supported(IBlockAccessor ba, BlockPos pos, Block b)
        {
            if (HeldByBlock(Read(ba), pos, out var f)) return true;
            return Liquids.IsSource(f) && Liquids.Same(f, b);
        }

        [ThreadStatic] static BlockPos heldBelow;

        /// <summary>
        /// The one "held up from below" check: the cell's own block closes its bottom or the cell under it is not open.
        /// Otherwise <paramref name="under"/> is the liquid under it, and each rule decides which liquid holds it up.
        /// </summary>
        internal static bool HeldByBlock(BlockReader r, BlockPos pos, out Block under)
        {
            under = null;
            if (Liquids.Tight(r.Solid(pos), BlockFacing.DOWN, pos)) return true;
            var below = heldBelow ??= new BlockPos(0);
            below.dimension = pos.dimension;
            below.Set(pos.X, pos.Y - 1, pos.Z);
            if (!r.Open(below, r.Solid(below, out var f))) return true;
            under = f;
            return false;
        }

        /// <summary>Survival: a source with nothing holding it from below turns into flowing water of height 6 and drains the
        /// vanilla way, so a source H2 made on a floor that is then taken away does not feed a column in the air for good.</summary>
        public static bool TrySurvival(BlockBehaviorFiniteSpreadingLiquid beh, IWorldAccessor world, BlockPos pos, Block b)
        {
            if (!Survival || !Liquids.Handles(b) || !Liquids.IsSource(b)) return false;
            if (Supported(world.BlockAccessor, pos, b)) return false;
            int id = beh.GetLiquidBlockId(world, pos, b, TopFlowingLevel);
            if (id == 0) return false;
            Liquids.SetAndWake(world, pos, id);
            HydrologyStats.SourcesDrained++;
            return true;
        }

        static bool FallingInAir(BlockReader r, BlockPos pos, Block f)
        {
            if (!Liquids.Handles(f) || Liquids.IsSource(f) || !Liquids.IsFalling(f)) return false;
            if (HeldByBlock(r, pos, out var u)) return false;
            return !(u.IsLiquid() && Liquids.IsSource(u));
        }

        public static int Label(IWorldAccessor world, BlockPos pos, int id, int level)
        {
            if (!FallLabel || id == 0 || level >= Liquids.SourceLevel) return id;
            int fall = Liquids.FallingOf(id);
            if (fall == 0 || fall == id) return id;
            if (HeldByBlock(Read(world.BlockAccessor), pos, out var u)) return id;
            if (u.IsLiquid() && Liquids.IsSource(u)) return id;
            HydrologyStats.Labelled++;
            return fall;
        }

        /// <summary>GetMaxNeighbourLiquidLevel as vanilla, except that a neighbour that is falling water still in the air does
        /// not count. Written from vanilla's behaviour.</summary>
        public static int MaxNeighbourLevel(Block ourblock, IWorldAccessor world, BlockPos pos, out bool feeds)
        {
            var r = Read(world.BlockAccessor);
            var solid = r.Solid(pos);
            var up = Liquids.Above(pos);
            var upSolid = r.Solid(up, out var above);
            if (Liquids.Same(above, ourblock)
                && solid.GetLiquidBarrierHeightOnSide(BlockFacing.UP, pos) == 0f
                && upSolid.GetLiquidBarrierHeightOnSide(BlockFacing.DOWN, up) == 0f)
            {
                feeds = true;
                return Liquids.SourceLevel;
            }
            int max = 0, level = ourblock.LiquidLevel;
            feeds = false;
            var n = Liquids.Side(pos);
            for (int i = 0; i < H.Length; i++)
            {
                n.Set(pos).Add(H[i]);
                var side = r.Solid(n, out var f);
                if (!Liquids.Same(f, ourblock)) continue;
                if (NoSideFeedFromFalling && FallingInAir(r, n, f)) continue;
                int l = f.LiquidLevel;
                if (l == level + 1) feeds = true;
                if (solid.GetLiquidBarrierHeightOnSide(H[i], pos) >= l / FullLevel) continue;
                if (side.GetLiquidBarrierHeightOnSide(H[i].Opposite, n) >= l / FullLevel) continue;
                max = Math.Max(max, l);
            }
            return max;
        }

        /// <summary>Wake on the fall label: a cell that has just turned falling stops feeding its sides, so the lower flowing
        /// cells beside it are woken. Vanilla writes labels without waking anyone, and a stray column beside a curtain was
        /// never re-checked.</summary>
        public static void AfterLabel(IWorldAccessor world, BlockPos pos, Block before)
        {
            if (!WakeOnFallLabel || !NoSideFeedFromFalling) return;
            var ba = world.BlockAccessor;
            var now = Liquids.Fluid(ba, pos);
            if (now.Id == before.Id || !Liquids.Handles(now) || !Liquids.IsFalling(now) || Liquids.IsFalling(before)) return;
            var n = new BlockPos(pos.dimension);
            for (int i = 0; i < H.Length; i++)
            {
                n.Set(pos).Add(H[i]);
                var f = Liquids.Fluid(ba, n);
                if (!Liquids.Same(f, now) || Liquids.IsSource(f) || f.LiquidLevel >= now.LiquidLevel) continue;
                f.OnNeighbourBlockChange(world, n.Copy(), pos);
            }
        }

        /// <summary>
        /// Level relax: a flowing cell lower than its feeders allow (6 under water of its liquid, else one less than its
        /// highest neighbour) is raised, unless vanilla has just lowered it, so ramps settle to the same heights in any update
        /// order. Not after vanilla's single-stream mode (a lone rapid rivulet), which lowers cells on purpose: raising them
        /// again looped.
        /// </summary>
        public static bool TryRelax(BlockBehaviorFiniteSpreadingLiquid beh, IWorldAccessor world, BlockPos pos, Block b, Block before)
        {
            if (!LevelRelax || !Liquids.Handles(b) || Liquids.IsSource(b)) return false;
            if (WheelCells.Touched(world, pos)) return false;
            if (before != null && Liquids.Same(before, b) && before.LiquidLevel > b.LiquidLevel) return false;
            // the same feeders vanilla's lowering counts (water above feeds fully: 7), so the two never disagree
            int target = Math.Min(TopFlowingLevel, MaxNeighbourLevel(b, world, pos, out _) - 1);
            if (b.LiquidLevel >= target) return false;
            int id = beh.GetLiquidBlockId(world, pos, b, target);
            if (id == 0 || id == b.Id) return false;
            Liquids.SetAndWake(world, pos, id);
            HydrologyStats.Relaxed++;
            return true;
        }
    }
}
