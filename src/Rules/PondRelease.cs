using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>H2 release (decisions 0007, 0008, 0009): an opened pond loses the water above the opening over time, and it
    /// collects at the lowest point its flow reaches (vanilla's endless sources would keep the level for ever). Only a
    /// player's break or an explosion starts it. The drains it starts, and their save: PondDrains; placed blocks and river marks: DamMarks.</summary>
    public static class PondRelease
    {
        public static bool Enabled = HydrologyConfig.Defaults.PondRelease;

        /// <summary>Seconds: a lake practically holds, a pond visibly empties.</summary>
        public static int UnlimitedSeconds = HydrologyConfig.Defaults.PondUnlimitedSeconds;

        const int MaxBody = 65536;

        const int AbsorbBody = 4096;

        const int MaxSearch = 32768;

        /// <summary>Vanilla's flowing water runs 7 blocks from a source.</summary>
        internal const int MaxRun = 8;

        /// <summary>Cells of a level walked past <see cref="MaxRun"/>: a ditch 1 wide carries the water this far, while
        /// over open land the first 8 blocks are more cells than this already.</summary>
        const int MaxDitch = 64;

        /// <summary>Kept-water lines go to the verbose debug log: a trench dug from a pond opens one at every break.</summary>
        public static System.Action<string> Log, LogKept;

        static readonly BlockFacing[] H = BlockFacing.HORIZONTALS;

        enum End { Fits, Absorbed, Kept }

        // the search is rebuilt so nothing it holds carries into the next world (HY-0032)
        internal static void ResetWorld() { largeBodies.Clear(); search = null; }

        public static int Opened(IWorldAccessor world, BlockPos pos)
        {
            int v = Opened(world, pos, 0, false, null, out _);
            if (v > 0 || pos.Y < 1 || PondDrains.WaitForLand(world, pos, missing)) return v;
            // the block was the sill of the gap over it: a dam opened to its bed lies beside the river's own water, which stays,
            // but the layer its last course held up over the river goes (HY-0031)
            var up = pos.UpCopy();
            if (!Liquids.Open(world.BlockAccessor, up)) return 0;
            v = Opened(world, up, 0, true, null, out _);
            if (v == 0) PondDrains.WaitForLand(world, up, missing);
            return v;
        }

        /// <param name="known">The openings of the drain this one continues: part of the breach even when water stands in them
        /// again.</param>
        /// <param name="unknown">The pond reached unloaded land, so it could not be measured (a saved drain asks again).</param>
        internal static int Opened(IWorldAccessor world, BlockPos pos, int rounds, bool again, List<(int x, int y, int z)> known, out bool unknown)
        {
            unknown = false;
            missing = null;
            if (!Enabled || !H2Filling.Enabled || pos.Y < 1) return 0;
            var ba = world.BlockAccessor;
            if (!Liquids.Open(ba, pos)) return 0;
            var here = Liquids.Fluid(ba, pos);
            if (here.Id != 0 && (!Liquids.Handles(here) || (Liquids.IsSource(here) && !again))) return 0;
            var b = SourceBeside(ba, pos) ?? (again ? SourceUpstream(ba, pos, here) : null);
            if (b == null) return 0;
            if (!Liquids.Open(ba, pos.UpCopy())) OverRiver(ba, pos, b);
            var start = openStart;
            if (PondDrains.Join(pos, start)) return 0;

            // one search reused (every break beside water runs it); a drain that starts takes the search's pond and plan with it
            var s = search ??= new Search();
            s.Reset(ba, pos, b);
            if (!Measure(world, s, pos, start, out unknown)) return 0;
            int topY = int.MinValue;
            foreach (var c in s.pond) if (c.y >= pos.Y) { s.drained.Add(c); s.walls.Add(c); if (c.y > topY) topY = c.y; }
            int v = s.drained.Count;
            if (v == 0) return 0;
            int layer = 0;
            foreach (var c in s.drained) if (c.y == topY) layer++;
            var outs = Outlets(ba, s, pos, b, known);
            if (TooSlow(pos, outs, layer, topY, out int width)) return 0;
            var end = WholeLayers(s, pos, topY, ref v, out bool part);
            if (end == End.Kept)
            {
                unknown = s.unknown;
                KeepsWater(s, pos, v);
                return 0;
            }

            // the top layer first, the far cells first, so the water by the opening runs to the end
            var order = s.drained.OrderByDescending(c => c.y)
                .ThenByDescending(c => (c.x - pos.X) * (c.x - pos.X) + (c.z - pos.Z) * (c.z - pos.Z)).Take(v).ToList();
            var job = new PondDrains.Drain
            {
                dim = pos.dimension, sill = pos.Y, rounds = rounds, liquid = b,
                sourceId = Liquids.SourceOf(b).Id,
                body = s.pond, drained = order, filled = s.filled, why = s.why, origin = (pos.X, pos.Y, pos.Z)
            };
            s.Release();
            PondDrains.Begin(job, outs);
            LogStarted(pos, job, v, width, topY, part);
            PondDrains.Run(world, job);
            return v;
        }

        /// <summary>Flowing cells walked from an opening to the pond it lets out.</summary>
        const int MaxUpstream = 256;

        static readonly Queue<(int x, int z)> upstream = new();
        static readonly HashSet<(int x, int z)> upstreamSeen = new();

        /// <summary>The nearest source at the opening's level through flowing water (in <see cref="openStart"/>), or null: near
        /// a gap the pond's own surface may be flowing already.</summary>
        static Block SourceUpstream(IBlockAccessor ba, BlockPos pos, Block here)
        {
            if (here.Id == 0) return null;
            var p = pos.Copy();
            var n = openN;
            upstream.Clear();
            upstreamSeen.Clear();
            upstream.Enqueue((pos.X, pos.Z));
            upstreamSeen.Add((pos.X, pos.Z));
            while (upstream.Count > 0)
            {
                var (x, z) = upstream.Dequeue();
                p.Set(x, pos.Y, z);
                foreach (var face in H)
                {
                    n.Set(p).Add(face);
                    if (upstreamSeen.Contains((n.X, n.Z)) || !Liquids.Loaded(ba, n) || !Liquids.Passes(ba, p, n, face)) continue;
                    var f = Liquids.Fluid(ba, n);
                    if (!Liquids.Same(f, here)) continue;
                    if (Liquids.IsSource(f)) { openStart.Set(n); return f; }
                    if (upstreamSeen.Count >= MaxUpstream) return null;
                    upstreamSeen.Add((n.X, n.Z));
                    upstream.Enqueue((n.X, n.Z));
                }
            }
            return null;
        }

        /// <summary>The first source beside the opening that water passes to from it (in <see cref="openStart"/>), or null.</summary>
        static Block SourceBeside(IBlockAccessor ba, BlockPos pos)
        {
            Block b = null;
            var n = openN ??= new BlockPos(0);
            var start = openStart ??= new BlockPos(0);
            n.dimension = start.dimension = pos.dimension;
            for (int i = 0; i < H.Length && b == null; i++)
            {
                n.Set(pos).Add(H[i]);
                var f = Liquids.Fluid(ba, n);
                if (Liquids.Handles(f) && Liquids.IsSource(f) && Liquids.Passes(ba, pos, n, H[i])) { b = f; start.Set(n); }
            }
            return b;
        }

        /// <summary>A tunnel through a dam's foot opens at the river's own water, which stays: the pond is what the dam holds above that river,
        /// no farther than a wall is thick (into <see cref="openStart"/>).</summary>
        static void OverRiver(IBlockAccessor ba, BlockPos pos, Block b)
        {
            if (!EarthRiverQuery.RiverWater(openStart)) return;
            var p = pos.Copy();
            var n = openN;
            upstream.Clear();
            upstreamSeen.Clear();
            upstream.Enqueue((pos.X, pos.Z));
            upstreamSeen.Add((pos.X, pos.Z));
            while (upstream.Count > 0)
            {
                var (x, z) = upstream.Dequeue();
                foreach (var face in H)
                {
                    n.Set(p.Set(x, pos.Y, z)).Add(face);
                    if (System.Math.Abs(n.X - pos.X) > H2DamPools.SameDam || System.Math.Abs(n.Z - pos.Z) > H2DamPools.SameDam || upstreamSeen.Contains((n.X, n.Z))) continue;
                    if (!Standing(ba, n, b) || !Liquids.Passes(ba, p, n, face)) continue;
                    upstreamSeen.Add((n.X, n.Z));
                    upstream.Enqueue((n.X, n.Z));
                    do p.Set(n); while (Standing(ba, n.Up(), b) && Liquids.Passes(ba, p, n, BlockFacing.UP) && EarthRiverQuery.RiverWater(n));
                    if (!Standing(ba, n, b) || !Liquids.Passes(ba, p, n, BlockFacing.UP)) continue;
                    openStart.Set(n);
                    return;
                }
            }
        }

        static bool Standing(IBlockAccessor ba, BlockPos p, Block b)
        {
            var f = Liquids.Fluid(ba, p);
            return Liquids.IsSource(f) && Liquids.Same(f, b);
        }

        /// <summary>False when the water is kept: its body was found large a moment ago, or it is large or reaches unloaded land
        /// (<paramref name="unknown"/>) now.</summary>
        static bool Measure(IWorldAccessor world, Search s, BlockPos pos, BlockPos start, out bool unknown)
        {
            unknown = false;
            // a body found large a moment ago is not measured again for every block broken on its shore
            if (InLargeBody(pos.dimension, start, world.ElapsedMilliseconds))
            {
                HydrologyStats.ReleaseKept++;
                return false;
            }
            if (s.Body(start, s.pond, MaxBody, pos.Y)) return true;
            if (s.large) RememberLargeBody(pos.dimension, s, world.ElapsedMilliseconds);
            // a body reaching unloaded land cannot be measured: the water stays (a saved drain waits)
            unknown = s.unknown;
            if (unknown) missing = s.missing;
            HydrologyStats.ReleaseKept++;
            return false;
        }

        /// <summary>The opening, the open cells beside the water above it, and a continued drain's own openings.</summary>
        static List<(int x, int y, int z)> Outlets(IBlockAccessor ba, Search s, BlockPos pos, Block b, List<(int x, int y, int z)> known)
        {
            var n = openN;
            var outs = openOuts;
            outs.Clear();
            outs.Add((pos.X, pos.Y, pos.Z));
            var a = openA ??= new BlockPos(0);
            a.dimension = pos.dimension;
            foreach (var c in s.drained)
                foreach (var face in H)
                {
                    n.Set(c.x, c.y, c.z).Add(face);
                    var m = (n.X, n.Y, n.Z);
                    // the breach is where the player opened it: leaks elsewhere on a long shore were there before
                    if (System.Math.Abs(m.X - pos.X) > MaxRun || System.Math.Abs(m.Z - pos.Z) > MaxRun) continue;
                    if (s.pond.Contains(m) || outs.Contains(m) || !Liquids.Open(ba, n) || !Liquids.Passes(ba, a.Set(c.x, c.y, c.z), n, face)) continue;
                    var f = Liquids.Fluid(ba, n);
                    if (Liquids.IsSource(f) && Liquids.Same(f, b)) continue;
                    outs.Add(m);
                }
            if (known != null)
                foreach (var o in known)
                    if (!outs.Contains(o) && Liquids.Open(ba, a.Set(o.x, o.y, o.z))) outs.Add(o);
            return outs;
        }

        /// <summary>True, the water kept, when the top layer would take longer than <see cref="UnlimitedSeconds"/> to let out.</summary>
        static bool TooSlow(BlockPos pos, List<(int x, int y, int z)> outs, int layer, int topY, out int width)
        {
            width = PondDrains.Width(outs);
            if (PondDrains.DrainRate > 0 && layer / (PondDrains.DrainRate * width * (topY - pos.Y + 1)) > UnlimitedSeconds)
            {
                HydrologyStats.ReleaseKept++;
                LogKept?.Invoke($"Hydrology: a pond opened at {pos.X},{pos.Y},{pos.Z} keeps its water (its top layer of {layer} would take over {UnlimitedSeconds} s to let out through {width} cells)");
                return true;
            }
            return false;
        }

        /// <summary>Pours the water down. A layer drained in part fills again from the sources left beside its holes, so when
        /// the basins hold less than all of it they take whole layers only (<paramref name="part"/>).</summary>
        static End WholeLayers(Search s, BlockPos pos, int topY, ref int v, out bool part)
        {
            var end = s.Pour(v);
            part = false;
            if (end == End.Kept && s.filled.Count > 0)
            {
                int whole = 0;
                for (int y = topY; y >= pos.Y; y--)
                {
                    int n1 = 0;
                    foreach (var c in s.drained) if (c.y == y) n1++;
                    if (whole + n1 > s.filled.Count) break;
                    whole += n1;
                }
                if (whole > 0)
                {
                    LogKept?.Invoke($"Hydrology: a pond opened at {pos.X},{pos.Y},{pos.Z} lets out only what the land below holds ({whole} of {v}, the basins take {s.filled.Count}; {s.why})");
                    v = whole;
                    end = End.Fits;
                    part = true;
                }
            }
            return end;
        }

        static void KeepsWater(Search s, BlockPos pos, int v)
        {
            HydrologyStats.ReleaseKept++;
            LogKept?.Invoke($"Hydrology: a pond opened at {pos.X},{pos.Y},{pos.Z} keeps its water ({s.why}; {v} sources above the opening" + (s.filled.Count > 0 ? $", {s.filled.Count} would fit below, less than its top layer" : "") + ")");
        }

        static void LogStarted(BlockPos pos, PondDrains.Drain job, int v, int width, int topY, bool part)
        {
            var plan = job.filled;
            string where = "";
            if (plan.Count > 0)
            {
                var (fx, fy, fz) = plan[0];
                int low = fy;
                foreach (var c in plan) if (c.y < low) low = c.y;
                where = $" from {fx},{fy},{fz} (lowest {low})";
            }
            Log?.Invoke($"Hydrology: a pond opened at {pos.X},{pos.Y},{pos.Z} lets out {v} sources" +
                        (PondDrains.DrainRate > 0 ? $" (about {v / (PondDrains.DrainRate * width * (topY - pos.Y + 1)):0} s through {width} cells)" : "") +
                        $": {System.Math.Min(v, plan.Count)} collect lower down{where}" + (v > plan.Count ? $", {v - plan.Count} join {job.why}" : "") +
                        (part ? $" (the pond keeps the rest: {job.why})" : ""));
        }

        // the last MaxLargeBodies bodies found large, kept LargeBodyMs (a lake does not change in that time)
        const long LargeBodyMs = 30000;
        const int MaxLargeBodies = 8;
        static readonly List<(int dim, CellSet cells, long until)> largeBodies = new();

        static bool InLargeBody(int dim, BlockPos start, long now)
        {
            ForgetOldLargeBodies(now);
            foreach (var (d, cells, _) in largeBodies) if (d == dim && cells.Contains(start.X, start.Y, start.Z)) return true;
            return false;
        }

        /// <summary>Also from the tick: each may hold a megabyte, and the next break may be long in coming.</summary>
        internal static void ForgetOldLargeBodies(long now)
        {
            for (int i = largeBodies.Count - 1; i >= 0; i--)
                if (now > largeBodies[i].until || now < largeBodies[i].until - LargeBodyMs) largeBodies.RemoveAt(i);
        }

        /// <summary>A placed block may wall a bay off from the sea, so the body is measured again; a break only joins water.</summary>
        public static void ForgetLargeBodyNear(int dim, int x, int y, int z)
        {
            for (int i = largeBodies.Count - 1; i >= 0; i--)
            {
                var (d, cells, _) = largeBodies[i];
                if (d != dim) continue;
                if (cells.Contains((x, y, z)) || cells.Contains((x + 1, y, z)) || cells.Contains((x - 1, y, z)) || cells.Contains((x, y + 1, z))
                    || cells.Contains((x, y - 1, z)) || cells.Contains((x, y, z + 1)) || cells.Contains((x, y, z - 1)))
                    largeBodies.RemoveAt(i);
            }
        }

        static void RememberLargeBody(int dim, Search s, long now)
        {
            if (largeBodies.Count >= MaxLargeBodies) largeBodies.RemoveAt(0);
            largeBodies.Add((dim, s.pond, now + LargeBodyMs));
            s.Release();
        }

        static Search search;

        /// <summary>Land not loaded that the pond of the last <see cref="Opened(IWorldAccessor, BlockPos)"/> reached.</summary>
        internal static (int x, int z)? missing;

        static BlockPos openN, openStart, openA;

        static readonly List<(int x, int y, int z)> openOuts = new();

        sealed class Search
        {
            readonly BlockReader blocks = new();
            Block b;
            int dim, sill;
            public CellSet pond = new();
            public readonly CellSet walls = new(), filledSet = new(), pools = new(), others = new();
            public List<(int x, int y, int z)> filled = new();
            public readonly List<(int x, int y, int z)> drained = new();
            public string why = "";
            int looked;
            bool fell;
            public bool unknown;
            /// <summary>Land not loaded that the pond reached.</summary>
            public (int x, int z) missing;
            public bool large;
            readonly BlockPos p = new(0), q = new(0), step = new(0), bodyA = new(0), bodyC = new(0);
            readonly Queue<(int x, int y, int z)> bodyQueue = new();
            readonly CellSet riverFloor = new(), hole = new(), beside = new();
            /// <summary>The columns of the river's own water under the pond and beside it: the held river, however deep.</summary>
            readonly CellSet riverUnder = new();
            readonly CellSet pool = new(), seen = new(), level = new(), notch = new();
            readonly Queue<((int x, int y, int z) c, int d)> layerQueue = new();
            readonly List<(int x, int y, int z)> seeds = new(), region = new();

            public void Reset(IBlockAccessor ba, BlockPos opening, Block b)
            {
                blocks.Start(ba);
                this.b = b;
                dim = opening.dimension;
                sill = opening.Y;
                p.dimension = q.dimension = step.dimension = bodyA.dimension = bodyC.dimension = dim;
                cur = (opening.X, opening.Y, opening.Z);
                pond.Clear(); walls.Clear(); filledSet.Clear(); pools.Clear(); others.Clear(); riverUnder.Clear();
                filled.Clear(); drained.Clear();
                why = "";
                looked = 0;
                fell = false;
                unknown = false;
                // else a later search that fails for another reason is remembered as a large body (HY-0032)
                large = false;
            }

            /// <summary>Water that has fallen from the opening's level runs down an open valley, which on Earth leads to a river or
            /// the sea. A lake of <see cref="AbsorbBody"/> sources keeps its water: it feeds the channel dug from it (decision 0008),
            /// while a drain's stream is only vanilla's flowing water.</summary>
            const string Unloaded = "unloaded land";

            End Beyond(string what)
            {
                if (!fell) { why = what; unknown |= what == Unloaded; return End.Kept; }
                if (pond.Count >= AbsorbBody) { why = $"{what}; a lake feeding its channel"; return End.Kept; }
                why = $"the flow down the open valley ({what})";
                return End.Absorbed;
            }

            public void Release()
            {
                pond = new();
                filled = new();
            }

            (int x, int y, int z) cur;

            /// <summary>River water is never part of the body. A body wholly outside the river's columns that meets river water at or
            /// above <paramref name="riverFrom"/> is a channel dug from the river, fed for ever; over the river's own columns the
            /// river is the floor and feed, so a dam's water drains when the dam opens (decision 0009).</summary>
            public bool Body(BlockPos from, CellSet into, int cap, int riverFrom = int.MinValue)
            {
                var f0 = blocks.Fluid(from);
                var queue = bodyQueue;
                queue.Clear();
                into.Add((from.X, from.Y, from.Z));
                queue.Enqueue((from.X, from.Y, from.Z));
                bool river = EarthRiverQuery.Active && dim == 0;
                var floor = riverFloor;
                floor.Clear();
                var a = bodyA;
                var c = bodyC;
                if (river && EarthRiverQuery.RiverWater(from)) { why = "river water"; return false; }
                bool pondBody = riverFrom != int.MinValue, fedChannel = false, overRiver = false;
                while (queue.Count > 0)
                {
                    var (x, y, z) = queue.Dequeue();
                    a.Set(x, y, z);
                    bool aRiver = river && pondBody && EarthRiverQuery.RiverColumn(a);
                    if (aRiver) overRiver = true;
                    var aSolid = blocks.Solid(a); // read once for the six faces
                    foreach (var face in BlockFacing.ALLFACES)
                    {
                        c.Set(a).Add(face);
                        if (c.Y < 0 || into.Contains(c.X, c.Y, c.Z)) continue;
                        // an unloaded neighbour reads as air: the body cannot be measured (it may be a lake)
                        if (!blocks.Loaded(c)) { unknown = true; missing = (c.X, c.Z); why = "unloaded land"; return false; }
                        if (!blocks.Passes(aSolid, a, c, face, out var f)) continue;
                        if (!Liquids.IsSource(f) || !Liquids.Same(f, f0)) continue;
                        if (river && (floor.Contains((c.X, c.Y, c.Z)) || EarthRiverQuery.RiverWater(c)))
                        {
                            if (c.Y >= riverFrom && !(pondBody ? aRiver : EarthRiverQuery.RiverColumn(a)))
                            {
                                if (!pondBody) { why = "river water"; return false; }
                                fedChannel = true;
                            }
                            floor.Add((c.X, c.Y, c.Z));
                            continue;
                        }
                        if (into.Count >= cap) { why = "a large body of water"; large = true; return false; }
                        into.Add(c.X, c.Y, c.Z);
                        queue.Enqueue((c.X, c.Y, c.Z));
                    }
                }
                looked += into.Count;
                if (pondBody) foreach (var (x, _, z) in floor) riverUnder.Add(x, 0, z);
                if (fedChannel && !overRiver) { why = "river water"; return false; }
                return true;
            }

            bool Loaded(int x, int y, int z) => blocks.Loaded(p.Set(x, y, z));

            bool Wall(int x, int y, int z, int fx, int fy, int fz, BlockFacing face)
            {
                p.Set(fx, fy, fz);
                q.Set(x, y, z);
                return walls.Contains((x, y, z)) || filledSet.Contains((x, y, z)) || !blocks.Open(q) || !blocks.Passes(p, q, face);
            }

            bool Supported(int x, int y, int z)
            {
                if (filledSet.Contains((x, y - 1, z)) || pools.Contains((x, y - 1, z))) return true;
                if (blocks.GroundBelow(p.Set(x, y, z))) return true;
                q.Set(x, y - 1, z);
                if (!blocks.Open(q) || !blocks.Passes(p, q, BlockFacing.DOWN)) return true;
                return false;
            }

            public End Pour(int v)
            {
                seeds.Clear();
                seeds.Add(cur);
                while (true)
                {
                    region.Clear();
                    var r = Layer(seeds, region, v, out var spill, out bool closed);
                    if (r != End.Fits) return r;
                    if (spill.HasValue)
                    {
                        var (x, y, z) = spill.Value;
                        fell = true;
                        while (true)
                        {
                            if (y - 1 < 1) { why = "the world's floor"; return End.Kept; }
                            if (!Loaded(x, y - 1, z)) return Beyond(Unloaded);
                            if (blocks.GroundBelow(p.Set(x, y, z)) || filledSet.Contains((x, y - 1, z)) || pools.Contains((x, y - 1, z))) break;
                            var f = blocks.Fluid(p.Set(x, y - 1, z));
                            if (Liquids.IsSource(f))
                            {
                                var e = Join(x, y - 1, z);
                                if (e != End.Fits) return e;
                                break;
                            }
                            if (!blocks.Open(p) || !blocks.Passes(q.Set(x, y, z), p, BlockFacing.DOWN)) break; // rests on it
                            y--;
                            if (++looked > MaxSearch) return Beyond("open land beyond the search");
                        }
                        seeds.Clear();
                        seeds.Add((x, y, z));
                        continue;
                    }
                    if (region[0].y >= sill) { why = $"no lower land within {MaxRun} blocks of the opening, or down a ditch of {MaxDitch}"; return End.Kept; }
                    if (v < region.Count) { FillPart(v); return End.Fits; }
                    foreach (var c in region) Put(c);
                    v -= region.Count;
                    if (v == 0) return End.Fits;
                    if (!closed) return Beyond("open land beyond the search");
                    seeds.Clear();
                    foreach (var (x, y, z) in region)
                        if (!Wall(x, y + 1, z, x, y, z, BlockFacing.UP)) seeds.Add((x, y + 1, z));
                    if (seeds.Count == 0) { why = "a closed basin too small for the water"; return End.Kept; }
                }
            }

            void Put((int x, int y, int z) c) { filled.Add(c); filledSet.Add(c); }

            /// <summary>Fills <paramref name="v"/> cells of the level, nearest first, and leaves no notch that the game would
            /// turn into one more source than the pond held.</summary>
            void FillPart(int v)
            {
                level.Clear();
                foreach (var c in region) level.Add(c);
                foreach (var c in region)
                {
                    if (v == 0) return;
                    if (filledSet.Contains(c)) continue;
                    notch.Clear();
                    notch.Add(c);
                    for (int i = 0; i < notch.Count && notch.Count <= v; i++)
                    {
                        var (x, y, z) = notch[i];
                        for (int dx = -1; dx <= 1; dx++)
                            for (int dz = -1; dz <= 1; dz++)
                                if (level.Contains(x + dx, y, z + dz) && Water(x + dx, y, z + dz) == 0 && Turns(x + dx, y, z + dz)) notch.Add(x + dx, y, z + dz);
                    }
                    if (notch.Count > v) continue;
                    foreach (var n in notch) Put(n);
                    v -= notch.Count;
                }
                notch.Clear();
                foreach (var c in region)
                {
                    if (v == 0) return;
                    if (filledSet.Contains(c)) continue;
                    Put(c);
                    v--;
                }
            }

            /// <summary>The game's own rule: flowing water with three sources beside it, or two and three at its corners,
            /// becomes a source.</summary>
            bool Turns(int x, int y, int z)
            {
                int beside = Water(x + 1, y, z) + Water(x - 1, y, z) + Water(x, y, z + 1) + Water(x, y, z - 1);
                return beside >= 3 || beside == 2
                    && Water(x + 1, y, z + 1) + Water(x + 1, y, z - 1) + Water(x - 1, y, z + 1) + Water(x - 1, y, z - 1) >= 3;
            }

            int Water(int x, int y, int z) => filledSet.Contains(x, y, z) || notch.Contains(x, y, z) || pools.Contains(x, y, z) || others.Contains(x, y, z) ? 1 : 0;

            End Join(int x, int y, int z)
            {
                if (pools.Contains((x, y, z))) return End.Fits;
                if (pond.Contains((x, y, z))) { why = "the pond itself"; return End.Kept; }
                var f = blocks.Fluid(p.Set(x, y, z));
                if (!Liquids.Same(f, b)) { why = "another liquid"; return End.Kept; }
                if (HeldRiver(x, y, z)) return End.Fits;
                pool.Clear();
                if (!Body(p, pool, AbsorbBody)) return unknown ? Beyond(Unloaded) : End.Absorbed;
                if (looked > MaxSearch) return Beyond("open land beyond the search");
                foreach (var c in pool) if (pond.Contains(c)) { why = "the pond itself"; return End.Kept; }
                pools.UnionWith(pool);
                return End.Fits;
            }

            /// <summary>Cells of a hole in a dam: more is the river going on below it, unless they lie along the held river; and those looked
            /// through at most.</summary>
            const int MaxHole = 256, MaxHoleAlong = 1024;

            /// <summary>The river water here is the dammed river itself, in a hole that does not go through its dam (HY-0056): from here,
            /// without the river under the pond, the water gets no farther than a wall is thick, counted from the opening or from the held
            /// river: many blocks gone from the lake in one instant are a hole longer than that, with the river all along it (HY-0070). The
            /// hole's cells then take none (<see cref="pools"/>).</summary>
            bool HeldRiver(int x, int y, int z)
            {
                if (riverUnder.Count == 0 || !EarthRiverQuery.RiverWater(p.Set(x, y, z))) return false;
                hole.Clear();
                beside.Clear();
                bool far = false;
                if (!riverUnder.Contains(x, 0, z)) hole.Add(x, y, z);
                for (int i = 0; i < hole.Count; i++)
                {
                    var c = hole[i];
                    if (hole.Count > MaxHoleAlong) return false;
                    far |= FarFromOpening(c);
                    bool held = false;
                    foreach (var face in BlockFacing.ALLFACES)
                    {
                        q.Set(c.x, c.y, c.z);
                        step.Set(q).Add(face);
                        if (step.Y > y || hole.Contains(step.X, step.Y, step.Z) || pond.Contains(step.X, step.Y, step.Z)) continue;
                        bool river = riverUnder.Contains(step.X, 0, step.Z);
                        if (river && held) continue;
                        if (!blocks.Loaded(step)) return false;
                        if (!blocks.Open(step) || !blocks.Passes(q, step, face)) continue;
                        if (river) held = true;
                        else hole.Add(step.X, step.Y, step.Z);
                    }
                    if (held) beside.Add(c.x, c.y, c.z);
                }
                if ((far || hole.Count > MaxHole) && !AlongHeldRiver()) return false;
                pools.UnionWith(hole);
                pools.Add(x, y, z);
                looked += hole.Count;
                return true;
            }

            bool FarFromOpening((int x, int y, int z) c) => System.Math.Abs(c.x - cur.x) > H2DamPools.SameDam || System.Math.Abs(c.z - cur.z) > H2DamPools.SameDam;

            /// <summary>The cells of <see cref="hole"/> are no farther from the held river, through the hole, than a wall is thick; in a small
            /// hole only those far from the opening count.</summary>
            bool AlongHeldRiver()
            {
                for (int i = 0, end = beside.Count, steps = 1; i < beside.Count && steps < H2DamPools.SameDam; steps++, end = beside.Count)
                    for (; i < end; i++)
                    {
                        var c = beside[i];
                        foreach (var face in BlockFacing.ALLFACES)
                        {
                            q.Set(c.x, c.y, c.z);
                            step.Set(q).Add(face);
                            if (hole.Contains(step.X, step.Y, step.Z) && blocks.Passes(q, step, face)) beside.Add(step.X, step.Y, step.Z);
                        }
                    }
                foreach (var c in hole) if (!beside.Contains(c) && (hole.Count > MaxHole || FarFromOpening(c))) return false;
                return true;
            }

            /// <summary>The level's open cells the water reaches, nearest first: a cell with nothing under it within
            /// <see cref="MaxRun"/>, or at the end of a ditch, is the <paramref name="spill"/>; without one, <paramref name="closed"/> says whether the level was
            /// searched to its walls.</summary>
            End Layer(List<(int x, int y, int z)> seeds, List<(int x, int y, int z)> region, int water,
                      out (int x, int y, int z)? spill, out bool closed)
            {
                spill = null;
                closed = true;
                bool atSill = seeds[0].y >= sill;
                int limit = atSill ? MaxRun : int.MaxValue;
                // a lake feeds the channel dug from it and keeps its level
                bool ditch = pond.Count < AbsorbBody;
                seen.Clear();
                var queue = layerQueue;
                queue.Clear();
                foreach (var c in seeds)
                    if (seen.Add(c)) queue.Enqueue((c, 0));
                while (queue.Count > 0)
                {
                    var (c, d) = queue.Dequeue();
                    if (d > limit && !(ditch && region.Count < MaxDitch)) { closed = false; continue; }
                    if (!Loaded(c.x, c.y, c.z)) return Beyond(Unloaded);
                    if (!Supported(c.x, c.y, c.z))
                    {
                        spill = c;
                        return End.Fits;
                    }
                    region.Add(c);
                    if (!atSill && region.Count == water) limit = d + MaxRun;
                    if (++looked > MaxSearch) return Beyond("open land beyond the search");
                    foreach (var face in H)
                    {
                        step.Set(c.x, c.y, c.z).Add(face);
                        var m = (x: step.X, y: step.Y, z: step.Z);
                        if (seen.Contains(m) || Wall(m.x, m.y, m.z, c.x, c.y, c.z, face)) continue;
                        seen.Add(m);
                        var f = blocks.Fluid(p.Set(m.x, m.y, m.z));
                        if (f.Id != 0 && !Liquids.Handles(f)) continue;
                        if (Liquids.IsSource(f))
                        {
                            // a level canal to water at the pond's own height carries nothing down
                            if (atSill && d > limit) continue;
                            if (pools.Contains(m) || pond.Contains(m) || others.Contains(m) || HeldRiver(m.x, m.y, m.z)) continue;
                            pool.Clear();
                            if (!Body(p, pool, AbsorbBody)) return unknown ? Beyond(Unloaded) : End.Absorbed;
                            others.UnionWith(pool);
                            if (looked > MaxSearch) return Beyond("open land beyond the search");
                            continue;
                        }
                        // over a pool it landed on the water runs on as a stream: only dry land counts towards the reach
                        queue.Enqueue((m, pools.Contains((c.x, c.y - 1, c.z)) ? d : d + 1));
                    }
                }
                return End.Fits;
            }
        }
    }
}
