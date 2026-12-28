using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Hydrology;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.Common;
using Vintagestory.Server;

namespace RegistryTests
{
    /// <summary>The searches' block reader against the game's own block accessor and barrier answers, on random blocks in real
    /// chunks: solid, half floors, plants in water, ice in the fluid layer, and blocks that answer by place.</summary>
    static class BlockReaderCase
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        const int Chunks = 3, Size = 32 * Chunks;

        sealed class PlaceBlock : Block
        {
            public override float GetLiquidBarrierHeightOnSide(BlockFacing face, BlockPos pos) => ((pos.X + pos.Y + pos.Z + face.Index) & 1) == 0 ? 1f : 0f;
        }

        sealed class PlaceBehavior : BlockBehavior
        {
            public PlaceBehavior(Block b) : base(b) { }
            public override float GetLiquidBarrierHeightOnSide(BlockFacing face, BlockPos pos, ref EnumHandling handled)
            {
                handled = EnumHandling.PreventDefault;
                return pos.X % 3 == 0 ? 1f : 0f;
            }
        }

        static void Set(object o, string name, object value)
        {
            for (var t = o.GetType(); t != null; t = t.BaseType)
                if (t.GetField(name, Any) is { } f) { f.SetValue(o, value); return; }
            throw new MissingFieldException(o.GetType().Name, name);
        }

        static readonly List<Block> blocks = new();

        static int Add(Block b, string code, EnumBlockMaterial material, int replaceable, int solidSides)
        {
            b.BlockId = blocks.Count;
            b.Code = new AssetLocation("game", code);
            b.BlockMaterial = material;
            b.Replaceable = replaceable;
            b.SideSolid = new SmallBoolArray(solidSides);
            blocks.Add(b);
            return b.BlockId;
        }

        /// <summary>A server of no more than its blocks and loaded chunks.</summary>
        static (ServerMain server, IBlockAccessor ba) World(Random rnd, int[] solids, int[] fluids)
        {
            var server = (ServerMain)RuntimeHelpers.GetUninitializedObject(typeof(ServerMain));
            var map = (ServerWorldMap)RuntimeHelpers.GetUninitializedObject(typeof(ServerWorldMap));
            var chunks = new Dictionary<long, ServerChunk>();
            Set(server, "Blocks", blocks);
            Set(server, "BlocksByCode", new Dictionary<AssetLocation, Block>());
            Set(server, "loadedChunks", chunks);
            Set(server, "WorldMap", map);
            Set(map, "server", server);
            Set(map, "mapsize", new Vec3i(1024, 256, 1024));
            map.index3dMulX = map.index3dMulZ = 32;
            var pool = new ChunkDataPool(32, server);
            for (int i = 0; i < Chunks * Chunks * Chunks; i++)
            {
                if (i == 13) continue; // the middle one is not loaded
                var c = ServerChunk.CreateNew(pool);
                for (int n = 0; n < 32768; n++)
                {
                    if (rnd.Next(2) == 0) c.Data[n] = solids[rnd.Next(solids.Length)];
                    if (rnd.Next(2) == 0) c.Data.SetFluid(n, fluids[rnd.Next(fluids.Length)]);
                }
                chunks[map.ChunkIndex3D(i % 3, i / 3 % 3, i / 9)] = c;
            }
            var ba = new BlockAccessorRelaxed(map, server, false, false);
            Set(map, "RelaxedBlockAccess", ba);
            return (server, ba);
        }

