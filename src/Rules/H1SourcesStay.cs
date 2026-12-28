using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>H1: supported source water never moves or drains. Vanilla still replaces one on two paths, both refused
    /// here: water resting on a source falls "into" it, and rapid water flowing down removes same-level neighbours (other
    /// sources, or the cell beside a fall's top, so a fall wider than one block kept one column).</summary>
    public static class H1SourcesStay
    {
        /// <summary>Vanilla would put <paramref name="ourBlock"/>'s falling water into the source <paramref name="below"/>.</summary>
        public static bool WouldDrain(Block ourBlock, Block below)
        {
            return Liquids.Handles(ourBlock) && !Liquids.IsSource(ourBlock)
                && Liquids.IsSource(below) && Liquids.Same(ourBlock, below);
        }

        /// <summary>Vanilla's RemoveOtherLowerNeighbours would also remove neighbours of the same level (water flowing down).</summary>
        public static bool RemovesSameLevel(Block liquidBlock, BlockFacing pathFacing)
        {
            return pathFacing == BlockFacing.DOWN && Liquids.Handles(liquidBlock);
        }

        /// <summary>Vanilla's RemoveOtherLowerNeighbours takes away the lower water beside a rapid cell, its older ways. Water that another
        /// stream feeds, as the foot of a fall, was put back at once and taken away again for ever (HY-0031, HY-0041): it stays, and only
        /// the rest is removed here (HY-0043). False: nothing to keep, vanilla does it.</summary>
        public static bool RemovesUnfed(IWorldAccessor world, Block liquidBlock, BlockPos pos, BlockFacing pathFacing)
        {
            if (!Liquids.Handles(liquidBlock)) return false;
            var ba = world.BlockAccessor;
            int kept = 0, lower = 0;
            for (int i = 0; i < 4; i++)
            {
                var face = BlockFacing.HORIZONTALS[i];
                var n = Liquids.Side2(pos).Set(pos).Add(face);
                if (face == pathFacing || !Lower(ba, liquidBlock, n)) continue;
                lower |= 1 << i;
                if (FedByAnother(ba, n, face.Opposite)) kept |= 1 << i;
            }
            if (kept == 0) return false;
            for (int i = 0; i < 4; i++)
                if ((lower & ~kept & (1 << i)) != 0) Liquids.SetAndWake(world, pos.AddCopy(BlockFacing.HORIZONTALS[i]), 0);
            return true;
        }

        static bool Lower(IBlockAccessor ba, Block liquidBlock, BlockPos n)
        {
            var f = Liquids.Fluid(ba, n);
            return Liquids.Same(f, liquidBlock) && f.LiquidLevel < liquidBlock.LiquidLevel;
        }

        /// <summary>Water above the cell, or higher water beside it other than on the side <paramref name="not"/>.</summary>
        static bool FedByAnother(IBlockAccessor ba, BlockPos at, BlockFacing not)
        {
            var own = Liquids.Fluid(ba, at);
            var n = at.UpCopy();
            if (Liquids.Same(Liquids.Fluid(ba, n), own)) return true;
            foreach (var face in BlockFacing.HORIZONTALS)
            {
                if (face == not) continue;
                var f = Liquids.Fluid(ba, n.Set(at).Add(face));
                if (Liquids.Same(f, own) && f.LiquidLevel > own.LiquidLevel && Liquids.Passes(ba, n, at, face.Opposite)) return true;
            }
            return false;
        }
    }
}
