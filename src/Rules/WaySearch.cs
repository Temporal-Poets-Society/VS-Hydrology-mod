using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>Where water standing at a place goes next (decision 0013): always to the lowest land it touches, so a hollow rises until
    /// its lowest rim lets it out. One search finds the way out of one hollow, over as many ticks as it needs. A column's height is the
    /// cell water would stand in there: the first open one over its ground or over the water already in it.</summary>
    internal sealed class WaySearch
    {
        internal enum Found { More, WayOut, Drainage, TooBig, Shut, Unloaded, CannotAsk, Flat }

        /// <summary>How many blocks from its dam a pool's water walks over land at its own level for a way down; past that it stands there as a shallow lake.</summary>
        internal static int FlatReach = 128;

        /// <summary>Columns one hollow may have; a lake this wide takes any river.</summary>
        internal static int MaxColumns = 65536;
        internal const int LakeColumns = 2048;
        const int MaxClimb = 48, MaxDrop = 384, PathEnd = -1;
        /// <summary>River columns looked over to see whether a river is the dammed one, and the highest step between two of them.</summary>
        const int RiverColumns = 4096, RiverStep = 8;
        const byte Water = 1, Drains = 2, Looked = 4, Salt = 8, Slopes = 16;

        static readonly BlockFacing[] H = BlockFacing.HORIZONTALS;

        struct Column { public int height, entry, from, steps; public byte flags; }

        readonly CellSet columns = new(), own = new(), upper = new(), seen = new();
        readonly PriorityQueue<(int x, int top, int z), int> river = new();
        int ownX0, ownZ0, ownX1, ownZ1;
        readonly List<Column> data = new();
        PriorityQueue<int, long> next = new();
        readonly BlockReader r = new();
        BlockPos p, n, b;
        int looked, lake, order, at;
        int highest;
        bool fromPool, noLake, unloaded, flat;
        int lakeX, lakeZ, lakeReach;

        /// <summary>The water's height when the search ended: a hollow on the way fills to the cell below it.</summary>
        public int Level { get; private set; }
        /// <summary>The place that Unloaded and CannotAsk are about.</summary>
        public (int x, int z) Missing { get; private set; }

        void Begin(int dim, int level)
        {
            columns.Clear(); own.Clear(); upper.Clear(); data.Clear();
            next = new();
            p = new BlockPos(dim); n = new BlockPos(dim); b = new BlockPos(dim);
            looked = lake = order = 0;
            unloaded = flat = false;
            lakeReach = 0;
            at = PathEnd;
            Level = level;
        }

        /// <param name="ownHollow">The water here is a hollow this stream fills itself, however wide: no lake.</param>
        /// <param name="poolLevel">The dammed pool the stream comes from: its water rises no higher, and does not run back into it.</param>
        /// <param name="river">The dammed reach, for a stream that came back to it.</param>
        public void FromStream(int dim, int x, int y, int z, bool water, bool ownHollow, int poolLevel, List<(int x, int z)> river)
        {
            Begin(dim, y);
            foreach (var (rx, rz) in river) Own(rx, rz);
            highest = poolLevel + 1;
            fromPool = false;
            noLake = ownHollow;
            Add(x, z, new Column { height = y, entry = y, from = PathEnd, flags = water ? Water : (byte)0 });
        }

        /// <summary>From a river's dammed pool: it stands at <paramref name="level"/> and rises no more.</summary>
        /// <param name="reach">The level laid up to its outlet ends this far from the dam (0: none was): there it slopes down along its
        /// own river, and that is no way out.</param>
        public void FromPool(int dim, List<(int x, int z)> pool, int level, IBlockAccessor ba, int damX, int damZ, int reach = 0)
        {
            Begin(dim, level + 1);
            (lakeX, lakeZ, lakeReach) = (damX, damZ, reach);
            fromPool = noLake = true;
            highest = level + 1;
            r.Start(ba);
            foreach (var (x, z) in pool)
            {
                Own(x, z);
                p.Set(x, level, z);
                var f = r.Fluid(p);
                if (!Liquids.Handles(f) || !Liquids.IsSource(f)) continue;
                p.Y++;
                f = r.Fluid(p);
                if (Liquids.Handles(f) && Liquids.IsSource(f)) continue;
                // a dam raises its river near it only: far up a long lake the water does not rise to leave it
                int steps = System.Math.Max(System.Math.Abs(x - damX), System.Math.Abs(z - damZ));
                if (steps >= FlatReach) continue;
                Add(x, z, new Column { height = level + 1, entry = level + 1, from = PathEnd, steps = steps, flags = Water });
            }
        }

        void Own(int x, int z)
        {
            if (own.Count == 0) { ownX0 = ownX1 = x; ownZ0 = ownZ1 = z; }
            own.Add(x, 0, z);
            ownX0 = System.Math.Min(ownX0, x); ownX1 = System.Math.Max(ownX1, x);
            ownZ0 = System.Math.Min(ownZ0, z); ownZ1 = System.Math.Max(ownZ1, z);
        }

        /// <summary>The search ended in the dammed river itself, or in the same river upstream of that reach.</summary>
        public bool EndsInOwn(List<(int x, int z)> reach, ref int budget)
        {
            foreach (var (x, z) in reach) Own(x, z);
            var (ex, _, ez) = columns[at];
            return (data[at].flags & Salt) == 0 && OwnRiver(ex, data[at].height - 1, ez, ref budget);
        }

        /// <summary>For the offline cases: <see cref="OwnRiver"/> alone.</summary>
        internal bool OwnRiver(IBlockAccessor ba, int dim, List<(int x, int z)> reach, int x, int top, int z)
        {
            Begin(dim, top);
            r.Start(ba);
            foreach (var (rx, rz) in reach) Own(rx, rz);
            int budget = int.MaxValue;
            return OwnRiver(x, top, z, ref budget);
        }

        /// <summary>The river whose water stands here up to <paramref name="top"/> runs on to the dammed reach without passing the dam.</summary>
        bool OwnRiver(int x, int top, int z, ref int budget)
        {
            if (own.Count == 0) return false;
            if (own.Contains(x, 0, z) || upper.Contains(x, 0, z)) return true;
            seen.Clear(); river.Clear();
            seen.Add(x, 0, z);
            river.Enqueue((x, top, z), 0);
            bool mine = false;
            while (!mine && river.Count > 0 && seen.Count < RiverColumns)
            {
                (x, top, z) = river.Dequeue();
                foreach (var face in H)
                {
                    int nx = x + face.Normali.X, nz = z + face.Normali.Z;
                    if (seen.Contains(nx, 0, nz)) continue;
                    budget--;
                    if (!RiverTop(nx, top, nz, out int other)) continue;
                    if (!Joined(x, z, nx, nz, System.Math.Max(top, other), face)) continue;
                    if (own.Contains(nx, 0, nz) || upper.Contains(nx, 0, nz)) { mine = true; break; }
                    seen.Add(nx, 0, nz);
                    river.Enqueue((nx, other, nz), System.Math.Max(0, System.Math.Max(ownX0 - nx, nx - ownX1)) + System.Math.Max(0, System.Math.Max(ownZ0 - nz, nz - ownZ1)));
                }
            }
            if (mine) for (int i = 0; i < seen.Count; i++) upper.Add(seen[i].x, 0, seen[i].z);
            return mine;
        }

        /// <summary>Water passes between the two columns at <paramref name="y"/>, or under it where both hold water (under lake ice).</summary>
        bool Joined(int x, int z, int nx, int nz, int y, BlockFacing face)
        {
            for (int k = 0; k < 2; k++)
            {
                p.Set(x, y - k, z); n.Set(nx, y - k, nz);
                if (k > 0 && (r.Fluid(p).Id == 0 || r.Fluid(n).Id == 0)) return false;
                if (!Liquids.Tight(r.Solid(p), face, p) && !Liquids.Tight(r.Solid(n), face.Opposite, n)) return true;
            }
            return false;
        }

        /// <summary>The top of a river's water in a column beside one whose water stands up to <paramref name="y"/>.</summary>
        bool RiverTop(int x, int y, int z, out int top)
        {
            top = y;
            if (!r.Loaded(n.Set(x, y, z))) return false;
            if (r.Fluid(n).Id != 0) { while (top < y + RiverStep && r.Fluid(n.Set(x, top + 1, z)).Id != 0) top++; }
            else
            {
                int step = Liquids.Floods(r.Solid(n), n) ? -1 : 1;
                for (; ; )
                {
                    top += step;
                    if (top < 1 || System.Math.Abs(top - y) > RiverStep) return false;
                    // lake ice and posts in the water hold water; water under a roof is not beside it
                    if (r.Fluid(n.Set(x, top, z)).Id != 0) break;
                    if (step < 0 && !Liquids.Floods(r.Solid(n), n)) return false;
                }
                while (step > 0 && top < y + RiverStep && r.Fluid(n.Set(x, top + 1, z)).Id != 0) top++;
            }
            if (own.Contains(x, 0, z)) return true;
            // raised water stands higher than the river Earth knows
            for (int d = top; d > top - RiverStep && r.Fluid(n.Set(x, d, z)).Id != 0; d--)
                if (EarthRiverQuery.RiverWater(n, out _)) return true;
            return false;
        }

        void Add(int x, int z, Column c)
        {
            if (!columns.Add(x, 0, z)) return;
            data.Add(c);
            // a pool leaves at its own level where it can: over a bank a layer higher only after that
            bool higher = fromPool && c.height == Level && (c.flags & Water) == 0;
            next.Enqueue(data.Count - 1, ((2L * Rank(c) + (higher ? 1 : 0)) << 32) | (uint)order++);
        }

        /// <summary>The height a column is looked at in: land the raised level slopes down over counts as under it.</summary>
        int Rank(in Column c) => (c.flags & Slopes) != 0 ? Level : c.height;

        public Found Run(IBlockAccessor ba, ref int budget)
        {
            r.Start(ba);
            while (next.Count > 0)
            {
                if (budget <= 0) return Found.More;
                budget--;
                int i = next.Dequeue();
                var c = data[i];
                // the dammed river, upstream of the reach the pool was marked over
                if ((c.flags & (Drains | Salt)) == Drains && OwnRiver(columns[i].x, c.height - 1, columns[i].z, ref budget)) continue;
                if (Rank(c) < Level) { at = i; return (c.flags & Drains) != 0 ? Found.Drainage : Found.WayOut; }
                if (c.height > Level)
                {
                    if (unloaded) return Found.Unloaded;
                    Level = System.Math.Max(Level, System.Math.Min(c.height, highest));
                    // a hollow as full as the pool: the pool knows its other banks too
                    if (c.height > highest || (!fromPool && c.height == highest)) return flat ? Found.Flat : Found.Shut;
                }
                if ((c.flags & Drains) != 0) { at = i; return Found.Drainage; }
                if ((c.flags & Water) != 0 && !noLake && ++lake >= LakeColumns) { at = i; return Found.Drainage; }
                if (++looked > MaxColumns) return unloaded ? Found.Unloaded : Found.TooBig;
                c.flags |= Looked;
                data[i] = c;
                var (x, _, z) = columns[i];
                foreach (var face in H)
                {
                    int nx = x + face.Normali.X, nz = z + face.Normali.Z;
                    // the dammed river: upstream of its raised water it stands lower, and is no way out
                    if (columns.Contains(nx, 0, nz) || own.Contains(nx, 0, nz)) continue;
                    // a pool's search never climbs: all it looks over is flat land at the pool's next layer
                    if (fromPool && c.steps >= FlatReach) { flat = true; continue; }
                    switch (Enter(x, z, c, nx, nz, face, out var to, ref budget))
                    {
                        // a dammed reach may be longer than the loaded land: the pool leaves where it finds a place
                        case Found.Unloaded when fromPool: unloaded = true; Missing = (nx, nz); break;
                        case Found.Unloaded: Missing = (nx, nz); return Found.Unloaded;
                        case Found.CannotAsk: Missing = (nx, nz); return Found.CannotAsk;
                        case Found.WayOut:
                            to.from = i; to.steps = c.steps + 1;
                            if (lakeReach > 0 && to.height == Level - 1 && (to.flags & (Water | Drains)) == 0
                                && System.Math.Max(System.Math.Abs(nx - lakeX), System.Math.Abs(nz - lakeZ)) > lakeReach) to.flags |= Slopes;
                            Add(nx, nz, to);
                            break;
                    }
                }
            }
            if (unloaded) return Found.Unloaded;
            if (flat) return Found.Flat;
            Level = System.Math.Max(Level, highest);
            return Found.Shut;
        }

        /// <summary>The water goes from a column to the one beside it: in at its own height, or over the lowest wall; then down to
        /// what holds it. Shut: it cannot.</summary>
        Found Enter(int x, int z, in Column from, int nx, int nz, BlockFacing face, out Column to, ref int budget)
        {
            to = default;
            int y0 = (from.flags & Water) != 0 ? from.height - 1 : from.height, y = y0;
            Block solid, fluid;
            for (; ; y++)
            {
                if (y > y0 + MaxClimb) return Found.Shut;
                if (y > y0) budget--;
                p.Set(x, y, z);
                n.Set(nx, y, nz);
                if (!r.Loaded(n)) return Found.Unloaded;
                var side = r.Solid(p);
                if (y > y0 && !Liquids.Floods(side, p)) return Found.Shut;
                solid = r.Solid(n, out fluid);
                if (Liquids.Floods(solid, n) && !Liquids.Tight(side, face, p) && !Liquids.Tight(solid, face.Opposite, n)) break;
            }
            if (fluid.Id != 0 && !Liquids.Handles(fluid)) return Found.Shut;
            to.entry = y;
            if (Liquids.Handles(fluid) && Liquids.IsSource(fluid))
            {
                int top = y + MaxClimb;
                while (y < top && Liquids.Handles(fluid) && Liquids.IsSource(fluid)) fluid = r.Fluid(n.Set(nx, ++y, nz));
                to.entry = y;
            }
            else
                for (int bottom = y - MaxDrop; ; y--)
                {
                    if (y <= 1 || y < bottom) return Found.Shut;
                    b.Set(nx, y - 1, nz);
                    var under = r.Solid(b, out fluid);
                    if (Liquids.Tight(under, BlockFacing.UP, b) || !Liquids.Floods(under, b) || Liquids.Tight(solid, BlockFacing.DOWN, n)) break;
                    if (Liquids.Handles(fluid) && Liquids.IsSource(fluid)) break;
                    if (fluid.Id != 0 && !Liquids.Handles(fluid)) return Found.Shut;
                    budget--;
                    solid = under;
                    n.Y--;
                }
            to.height = y;
            fluid = r.Fluid(b.Set(nx, y - 1, nz));
            if (fluid.Id == 0) return Found.WayOut;
            if (Liquids.Handles(fluid) && Liquids.IsSource(fluid))
            {
                if (!fromPool && y >= highest) return Found.Shut;
                to.flags |= Water;
            }
            if (Liquids.IsSalt(fluid)) to.flags |= Drains | Salt;
            else if (!own.Contains(nx, 0, nz))
            {
                // also under ice
                bool river = EarthRiverQuery.RiverWater(b, out bool answered);
                if (!answered && b.dimension == 0 && EarthRiverQuery.Active) return Found.CannotAsk;
                if (river) to.flags |= Drains;
            }
            return Found.WayOut;
        }

        /// <summary>The way from the start to where the search ended.</summary>
        public void Way(List<(int x, int z, int height, int entry, bool water)> way)
        {
            way.Clear();
            for (int i = at; i != PathEnd; i = data[i].from)
                way.Add((columns[i].x, columns[i].z, data[i].height, data[i].entry, (data[i].flags & Water) != 0));
            way.Reverse();
        }

        /// <summary>The columns the water stands over before it runs out: lower than <see cref="Level"/>.</summary>
        public void Hollow(List<(int x, int z, int height)> hollow)
        {
            hollow.Clear();
            if (fromPool) return;
            for (int i = 0; i < data.Count; i++)
                if ((data[i].flags & Looked) != 0 && data[i].height < Level) hollow.Add((columns[i].x, columns[i].z, data[i].height));
            hollow.Sort((s, t) => s.height.CompareTo(t.height));
        }

        /// <summary>A wide search's memory goes.</summary>
        public void Done()
        {
            columns.Clear(); own.Clear(); upper.Clear(); seen.Clear(); river.Clear(); data.Clear();
            r.Start(null);
            if (data.Capacity > LakeColumns) data.Capacity = 0;
            next = new();
        }
    }
}
