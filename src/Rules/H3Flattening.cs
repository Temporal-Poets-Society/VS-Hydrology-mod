using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>H3: a 1-block drop is flattened, and flowing water has no standing faces in the air. Vanilla treats water on
    /// a same-liquid source as spreading down even when nothing can, so it never spreads sideways there and draws no ramp.</summary>
    public static class H3Flattening
    {
        public static bool SpreadsOnLowerWater = HydrologyConfig.Defaults.Flatten;

        /// <summary>The whole run in the column at once: vanilla relabels a lone fixed cell still from its still neighbours. A
        /// cell resting on the ground or a pool is left to vanilla (relabelling it looped in Earth's rock tubes).</summary>
        [ThreadStatic] static BlockPos flatP, flatQ;
        [ThreadStatic] static BlockReader reader;

        public static bool FallsInAir(IWorldAccessor world, BlockPos pos, Block b)
        {
            if (!Liquids.Handles(b) || Liquids.IsSource(b)) return false;
            var ba = world.BlockAccessor;
            var r = (reader ??= new BlockReader()).Start(ba);
            var p = flatP ??= new BlockPos(0);
            p.dimension = pos.dimension;
            p.Set(pos);
            int top = pos.Y, bottom = pos.Y;
            for (int i = 0; i < H4Rapids.MaxDropScan; i++)
            {
                var f = r.Fluid(p.Set(pos.X, top + 1, pos.Z));
                if (!Liquids.Same(f, b) || Liquids.IsSource(f)) break;
                top++;
            }
            for (int i = 0; i < H4Rapids.MaxDropScan; i++)
            {
                var f = r.Fluid(p.Set(pos.X, bottom - 1, pos.Z));
                if (!Liquids.Same(f, b) || Liquids.IsSource(f)) break;
                bottom--;
            }
            int changed = 0;
            var q = flatQ ??= new BlockPos(0);
            q.dimension = pos.dimension;
            for (int y = top; y >= bottom; y--)
            {
                p.Set(pos.X, y, pos.Z);
                var c = r.Fluid(p);
                if (!Liquids.IsStill(c)) continue;
                // a block with its own floor (a bottom slab, stairs) holds water up; otherwise a pool floored with slabs over air
                // flips between still and falling for ever
                if (!Liquids.Same(r.Fluid(q.Set(pos.X, y + 1, pos.Z)), c)) continue;
                if (H7Settling.HeldByBlock(r, p, out var under)) continue;
                if (under.IsLiquid() && (Liquids.IsSource(under) || !Liquids.Same(under, c))) continue;
                int falling = Liquids.FallingOf(c.Id);
                if (falling == 0) continue;
                ba.SetBlock(falling, p, BlockLayersAccess.Fluid);
                changed++;
            }
            if (changed == 0) return false;
            p.Set(pos.X, bottom, pos.Z);
            Liquids.Fluid(ba, p).OnNeighbourBlockChange(world, p.Copy(), pos);
            HydrologyStats.MadeFalling += changed;
            return true;
        }
    }
}
