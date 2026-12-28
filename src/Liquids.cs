using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hydrology
{
    /// <summary>
    /// Block facts the rules share: which liquids Hydrology handles (vanilla's water, salt water and rapid water), sources,
    /// open cells, solid ground, and the ordinary/rapid counterpart of each fresh-water block.
    /// </summary>
    public static class Liquids
    {
        public const int SourceLevel = 7;

        public static Block WaterSource, SaltSource, RapidSource;

        // tables indexed by block id, built once per world: the rules ask a block's facts here instead of reading its code or
        // variants (a string split or lookup) many times per liquid update.
        // toRapid/toWater: the same flow and height in the other kind of fresh water; toFalling: the falling ("d") variant;
        // flowOf: a fresh source's flow label (1..8 for n..nw, 0 none); kindOf and handledOf: the codes below (0: not known)
        const int FlowLabels = 8;
        const byte KindStill = 1, KindFalling = 2, KindDirectional = 3;
        const byte HandledNot = 1, HandledSalt = 2, HandledFresh = 3;
        static int[] toRapid = new int[0], toWater = new int[0];
        static int[] toFalling = new int[0];
        static byte[] flowOf = new byte[0];
        static byte[] kindOf = new byte[0];
        static byte[] handledOf = new byte[0];
        // barrierOf: whether a block lets liquid through, found when first asked (0 until then), as mods change blocks while loading
        const byte BarrierNone = 1, BarrierFull = 2, BarrierAsk = 3;
        static byte[] barrierOf = new byte[0];
        static Block[] blockOf = new Block[0];
        static readonly int[] waterSourceByFlow = new int[FlowLabels + 1], rapidSourceByFlow = new int[FlowLabels + 1];
        /// <summary>[ordinary or rapid, flow (0..7 from north by east, 8 falling), level].</summary>
        static readonly int[,,] flowing = new int[2, FlowLabels + 1, SourceLevel + 1];
        static readonly string[] Flows = { "n", "ne", "e", "se", "s", "sw", "w", "nw" };

        public static void Init(IWorldAccessor world)
        {
            WaterSource = world.GetBlock(new AssetLocation("game:water-still-7"));
            SaltSource = world.GetBlock(new AssetLocation("game:saltwater-still-7"));
            RapidSource = world.GetBlock(new AssetLocation("game:rapidwater-still-7"));
            int max = 0;
            foreach (var b in world.Blocks) if (b != null && b.Id > max) max = b.Id;
            toRapid = new int[max + 1];
            toWater = new int[max + 1];
            toFalling = new int[max + 1];
            flowOf = new byte[max + 1];
            kindOf = new byte[max + 1];
            var handled = new byte[max + 1];
            foreach (var b in world.Blocks)
                if (b != null && b.Id > 0) handled[b.Id] = (byte)(!HandlesByCode(b) ? HandledNot : b.LiquidCode == "water" ? HandledFresh : HandledSalt);
            handledOf = handled;
            barrierOf = new byte[max + 1];
            blockOf = new Block[max + 1];
            foreach (var b in world.Blocks)
                if (b != null && b.Id >= 0) blockOf[b.Id] = b;
            // a world in the same process may lack a variant the previous one had
            System.Array.Clear(waterSourceByFlow);
            System.Array.Clear(rapidSourceByFlow);
            foreach (var b in world.Blocks)
            {
                if (b == null || !Handles(b)) continue;
                string flow = b.Variant["flow"];
                kindOf[b.Id] = (byte)(flow == "still" ? KindStill : flow == "d" ? KindFalling : flow == null ? 0 : KindDirectional);
                if (b.Variant["height"] == null) continue;
                var d = world.GetBlock(b.CodeWithParts("d", b.Variant["height"]));
                if (d != null && d.Id > 0) toFalling[b.Id] = d.Id;
            }
            foreach (var b in world.Blocks)
            {
                if (b == null || !IsFresh(b) || b.Variant["height"] != "7") continue;
                int f = System.Array.IndexOf(Flows, b.Variant["flow"]) + 1;
                if (f <= 0) continue;
                flowOf[b.Id] = (byte)f;
                (b.FirstCodePart() == "rapidwater" ? rapidSourceByFlow : waterSourceByFlow)[f] = b.Id;
            }
            for (int rapid = 0; rapid < 2; rapid++)
                for (int flow = 0; flow <= FlowLabels; flow++)
                    for (int level = 1; level <= SourceLevel; level++)
                        flowing[rapid, flow, level] = world.GetBlock(new AssetLocation("game", $"{(rapid == 1 ? "rapid" : "")}water-{(flow < FlowLabels ? Flows[flow] : "d")}-{level}"))?.Id ?? 0;
            foreach (var b in world.Blocks)
            {
                if (b?.Code == null || b.Code.Domain != "game" || b.FirstCodePart() != "water") continue;
                var rapid = world.GetBlock(new AssetLocation("game", "rapid" + b.Code.Path));
                if (rapid == null || rapid.Id == 0) continue;
                toRapid[b.Id] = rapid.Id;
                toWater[rapid.Id] = b.Id;
            }
        }

        /// <summary>The world closes: its blocks hold on to the whole server.</summary>
        internal static void Forget()
        {
            WaterSource = SaltSource = RapidSource = null;
            blockOf = new Block[0];
        }

        const string BarrierMethod = nameof(Block.GetLiquidBarrierHeightOnSide);

        /// <summary><see cref="BarrierAsk"/> for a block to be asked each time: its sides differ, or a class or behaviour of its own answers (doors,
        /// chiseled blocks), which may depend on the place.</summary>
        static byte BarrierKind(Block b)
        {
            if (b.GetType().GetMethod(BarrierMethod, new[] { typeof(BlockFacing), typeof(BlockPos) })?.DeclaringType != typeof(Block)) return BarrierAsk;
            foreach (var beh in b.BlockBehaviors)
                if (beh.GetType().GetMethod(BarrierMethod, new[] { typeof(BlockFacing), typeof(BlockPos), typeof(EnumHandling).MakeByRefType() })?.DeclaringType != typeof(BlockBehavior)) return BarrierAsk;
            var origin = new BlockPos(0);
            int tight = 0;
            foreach (var face in BlockFacing.ALLFACES) if (b.GetLiquidBarrierHeightOnSide(face, origin) >= 1f) tight++;
            return tight == 0 ? BarrierNone : tight == BlockFacing.ALLFACES.Length ? BarrierFull : BarrierAsk;
        }

        /// <summary>No liquid passes this side of the block.</summary>
        public static bool Tight(Block b, BlockFacing face, BlockPos pos)
        {
            var t = barrierOf;
            int kind = b.Id >= t.Length ? BarrierAsk : t[b.Id] != 0 ? t[b.Id] : t[b.Id] = BarrierKind(b);
            return kind == BarrierFull || (kind == BarrierAsk && b.GetLiquidBarrierHeightOnSide(face, pos) >= 1f);
        }

        internal static Block BlockOf(IBlockAccessor ba, int id) => id < blockOf.Length && blockOf[id] is { } b ? b : ba.GetBlock(id);

        public static bool Handles(Block b)
        {
            if (b == null || b.Id == 0) return false;
            var t = handledOf;
            return b.Id < t.Length && t[b.Id] != 0 ? t[b.Id] >= HandledSalt : HandlesByCode(b);
        }

        static bool HandlesByCode(Block b)
        {
            if (b == null || b.Id == 0 || b.Code?.Domain != "game" || !b.IsLiquid()) return false;
            string first = b.FirstCodePart();
            return first == "water" || first == "saltwater" || first == "rapidwater";
        }

        public static bool CanTake(IBlockAccessor ba, BlockPos p, Block liquid)
        {
            if (!Open(ba, p)) return false;
            var f = Fluid(ba, p);
            return f.Id == 0 || (Same(f, liquid) && !IsSource(f));
        }

        public static bool IsFresh(Block b)
        {
            if (b == null || b.Id == 0) return false;
            var t = handledOf;
            return b.Id < t.Length && t[b.Id] != 0 ? t[b.Id] == HandledFresh : HandlesByCode(b) && b.LiquidCode == "water";
        }

        public static bool IsSalt(Block b)
        {
            if (b == null || b.Id == 0) return false;
            var t = handledOf;
            return b.Id < t.Length && t[b.Id] != 0 ? t[b.Id] == HandledSalt : HandlesByCode(b) && b.LiquidCode == "saltwater";
        }

        public static Block SourceOf(Block b) => IsSalt(b) ? SaltSource : WaterSource;

        public static bool IsRapid(Block b) => b.Id < toWater.Length && toWater[b.Id] != 0;

        public static int FallingOf(int id) => id > 0 && id < toFalling.Length ? toFalling[id] : 0;

        public static bool IsSource(Block b) => b.LiquidLevel == SourceLevel;

        public static bool IsStill(Block b) => b.Id < kindOf.Length && kindOf[b.Id] == KindStill;

        public static bool IsFalling(Block b) => b.Id < kindOf.Length && kindOf[b.Id] == KindFalling;

        public static int FlowLabel(Block b) => (b.Id < flowOf.Length ? flowOf[b.Id] : 0) - 1;

        public static int SourceWithFlow(Block kind, int flow)
        {
            int id = flow < 0 || flow >= FlowLabels ? 0 : (IsRapid(kind) ? rapidSourceByFlow : waterSourceByFlow)[flow + 1];
            return id != 0 ? id : kind.Id;
        }

        /// <summary>Flowing fresh water; flow 0..7 from north by east, below 0 falling. 0: the game has no such block.</summary>
        public static int Flowing(int flow, int level, bool rapid) => flowing[rapid ? 1 : 0, flow < 0 ? FlowLabels : flow, level];

        /// <summary>Writes a fluid block without waking anything: for water that stays as it is written.</summary>
        public static void Place(IWorldAccessor world, BlockPos pos, int blockId) => world.BlockAccessor.SetBlock(blockId, pos, BlockLayersAccess.Fluid);

        public static bool Same(Block a, Block b) => a.IsLiquid() && b.IsLiquid() && a.LiquidCode == b.LiquidCode;

        public static int Counterpart(Block b, bool rapid)
        {
            if (b.Id >= toRapid.Length) return b.Id;
            int id = rapid ? toRapid[b.Id] : toWater[b.Id];
            return id != 0 ? id : b.Id;
        }

        public static Block Fluid(IBlockAccessor ba, BlockPos p) => ba.GetBlock(p, BlockLayersAccess.Fluid);

        // scratch positions for the hot paths, one set per thread; none is held across a call that takes the same one.
        // Set(p) copies the coordinates only, so the dimension is copied too.
        [System.ThreadStatic] static BlockPos below, above, side, side2, ground;

        public static BlockPos Below(BlockPos p) { var s = below ??= new BlockPos(0); s.Set(p); s.dimension = p.dimension; return s.Down(); }
        public static BlockPos Above(BlockPos p) { var s = above ??= new BlockPos(0); s.Set(p); s.dimension = p.dimension; return s.Up(); }
        public static BlockPos Side(BlockPos p) { var s = side ??= new BlockPos(0); s.Set(p); s.dimension = p.dimension; return s; }
        public static BlockPos Side2(BlockPos p) { var s = side2 ??= new BlockPos(0); s.Set(p); s.dimension = p.dimension; return s; }

        /// <summary>
        /// The block that holds water in or out, as vanilla reads floors (GetMostSolidBlock): lake ice in the fluid layer, else
        /// the solid blocks layer. Ice must not read as air, or a source on a frozen pond drains (H7) and water over ice loops.
        /// </summary>
        public static Block Solid(IBlockAccessor ba, BlockPos p) => ba.GetBlock(p, BlockLayersAccess.MostSolid);

        /// <summary>Soil, sand or gravel as it lies (decision 0012). Built earth of the same material (rammed earth, mud brick,
        /// cob, stone paths) holds.</summary>
        public static bool Loose(Block b) =>
            b.BlockMaterial is EnumBlockMaterial.Soil or EnumBlockMaterial.Sand or EnumBlockMaterial.Gravel
            && !System.Array.Exists(BuiltEarth, s => b.Code?.Path.StartsWith(s, System.StringComparison.Ordinal) == true);

        static readonly string[] BuiltEarth = { "rammed", "mudbrick", "cob", "stonepath", "peatbrick" };

        /// <summary>Water takes the block away: no drops, the game's own break otherwise.</summary>
        public static void WashAway(IWorldAccessor world, BlockPos p) => world.BlockAccessor.BreakBlock(p, null, 0f);

        /// <summary>The solid blocks layer only: the block a player placed, never ice in the fluid layer.</summary>
        public static Block Placed(IBlockAccessor ba, BlockPos p) => ba.GetBlock(p, BlockLayersAccess.SolidBlocks);

        /// <summary>
        /// A cell liquid can be in: no solid block, one liquids replace, or a water plant (seaweed, reeds) that already holds
        /// liquid. World generation puts plants into Earth's pools after the water; read as solid, a plant under a ramp hid the
        /// drop beyond it from H4 and turned a chute ordinary.
        /// </summary>
        public static bool Open(IBlockAccessor ba, BlockPos p)
        {
            var s = Solid(ba, p);
            if (Replaced(s)) return true;
            // only plants: other blocks that hold water (clutter, chiseled blocks) stay solid as vanilla treats them (a rivulet
            // over waterlogged clutter looped when they counted as open)
            return s.BlockMaterial == EnumBlockMaterial.Plant && Fluid(ba, p).IsLiquid() && Floods(s, p);
        }

        /// <summary>A blocked river's water goes in here: also among dry plants (reeds, ferns, flowers), as the game's own water does.
        /// They stay and stand in it.</summary>
        public static bool Floods(Block solid, BlockPos p) => Replaced(solid) || (solid.BlockMaterial == EnumBlockMaterial.Plant
            && solid.GetLiquidBarrierHeightOnSide(BlockFacing.UP, p) < 1f && solid.GetLiquidBarrierHeightOnSide(BlockFacing.DOWN, p) < 1f);

        public static bool CanFlood(IBlockAccessor ba, BlockPos p, Block liquid = null)
        {
            if (!Floods(Solid(ba, p), p)) return false;
            var f = Fluid(ba, p);
            return f.Id == 0 || (Same(f, liquid ?? WaterSource) && !IsSource(f));
        }

        /// <summary>Air, or a block liquids replace.</summary>
        internal static bool Replaced(Block s) => s.Id == 0 || s.Replaceable >= BlockBehaviorFiniteSpreadingLiquid.ReplacableThreshold;

        public static bool Loaded(IBlockAccessor ba, BlockPos p) => ba.GetChunkAtBlockPos(p) != null;

        public static bool GroundBelow(IBlockAccessor ba, BlockPos p)
        {
            var below = ground ??= new BlockPos(0);
            below.Set(p);
            below.dimension = p.dimension;
            below.Down();
            return Tight(Solid(ba, below), BlockFacing.UP, below);
        }

        public static bool Passes(IBlockAccessor ba, BlockPos p, BlockPos n, BlockFacing face) => Passes(ba, Solid(ba, p), p, n, face);

        public static bool Passes(IBlockAccessor ba, Block pSolid, BlockPos p, BlockPos n, BlockFacing face)
        {
            return !Tight(pSolid, face, p) && !Tight(Solid(ba, n), face.Opposite, n);
        }

        /// <summary>Writes a fluid block and wakes it and (unless <paramref name="neighbours"/> is false) its neighbours, the
        /// vanilla way, so a changed cell spreads on by itself.</summary>
        public static void SetAndWake(IWorldAccessor world, BlockPos pos, int blockId, bool neighbours = true)
        {
            pos = pos.Copy(); // callers reuse their positions; the scheduled update keeps this one
            world.BlockAccessor.SetBlock(blockId, pos, BlockLayersAccess.Fluid);
            world.GetBlock(blockId).OnNeighbourBlockChange(world, pos, pos);
            if (neighbours) world.BlockAccessor.TriggerNeighbourBlockUpdate(pos);
        }

        /// <summary>Empties the fluid layer, also under a solid block, and wakes the neighbours.</summary>
        public static void Clear(IWorldAccessor world, BlockPos pos) => SetAndWake(world, pos, 0);
    }
}