        public static void Run(Action<bool, string> check)
        {
            blocks.Clear();
            Add(new Block(), "air", EnumBlockMaterial.Air, 9999, 0);
            var placeBehavior = new Block();
            placeBehavior.BlockBehaviors = new BlockBehavior[] { new PlaceBehavior(placeBehavior) };
            var solids = new[]
            {
                Add(new Block(), "rock", EnumBlockMaterial.Stone, 0, 63), Add(new Block(), "slab", EnumBlockMaterial.Wood, 0, 1 << BlockFacing.DOWN.Index),
                Add(new Block(), "seaweed", EnumBlockMaterial.Plant, 0, 0), Add(new Block(), "grass", EnumBlockMaterial.Plant, 6000, 0),
                Add(new Block(), "fence", EnumBlockMaterial.Wood, 0, 0), Add(new PlaceBlock(), "door", EnumBlockMaterial.Wood, 0, 0),
                Add(placeBehavior, "coverable", EnumBlockMaterial.Stone, 0, 63),
            };
            var fluids = new[]
            {
                Add(new Block { MatterState = EnumMatterState.Liquid, LiquidLevel = 7, LiquidCode = "water" }, "water-still-7", EnumBlockMaterial.Water, 9500, 0),
                Add(new Block { MatterState = EnumMatterState.Liquid, LiquidLevel = 3, LiquidCode = "water" }, "water-n-3", EnumBlockMaterial.Water, 9500, 0),
                Add(new Block(), "lakeice", EnumBlockMaterial.Ice, 0, 63),
            };
            var rnd = new Random(31);
            var (server, ba) = World(rnd, solids, fluids);
            Liquids.Init(server);

            bool Barrier(Block b, BlockFacing face, BlockPos p) => b.GetLiquidBarrierHeightOnSide(face, p) >= 1f;
            Block Game(BlockPos p, int layer) => ba.GetBlock(p, layer);

            int reads = 0;
            var wrong = new SortedDictionary<string, int>();
            void Same(string what, bool same) { reads++; if (!same) wrong[what] = wrong.GetValueOrDefault(what) + 1; }

            var r = new BlockReader().Start(ba);
            var p = new BlockPos(0);
            var n = new BlockPos(0);
            for (int i = 0; i < 200000; i++)
            {
                // a step past the loaded chunks and the world's corner on every side
                if (i % 50 == 0) p.Set(rnd.Next(-1, Size + 1), rnd.Next(-1, Size + 1), rnd.Next(-1, Size + 1));
                else p.Set(Math.Clamp(p.X + rnd.Next(-1, 2), -1, Size), Math.Clamp(p.Y + rnd.Next(-1, 2), -1, Size), Math.Clamp(p.Z + rnd.Next(-1, 2), -1, Size));
                p.dimension = n.dimension = i % 1000 < 20 ? 1 : 0;
                var face = BlockFacing.ALLFACES[rnd.Next(6)];
                n.Set(p).Add(face);
                var solid = Game(p, BlockLayersAccess.MostSolid);
                var beyond = Game(n, BlockLayersAccess.MostSolid);
                var fluid = Game(p, BlockLayersAccess.Fluid);
                bool passes = !Barrier(solid, face, p) && !Barrier(beyond, face.Opposite, n);
                Same("fluid", r.Fluid(p) == fluid);
                Same("solid", r.Solid(p) == solid);
                Same("both layers", r.Solid(p, out var f) == solid && f == fluid);
                Same("loaded", r.Loaded(p) == (ba.GetChunkAtBlockPos(p) != null));
                Same("passes", r.Passes(p, n, face) == passes && Liquids.Passes(ba, p, n, face) == passes);
                Same("fluid passed into", r.Passes(solid, p, n, face, out var into) == passes && (!passes || into == Game(n, BlockLayersAccess.Fluid)));
                bool open = solid.Id == 0 || solid.Replaceable >= GameReplaceable
                    || (solid.BlockMaterial == EnumBlockMaterial.Plant && fluid.IsLiquid() && !Barrier(solid, BlockFacing.UP, p) && !Barrier(solid, BlockFacing.DOWN, p));
                Same("open", r.Open(p) == open && Liquids.Open(ba, p) == open);
                n.Set(p).Down();
                bool ground = Barrier(Game(n, BlockLayersAccess.MostSolid), BlockFacing.UP, n);
                Same("ground below", r.GroundBelow(p) == ground && Liquids.GroundBelow(ba, p) == ground);
            }
            check(wrong.Count == 0, $"block reader: {reads} reads as the game's own ({string.Join(", ", wrong)})");

            // decision 0013: a blocked river's water goes among dry plants as the game's own water does, not into other blocks that let it by
            var origin = new BlockPos(0);
            int made = 0;
            Block Made(string code, EnumBlockMaterial material, int replaceable, int solidSides)
            {
                var b = new Block { BlockId = code == "air" ? 0 : 1000 + made++, Code = new AssetLocation("game", code), BlockMaterial = material, Replaceable = replaceable, SideSolid = new SmallBoolArray(solidSides) };
                return b;
            }
            var floods = new (Block b, bool goes)[]
            {
                (Made("air", EnumBlockMaterial.Air, 9999, 0), true), (Made("tallgrass", EnumBlockMaterial.Plant, 6000, 0), true),
                (Made("fern", EnumBlockMaterial.Plant, 3000, 0), true), (Made("tallplant-reed", EnumBlockMaterial.Plant, 3000, 0), true),
                (Made("crop-flax", EnumBlockMaterial.Plant, 3000, 0), true), (Made("leaves", EnumBlockMaterial.Leaves, 3000, 0), false),
                (Made("fence", EnumBlockMaterial.Wood, 0, 0), false), (Made("clutter", EnumBlockMaterial.Wood, 3000, 0), false),
                (Made("log", EnumBlockMaterial.Wood, 0, 63), false), (Made("rock", EnumBlockMaterial.Stone, 0, 63), false),
                (Made("plant-solid", EnumBlockMaterial.Plant, 3000, 63), false),
            };
            var wrongFloods = floods.Where(f => Liquids.Floods(f.b, origin) != f.goes).Select(f => f.b.Code.Path).ToList();
            check(wrongFloods.Count == 0, $"floods: dry plants yes, other blocks no ({string.Join(", ", wrongFloods)})");
        }

        static readonly int GameReplaceable = Vintagestory.GameContent.BlockBehaviorFiniteSpreadingLiquid.ReplacableThreshold;
    }
}
