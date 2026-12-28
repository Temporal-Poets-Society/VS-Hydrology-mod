using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology
{
    /// <summary>
    /// Reads blocks for one search: what <see cref="Liquids"/>' reads give, without looking the chunk up for every cell. It
    /// keeps the last chunks' data, so it is good only until the search returns (a kept chunk may be unloaded or packed
    /// later): <see cref="Start"/> begins each search. Main thread only, as the searches are; the rules keep theirs per thread, so
    /// a closed world's goes with the server's thread.
    /// </summary>
    public sealed class BlockReader
    {
        const int Bits = 5, Mask = 31, Kept = 4;

        readonly (int x, int y, int z)[] at = new (int x, int y, int z)[Kept];
        readonly IChunkBlocks[] data = new IChunkBlocks[Kept];
        readonly bool[] known = new bool[Kept];
        readonly BlockPos under = new(0);
        IBlockAccessor ba;
        int last, next;

        public BlockReader Start(IBlockAccessor ba)
        {
            this.ba = ba;
            System.Array.Clear(known);
            System.Array.Clear(data);
            last = next = 0;
            return this;
        }

        /// <summary>The chunk's blocks; null where none is loaded or outside the world, which reads as air.</summary>
        IChunkBlocks Chunk(int x, int y, int z)
        {
            var c = (x >> Bits, y >> Bits, z >> Bits);
            if (known[last] && at[last] == c) return data[last];
            for (int i = 0; i < Kept; i++)
                if (known[i] && at[i] == c) { last = i; return data[i]; }
            last = next;
            next = (next + 1) % Kept;
            at[last] = c;
            known[last] = true;
            var chunk = (x | y | z) < 0 ? null : ba.GetChunk(c.Item1, c.Item2, c.Item3);
            if (chunk == null || chunk.Disposed) return data[last] = null;
            // marks it as just used, so the game does not pack it away for seconds
            chunk.Unpack_ReadOnly();
            return data[last] = chunk.Data;
        }

        static int Index(int x, int y, int z) => ((y & Mask) << Bits | z & Mask) << Bits | x & Mask;

        public Block Fluid(BlockPos p) => Fluid(p.X, p.InternalY, p.Z);

        Block Fluid(int x, int y, int z)
        {
            var d = Chunk(x, y, z);
            return Liquids.BlockOf(ba, d == null ? 0 : d.GetFluid(Index(x, y, z)));
        }

        public Block Solid(BlockPos p) => Solid(p, out _);

        /// <summary>Both layers in one read: the solid block as <see cref="Liquids.Solid"/> (ice in the fluid layer counts), and
        /// the fluid.</summary>
        public Block Solid(BlockPos p, out Block fluid)
        {
            int y = p.InternalY;
            var d = Chunk(p.X, y, p.Z);
            if (d == null) return fluid = Liquids.BlockOf(ba, 0);
            int i = Index(p.X, y, p.Z);
            fluid = Liquids.BlockOf(ba, d.GetFluid(i));
            return fluid.Id != 0 && fluid.SideSolid.Any ? fluid : Liquids.BlockOf(ba, d.GetBlockId(i, BlockLayersAccess.SolidBlocks));
        }

        public bool Loaded(BlockPos p) => (p.X | p.InternalY | p.Z) < 0 ? Liquids.Loaded(ba, p) : Chunk(p.X, p.InternalY, p.Z) != null;

        public bool Open(BlockPos p) => Open(p, Solid(p));

        /// <summary><see cref="Liquids.Open"/> of a cell whose solid block is known.</summary>
        public bool Open(BlockPos p, Block solid) =>
            Liquids.Replaced(solid) || (solid.BlockMaterial == EnumBlockMaterial.Plant && Liquids.Open(ba, p));

        public bool GroundBelow(BlockPos p)
        {
            under.Set(p.X, p.Y - 1, p.Z);
            under.dimension = p.dimension;
            return Liquids.Tight(Solid(under), BlockFacing.UP, under);
        }

        public bool Passes(BlockPos p, BlockPos n, BlockFacing face) => Passes(Solid(p), p, n, face);

        public bool Passes(Block pSolid, BlockPos p, BlockPos n, BlockFacing face) =>
            Passes(pSolid, p, n, face, out _);

        /// <param name="fluid">The fluid in <paramref name="n"/>, where the liquid passes.</param>
        public bool Passes(Block pSolid, BlockPos p, BlockPos n, BlockFacing face, out Block fluid)
        {
            fluid = null;
            return !Liquids.Tight(pSolid, face, p) && !Liquids.Tight(Solid(n, out fluid), face.Opposite, n);
        }
    }
}
