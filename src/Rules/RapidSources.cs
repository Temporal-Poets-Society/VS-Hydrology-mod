using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>
    /// P6 (2), decision 2: a block a player places on a rapid water source removes the water, as 1.22 did, so a dam on
    /// rapids holds. 1.23 keeps <c>rapidwater-*-7</c> under any placed block (<c>cannotBeDisplaced</c>); world generation
    /// and other mods' writes keep that rule, since only the place event calls this.
    /// </summary>
    public static class RapidSources
    {
        /// <summary>Vanilla's own predicate for the block (DisplacesLiquids), and vanilla's cannotBeDisplaced set for the fluid
        /// (every rapid water block of height 7).</summary>
        public static bool Displaced(IBlockAccessor ba, BlockPos pos)
        {
            var fluid = Liquids.Fluid(ba, pos);
            if (!Liquids.IsRapid(fluid) || !Liquids.IsSource(fluid)) return false;
            return Liquids.Placed(ba, pos).DisplacesLiquids(ba, pos);
        }

        public static bool ClearUnderPlaced(IWorldAccessor world, BlockPos pos)
        {
            if (!Displaced(world.BlockAccessor, pos)) return false;
            Liquids.Clear(world, pos);
            return true;
        }
    }
}
