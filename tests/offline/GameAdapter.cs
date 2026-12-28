// Minimal API facts for compiling the actual H2 rule (H2Filling, HeldLevels, PondRelease, PondDrains, DamMarks, H2DamPools) and, since
// HY-0019, the actual H4Rapids and H7Settling without game DLLs. The surrounding engine is watersim's calibrated port, not
// the engine itself. A block is the sim's fluid code (kind, flow, level); a solid cell is a full liquid barrier. No Harmony,
// chunk packing or Earth binding is emulated here.
using System.Linq;
using WaterSim;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Vintagestory.API.MathTools
{
    public sealed class Vec3i { public int X, Y, Z; public Vec3i(int x, int y, int z) { X = x; Y = y; Z = z; } }
    public sealed class BlockFacing
    {
        public int X, Y, Z;
        public Vec3i Normali => new(X, Y, Z);
        public BlockFacing Opposite => X == 1 ? HORIZONTALS[3] : X == -1 ? HORIZONTALS[1] : Z == 1 ? HORIZONTALS[0] : Z == -1 ? HORIZONTALS[2] : Y == 1 ? DOWN : UP;
        BlockFacing(int x, int y, int z) { X = x; Y = y; Z = z; }
        public static readonly BlockFacing[] HORIZONTALS = { new(0, 0, -1), new(1, 0, 0), new(0, 0, 1), new(-1, 0, 0) };
        public static readonly BlockFacing UP = new(0, 1, 0);
        public static readonly BlockFacing DOWN = new(0, -1, 0);
        public static readonly BlockFacing[] ALLFACES = { HORIZONTALS[0], HORIZONTALS[1], HORIZONTALS[2], HORIZONTALS[3], UP, DOWN };
    }
    public sealed class BlockPos
    {
        public int X, Y, Z, dimension;
        public BlockPos(int dim) { dimension = dim; }
        public BlockPos(int x, int y, int z, int dim = 0) { X = x; Y = y; Z = z; dimension = dim; }
        public BlockPos Set(BlockPos p) { X = p.X; Y = p.Y; Z = p.Z; return this; }
        public BlockPos Set(int x, int y, int z) { X = x; Y = y; Z = z; return this; }
        public BlockPos Add(BlockFacing f) { X += f.X; Y += f.Y; Z += f.Z; return this; }
        public BlockPos AddCopy(BlockFacing f) => Copy().Add(f);
        public BlockPos Copy() => new(X, Y, Z, dimension);
        public BlockPos Down() { Y--; return this; }
        public BlockPos DownCopy() => Copy().Down();
        public BlockPos Up() { Y++; return this; }
        public BlockPos UpCopy() => Copy().Up();
    }
}
namespace Vintagestory.API.Common
{
    public sealed class Block
    {
        public int Id;
        /// <summary>The solid layer's block of a cell (Liquids.Solid): a full liquid barrier when the cell is solid.</summary>
        public float Barrier;
        /// <summary>P6: vanilla's default DisplacesLiquids is SideSolid.SidesAndBase (a full block yes; a slab, a fence no).</summary>
        public bool SidesAndBase;
        /// <summary>Soil, sand or gravel (Liquids.Loose).</summary>
        public bool Loose;
        public bool DisplacesLiquids(IBlockAccessor ba, BlockPos pos) => SidesAndBase;
        public int LiquidLevel => F.Level(Id);
        public string LiquidCode => Id == 0 ? null : F.Kind(Id) == F.Salt ? "saltwater" : "water";
        public bool IsLiquid() => Id != 0;
        public float GetLiquidBarrierHeightOnSide(Vintagestory.API.MathTools.BlockFacing face, BlockPos pos) => Barrier;
        public void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neib) => ((Issue20Tests.GameWorld)world).Sim.Wake(pos.X, pos.Y, pos.Z);
    }
    public interface IBlockAccessor { Block Fluid(BlockPos p); bool Solid(BlockPos p); object GetChunkAtBlockPos(BlockPos p); }
    public interface IWorldAccessor { IBlockAccessor BlockAccessor { get; } Config Config { get; } long ElapsedMilliseconds { get; } Block[] Blocks { get; } }
}
namespace Vintagestory.API.Config
{
    public static class GlobalConstants { public const int ChunkSize = 32; }
}
namespace Vintagestory.GameContent
{
    /// <summary>Vanilla's liquid behaviour, as far as H7 calls it: the block of the same liquid and flow at a level.</summary>
    public class BlockBehaviorFiniteSpreadingLiquid
    {
        public int GetLiquidBlockId(Vintagestory.API.Common.IWorldAccessor world, BlockPos pos, Vintagestory.API.Common.Block b, int level) =>
            level < 1 ? 0 : WaterSim.F.Make(WaterSim.F.Kind(b.Id), WaterSim.F.Flow(b.Id), level);
    }
}
namespace Vintagestory.API.Common
{
    public sealed class Config
    {
        public bool Vessels = true, VesselsWithQuery;
        public bool? Flooding;
        public bool HasAttribute(string key) => key == "hydrologyFlooding" && Flooding.HasValue;
        public void SetBool(string key, bool value) { if (key == "hydrologyFlooding") Flooding = value; }
        public bool GetAsBool(string key, bool fallback) => key switch
        {
            "hydrologyFlooding" => Flooding ?? fallback,
            "hydrologyFillVessels" => Vessels,
            "hydrologyFillVesselsWithRiverQuery" => VesselsWithQuery,
            _ => fallback
        };
    }
}
namespace Hydrology
{
    public static class EarthRiverQuery
    {
        public static bool Active;
        public static System.Func<BlockPos, bool> IsRiver = _ => false;
        /// <summary>Earth's span: the column's generated water surface (null: no span, any height is river, as before
        /// Earth 2.0.0-rc.2).</summary>
        public static System.Func<BlockPos, int> Surface;
        /// <summary>The lowest river water; null: no range, water at any height.</summary>
        public static System.Func<BlockPos, int> Bed;
        /// <summary>F1: columns Earth gives no answer for (not ready, resting after a failure); null: every column answers.
        /// The old reads say "no river" there, as the real ones do.</summary>
        public static System.Func<BlockPos, bool> NoAnswer;
        /// <summary>F1: where the discharge read (At) alone gets no answer, the marking reads before it having been answered.</summary>
        public static System.Func<BlockPos, bool> NoAnswerAt;
        /// <summary>F1: runs as the discharge read (At) starts, as a read that trips Earth's breaker (and unbinds) would.</summary>
        public static System.Action<BlockPos> OnAt;
        /// <summary>Only dimension 0 has rivers: elsewhere a bound query's "no" is an answer.</summary>
        static bool Answered(BlockPos p) => Active && (p.dimension != 0 || NoAnswer == null || !NoAnswer(p));
        static bool AnsweredAt(BlockPos p) => Answered(p) && (p.dimension != 0 || NoAnswerAt == null || !NoAnswerAt(p));
        public static bool River(BlockPos p) => Active && p.dimension == 0 && Answered(p) && IsRiver(p) && (Surface == null || p.Y <= Surface(p) + 2);
        public static bool RiverColumn(BlockPos p) => Active && p.dimension == 0 && Answered(p) && IsRiver(p);
        public static double Discharge = 1200;
        /// <summary>The way every river runs (0..7 from north by east).</summary>
        public static int FlowAt = -1;
        public static System.Func<BlockPos, int> FlowOf;
        public static bool At(BlockPos p, out bool rapids, out double slope, out double discharge, out int flow)
        {
            // the discharge stays the fixed one unbound, as the cases before F1 read it; only a column without an answer reads 0
            OnAt?.Invoke(p);
            bool silent = p.dimension == 0 && ((NoAnswer != null && NoAnswer(p)) || (NoAnswerAt != null && NoAnswerAt(p)));
            rapids = false; slope = 0; discharge = silent ? 0 : Discharge; flow = FlowOf?.Invoke(p) ?? FlowAt;
            return !silent && River(p);
        }
        public static bool RiverWater(BlockPos p) => Active && p.dimension == 0 && Answered(p) && IsRiver(p) && (Surface == null || p.Y <= Surface(p)) && (Bed == null || p.Y >= Bed(p));
        // F1: the reads that say whether they were answered
        public static bool At(BlockPos p, out bool rapids, out double slope, out double discharge, out int flow, out bool answered)
        {
            bool river = At(p, out rapids, out slope, out discharge, out flow);
            answered = AnsweredAt(p);
            return river;
        }
        public static bool RiverWater(BlockPos p, out bool answered) { answered = Answered(p); return answered && RiverWater(p); }
        public static bool RiverColumn(BlockPos p, out bool answered) { answered = Answered(p); return answered && RiverColumn(p); }
        // HY-0019: what H4 reads
        public static int Version = 3;
        public static System.Func<BlockPos, bool> IsRapids = _ => false;
        public static bool Rapids(BlockPos p, bool source = false) => River(p) && IsRapids(p);
        public static int LabelledFlow(BlockPos p) => -1;
        public static bool NotReady(BlockPos p) => false;
        // Fable's pass (R2): the driver asks whether the query was unbound at run time
        public static bool UnboundPending;
        public static bool TakeUnbound() { bool u = UnboundPending; UnboundPending = false; return u; }
    }
    public static class HydrologyStats
    {
        public static long Filled, Refilled, FilledVessels, VesselsRefused, VesselsInRiverRefused, FilledPockets, Unheld, Unsupplied, FedChannel, DamsWoken, DrainSourcesRefused,
            Released, ReleasedCells, ReleaseAbsorbed, ReleaseKept, DamLayers, DamSources, DamBlocksWashed, StreamCells, StreamSources,
            SourcesDrained, Relaxed, RapidSourcesReverted, RapidSourcesByQuery, RapidSources, MadeRapid, MadeOrdinary, LabelsKeptWaiting,
            Labelled, FlowLabelsKept, EdgeWakes;
    }
    /// <summary>The searches' reader; the real one (src/BlockReader.cs) is checked against the game's reads by the registry test.</summary>
    public sealed class BlockReader
    {
        IBlockAccessor ba;
        public BlockReader Start(IBlockAccessor ba) { this.ba = ba; return this; }
        public Block Fluid(BlockPos p) => Liquids.Fluid(ba, p);
        public Block Solid(BlockPos p) => Liquids.Solid(ba, p);
        public Block Solid(BlockPos p, out Block fluid) { fluid = Fluid(p); return Solid(p); }
        public bool Loaded(BlockPos p) => Liquids.Loaded(ba, p);
        public bool Open(BlockPos p) => Liquids.Open(ba, p);
        public bool Open(BlockPos p, Block solid) => Open(p);
        public bool GroundBelow(BlockPos p) => Liquids.GroundBelow(ba, p);
        public bool Passes(BlockPos p, BlockPos n, BlockFacing face) => Liquids.Passes(ba, p, n, face);
        public bool Passes(Block pSolid, BlockPos p, BlockPos n, BlockFacing face) => Liquids.Passes(ba, pSolid, p, n, face);
        public bool Passes(Block pSolid, BlockPos p, BlockPos n, BlockFacing face, out Block fluid) { fluid = Fluid(n); return Passes(pSolid, p, n, face); }
    }
    public static class Liquids
    {
        public static readonly Block WaterSource = new() { Id = F.Make(F.Water, F.Still, 7) };
        public static readonly Block SaltSource = new() { Id = F.Make(F.Salt, F.Still, 7) };
        public static readonly Block RapidSource = new() { Id = F.Make(F.Rapid, F.Still, 7) };
        public const int SourceLevel = 7;
        public static bool IsSource(Block b) => F.IsSource(b.Id);
        // HY-0019: what H4 and H7 read
        public static bool IsRapid(Block b) => F.IsRapid(b.Id);
        public static bool IsFresh(Block b) => F.IsFresh(b.Id);
        public static int Counterpart(Block b, bool rapid) => b.Id == 0 || F.Kind(b.Id) == F.Salt ? b.Id : F.WithKind(b.Id, rapid ? F.Rapid : F.Water);
        public static int FallingOf(int id) => id == 0 ? 0 : F.WithFlow(id, F.D);
        public static int FlowLabel(Block b) => F.IsFresh(b.Id) && F.IsSource(b.Id) && F.Flow(b.Id) >= F.N && F.Flow(b.Id) <= F.NW ? F.Flow(b.Id) - 1 : -1;
        public static int SourceWithFlow(Block kind, int flow) => flow < 0 || flow > 7 ? kind.Id : F.Make(F.Kind(kind.Id), flow + 1, 7);
        public static int Flowing(int flow, int level, bool rapid) => F.Make(rapid ? F.Rapid : F.Water, flow < 0 ? F.D : flow + 1, level);
        public static void Place(IWorldAccessor world, BlockPos p, int id) => ((Issue20Tests.GameWorld)world).Sim.W.SetFluid(p.X, p.Y, p.Z, id);
        public static bool IsStill(Block b) => b.Id != 0 && F.Flow(b.Id) == F.Still;
        public static bool IsFalling(Block b) => b.Id != 0 && F.Flow(b.Id) == F.D;
        static readonly Block solidCell = new() { Barrier = 1f }, openCell = new() { Barrier = 0f };
        /// <summary>Lake ice, or a post standing in water: the fluid layer holds water, the cell reads solid.</summary>
        public static System.Predicate<BlockPos> Ice = _ => false;
        public static Block Solid(IBlockAccessor ba, BlockPos p) => ba.Solid(p) || Ice(p) ? solidCell : openCell;
        // P6: the solid layer's block, as placed (GameWorld.Placed), else a full block or air
        static readonly Block fullBlock = new() { Barrier = 1f, SidesAndBase = true };
        public static Block Placed(IBlockAccessor ba, BlockPos p) =>
            ba is Issue20Tests.GameWorld g && g.Placed.TryGetValue((p.X, p.Y, p.Z), out var b) ? b : ba.Solid(p) ? fullBlock : openCell;
        public static bool Loose(Block b) => b.Loose;
        public static void WashAway(IWorldAccessor world, BlockPos p)
        {
            var g = (Issue20Tests.GameWorld)world;
            g.Placed.Remove((p.X, p.Y, p.Z));
            g.Sim.BreakBlock(p.X, p.Y, p.Z);
        }
        /// <summary>Also under a solid cell, which SetDirect refuses.</summary>
        public static void Clear(IWorldAccessor world, BlockPos p)
        {
            var sim = ((Issue20Tests.GameWorld)world).Sim;
            sim.W.SetFluid(p.X, p.Y, p.Z, 0);
            sim.QueueNeighbourUpdate(p.X, p.Y, p.Z);
        }
        public static BlockPos Above(BlockPos p) => p.UpCopy();
        public static BlockPos Side(BlockPos p) => p.Copy();
        public static bool Handles(Block b) => b.Id != 0;
        public static bool Same(Block a, Block b) => F.Same(a.Id, b.Id);
        // Fable's pass (R3, R5)
        public static bool IsSalt(Block b) => b.Id != 0 && F.Kind(b.Id) == F.Salt;
        public static Block SourceOf(Block b) => IsSalt(b) ? SaltSource : WaterSource;
        public static bool CanTake(IBlockAccessor ba, BlockPos p, Block liquid)
        {
            if (!Open(ba, p)) return false;
            var f = Fluid(ba, p);
            return f.Id == 0 || (Same(f, liquid) && !IsSource(f));
        }
        public static Block Fluid(IBlockAccessor ba, BlockPos p) => ba.Fluid(p);
        public static bool GroundBelow(IBlockAccessor ba, BlockPos p) => ba.Solid(p.DownCopy());
        public static bool Tight(Block b, BlockFacing face, BlockPos pos) => b.Barrier >= 1f;
        /// <summary>Dry plants stand here.</summary>
        public static System.Predicate<BlockPos> Plants = _ => false;
        public static bool Open(IBlockAccessor ba, BlockPos p) => !ba.Solid(p) && (!Plants(p) || ba.Fluid(p).Id != 0);
        public static bool Floods(Block solid, BlockPos p) => solid.Barrier < 1f;
        public static bool CanFlood(IBlockAccessor ba, BlockPos p, Block liquid = null)
        {
            var f = Fluid(ba, p);
            return !ba.Solid(p) && (f.Id == 0 || (Same(f, liquid ?? WaterSource) && !IsSource(f)));
        }
        public static bool Loaded(IBlockAccessor ba, BlockPos p) => !(ba is Issue20Tests.GameWorld g && g.Unloaded != null && g.Unloaded(p));
        public static bool Passes(IBlockAccessor ba, BlockPos p, BlockPos n, BlockFacing face) => !ba.Solid(p) && !ba.Solid(n);
        public static bool Passes(IBlockAccessor ba, Block pSolid, BlockPos p, BlockPos n, BlockFacing face) => pSolid.Barrier < 1f && !ba.Solid(n);
        public static BlockPos Below(BlockPos p) => p.DownCopy();
        public static BlockPos Side2(BlockPos p) => p.Copy();
        public static void SetAndWake(IWorldAccessor world, BlockPos p, int id, bool neighbours = true)
        {
            var sim = ((Issue20Tests.GameWorld)world).Sim;
            sim.SetDirect(p.X, p.Y, p.Z, id);
            Hydrology.Rules.DamWashout.WaterAt(p);
            sim.Wake(p.X, p.Y, p.Z);
            if (neighbours) sim.QueueNeighbourUpdate(p.X, p.Y, p.Z);
        }
    }
}
namespace Issue20Tests
{
    public sealed class GameWorld : IWorldAccessor, IBlockAccessor
    {
        public Sim Sim;
        public IBlockAccessor BlockAccessor => this;
        public Config Config { get; } = new();
        /// <summary>Cells the rules see as unloaded chunks (null: all loaded).</summary>
        public System.Func<BlockPos, bool> Unloaded;
        /// <summary>P6: blocks placed with a shape (a slab, a fence), by cell; others read as a full block or air.</summary>
        public readonly System.Collections.Generic.Dictionary<(int, int, int), Block> Placed = new();
        public long ElapsedMilliseconds => Sim.Now;
        // one Block per id, as the game hands out its registered blocks (HY-0010's measurement counts only the rules' own garbage)
        static readonly System.Collections.Generic.Dictionary<int, Block> blocks = new();
        public Block Fluid(BlockPos p)
        {
            int id = Sim.Fl(p.X, p.Y, p.Z);
            if (!blocks.TryGetValue(id, out var b)) blocks[id] = b = new Block { Id = id };
            return b;
        }
        public bool Solid(BlockPos p) => Sim.Solid(p.X, p.Y, p.Z);
        public object GetChunkAtBlockPos(BlockPos p) => Unloaded != null && Unloaded(p) ? null : this;
        // every fluid code the sim can make (kind << 8 | flow << 4 | level), as world.Blocks indexes the game's blocks
        static Block[] all;
        public Block[] Blocks => all ??= System.Linq.Enumerable.Range(0, 1024).Select(i => new Block { Id = i }).ToArray();
        public GameWorld(Sim sim, int dimension = 0)
        {
            Sim = sim;
            Probe.Register(sim);
            Hydrology.Rules.H2Filling.ResetWorld();
            Hydrology.Rules.DamWashout.ResetWorld();
            sim.Holds = (x, y, z) => Hydrology.Rules.DamStreams.Holds(this, new BlockPos(x, y, z, dimension));
            // H5's After: the game's own rules make no source in a cell a drain has emptied
            sim.AfterOverride = (x, y, z, before) =>
            {
                var pos = new BlockPos(x, y, z, dimension);
                int now = sim.Fl(x, y, z), below = sim.Fl(x, y - 1, z);
                if (!F.IsSource(now)) return false;
                if (!F.IsSource(before)) Hydrology.Rules.HeldLevels.Progress(pos);
                if (Hydrology.Rules.PondDrains.Running == 0) return false;
                if (F.IsSource(below) && F.Same(now, below) && Hydrology.Rules.PondDrains.Draining(pos.DownCopy())) Hydrology.Liquids.SetAndWake(this, pos.DownCopy(), 0);
                if (F.IsSource(before) || !Hydrology.Rules.PondDrains.Draining(pos)) return false;
                Hydrology.Liquids.SetAndWake(this, pos, 0);
                return true;
            };
            sim.FillOverride = (x, y, z, id) =>
            {
                var pos = new BlockPos(x, y, z, dimension);
                Hydrology.Rules.DamWashout.WaterAt(pos); // H5's After, on every update
                return Hydrology.Rules.H2Filling.TryFill(this, pos, new Block { Id = id });
            };
        }
    }
}
