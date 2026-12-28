using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>H4: a fall of 2 or more over a short distance makes rapids (Earth decision 0024 section 1b; rules in
    /// docs/design.md). Flowing water follows the kind of the water feeding it, because vanilla never lets rapid water
    /// replace ordinary flowing water. Salt water has no rapid block, so its drops stay vanilla.</summary>
    public static class H4Rapids
    {
        public static bool Enabled = HydrologyConfig.Defaults.Rapids;
        public static bool RapidSourceSheets = HydrologyConfig.Defaults.RapidSourceSheets;
        public static bool WakeOnNewSource = HydrologyConfig.Defaults.WakeEdgesOnNewSource;
        public static bool LoneVertical = HydrologyConfig.Defaults.LoneVertical;
        public static int MaxDropScan = HydrologyConfig.Defaults.MaxDropScan;
        public const int RapidDrop = 2;
        /// <summary>A chute's steps 3 blocks apart along a diagonal river are up to 5 column steps apart, plus 1 to reach the
        /// water below the next step.</summary>
        public const int Reach = 6;
        /// <summary>Levels above and below a changed edge whose sources are woken: a chute is at most 4 steps.</summary>
        const int WakeDepth = 4;

        static readonly BlockFacing[] H = BlockFacing.HORIZONTALS;

        [ThreadStatic] static BlockReader edgeReader, wakeReader, feederReader;
        /// <summary>Columns: their cells have no height.</summary>
        [ThreadStatic] static CellSet downSeen, upSeen;
        [ThreadStatic] static Queue<(int x, int z, int level, bool wet, int dist)> downQueue;
        [ThreadStatic] static Queue<(int x, int z, int level, int dist)> upQueue;
        [ThreadStatic] static int[] downLevels, upLevels;
        [ThreadStatic] static BlockPos edgeScratch, dropScratch;

        static int DropAt(BlockReader r, BlockPos n, out bool onWater)
        {
            onWater = false;
            var p = dropScratch ??= new BlockPos(0);
            p.Set(n);
            p.dimension = n.dimension;
            for (int d = 1; d <= MaxDropScan; d++)
            {
                p.Y--;
                if (p.Y < 1) return d - 1;
                if (!r.Open(p, r.Solid(p, out var f))) return d - 1;
                if (f.IsLiquid() && Liquids.IsSource(f)) { onWater = true; return d; }
            }
            return MaxDropScan;
        }

        /// <summary>The server's block accessor reads a column that is not loaded as air, which the window takes for a
        /// bottomless drop: a source near the loaded area's border turned rapid and stayed so after the column loaded.</summary>
        static bool WindowLoaded(IBlockAccessor ba, BlockPos pos)
        {
            const int Size = GlobalConstants.ChunkSize;
            var p = loadScratch ??= new BlockPos(0);
            p.dimension = pos.dimension;
            int x0 = (pos.X - Reach) / Size, x1 = (pos.X + Reach) / Size, z0 = (pos.Z - Reach) / Size, z1 = (pos.Z + Reach) / Size;
            if (pos.X - Reach < 0 || pos.Z - Reach < 0) return false; // the world's edge: no answer either
            for (int cx = x0; cx <= x1; cx++)
                for (int cz = z0; cz <= z1; cz++)
                {
                    p.Set(cx * Size, pos.Y, cz * Size);
                    if (ba.GetChunkAtBlockPos(p) == null) return false;
                }
            return true;
        }

        [ThreadStatic] static BlockPos loadScratch;

        /// <summary>The downstream path ends where water has fallen onto dry ground: a lone step's pool must not reach an
        /// unrelated drop beyond its bank.</summary>
        public static bool IsEdge(IBlockAccessor ba, BlockPos pos)
        {
            var r = (edgeReader ??= new BlockReader()).Start(ba);
            int y0 = pos.Y;
            var n = edgeScratch ??= new BlockPos(0);
            n.dimension = pos.dimension;

            var down = downLevels ??= new int[Reach + 1];
            for (int d = 0; d <= Reach; d++) down[d] = int.MaxValue;
            var seen = downSeen ??= new CellSet();
            var queue = downQueue ??= new Queue<(int x, int z, int level, bool wet, int dist)>();
            seen.Clear();
            queue.Clear();
            seen.Add(pos.X, 0, pos.Z);
            var here = r.Solid(pos, out var b); // read once for the four sides
            int nearest = int.MaxValue; // the lowest landing level one step away: down[1] once the search has run
            for (int i = 0; i < H.Length; i++)
            {
                n.Set(pos).Add(H[i]);
                var side = r.Solid(n, out var f);
                if (f.IsLiquid() && Liquids.IsSource(f)) continue;
                if (!r.Open(n, side) || Liquids.Tight(here, H[i], pos) || Liquids.Tight(side, H[i].Opposite, n)) continue;
                seen.Add(n.X, 0, n.Z);
                int drop = DropAt(r, n, out bool onWater);
                queue.Enqueue((n.X, n.Z, y0 - drop, onWater || drop == 0, 1));
                nearest = Math.Min(nearest, y0 - drop);
            }
            if (queue.Count == 0) return false;
            if (y0 - nearest >= RapidDrop) return true;
            while (queue.Count > 0)
            {
                var (x, z, level, wet, dist) = queue.Dequeue();
                down[dist] = Math.Min(down[dist], level);
                if (dist == Reach || !wet) continue;
                for (int i = 0; i < H.Length; i++)
                {
                    int bx = x + H[i].Normali.X, bz = z + H[i].Normali.Z;
                    if (seen.Contains(bx, 0, bz)) continue;
                    n.Set(bx, level, bz);
                    if (!r.Open(n, r.Solid(n, out var f))) continue;
                    seen.Add(bx, 0, bz);
                    if (f.IsLiquid() && Liquids.IsSource(f)) queue.Enqueue((bx, bz, level, true, dist + 1));
                    else
                    {
                        int drop = DropAt(r, n, out bool landsOnWater);
                        queue.Enqueue((bx, bz, level - drop, landsOnWater || drop == 0, dist + 1));
                    }
                }
            }
            for (int d = 2; d <= Reach; d++) down[d] = Math.Min(down[d], down[d - 1]);
            if (y0 - down[1] >= RapidDrop) return true;

            var up = upLevels ??= new int[Reach];
            for (int d = 0; d < Reach; d++) up[d] = y0;
            var seenUp = upSeen ??= new CellSet();
            var queueUp = upQueue ??= new Queue<(int x, int z, int level, int dist)>();
            seenUp.Clear();
            queueUp.Clear();
            seenUp.Add(pos.X, 0, pos.Z);
            queueUp.Enqueue((pos.X, pos.Z, y0, 0));
            while (queueUp.Count > 0)
            {
                var (x, z, level, dist) = queueUp.Dequeue();
                up[dist] = Math.Max(up[dist], level);
                if (dist == Reach - 1) continue;
                for (int i = 0; i < H.Length; i++)
                {
                    int bx = x + H[i].Normali.X, bz = z + H[i].Normali.Z;
                    if (seenUp.Contains(bx, 0, bz)) continue;
                    int surface = Surface(r, n, bx, level, bz, b);
                    if (surface < level) continue;
                    seenUp.Add(bx, 0, bz);
                    queueUp.Enqueue((bx, bz, surface, dist + 1));
                }
            }
            for (int d = 1; d < Reach; d++) up[d] = Math.Max(up[d], up[d - 1]);

            for (int i = 0; i < Reach; i++)
                for (int j = 1; i + j <= Reach; j++)
                    if (up[i] - down[j] >= RapidDrop) return true;
            return false;
        }

        static int Surface(BlockReader r, BlockPos n, int x, int level, int z, Block b)
        {
            for (int y = level; y <= level + RapidDrop; y++)
            {
                if (!Liquids.Same(r.Fluid(n.Set(x, y, z)), b)) continue;
                for (int top = y + MaxDropScan; y < top && Liquids.Same(r.Fluid(n.Set(x, y + 1, z)), b); ) y++;
                return y;
            }
            return int.MinValue;
        }

        /// <summary>From query version 3 only a rapids reach's drops, so the pools between them stay calm.</summary>
        public static bool QueryRapids = HydrologyConfig.Defaults.QueryRapids;

        static bool RapidsByQuery(BlockPos pos, bool source = false) => Enabled && QueryRapids && EarthRiverQuery.Active && EarthRiverQuery.Rapids(pos, source);

        /// <summary>Vanilla relabels a source from the levels around it whenever water beside it updates, which would leave still
        /// or odd patches wherever a player touched the river.</summary>
        public static bool QueryFlowLabels = HydrologyConfig.Defaults.QueryFlowLabels;

        public static int RiverFlowLabel(IWorldAccessor world, BlockPos pos, int result, int liquidLevel)
        {
            // its own switch only: Earth's layout 11 relies on Hydrology keeping the labels in calm columns
            if (!QueryFlowLabels || liquidLevel != Liquids.SourceLevel || !EarthRiverQuery.Active || EarthRiverQuery.Version < 2) return result;
            var r = world.Blocks[result];
            if (!Liquids.IsFresh(r)) return result;
            int flow = EarthRiverQuery.LabelledFlow(pos);
            var ba = world.BlockAccessor;
            if (flow < 0)
            {
                // Earth's answer is not ready yet: the source keeps its label while the column's updates wait for the answer
                if (EarthRiverQuery.NotReady(pos))
                {
                    var current = Liquids.Fluid(ba, pos);
                    if (Liquids.IsFresh(current) && Liquids.IsSource(current) && Liquids.IsRapid(current) == Liquids.IsRapid(r) && current.Id != result)
                    {
                        HydrologyStats.LabelsKeptWaiting++;
                        return current.Id;
                    }
                }
                return result;
            }
            if (Liquids.FlowLabel(r) == flow) return result;
            if (Liquids.Same(Liquids.Fluid(ba, Liquids.Above(pos)), r)) return result;
            var below = Liquids.Below(pos);
            if (Liquids.Open(ba, below) && !Liquids.IsSource(Liquids.Fluid(ba, below))) return result;
            HydrologyStats.FlowLabelsKept++;
            return Liquids.SourceWithFlow(r, flow);
        }

        public static void CheckSource(IWorldAccessor world, BlockPos pos, Block b)
        {
            if (!Enabled || !Liquids.IsFresh(b) || !Liquids.IsSource(b)) return;
            if (WheelCells.Touched(world, pos)) return; // a wheel's cell: vanilla's rule wins
            var ba = world.BlockAccessor;
            if (RapidsByQuery(pos, source: true))
            {
                // a block with no rapid counterpart would be written back as itself and wake itself for ever
                if (!Liquids.IsRapid(b) && !Liquids.Same(Liquids.Fluid(ba, Liquids.Above(pos)), b) && Liquids.Counterpart(b, true) != b.Id)
                {
                    Liquids.SetAndWake(world, pos, Liquids.Counterpart(b, true));
                    HydrologyStats.RapidSourcesByQuery++;
                }
                return;
            }
            if (!WindowLoaded(ba, pos)) return;
            bool edge = IsEdge(ba, pos);
            bool rapid = Liquids.IsRapid(b);
            if (edge && !rapid)
            {
                Liquids.SetAndWake(world, pos, Liquids.RapidSource.Id);
                HydrologyStats.RapidSources++;
                WakeEdgesAround(world, pos);
            }
            else if (!edge && rapid && !Lone(ba, pos, b))
            {
                Liquids.SetAndWake(world, pos, Liquids.WaterSource.Id);
                HydrologyStats.RapidSourcesReverted++;
                WakeEdgesAround(world, pos);
            }
        }

        internal static void WakeEdgesAround(IWorldAccessor world, BlockPos pos)
        {
            var ba = world.BlockAccessor;
            // a cell is woken at most once per WakeWindowMs (filling a basin woke the same rim sources once per filled cell); the
            // window is shorter than rapid water's 50 ms update delay, so no wake is lost
            long now = world.ElapsedMilliseconds;
            if (now - wokenTick >= WakeWindowMs || now < wokenTick || woken.Count > MaxWokenPerTick)
            {
                wokenTick = now;
                woken.Clear();
                scanned.Clear();
            }
            if (!scanned.Add((pos.dimension, pos.X, pos.Y, pos.Z))) return;
            var r = (wakeReader ??= new BlockReader()).Start(ba);
            var p = wakeP ??= new BlockPos(0);
            p.dimension = pos.dimension;
            for (int dx = -Reach; dx <= Reach; dx++)
                for (int dz = -Reach; dz <= Reach; dz++)
                {
                    if (Math.Abs(dx) + Math.Abs(dz) > Reach || (dx == 0 && dz == 0)) continue;
                    for (int dy = -WakeDepth; dy <= WakeDepth; dy++)
                    {
                        p.Set(pos.X + dx, pos.Y + dy, pos.Z + dz);
                        var f = r.Fluid(p);
                        if (!Liquids.IsSource(f) || !Liquids.IsFresh(f)) continue;
                        if (woken.Contains((p.dimension, p.X, p.Y, p.Z))) continue;
                        if (!Liquids.IsRapid(f) && !HasOpenSide(r, p)) continue;
                        woken.Add((p.dimension, p.X, p.Y, p.Z));
                        HydrologyStats.EdgeWakes++;
                        f.OnNeighbourBlockChange(world, p.Copy(), pos);
                        r.Start(ba); // the wake may have run other code
                    }
                }
        }

        static readonly HashSet<(int, int, int, int)> woken = new(), scanned = new();
        // far in the past, yet the subtraction from the clock cannot overflow
        static long wokenTick = long.MinValue / 2;
        const int MaxWokenPerTick = 65536;

        public static void ResetWorld() { woken.Clear(); scanned.Clear(); wokenTick = long.MinValue / 2; }
        const long WakeWindowMs = 40;
        [ThreadStatic] static BlockPos wakeP, sideP;

        static bool HasOpenSide(BlockReader r, BlockPos pos)
        {
            var n = sideP ??= new BlockPos(0);
            n.dimension = pos.dimension;
            for (int i = 0; i < H.Length; i++)
            {
                n.Set(pos).Add(H[i]);
                var f = r.Fluid(n);
                if (!(f.IsLiquid() && Liquids.IsSource(f)) && r.Open(n)) return true;
            }
            return false;
        }

        /// <summary>Else an edge that went rapid while a hole was open nearby stayed rapid until something woke it.</summary>
        public static void WakeEdgesOnNewSource(IWorldAccessor world, BlockPos pos)
        {
            if (Enabled && WakeOnNewSource) WakeEdgesAround(world, pos);
        }

        public static bool SourceSpreadsAsSheet(IBlockAccessor ba, BlockPos pos)
        {
            if (!Enabled || !RapidSourceSheets) return false;
            var b = Liquids.Fluid(ba, pos);
            return Liquids.IsRapid(b) && Liquids.IsSource(b) && !Lone(ba, pos, b);
        }

        [ThreadStatic] static BlockPos loneN, sheetN, wantN;

        static bool Lone(IBlockAccessor ba, BlockPos pos, Block b)
        {
            var n = loneN ??= new BlockPos(0);
            n.dimension = pos.dimension;
            if (LoneVertical)
                for (int dy = -1; dy <= 1; dy += 2)
                {
                    var v = Liquids.Fluid(ba, n.Set(pos.X, pos.Y + dy, pos.Z));
                    if (Liquids.IsSource(v) && Liquids.Same(v, b)) return false;
                }
            for (int i = 0; i < H.Length; i++)
            {
                var f = Liquids.Fluid(ba, n.Set(pos).Add(H[i]));
                if (Liquids.IsSource(f) && Liquids.Same(f, b)) return false;
            }
            return true;
        }

        /// <summary>Vanilla rapid water spreads as a single stream, so a fall or ramp wider than one block keeps one column and an
        /// irregular ramp lowers and raises its cells for ever: a rapid cell in a sheet spreads like ordinary water instead.</summary>
        public static bool SpreadsAsSheet(IBlockAccessor ba, BlockPos pos)
        {
            if (!Enabled) return false;
            var b = Liquids.Fluid(ba, pos);
            if (!Liquids.IsRapid(b) || Liquids.IsSource(b)) return false;
            if (Liquids.Same(Liquids.Fluid(ba, Liquids.Below(pos)), b)) return true;
            var n = sheetN ??= new BlockPos(0);
            n.dimension = pos.dimension;
            for (int i = 0; i < H.Length; i++)
            {
                n.Set(pos).Add(H[i]);
                var f = Liquids.Fluid(ba, n);
                if (!Liquids.Same(f, b)) continue;
                if (f.LiquidLevel == b.LiquidLevel) return true;
                if (Liquids.IsSource(f) && Liquids.IsRapid(f) && !Lone(ba, n, f)) return true;
            }
            return false;
        }

        /// <summary>Wakes only the cell itself: waking its neighbours would wake an ordinary source beside it, and a cell fed by
        /// both an ordinary source and a rapid edge flipped about a thousand times a second.</summary>
        public static void FollowFeeder(IWorldAccessor world, BlockPos pos)
        {
            if (!Enabled) return;
            var ba = world.BlockAccessor;
            var r = (feederReader ??= new BlockReader()).Start(ba);
            var b = r.Fluid(pos);
            if (!Liquids.IsFresh(b) || Liquids.IsSource(b)) return;
            if (WheelCells.Touched(world, pos)) return;

            bool? wantRapid = WantRapid(r, pos, b, out var ordinarySource);
            if (wantRapid == false && Liquids.IsRapid(b) && ordinarySource != null)
            {
                // Earth generates its chutes with ordinary sources and rapid ramps: the source may be an edge nothing has checked yet
                CheckSource(world, ordinarySource, Liquids.Fluid(ba, ordinarySource));
                wantRapid = WantRapid(r.Start(ba), pos, b, out _);
            }
            if (wantRapid == null || wantRapid == Liquids.IsRapid(b)) return;
            int id = Liquids.Counterpart(b, wantRapid.Value);
            if (id == b.Id) return; // no counterpart (a modded variant): writing it back would wake the cell for ever
            Liquids.SetAndWake(world, pos, id, neighbours: false);
            if (wantRapid.Value) HydrologyStats.MadeRapid++; else HydrologyStats.MadeOrdinary++;
        }

        /// <summary>Water a wheel calmed and let go is rapid again, as the wheel found it; its own update then judges it as any other.
        /// Its neighbours are not woken, as in <see cref="FollowFeeder"/>.</summary>
        public static void GiveBack(IWorldAccessor world, BlockPos pos)
        {
            if (!Enabled) return;
            var b = Liquids.Fluid(world.BlockAccessor, pos); // air where the land was unloaded or the water has gone
            if (!Liquids.IsFresh(b) || Liquids.IsRapid(b)) return;
            int id = Liquids.Counterpart(b, true);
            if (id != b.Id) Liquids.SetAndWake(world, pos, id, neighbours: false);
        }

        static bool? WantRapid(BlockReader r, BlockPos pos, Block b, out BlockPos ordinarySource)
        {
            ordinarySource = null;
            if (RapidsByQuery(pos)) return true;
            var above = r.Fluid(Liquids.Above(pos));
            if (Liquids.Same(above, b)) return Liquids.IsRapid(above);
            bool? wantRapid = null;
            int best = b.LiquidLevel;
            var n = wantN ??= new BlockPos(0);
            n.dimension = pos.dimension;
            for (int i = 0; i < H.Length; i++)
            {
                n.Set(pos).Add(H[i]);
                var f = r.Fluid(n);
                if (!Liquids.Same(f, b) || f.LiquidLevel <= b.LiquidLevel || !r.Passes(n, pos, H[i].Opposite)) continue;
                if (f.LiquidLevel > best) { best = f.LiquidLevel; wantRapid = Liquids.IsRapid(f); }
                else if (f.LiquidLevel == best && Liquids.IsRapid(f)) wantRapid = true;
                if (Liquids.IsSource(f) && !Liquids.IsRapid(f)) ordinarySource = n.Copy();
            }
            return wantRapid;
        }

        public static void Propagate(IWorldAccessor world, BlockPos pos)
        {
            if (!Enabled) return;
            FollowFeeder(world, pos.DownCopy());
            var n = new BlockPos(pos.dimension);
            for (int i = 0; i < H.Length; i++) FollowFeeder(world, n.Set(pos).Add(H[i]));
        }

        /// <summary>A change in flowing water can open or fill a drop whose edge is out of reach of the change.</summary>
        public static void RecheckEdgesAbove(IWorldAccessor world, BlockPos pos)
        {
            if (!Enabled) return;
            var ba = world.BlockAccessor;
            var b = Liquids.Fluid(ba, pos);
            if (!Liquids.IsFresh(b) || Liquids.IsSource(b)) return;
            var top = pos.Copy();
            for (int i = 0; i < MaxDropScan; i++)
            {
                var up = Liquids.Fluid(ba, top.Up());
                if (!Liquids.Same(up, b) || Liquids.IsSource(up)) { top.Down(); break; }
            }
            var n = new BlockPos(pos.dimension);
            for (int i = 0; i < H.Length; i++)
            {
                n.Set(top).Add(H[i]);
                var f = Liquids.Fluid(ba, n);
                if (Liquids.IsFresh(f) && Liquids.IsSource(f)) CheckSource(world, n, f);
            }
        }
    }
}
