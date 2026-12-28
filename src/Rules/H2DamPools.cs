using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>Dammed river pools (decision 0010): H2 fills a level only from water above it, so a calm pool with no step
    /// near its dam rose nothing; here the river fills it from its own flow, layer by layer. Waiting for unloaded land:
    /// docs/design.md, "State outside the blocks".</summary>
    public static class H2DamPools
    {
        public static bool Enabled = HydrologyConfig.Defaults.DamFill;
        /// <summary>Cells a second per m³/s of discharge (the default fills 16 cells a second from a 160 m³/s river).</summary>
        public static double FillPerCubic = HydrologyConfig.Defaults.DamFillPerCubic;
        public static int FillMax = HydrologyConfig.Defaults.DamFillMax;
        internal static int MaxLayer = 16384;
        public const int MaxSpillEdges = 64, MaxRise = 32;
        static int FlatLayerCells => (2 * WaySearch.FlatReach - 1) * (2 * WaySearch.FlatReach - 1);
        /// <summary>A lake reaches no farther than this from its river: past it the water runs on as a stream. A lake closed in all
        /// round (no way out found) fills its valley whole.</summary>
        public const int MaxWidth = 48;
        /// <summary>Pools filling at once on the whole server (32 since 18 December 2026, the author: for a hundred players).</summary>
        public const int MaxPools = 32;
        public static System.Action<string> Log;

        static readonly BlockFacing[] H = BlockFacing.HORIZONTALS;

        sealed class Pool
        {
            public int dim, px, py, pz, level, top;
            public readonly HashSet<(int x, int z)> cols = new();
            public double rate, credit, discharge;
            public Block liquid;
            public int sourceId;
            public readonly List<(int x, int y, int z)> layer = new();
            public int next;
            public bool spill;
            public int raised;
            public int placedSincePlan, waits;
            public bool planned;
            /// <summary>Only the water near the dam rises.</summary>
            public bool near;
            /// <summary>The water found no way out at this dam: all the loaded land rises, not only near it.</summary>
            public bool wide;
            /// <summary>The layer that rises over the flat land within <see cref="WaySearch.FlatReach"/> of the dam; 0: none.</summary>
            public int flatLayer;
            /// <summary>The level laid up to its outlet (HY-0052), the pool's last; 0: none.</summary>
            public int lakeLayer;
            /// <summary>The dam whose stream asked for that level.</summary>
            public (int x, int y, int z) lakeAt;
            /// <summary>The river above the dam, from which the shallow lake and the level up to an outlet grow; null: none known, so neither.</summary>
            public HashSet<(int x, int z)> flatCols;
            /// <summary>The dam's counted waiting (ms), carried between its entry and its pool.</summary>
            public long waitedMs;
            public bool logged;
            /// <summary>When the last counted wait for land was (ms); NoStreak after a layer, a cannot-ask wait or a start.</summary>
            public long lastWaitMs = NoStreak;
            public const long NoStreak = long.MinValue;
            /// <summary>Waits in a row that could not ask Earth, counted on their own.</summary>
            public int cannotAskWaits;
            /// <summary>No layer is planned before this (ms): an open layer is looked at again.</summary>
            public long notBeforeMs;
            /// <summary>Plans that found the next layer open since the last layer.</summary>
            public int openTries;
            /// <summary>Its own wall, then the other places where blocks were set on this river while it was at work (HY-0069): a dam may stand
            /// there, and gets its turn when this pool is done.</summary>
            public readonly List<Wall> walls = new();
        }

        /// <summary>A place where blocks were set in a river: the first of them, and the box they fill.</summary>
        sealed class Wall
        {
            public int x, y, z;
            /// <summary>The counted waiting it has spent (ms): the turns of the others do not give it back.</summary>
            public long waitedMs;
            int x0, x1, y0, y1, z0, z1;

            public Wall(int x, int y, int z) { (this.x, this.y, this.z) = (x, y, z); (x0, x1, y0, y1, z0, z1) = (x, x, y, y, z, z); }

            public bool Near(Wall o) => o.x1 >= x0 - SameDam && o.x0 <= x1 + SameDam && o.y1 >= y0 - SameDam && o.y0 <= y1 + SameDam && o.z1 >= z0 - SameDam && o.z0 <= z1 + SameDam;

            public void Add(Wall o)
                => (x0, x1, y0, y1, z0, z1) = (System.Math.Min(x0, o.x0), System.Math.Max(x1, o.x1), System.Math.Min(y0, o.y0), System.Math.Max(y1, o.y1), System.Math.Min(z0, o.z0), System.Math.Max(z1, o.z1));
        }

        /// <summary>Places kept beside a pool's own.</summary>
        const int MaxWalls = 8;

        /// <summary>A block set on the pool's river, or a waiting dam's wall, belongs to the wall within <see cref="SameDam"/> of it, and joins two
        /// it stands between.</summary>
        static void Built(Pool pool, Wall set)
        {
            Wall at = null;
            for (int i = 0; i < pool.walls.Count; i++)
            {
                var w = pool.walls[i];
                if (!w.Near(set)) continue;
                if (at == null) { at = w; w.Add(set); continue; }
                at.Add(w);
                pool.walls.RemoveAt(i--);
            }
            if (at == null && pool.walls.Count <= MaxWalls) pool.walls.Add(set);
        }

        /// <summary>The other places on a pool's river are asked for themselves, now that it is done.</summary>
        static void AskOthers(Pool pool, long now)
        {
            for (int i = 1; i < pool.walls.Count; i++)
            {
                var o = pool.walls[i];
                Wait(pool.dim, o.x, o.y, o.z, now, null, o.waitedMs);
                Keep(pool.dim, o);
            }
        }

        /// <summary>The wall of the waiting dam that is asked again, with what it has waited; otherwise a new one of this block.</summary>
        static Wall WallOf(BlockPos pos)
        {
            var wall = current?.wall ?? new Wall(pos.X, pos.Y, pos.Z);
            if (current != null) wall.waitedMs = System.Math.Max(wall.waitedMs, current.waitedMs);
            return wall;
        }

        /// <summary>The waiting dam at this wall's first block keeps the wall.</summary>
        static void Keep(int dim, Wall wall)
        {
            if (Near(dim, wall.x, wall.y, wall.z) is { } w && (w.x, w.y, w.z) == (wall.x, wall.y, wall.z)) w.wall = wall;
        }

        /// <summary>A dam within <paramref name="reach"/> of here is at work or waits for its turn: what it does is not known yet.</summary>
        internal static bool AtWork(int dim, int x, int z, int reach)
            => pools.Exists(p => p.dim == dim && System.Math.Abs(p.px - x) <= reach && System.Math.Abs(p.pz - z) <= reach)
            || pending.Exists(w => w.dim == dim && System.Math.Abs(w.x - x) <= reach && System.Math.Abs(w.z - z) <= reach);

        /// <summary>The dam here has a pool, or waits for one, and its own land is there: the land loaded for it is needed.</summary>
        internal static bool NeedsLand(IBlockAccessor ba, int dim, int x, int y, int z)
            => (Near(dim, x, y, z) != null || pools.Exists(p => p.dim == dim && System.Math.Abs(p.px - x) <= SameDam && System.Math.Abs(p.py - y) <= SameDam && System.Math.Abs(p.pz - z) <= SameDam))
            && Liquids.Loaded(ba, new BlockPos(x, y, z, dim));

        static readonly List<Pool> pools = new();

        sealed class Waiting
        {
            public int dim, x, y, z;
            public long notBefore;
            /// <summary>Counted waiting (ms): only asked answers of "no river here" count, and a pool's waits for its land.</summary>
            public long waitedMs;
            public bool logged;
            /// <summary>Its pool rose near the dam only, and does so when it starts again.</summary>
            public bool near;
            /// <summary>The wall it stands for, when more than its first block is known.</summary>
            public Wall wall;
            /// <summary>Its retry started or joined a pool: the entry leaves the list.</summary>
            public bool started;
        }
        static readonly List<Waiting> pending = new();
        /// <summary>Milliseconds.</summary>
        const long PendingRetryMs = 5000;
        /// <summary>A dam's counted waiting at most (ms): 20 minutes.</summary>
        const long DeadlineMs = 20 * 60 * 1000;
        /// <summary>The author's decision (12 December 2026): a dam waiting for a place (all pools filling, or the water beside it
        /// draining) does not spend its 20 minutes.</summary>
        const bool CapacityWaitsCount = false;
        const int MaxPending = 256;
        static bool pendingCapLogged;

        /// <summary>Why a dam cannot ask: one log line per cause; the unbound and rules-off lines again after their cause
        /// cleared and came back.</summary>
        internal enum Unasked { NoAnswer, Unbound, RulesOff }

        static readonly bool[] unaskedLogged = new bool[3];
        internal static bool Retrying;
        /// <summary>The entry Tick is asking again: Dammed's waits keep it, by reference, and its pool takes its budget.</summary>
        static Waiting current;
        /// <summary>Saved dams Load could not keep (more than <see cref="MaxPending"/> + <see cref="MaxPools"/>).</summary>
        static int loadDropped;

        /// <summary>What Dammed did. Refused: nothing started and nothing waits.</summary>
        public enum Start { Started, Waits, CannotAsk, Refused }
        /// <summary>A layer that placed nothing must not be planned again for ever on the main thread.</summary>
        const int MaxPlansPerStep = 4;
        /// <summary>Cells all pools together walk in a tick to climb past layers and plan them; it ends with the layer that passes it,
        /// and the pool put off goes on first in the next tick.</summary>
        static int PlanColumnsPerTick = 4 * MaxLayer;
        /// <summary>Sources all pools together place in a tick, in seconds of one full pool (<see cref="FillMax"/>). Each source wakes the
        /// water round it: the limit keeps that work of 32 wide lakes to a part of a tick (HY-0045 has the measurements).</summary>
        static double WaterPerTick = 4;
        static int sourcesPlaced;
        /// <summary>Columns waiting dams are asked over in a tick; the dam past it goes on first in the next tick.</summary>
        static int AskColumnsPerTick = 8192;
        static Waiting askNext;
        static int columnsWalked;
        static Pool putOff;
        const int MaxWaits = 120;
        /// <summary>A reach that cannot rise whole (longer than the loaded land, or than <see cref="MaxLayer"/>) rises near its dam: this
        /// many blocks to each side, less by a step for each layer so that its upstream end slopes; after this many waits for the land
        /// (5 s of ticks; 30 s before HY-0068: the player saw a dam that did nothing).</summary>
        const int NearDam = 64, NearStep = 8, NearLeast = 16, NearWaits = 10;

        /// <summary>RunAll's rounds at most, and the water each round brings (more than any pool takes).</summary>
        const int MaxPoolRunAllRounds = 256, RunAllWater = 1 << 20;

        /// <summary>Dams whose stop is logged, per world.</summary>
        const int MaxStopsLogged = 4096;

        /// <summary>Different reasons a layer is open, logged at most.</summary>
        const int MaxOpenWhys = 6;

        /// <summary>Full levels Plan passes over to find one to fill.</summary>
        const int MaxPlanLevels = 64;

        /// <summary>An open layer, or one over the crest, is planned again this many times, this long apart (ms), before the pool
        /// ends: water running below it (the foot of a step, the stream itself, a hollow filling) may still be settling. With streams
        /// (<see cref="DamStreams"/>) the river's way on is looked for next, and the pool is asked again after it: a short time does (HY-0068).
        /// Without them its end is final.</summary>
        const int MaxOpenTries = 3;
        const long OpenRetryMs = 1000, FinalRetryMs = 10000;
        /// <summary>Pools that ended lately (ms, how many): a block placed at their dam starts them again (a player may build
        /// a dam over minutes).</summary>
        const long RecentMs = 600000;
        const int MaxRecent = 64;
        static readonly List<(Pool pool, long ended)> recent = new();
        /// <summary>RunAll fills without the server's time: nothing waits.</summary>
        static bool instant;

        /// <summary>A waiting dam's own block is gone: it waits at another block of its wall that stands in the water, or no more.</summary>
        internal static void Broken(IBlockAccessor ba, BlockPos pos)
        {
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                var w = pending[i];
                if (w.dim != pos.dimension || w.x != pos.X || w.y != pos.Y || w.z != pos.Z) continue;
                if (NextInWall(ba, pos) is { } n) (w.x, w.y, w.z) = (n.X, n.Y, n.Z);
                else pending.RemoveAt(i);
            }
        }

        static BlockPos NextInWall(IBlockAccessor ba, BlockPos pos)
        {
            // the block may have stood over the water: its wall is followed down to it
            for (int y = pos.Y; y >= System.Math.Max(1, pos.Y - DamMarks.DamDepth - 1); y--)
                foreach (var face in BlockFacing.ALLFACES)
                {
                    var n = new BlockPos(pos.X, y, pos.Z, pos.dimension).Add(face);
                    if (Liquids.Floods(Liquids.Solid(ba, n), n)) continue;
                    foreach (var side in H)
                    {
                        var f = Liquids.Fluid(ba, n.AddCopy(side));
                        if (Liquids.Handles(f) && Liquids.IsSource(f)) return n;
                    }
                }
            return null;
        }

        /// <summary>A saved pool's line: "pool", dimension, x,y,z, and "near" if it rises near its dam only.</summary>
        const int PoolFields = 3, PoolCoordinates = 3;

        public static int Running => pools.Count;
        /// <summary>The shallow lake's layer of the pool of the dam at x, y, z; -1: no pool there.</summary>
        internal static int FlatLayerOf(int x, int y, int z) => pools.Find(p => p.px == x && p.py == y && p.pz == z)?.flatLayer ?? -1;
        /// <summary>A pool can lay a level now or later.</summary>
        internal static bool Fill => Enabled && PondRelease.Enabled && H2Filling.Enabled;
        /// <summary>A pool has begun the level asked for by the stream of this dam. One that has placed nothing yet gives it up and plans
        /// without it.</summary>
        internal static bool LakeBegun(int dim, int x, int y, int z)
        {
            var pool = pools.Find(p => p.dim == dim && p.lakeLayer > 0 && p.lakeAt == (x, y, z));
            if (pool == null || pool.raised > 0) return pool != null;
            pool.lakeLayer = 0;
            pool.layer.Clear();
            pool.next = 0;
            pool.planned = false;
            return false;
        }
        /// <summary>A pool lays the level asked for by the stream of this dam.</summary>
        static bool Lays(int dim, int x, int y, int z) => pools.Exists(p => p.dim == dim && p.lakeLayer > 0 && p.lakeAt == (x, y, z));
        /// <summary>The offline cases: a pool has a level to lay.</summary>
        internal static bool LaysLevel => pools.Exists(p => p.lakeLayer > 0);
        /// <summary>The cell stands in the layer a pool fills next.</summary>
        internal static bool FillsNext(BlockPos pos)
        {
            foreach (var p in pools) if (p.dim == pos.dimension && pos.Y == p.level + 1 && p.cols.Contains((pos.X, pos.Z))) return true;
            return false;
        }
        /// <summary>The dam's pool fills, or waits to.</summary>
        internal static bool Fills(int dim, int x, int y, int z) => Fill && (Near(dim, x, y, z) != null
            || Lays(dim, x, y, z) || pools.Exists(p => p.dim == dim && p.px == x && p.py == y && p.pz == z));
        public static bool HasPending => pending.Count > 0;

        public static void ResetWorld() { pools.Clear(); pending.Clear(); recent.Clear(); pendingCapLogged = false; System.Array.Clear(unaskedLogged); stopsLogged.Clear(); current = null; putOff = null; lakePool = null; askNext = null; loadDropped = 0; }

        /// <summary>Once per dam and world: a pool whose land stays unloaded cycles between waiting and starting.</summary>
        static readonly HashSet<(int dim, int x, int y, int z)> stopsLogged = new();

        public static int EndPools()
        {
            int n = pools.Count;
            // never refused: the list holds at most MaxPending + MaxPools, as a placement starts no pool while MaxPending wait
            foreach (var p in pools) WaitAgain(p, 0);
            pools.Clear();
            return n;
        }

        internal const int SameDam = 8;

        static Waiting Near(int dim, int x, int y, int z)
        {
            foreach (var e in pending)
                if (e.dim == dim && System.Math.Abs(e.x - x) <= SameDam && System.Math.Abs(e.y - y) <= SameDam && System.Math.Abs(e.z - z) <= SameDam) return e;
            return null;
        }

        /// <summary>A dam waits. The entry Tick is asking again stays itself; otherwise a dam within <see cref="SameDam"/> of a
        /// waiting one joins it, which keeps its place and its time, and keeps the larger budget only at the same position.
        /// <paramref name="force"/>: a dam coming back from a pool is never refused.</summary>
        static void Wait(int dim, int x, int y, int z, long notBefore, string why, long waitedMs = 0, bool logged = false, bool force = false)
        {
            var w = current;
            if (w != null) w.notBefore = notBefore;
            else if ((w = Near(dim, x, y, z)) != null)
            {
                w.logged |= logged;
                if (w.x == x && w.y == y && w.z == z && waitedMs > w.waitedMs) w.waitedMs = waitedMs;
            }
            else
            {
                if (pending.Count >= MaxPending && !force)
                {
                    RefuseNew(x, y, z);
                    return;
                }
                w = new Waiting { dim = dim, x = x, y = y, z = z, notBefore = notBefore, waitedMs = waitedMs, logged = logged };
                pending.Add(w);
            }
            if (why != null && !w.logged && !Retrying) { w.logged = true; Log?.Invoke($"Hydrology: a dam at {x},{y},{z} waits: {why}"); }
            else if (why != null && Retrying) w.logged = true;
        }

        /// <summary>A pool goes back to the list: its budget goes with it, and that it rises near its dam only.</summary>
        static void WaitAgain(Pool pool, long notBefore)
        {
            Wait(pool.dim, pool.px, pool.py, pool.pz, notBefore, null, pool.waitedMs, pool.logged, true);
            if (NearOnly(pool) && Near(pool.dim, pool.px, pool.py, pool.pz) is { } w && (w.x, w.y, w.z) == (pool.px, pool.py, pool.pz)) w.near = true;
            Keep(pool.dim, pool.walls[0]);
            AskOthers(pool, notBefore);
        }

        static bool NearOnly(Pool pool) => pool.near && !pool.wide;

        static void RefuseNew(int x, int y, int z)
        {
            if (!pendingCapLogged) { pendingCapLogged = true; Log?.Invoke($"Hydrology: {MaxPending} dams are waiting to fill their river pools; a dam at {x},{y},{z} is not kept (place a block there again later)"); }
        }

        static void Wait(BlockPos pos, long now, string why) => Wait(pos.dimension, pos.X, pos.Y, pos.Z, now + PendingRetryMs, why);

        /// <summary>A placed dam whose river Hydrology cannot ask (no answer, or the session's cap): it waits without counting.</summary>
        public static void WaitUnasked(IWorldAccessor world, BlockPos pos)
        {
            if (!Enabled) return;
            Wait(pos, world.ElapsedMilliseconds, null);
            NoteUnasked(1, EarthRiverQuery.Active ? Unasked.NoAnswer : Unasked.Unbound);
        }

        static void NoteUnasked(int dams, Unasked why)
        {
            if (dams == 0 || unaskedLogged[(int)why]) return;
            unaskedLogged[(int)why] = true;
            string who = dams == 1 ? "1 dam waits" : $"{dams} dams wait";
            Log?.Invoke($"Hydrology: {who}: " + why switch
            {
                Unasked.Unbound => "Earth's river query is not bound (no Earth in this world, or switched off after errors); they start after a restart with Earth's query working",
                Unasked.RulesOff => "Hydrology's pond release or filling is off; they start once both are on again",
                _ => "Earth's river query does not answer there yet (not ready, resting after an error, or this session's mark cap); they start when it answers, or after a restart",
            });
        }

        public static Start Dammed(IWorldAccessor world, BlockPos pos, int top, List<(int x, int z)> cols, BlockPos river)
        {
            if (!Enabled) return Start.Refused;
            if (cols.Count == 0) return Start.CannotAsk;
            long now = world.ElapsedMilliseconds;
            // no pool over a body a drain is emptying (its next layer would be all guarded cells)
            if (PondDrains.DrainingIn(pos.dimension, cols))
            {
                Wait(pos, now, "the water beside it is draining");
                return Start.Waits;
            }
            foreach (var p in pools)
            {
                if (p.dim != pos.dimension) continue;
                bool shared = false;
                foreach (var c in cols) if (p.cols.Contains(c)) { shared = true; break; }
                if (!shared) continue;
                foreach (var c in cols) p.cols.Add(c);
                Built(p, WallOf(pos));
                if (p.lakeLayer == 0) TakeLake(world.BlockAccessor, p);
                p.layer.Clear();
                p.next = 0;
                p.spill = false;
                p.planned = false;
                p.placedSincePlan = 0;
                if (current != null) current.started = true;
                return Start.Started;
            }
            if (pools.Count >= MaxPools)
            {
                Wait(pos, now, $"{MaxPools} river pools are filling already");
                return Start.Waits;
            }
            // a pool can go back to the list unrefused, so the list stays bounded only if no new pool starts while it is full
            if (!Retrying && pending.Count >= MaxPending)
            {
                RefuseNew(pos.X, pos.Y, pos.Z);
                return Start.Refused;
            }
            // bound before the read: a read that trips the breaker and unbinds the query is still a read without an answer
            bool asked = EarthRiverQuery.Active;
            EarthRiverQuery.At(river, out _, out _, out double discharge, out _, out bool answered);
            // without an answer the pool would fill at 1 source a second (Dammed is reached only through a bound query's marks)
            if (!answered && pos.dimension == 0 && (asked || EarthRiverQuery.Active))
            {
                if (!Retrying) WaitUnasked(world, pos);
                return Start.CannotAsk;
            }
            // a discharge that is not a number made a pool whose credit never reached a source
            if (!double.IsFinite(discharge) || discharge < 0) discharge = 0;
            var b = Liquids.Fluid(world.BlockAccessor, river);
            var pool = new Pool
            {
                dim = pos.dimension, px = pos.X, py = pos.Y, pz = pos.Z, level = top, top = top, liquid = b,
                sourceId = Liquids.SourceOf(b).Id,
                discharge = discharge, rate = System.Math.Clamp(discharge * FillPerCubic, 1, FillMax)
            };
            pool.walls.Add(WallOf(pos));
            pool.near = pool.wide = DamStreams.ClosedIn(pool.dim, pool.px, pool.py, pool.pz);
            pool.near |= DamStreams.RisesNear(pool.dim, pool.px, pool.py, pool.pz);
            pool.flatLayer = DamStreams.FlatLayer(pool.dim, pool.px, pool.py, pool.pz, out var above);
            foreach (var c in cols) pool.cols.Add(c);
            // a stream of a dam near by, on another river, sets no lake here
            if (pool.flatLayer > 0 && !pool.cols.Contains(above)) pool.flatLayer = 0;
            if (pool.flatLayer > 0) pool.flatCols = Above(world.BlockAccessor, pool, above);
            TakeLake(world.BlockAccessor, pool);
            if (current != null) { pool.near |= current.near; pool.waitedMs = current.waitedMs; pool.logged = current.logged; current.started = true; }
            pools.Add(pool);
            if (!Retrying)
                Log?.Invoke($"Hydrology: a dam at {pos.X},{pos.Y},{pos.Z} backs up the river ({cols.Count} columns, surface {top}, {discharge:0} m³/s: {pool.rate:0.#} sources a second)");
            return Start.Started;
        }

        /// <summary>A stream on this pool's river waits for a level: the pool lays it.</summary>
        static void TakeLake(IBlockAccessor ba, Pool pool)
        {
            int layer = DamStreams.LakeLayer(pool.dim, pool.cols, out var above, out var at, out bool near);
            if (layer == 0 || Above(ba, pool, above) is not { } cols) return;
            pool.flatCols = cols;
            pool.lakeLayer = layer;
            pool.lakeAt = at;
            pool.near |= near;
        }

        public static void Stop(int dim, CellSet body)
        {
            for (int i = pools.Count - 1; i >= 0; i--)
            {
                var p = pools[i];
                if (p.dim != dim) continue;
                foreach (var c in body)
                    if (p.cols.Contains((c.x, c.z)))
                    {
                        Log?.Invoke($"Hydrology: the dam at {p.px},{p.py},{p.pz} is open: its pool stops filling at {p.level} ({p.raised} sources raised)");
                        pools.RemoveAt(i);
                        break;
                    }
            }
        }

        public static void Tick(IWorldAccessor world, float dt)
        {
            NewTick();
            if (!Enabled) return;
            var ba = world.BlockAccessor;
            var p0 = new BlockPos(0);
            long now = world.ElapsedMilliseconds;
            // a cause that cleared is told again if it comes back
            if (EarthRiverQuery.Active) unaskedLogged[(int)Unasked.Unbound] = false;
            if (PondRelease.Enabled && H2Filling.Enabled) unaskedLogged[(int)Unasked.RulesOff] = false;
            int noAnswer = 0, unbound = 0, rulesOff = 0;
            var waiting = pending.ToArray();
            int last = askNext == null ? -1 : System.Array.IndexOf(waiting, askNext);
            if (last < 0) last = waiting.Length - 1;
            askNext = null;
            int asked = 0;
            for (int i = 0; i < waiting.Length; i++)
            {
                var w = waiting[(last - i + waiting.Length) % waiting.Length];
                if (now < w.notBefore) continue;
                p0.dimension = w.dim;
                // a cheap first gate; the mark walk itself says when the river runs on into unloaded land
                bool loaded = true;
                for (int dx = -GlobalConstants.ChunkSize; dx <= GlobalConstants.ChunkSize && loaded; dx += GlobalConstants.ChunkSize)
                    for (int dz = -GlobalConstants.ChunkSize; dz <= GlobalConstants.ChunkSize && loaded; dz += GlobalConstants.ChunkSize)
                        if (!Liquids.Loaded(ba, p0.Set(w.x + dx, w.y, w.z + dz))) loaded = false;
                if (!loaded) continue;
                if (asked >= AskColumnsPerTick) { askNext = w; break; }
                // the entry stays in the list while it is asked, so a wait inside Dammed keeps it (and its budget) by reference
                DamMarks.DamRetry retry;
                current = w;
                try { retry = DamMarks.RetryDam(world, new BlockPos(w.x, w.y, w.z, w.dim)); }
                finally { current = null; }
                asked += DamMarks.Walked;
                if (w.started) { pending.Remove(w); continue; }
                switch (retry)
                {
                    case DamMarks.DamRetry.CannotAsk:
                        w.notBefore = now + PendingRetryMs;
                        noAnswer++;
                        break;
                    case DamMarks.DamRetry.Unbound:
                        w.notBefore = now + PendingRetryMs;
                        unbound++;
                        break;
                    case DamMarks.DamRetry.RulesOff:
                        w.notBefore = now + PendingRetryMs;
                        rulesOff++;
                        break;
                    case DamMarks.DamRetry.NoRiver:
                        w.notBefore = now + PendingRetryMs;
                        // a block inside a thick wall: its stream would wait behind it (HY-0065)
                        if (DamStreams.AtRiver(ba, w.dim, w.y, ref w.x, ref w.z)) w.notBefore = now;
                        if (Spend(w, PendingRetryMs))
                            Log?.Invoke($"Hydrology: the dam at {w.x},{w.y},{w.z} stops waiting after 20 minutes (no river beside it); place a block there again to start its pool");
                        break;
                    default:
                        // a wait for a place (all pools filling, or the water beside it draining): Dammed set its next ask
#pragma warning disable CS0162 // one switch: the waits for a place do not count (CapacityWaitsCount)
                        if (CapacityWaitsCount && Spend(w, PendingRetryMs))
                            Log?.Invoke($"Hydrology: the dam at {w.x},{w.y},{w.z} stops waiting after 20 minutes (no place to fill); place a block there again to start its pool");
#pragma warning restore CS0162
                        break;
                }
            }
            NoteUnasked(noAnswer, Unasked.NoAnswer);
            NoteUnasked(unbound, Unasked.Unbound);
            NoteUnasked(rulesOff, Unasked.RulesOff);
            StepPools(world, dt);
        }

        /// <summary>Counts <paramref name="ms"/> of a waiting dam's time; at 20 minutes it stops: true, and it leaves the list.</summary>
        static bool Spend(Waiting w, long ms)
        {
            w.waitedMs += ms;
            if (w.waitedMs < DeadlineMs) return false;
            pending.Remove(w);
            return true;
        }

        static void StepPools(IWorldAccessor world, float dt)
        {
            var ba = world.BlockAccessor;
            var p0 = new BlockPos(0);
            var all = pools.ToArray();
            int first = System.Math.Max(0, pools.IndexOf(putOff));
            putOff = null;
            columnsWalked = 0;
            for (int i = 0; i < all.Length; i++)
            {
                var pool = all[(first + i) % all.Length];
                p0.dimension = pool.dim;
                if (!Liquids.Loaded(ba, p0.Set(pool.px, pool.py, pool.pz))) continue;
                bool whole = columnsWalked == 0 && sourcesPlaced == 0;
                Step(world, pool, pool.rate * dt);
                // it had the whole tick and wants more: the next one's turn
                if (whole && putOff == pool) putOff = all[(first + i + 1) % all.Length];
            }
        }

        /// <summary>The water that pools and streams (<see cref="DamStreams"/>) place in a tick has one limit.</summary>
        internal static bool SourcesLeft => sourcesPlaced < WaterPerTick * FillMax;
        internal static void CountSource() => sourcesPlaced++;
        internal static void NewTick() => sourcesPlaced = 0;

        public static void RunAll(IWorldAccessor world)
        {
            instant = true;
            try
            {
                for (int guard = 0; pools.Count > 0 && guard < MaxPoolRunAllRounds; guard++)
                    foreach (var pool in pools.ToArray()) Step(world, pool, RunAllWater);
            }
            finally { instant = false; }
        }

        static void Step(IWorldAccessor world, Pool pool, double water)
        {
            pool.credit += water;
            int raisedBefore = pool.raised;
            try { StepLayers(world, pool); }
            finally
            {
                // a step that placed nothing keeps at most one second of the river's water, not all it brought while it waited
                if (pool.raised == raisedBefore && pool.credit > pool.rate) pool.credit = pool.rate;
            }
        }

        static void StepLayers(IWorldAccessor world, Pool pool)
        {
            var ba = world.BlockAccessor;
            var p = new BlockPos(pool.dim);
            int plans = 0;
            while (pool.credit >= 1)
            {
                // unbound, nothing of a river pool can be asked: not even its planned cells are placed
                if (pool.dim == 0 && !EarthRiverQuery.Active) { CannotAskWait(world, pool); return; }
                if (pool.next >= pool.layer.Count)
                {
                    if (!instant && world.ElapsedMilliseconds < pool.notBeforeMs) return;
                    // a planned layer none of whose cells could take water: planning it again would give the same layer. Not one that
                    // other water filled first: the pool stands at it
                    if (pool.planned && pool.placedSincePlan == 0 && !pool.spill && (pool.layer.Count == 0 || pool.layer[^1].y > pool.level))
                    {
                        Log?.Invoke($"Hydrology: the dam at {pool.px},{pool.py},{pool.pz} holds its pool at {pool.level} (no cell of the next layer could take water) ({pool.raised} sources raised)");
                        Ended(world, pool);
                        return;
                    }
                    if (!instant && columnsWalked >= PlanColumnsPerTick) { putOff ??= pool; return; }
                    if (++plans > MaxPlansPerStep) return;
                    // a spill layer is planned again too: what read as the overflow may have been a hollow still filling, or a
                    // crest still being built; water that already runs off reads as the overflow again (RunsOff)
                    var plan = Plan(ba, pool);
                    columnsWalked += seen.Count;
                    if (missing is var (mx, mz) && (plan == PlanResult.Wait || plan == PlanResult.None)) LandLoader.Ask(world, pool.dim, pool.px, pool.py, pool.pz, mx, mz);
                    if (plan == PlanResult.PutOff) { pool.planned = false; return; }
                    if (plan == PlanResult.CannotAsk) { CannotAskWait(world, pool); return; }
                    if (plan == PlanResult.Wait)
                    {
                        pool.layer.Clear();
                        pool.next = 0;
                        pool.planned = false;
                        long nowMs = world.ElapsedMilliseconds;
                        pool.cannotAskWaits = 0;
                        // server time since the last counted wait, at most one retry's worth; a streak's first wait adds nothing
                        if (pool.lastWaitMs != Pool.NoStreak) pool.waitedMs += System.Math.Clamp(nowMs - pool.lastWaitMs, 0, PendingRetryMs);
                        pool.lastWaitMs = nowMs;
                        if (pool.waitedMs >= DeadlineMs)
                        {
                            Log?.Invoke($"Hydrology: the dam at {pool.px},{pool.py},{pool.pz} stops: it waited 20 minutes for its land; place a block there again to start its pool");
                            pools.Remove(pool);
                            AskOthers(pool, nowMs);
                            return;
                        }
                        pool.waits++;
                        if (pool.waits > NearWaits && RiseNear(pool)) return;
                        if (pool.waits > MaxWaits)
                        {
                            if (stopsLogged.Count < MaxStopsLogged && stopsLogged.Add((pool.dim, pool.px, pool.py, pool.pz)))
                                Log?.Invoke($"Hydrology: the dam at {pool.px},{pool.py},{pool.pz} stops filling at {pool.level} and waits: its land stayed unloaded ({openWhy})");
                            pools.Remove(pool);
                            WaitAgain(pool, world.ElapsedMilliseconds + PendingRetryMs);
                        }
                        return;
                    }
                    if (plan == PlanResult.None)
                    {
                        // the stream waits for this answer, and what lies round the pool has settled
                        bool answered = pool.lakeLayer > 0 && pool.level + 1 >= pool.lakeLayer;
                        if (pool.openTries < MaxOpenTries && !instant && !answered)
                        {
                            pool.openTries++;
                            pool.planned = false;
                            pool.notBeforeMs = world.ElapsedMilliseconds + (DamStreams.On(world) ? OpenRetryMs : FinalRetryMs);
                            return;
                        }
                        Log?.Invoke($"Hydrology: the dam at {pool.px},{pool.py},{pool.pz} holds its pool at {pool.level}" +
                                    (pool.spill ? ", the water running over its crest" : $" (the next layer is open: {(openWhys.Count > 0 ? string.Join("; ", openWhys) : openWhy)})") + $" ({pool.raised} sources raised)");
                        Ended(world, pool);
                        return;
                    }
                    pool.openTries = 0;
                    pool.planned = true;
                    pool.placedSincePlan = 0;
                    pool.waits = 0;
                    pool.cannotAskWaits = 0;
                    pool.lastWaitMs = Pool.NoStreak;
                    continue;
                }
                if (!instant && !SourcesLeft)
                {
                    putOff ??= pool;
                    // after ticks of seconds the water saved up would take many ticks whole
                    pool.credit = System.Math.Min(pool.credit, pool.rate);
                    return;
                }
                var (x, y, z) = pool.layer[pool.next++];
                p.Set(x, y, z);
                if (!Liquids.Loaded(ba, p)) { pool.next--; LandLoader.AskAgain(world, pool.dim, pool.px, pool.py, pool.pz, x, z); return; }
                if (CanTake(ba, p, pool.liquid))
                {
                    Liquids.SetAndWake(world, p, pool.sourceId);
                    pool.placedSincePlan++;
                    pool.credit--;
                    sourcesPlaced++;
                    if (pool.raised++ == 0) DamNews.Say(DamNews.Kind.Rises, pool.dim, pool.px, pool.pz, world.ElapsedMilliseconds);
                    HydrologyStats.DamSources++;
                }
                // its last cell may hold water already, filled by the water beside it
                if (pool.next >= pool.layer.Count && !pool.spill && (pool.placedSincePlan > 0 || Liquids.IsSource(Liquids.Fluid(ba, p)))) pool.level = y;
            }
        }

        /// <summary>The pool's river reached from <paramref name="above"/> through its standing water, not through the dam; null if that
        /// column is not the pool's.</summary>
        static HashSet<(int x, int z)> Above(IBlockAccessor ba, Pool pool, (int x, int z) above)
        {
            if (!pool.cols.Contains(above)) return null;
            var set = new HashSet<(int x, int z)> { above };
            var todo = new Queue<(int x, int z)>();
            todo.Enqueue(above);
            var p = new BlockPos(pool.dim);
            var n = new BlockPos(pool.dim);
            while (todo.Count > 0)
            {
                var (x, z) = todo.Dequeue();
                foreach (var face in BlockFacing.HORIZONTALS)
                {
                    p.Set(x, pool.top, z);
                    n.Set(p).Add(face);
                    int nx = n.X, nz = n.Z;
                    if (!pool.cols.Contains((nx, nz)) || set.Contains((nx, nz))) continue;
                    var f = Liquids.Fluid(ba, n);
                    // a dam of panels holds water in its own cells: the water must pass the faces between them
                    if (!Liquids.IsSource(f) || !Liquids.Same(f, pool.liquid) || !Liquids.Passes(ba, p, n, face)) continue;
                    set.Add((nx, nz));
                    todo.Enqueue((nx, nz));
                }
            }
            return set;
        }

        /// <summary>A pool that holds its level leaves; a block placed at its dam soon after starts it again (<see cref="Touched"/>).
        /// The river's water goes on from there (<see cref="DamStreams"/>).</summary>
        static void Ended(IWorldAccessor world, Pool pool)
        {
            pools.Remove(pool);
            long now = world.ElapsedMilliseconds;
            recent.RemoveAll(r => now - r.ended > RecentMs);
            if (recent.Count >= MaxRecent) recent.RemoveAt(0);
            recent.Add((pool, now));
            if (pool.raised > 0 && !DamStreams.On(world)) DamNews.Say(DamNews.Kind.Stands, pool.dim, pool.px, pool.pz, now);
            var (x, y, z) = pool.lakeLayer > 0 ? pool.lakeAt : (pool.px, pool.py, pool.pz);
            DamStreams.Blocked(world, pool.dim, x, y, z, pool.rate, pool.discharge);
            if (System.Math.Abs(x - pool.px) > SameDam || System.Math.Abs(z - pool.pz) > SameDam) DamStreams.Blocked(world, pool.dim, pool.px, pool.py, pool.pz, pool.rate, pool.discharge);
            AskOthers(pool, now);
        }

        /// <summary>What kept a pool from rising may be gone: its dam is asked again.</summary>
        internal static void Again(IWorldAccessor world, int dim, int x, int y, int z) => Wait(dim, x, y, z, world.ElapsedMilliseconds, null, 0, false, true);

        static bool AtDam(Pool pool, BlockPos pos)
        {
            if (pool.dim != pos.dimension) return false;
            if (System.Math.Abs(pool.px - pos.X) <= SameDam && System.Math.Abs(pool.py - pos.Y) <= SameDam && System.Math.Abs(pool.pz - pos.Z) <= SameDam) return true;
            if (pool.cols.Contains((pos.X, pos.Z))) return true;
            foreach (var f in H) if (pool.cols.Contains((pos.X + f.Normali.X, pos.Z + f.Normali.Z))) return true;
            return false;
        }

        /// <summary>A block was placed: a pool whose dam it may finish plans its layer again, and one that ended lately at it
        /// starts again. A layer planned while the dam was half built ran over its unfinished crest, and that was the pool's end,
        /// as the blocks that finished it touched no river water and never reached <see cref="Dammed"/> (HY-0031, the stream dam
        /// on the server).</summary>
        public static void Touched(IWorldAccessor world, BlockPos pos)
        {
            if (!Enabled || (pools.Count == 0 && recent.Count == 0)) return;
            long now = world.ElapsedMilliseconds;
            foreach (var pool in pools)
            {
                if (!AtDam(pool, pos)) continue;
                pool.openTries = 0;
                pool.notBeforeMs = 0;
                if (pool.next >= pool.layer.Count || pool.spill) { pool.layer.Clear(); pool.next = 0; pool.spill = false; pool.planned = false; pool.placedSincePlan = 0; }
            }
            for (int i = recent.Count - 1; i >= 0; i--)
            {
                var (pool, ended) = recent[i];
                if (now - ended > RecentMs) { recent.RemoveAt(i); continue; }
                if (!AtDam(pool, pos)) continue;
                recent.RemoveAt(i);
                Wait(pool.dim, pool.px, pool.py, pool.pz, now, null, 0, false, true);
                Keep(pool.dim, pool.walls[0]);
            }
        }

        /// <summary>Plan and Step use the same test, so a planned cell is one Step can fill. A river's pool goes among dry plants as its stream
        /// does (decision 0013).</summary>
        static bool CanTake(IBlockAccessor ba, BlockPos p, Block liquid) => !PondDrains.Draining(p) && Liquids.CanFlood(ba, p, liquid);

        /// <summary>A step that could not ask Earth: nothing is placed, ended or counted, and the waiting streak ends. After
        /// <see cref="MaxWaits"/> in a row the pool gives its place back and waits in the list with its budget.</summary>
        static void CannotAskWait(IWorldAccessor world, Pool pool)
        {
            pool.layer.Clear();
            pool.next = 0;
            pool.planned = false;
            pool.lastWaitMs = Pool.NoStreak;
            if (++pool.cannotAskWaits <= MaxWaits) return;
            pools.Remove(pool);
            WaitAgain(pool, world.ElapsedMilliseconds + PendingRetryMs);
        }

        enum PlanResult { Layer, None, Wait, CannotAsk, PutOff }

        [System.ThreadStatic] static BlockReader reader;
        /// <summary>Columns: their cells have no height.</summary>
        static readonly CellSet seen = new(), offSeen = new();
        static readonly Queue<(int x, int z, bool lip)> queue = new();
        static readonly List<(int x, int z)> part = new(), lipCols = new();
        static readonly HashSet<(int x, int z)> edgeCells = new(), riverSide = new();
        static readonly Dictionary<(int x, int z), int> width = new();
        static readonly Queue<(int x, int z)> widthQueue = new();
        static string openWhy = "";
        /// <summary>Land not loaded that the last plan reached.</summary>
        static (int x, int z)? missing;
        static readonly List<string> openWhys = new();
        static void NoteOpen(string why) { openWhy = why; if (openWhys.Count < MaxOpenWhys && !openWhys.Contains(why)) openWhys.Add(why); }

        /// <summary>From here on only the water near the dam rises. False: it already did, or no stream would take the water on.</summary>
        static bool RiseNear(Pool pool)
        {
            if (pool.near || !DamStreams.Enabled) return false;
            pool.near = true;
            pool.waits = 0;
            Log?.Invoke($"Hydrology: the river at the dam at {pool.px},{pool.py},{pool.pz} rises near the dam only ({openWhy})");
            return true;
        }

        /// <summary>A pool that rose over all the land, as no way out was known, lays the level of the way out near its dam only.</summary>
        static bool Narrower(Pool pool)
        {
            if (!pool.wide || !DamStreams.Enabled) return false;
            pool.near = true;
            pool.wide = false;
            return true;
        }

        static bool Rises(Pool pool, int x, int y, int z)
        {
            if (y == pool.flatLayer) return System.Math.Abs(x - pool.px) < WaySearch.FlatReach && System.Math.Abs(z - pool.pz) < WaySearch.FlatReach;
            if (!pool.near || pool.wide) return true;
            int reach = NearReach(pool, y);
            var (px, pz) = y == pool.lakeLayer ? (pool.lakeAt.x, pool.lakeAt.z) : (pool.px, pool.pz);
            return System.Math.Abs(x - px) <= reach && System.Math.Abs(z - pz) <= reach;
        }

        static int NearReach(Pool pool, int y) => System.Math.Max(NearLeast, NearDam - NearStep * (y - pool.top - 1));

        static PlanResult Plan(IBlockAccessor ba, Pool pool)
        {
            pool.layer.Clear();
            pool.next = 0;
            pool.spill = false;
            openWhy = "nothing to fill"; openWhys.Clear();
            missing = null;
            seen.Clear();
            var r = (reader ??= new BlockReader()).Start(ba);
            var p = new BlockPos(pool.dim);
            var q = new BlockPos(pool.dim);
            for (int guard = 0; guard < MaxPlanLevels; guard++)
            {
                int y = pool.level + 1;
                if (y > pool.top + MaxRise) return PlanResult.None;
                // the shallow lake is the last layer: the river runs on over it, and nothing above it is held
                if (pool.flatLayer > 0 && y > pool.flatLayer) { openWhy = "its shallow lake is its last layer"; return PlanResult.None; }
                if (pool.lakeLayer > 0 && y > pool.lakeLayer) { openWhy = "its water leaves there"; return PlanResult.None; }
                columnsWalked += seen.Count;
                if (y == pool.lakeLayer) return Lake(ba, r, pool, y, p, q);
                seen.Clear();
                // the layers climbed so far stay climbed: the pool's level is kept
                if (guard > 0 && !instant && columnsWalked >= PlanColumnsPerTick) return PlanResult.PutOff;
                bool any = false, full = false, spill = false;
                foreach (var (cx, cz) in pool.cols)
                {
                    if (seen.Contains(cx, 0, cz) || !Rises(pool, cx, y, cz)) continue;
                    // the river below the dam is not dammed: the shallow lake lies above it
                    if (y == pool.flatLayer && (pool.flatCols == null || !pool.flatCols.Contains((cx, cz)))) continue;
                    columnsWalked++;
                    p.Set(cx, y, cz);
                    if (!r.Loaded(p))
                    {
                        if (pool.near) continue;
                        openWhy = $"unloaded land at {cx},{y},{cz}";
                        missing = (cx, cz);
                        return PlanResult.Wait;
                    }
                    var f = r.Fluid(p);
                    if (Liquids.IsSource(f) && Liquids.Same(f, pool.liquid))
                    {
                        // unanswered, the river's own water would read as raised water and the level would climb past it
                        bool river = EarthRiverQuery.RiverWater(p, out bool answered);
                        if (!answered && pool.dim == 0) { pool.layer.Clear(); return PlanResult.CannotAsk; }
                        if (!river) full = true;
                        // a restarted pool finishes its shallow lake from the water it raised
                        if (river || y != pool.flatLayer) continue;
                    }
                    else if (!CanTake(ba, p, pool.liquid)) continue;
                    var kind = Part(r, pool, cx, y, cz, p, q);
                    if (kind == PartKind.TooBig) { pool.layer.Clear(); return RiseNear(pool) ? PlanResult.PutOff : PlanResult.None; }
                    if (kind == PartKind.Wait) { pool.layer.Clear(); return PlanResult.Wait; }
                    if (kind == PartKind.CannotAsk) { pool.layer.Clear(); return PlanResult.CannotAsk; }
                    if (kind == PartKind.Open) continue;
                    foreach (var (x, z) in part) pool.layer.Add((x, y, z));
                    if (kind == PartKind.Spill) spill = true;
                    any = true;
                }
                if (any)
                {
                    pool.spill = spill;
                    HydrologyStats.DamLayers++;
                    Log?.Invoke($"Hydrology: the dam at {pool.px},{pool.py},{pool.pz} fills layer {y} ({pool.layer.Count} cells{(spill ? ", over its crest" : "")})");
                    return PlanResult.Layer;
                }
                if (full)
                {
                    // raised water that already runs off is the overflow: nothing stands on it (a restarted pool climbed over
                    // its own spill layer otherwise)
                    bool runsOff = RunsOff(r, pool, y, p, q);
                    columnsWalked += offSeen.Count;
                    if (runsOff) { pool.spill = true; return PlanResult.None; }
                    pool.level = y;
                    continue;
                }
                return PlanResult.None;
            }
            return PlanResult.None;
        }

        static readonly CellSet shoreBelow = new(), ownWater = new(), otherWater = new(), ponds = new(), shoreBody = new();
        static readonly Queue<(int x, int z, bool below)> shore = new();
        static readonly HashSet<(int x, int z)> lakeSeeds = new();
        const int LakeWalk = 8;
        static bool lakeUnasked;
        /// <summary>The level whose walk goes on in the next tick: another pool's waits for it, unless its own dam has not come back to it
        /// for a while (its land is not loaded).</summary>
        static Pool lakePool;
        static (int y, bool near, bool wide, HashSet<(int x, int z)> river) lakeWalk;
        static int lakeWalked;
        static long lakeWalkMs;
        const long LakeWalkLeftMs = 2000;
        /// <summary>Columns the pools walked in the last tick.</summary>
        internal static int Walked => columnsWalked;

        /// <summary>The level a way out was found on, laid up to that outlet (decision 0013, point 2): from the river above the dam over all
        /// it covers; near the dam only where that is more than <see cref="MaxLayer"/>. It ends where the land falls away, and half-way to
        /// other water that takes it (<see cref="Takes"/>, <see cref="RiverUnder"/>): for the river below the dam that is at the wall's end.
        /// Open along more than <see cref="MaxSpillEdges"/> cells, or wider than <see cref="MaxWidth"/>, it is open land and is not laid.</summary>
        static PlanResult Lake(IBlockAccessor ba, BlockReader r, Pool pool, int y, BlockPos p, BlockPos q)
        {
            seen.Clear();
            var walk = (y, pool.near, pool.wide, pool.flatCols);
            bool left = HeldLevels.Clock() - lakeWalkMs > LakeWalkLeftMs;
            if (lakePool != null && lakePool != pool && !left && pools.Contains(lakePool)) return PlanResult.PutOff;
            bool goesOn = lakePool == pool && !left && lakeWalk == walk;
            lakePool = null;
            lakeUnasked = false;
            int walked = lakeWalked;
            if (!goesOn)
            {
                otherWater.Clear(); ponds.Clear(); lakeSeeds.Clear();
                walked = OwnWater(r, pool, y, p, q);
                columnsWalked += walked;
                foreach (var c in pool.cols) if (!ownWater.Contains(c.x, 0, c.z)) lakeSeeds.Add(c);
            }
            string wide = null;
            // other water is found as the level reaches it; the level is walked again with that water's side counted from there
            while (true)
            {
                int known = lakeSeeds.Count, before = walked;
                var end = LakeWalkOnce(ba, r, pool, y, p, q, ref walked, out wide);
                columnsWalked += walked - before;
                if (lakeUnasked) return PlanResult.CannotAsk;
                if (walked > LakeWalk * MaxLayer) { wide = $"other water all round at {y}"; break; }
                if (lakeSeeds.Count > known)
                {
                    seen.Clear();
                    if (instant || columnsWalked < PlanColumnsPerTick) continue;
                    (lakePool, lakeWalk, lakeWalked, lakeWalkMs) = (pool, walk, walked, HeldLevels.Clock());
                    return PlanResult.PutOff;
                }
                if (end == PlanResult.PutOff) return end;
                break;
            }
            if (wide != null) NoteOpen(wide);
            if (wide != null || part.Count == 0 || (!pool.wide && TooWide(pool, y)))
            {
                // near the dam it may be closed enough: the same answer as with the land past it not loaded (HY-0057)
                if (part.Count > 0 && (RiseNear(pool) || Narrower(pool))) return PlanResult.PutOff;
                int x0 = pool.lakeAt.x, x1 = x0, z0 = pool.lakeAt.z, z1 = z0;
                foreach (var c in seen) { x0 = System.Math.Min(x0, c.x); x1 = System.Math.Max(x1, c.x); z0 = System.Math.Min(z0, c.z); z1 = System.Math.Max(z1, c.z); }
                DamStreams.LakeRefused(pool.dim, pool.lakeAt, x0, z0, x1, z1);
                return PlanResult.None;
            }
            foreach (var (x, z) in part) pool.layer.Add((x, y, z));
            DamStreams.LakeLaid(pool.dim, pool.lakeAt, pool.near && !pool.wide ? NearReach(pool, y) : 0);
            HydrologyStats.DamLayers++;
            Log?.Invoke($"Hydrology: the dam at {pool.px},{pool.py},{pool.pz} fills layer {y} up to its outlet ({part.Count} cells)");
            return PlanResult.Layer;
        }

        static PlanResult LakeWalkOnce(IBlockAccessor ba, BlockReader r, Pool pool, int y, BlockPos p, BlockPos q, ref int walked, out string wide)
        {
            wide = null;
            shoreBelow.Clear(); shore.Clear(); part.Clear(); riverSide.Clear();
            int known = lakeSeeds.Count, outlet = 0;
            foreach (var (x, z) in pool.flatCols)
            {
                if (!Rises(pool, x, y, z)) continue;
                if (!r.Loaded(p.Set(x, y, z))) { if (LakeNear(pool, x, y, z)) return PlanResult.PutOff; continue; }
                if (Enters(ba, r, pool, p)) { seen.Add(x, 0, z); shore.Enqueue((x, z, false)); }
            }
            foreach (var (x, z) in lakeSeeds)
                if (Rises(pool, x, y, z) && !seen.Contains(x, 0, z)) { shoreBelow.Add(x, 0, z); shore.Enqueue((x, z, true)); }
            while (shore.Count > 0 && !lakeUnasked)
            {
                walked++;
                var (x, z, below) = shore.Dequeue();
                p.Set(x, y, z);
                var solid = r.Solid(p);
                var held = Supported(r, pool, p, solid, q, out _);
                if (held == null) { lakeUnasked = true; break; }
                bool lip = held == false;
                // other water may stand lower than the level: its side is counted from its shore all the same
                if (!lip || (below && lakeSeeds.Contains((x, z))))
                {
                    if (!below)
                    {
                        part.Add((x, z));
                        if (pool.flatCols.Contains((x, z)) || EarthRiverQuery.River(p)) riverSide.Add((x, z));
                    }
                    if (seen.Count > MaxLayer || shoreBelow.Count > MaxLayer)
                    {
                        if (lakeSeeds.Count > known) return PlanResult.None;
                        NoteOpen(wide = $"more than {MaxLayer} cells at {y}");
                        return RiseNear(pool) ? PlanResult.PutOff : PlanResult.None;
                    }
                    foreach (var face in H)
                    {
                        q.Set(x, y, z).Add(face);
                        if (seen.Contains(q.X, 0, q.Z) || !Rises(pool, q.X, y, q.Z)) continue;
                        if (!r.Loaded(q)) { if (!below && lakeSeeds.Count == known && LakeNear(pool, q.X, y, q.Z)) return PlanResult.PutOff; continue; }
                        var side = r.Solid(q);
                        if (Liquids.Tight(solid, face, p) || Liquids.Tight(side, face.Opposite, q) || !Liquids.Floods(side, q)) continue;
                        if (shoreBelow.Contains(q.X, 0, q.Z)) { lip = true; continue; }
                        if (!below && (Takes(r, pool, q.X, y - 1, q.Z, ref walked) || RiverUnder(r, pool, q.X, y, q.Z))) { lip = true; lakeSeeds.Add((q.X, q.Z)); continue; }
                        if (!Enters(ba, r, pool, q)) continue;
                        (below ? shoreBelow : seen).Add(q.X, 0, q.Z);
                        shore.Enqueue((q.X, q.Z, below));
                    }
                }
                if (lip && !below && ++outlet > MaxSpillEdges && lakeSeeds.Count == known) { wide = $"open along more than {MaxSpillEdges} blocks at {y}"; break; }
            }
            return PlanResult.Layer;
        }

        /// <summary>No other water stands in the cell: not the river's own farther up, nor another liquid.</summary>
        static bool Enters(IBlockAccessor ba, BlockReader r, Pool pool, BlockPos at)
        {
            var f = r.Fluid(at);
            if (!Liquids.IsSource(f) || !Liquids.Same(f, pool.liquid)) return (f.Id == 0 || Liquids.Same(f, pool.liquid)) && CanTake(ba, at, pool.liquid);
            return !RiverAt(pool, at);
        }

        static bool RiverAt(Pool pool, BlockPos at)
        {
            bool river = EarthRiverQuery.RiverWater(at, out bool answered);
            if (!answered && pool.dim == 0) lakeUnasked = true;
            return river;
        }

        static BlockPos waterAt, waterBeside;

        /// <summary>The held water a layer under the level into <see cref="ownWater"/>.</summary>
        static int OwnWater(BlockReader r, Pool pool, int y, BlockPos p, BlockPos q)
        {
            ownWater.Clear();
            foreach (var c in pool.flatCols) ownWater.Add(c.x, 0, c.z);
            for (int i = 0; i < ownWater.Count && ownWater.Count < 2 * MaxLayer; i++)
            {
                var (x, _, z) = ownWater[i];
                if (!Rises(pool, x, y, z) || !StillWater(r, pool, p.Set(x, y - 1, z))) continue;
                var solid = r.Solid(p);
                foreach (var face in H)
                {
                    q.Set(p).Add(face);
                    if (!ownWater.Contains(q.X, 0, q.Z) && StillWater(r, pool, q) && r.Passes(solid, p, q, face, out _)) ownWater.Add(q.X, 0, q.Z);
                }
            }
            return ownWater.Count;
        }

        static bool StillWater(BlockReader r, Pool pool, BlockPos at)
        {
            if (!r.Loaded(at)) return false;
            var f = r.Fluid(at);
            return Liquids.IsSource(f) && Liquids.Same(f, pool.liquid);
        }

        /// <summary>Other water stands right under the level there and takes it: a river, or a lake of <see cref="WaySearch.LakeColumns"/>
        /// columns or more. A smaller pond is covered.</summary>
        static bool Takes(BlockReader r, Pool pool, int x, int y, int z, ref int walked)
        {
            if (ownWater.Contains(x, 0, z) || ponds.Contains(x, 0, z)) return false;
            if (otherWater.Contains(x, 0, z)) return true;
            var a = waterAt ??= new BlockPos(0);
            var n = waterBeside ??= new BlockPos(0);
            a.dimension = n.dimension = pool.dim;
            if (!StillWater(r, pool, a.Set(x, y, z))) return false;
            if (RiverAt(pool, a)) { otherWater.Add(x, 0, z); return true; }
            shoreBody.Clear();
            shoreBody.Add(x, 0, z);
            for (int i = 0; i < shoreBody.Count && shoreBody.Count < MaxLayer; i++)
            {
                a.Set(shoreBody[i].x, y, shoreBody[i].z);
                var solid = r.Solid(a);
                foreach (var face in H)
                {
                    n.Set(a).Add(face);
                    if (!shoreBody.Contains(n.X, 0, n.Z) && StillWater(r, pool, n) && r.Passes(solid, a, n, face, out _)) shoreBody.Add(n.X, 0, n.Z);
                }
            }
            walked += shoreBody.Count;
            bool takes = shoreBody.Count >= WaySearch.LakeColumns;
            foreach (var c in shoreBody) (takes ? otherWater : ponds).Add(c.x, 0, c.z);
            return takes;
        }

        /// <summary>A river about as high as the dammed one was lies under the cell, lower than the level: the river below the dam, once the
        /// lake has risen.</summary>
        static bool RiverUnder(BlockReader r, Pool pool, int x, int y, int z)
        {
            if (ownWater.Contains(x, 0, z)) return false;
            var a = waterAt ??= new BlockPos(0);
            a.dimension = pool.dim;
            for (int d = System.Math.Min(y - 1, pool.top); d >= pool.top - LowerRiver; d--)
            {
                if (Liquids.Tight(r.Solid(a.Set(x, d, z)), BlockFacing.UP, a)) return false;
                if (StillWater(r, pool, a)) return RiverAt(pool, a);
            }
            return false;
        }

        const int LowerRiver = 8;

        static bool LakeNear(Pool pool, int x, int y, int z) { NoteOpen($"unloaded land at {x},{y},{z}"); return RiseNear(pool); }

        enum PartKind { Open, Closed, Spill, TooBig, Wait, CannotAsk }

        /// <summary>Is the cell held up from below: ground, the pool's own source water, a closed or walled-off space under it,
        /// or the river's own flowing water? Null: Earth did not answer.</summary>
        /// <param name="solid">The cell's own solid block.</param>
        static bool? Supported(BlockReader r, Pool pool, BlockPos p, Block solid, BlockPos q, out bool ground)
        {
            q.Set(p.X, p.Y - 1, p.Z);
            var under = r.Solid(q, out var below);
            if (ground = Liquids.Tight(under, BlockFacing.UP, q)) return true;
            if ((Liquids.IsSource(below) && Liquids.Same(below, pool.liquid)) || !Liquids.Floods(under, q) || Liquids.Tight(solid, BlockFacing.DOWN, p)) return true;
            // a hole of flowing water in the river's own water holds the layer up as the river does (otherwise scattered holes in
            // a pool above a step read as edges)
            if (Liquids.Same(below, pool.liquid) && ShutIn(r, pool, q)) return true;
            if (Liquids.Same(below, pool.liquid) && EarthRiverQuery.Active && pool.dim == 0)
            {
                bool river = EarthRiverQuery.RiverWater(q, out bool answered);
                if (!answered) return null;
                return river;
            }
            return false;
        }

        static readonly BlockPos hole = new(0), beside = new(0);

        /// <summary>One cell of flowing water with still water or walls all round and something to stand on: it fills by itself.</summary>
        static bool ShutIn(BlockReader r, Pool pool, BlockPos at)
        {
            hole.Set(at); hole.dimension = beside.dimension = pool.dim;
            var own = r.Solid(hole);
            foreach (var face in BlockFacing.ALLFACES)
            {
                if (face == BlockFacing.UP) continue;
                beside.Set(hole).Add(face);
                if (!r.Loaded(beside)) return false;
                var side = r.Solid(beside, out var f);
                if (!(Liquids.IsSource(f) && Liquids.Same(f, pool.liquid)) && !Liquids.Tight(own, face, hole) && !Liquids.Tight(side, face.Opposite, beside)) return false;
            }
            return true;
        }

        /// <summary>Does the raised water standing at <paramref name="y"/> run off somewhere, past a cell nothing holds up?
        /// Unloaded land, an unanswered read or a body too large to walk: no.</summary>
        static bool RunsOff(BlockReader r, Pool pool, int y, BlockPos p, BlockPos q)
        {
            offSeen.Clear();
            var n = new BlockPos(pool.dim);
            foreach (var (x, z) in pool.cols)
            {
                p.Set(x, y, z);
                var f = r.Fluid(p);
                if (Liquids.IsSource(f) && Liquids.Same(f, pool.liquid)) offSeen.Add(x, 0, z);
            }
            for (int next = 0; next < offSeen.Count; next++)
            {
                var (x, _, z) = offSeen[next];
                p.Set(x, y, z);
                var solid = r.Solid(p); // read once for the four sides
                foreach (var face in H)
                {
                    n.Set(x, y, z).Add(face);
                    if (offSeen.Contains(n.X, 0, n.Z)) continue;
                    var side = r.Solid(n, out var f);
                    if (Liquids.Tight(solid, face, p) || Liquids.Tight(side, face.Opposite, n)) continue;
                    if (!r.Loaded(n)) return false;
                    if (Liquids.IsSource(f) && Liquids.Same(f, pool.liquid))
                    {
                        if (offSeen.Count >= MaxLayer) return false;
                        offSeen.Add(n.X, 0, n.Z);
                        continue;
                    }
                    if ((f.Id != 0 && !Liquids.Same(f, pool.liquid)) || !Liquids.Floods(side, n)) continue;
                    if (Supported(r, pool, n, side, q, out _) == false) return true;
                }
            }
            return false;
        }

        /// <summary>Past the loaded land the river goes on at the pool's height or above it, up to the layer (it may climb there); a lower
        /// river is a way out.</summary>
        static bool OwnRiverOn(Pool pool, BlockPos q, int y)
        {
            int x = q.X, z = q.Z;
            bool own = false;
            for (int d = pool.top; d <= y && !own; d++) own = EarthRiverQuery.RiverWater(q.Set(x, d, z));
            q.Set(x, y, z);
            return own;
        }

        /// <summary>The part reaches farther than <see cref="MaxWidth"/> from its river (Earth's river, its own dammed reach, or
        /// water standing higher beside it): the lake goes no wider, its water runs off there.</summary>
        static bool TooWide(Pool pool, int y)
        {
            width.Clear();
            widthQueue.Clear();
            foreach (var c in part) width[c] = int.MaxValue;
            foreach (var c in riverSide) { width[c] = 0; widthQueue.Enqueue(c); }
            if (widthQueue.Count == 0) return false;
            while (widthQueue.Count > 0)
            {
                var (x, z) = widthQueue.Dequeue();
                int d = width[(x, z)] + 1;
                foreach (var face in H)
                {
                    var n = (x + face.Normali.X, z + face.Normali.Z);
                    if (!width.TryGetValue(n, out int had) || had <= d) continue;
                    if (d > MaxWidth) { NoteOpen($"more than {MaxWidth} blocks from its river at {n.Item1},{y},{n.Item2}"); return true; }
                    width[n] = d;
                    widthQueue.Enqueue(n);
                }
            }
            return false;
        }

        static PartKind Part(BlockReader r, Pool pool, int x0, int y, int z0, BlockPos p, BlockPos q)
        {
            part.Clear();
            queue.Clear();
            edgeCells.Clear();
            riverSide.Clear();
            var missingBefore = missing;
            seen.Add(x0, 0, z0);
            queue.Enqueue((x0, z0, false));
            bool open = false;
            int edges = 0;
            while (queue.Count > 0)
            {
                var (x, z, fromGround) = queue.Dequeue();
                p.Set(x, y, z);
                var solid = r.Solid(p); // read once for its faces
                var held = Supported(r, pool, p, solid, q, out bool ground);
                if (held == null) return PartKind.CannotAsk;
                if (held == false)
                {
                    if (!fromGround && !open) { open = true; NoteOpen($"water falls at {x},{y},{z} beside water"); }
                    edges++;
                    edgeCells.Add((x, z));
                    continue;
                }
                part.Add((x, z));
                if (pool.cols.Contains((x, z)) || EarthRiverQuery.River(p)) riverSide.Add((x, z));
                // an open part is still walked to its end, so none of its cells is taken for a closed part of its own
                if (part.Count > (y == pool.flatLayer ? FlatLayerCells : MaxLayer)) { NoteOpen($"more than {MaxLayer} cells at {y}"); return PartKind.TooBig; }
                foreach (var face in H)
                {
                    q.Set(x, y, z).Add(face);
                    if (seen.Contains(q.X, 0, q.Z)) continue;
                    // the shallow lake ends at its reach
                    if (y == pool.flatLayer && !Rises(pool, q.X, y, q.Z)) continue;
                    var side = r.Solid(q, out var f);
                    if (Liquids.Tight(solid, face, p) || Liquids.Tight(side, face.Opposite, q)) continue;
                    // unloaded land is no outlet: the pool waits for it, or ends there when it rises near the dam only. A pool closed in
                    // stops rising at land there (its way out may lie there), not at its own river going on
                    if (!r.Loaded(q) && pool.wide && !pool.cols.Contains((q.X, q.Z)) && !OwnRiverOn(pool, q, y)) { if (!open) NoteOpen($"unloaded land at {q.X},{y},{q.Z}"); missing ??= (q.X, q.Z); open = true; continue; }
                    if (!r.Loaded(q) && pool.near) continue;
                    if (!r.Loaded(q)) { openWhy = $"unloaded land at {q.X},{y},{q.Z}"; missing = (q.X, q.Z); return PartKind.Wait; }
                    if (PondDrains.Draining(q)) { if (!open) NoteOpen($"a drain is emptying {q.X},{y},{q.Z}"); open = true; continue; }
                    if (f.Id != 0 && Liquids.Same(f, pool.liquid) && Liquids.IsSource(f)) riverSide.Add((x, z));
                    bool raised = y == pool.flatLayer && Liquids.IsSource(f) && Liquids.Same(f, pool.liquid);
                    if ((f.Id != 0 && !raised && (!Liquids.Same(f, pool.liquid) || Liquids.IsSource(f))) || !Liquids.Floods(side, q)) continue;
                    if (!Rises(pool, q.X, y, q.Z))
                    {
                        // over the river the raised water slopes down to it; over land it would run on
                        int nx = q.X, nz = q.Z;
                        q.Y--;
                        if (!Liquids.IsSource(r.Fluid(q))) { if (!open) NoteOpen($"land far from the dam at {nx},{y},{nz}"); open = true; }
                        continue;
                    }
                    // a river column needs no rule of its own (HY-0031): where its water stands at the layer below (a step upstream) it
                    // carries the layer, and where it stands lower the cell is an edge (over the dam's crest, the overflow)
                    seen.Add(q.X, 0, q.Z);
                    queue.Enqueue((q.X, q.Z, ground));
                }
            }
            if (part.Count == 0) return PartKind.Open;
            if (!pool.near && !pool.wide && y != pool.flatLayer && TooWide(pool, y)) { missing = missingBefore; return PartKind.Open; }
            if (open) return PartKind.Open;
            if (edges == 0) return PartKind.Closed;
            if (edges <= MaxSpillEdges) return PartKind.Spill;
            NoteOpen($"{edges} edges at {y} (from {x0},{z0})");
            // only the lip, where the water would go over: not a path or a bank under the rest of the layer
            lipCols.Clear();
            foreach (var (x, z) in part)
                foreach (var face in H)
                    if (edgeCells.Contains((x + face.Normali.X, z + face.Normali.Z))) { lipCols.Add((x, z)); break; }
            DamWashout.Brim(pool.dim, lipCols, y - 1);
            return PartKind.Open;
        }

        public static void Save(StringBuilder sb)
        {
            foreach (var p in pools)
            {
                Line(sb, p.dim, p.px, p.py, p.pz, NearOnly(p));
                for (int i = 1; i < p.walls.Count; i++) Line(sb, p.dim, p.walls[i].x, p.walls[i].y, p.walls[i].z, false);
            }
            foreach (var w in pending) Line(sb, w.dim, w.x, w.y, w.z, w.near);
        }

        static void Line(StringBuilder sb, int dim, int x, int y, int z, bool near)
            => sb.Append("pool ").Append(dim).Append(' ').Append(x).Append(',').Append(y).Append(',').Append(z).Append(near ? " near\n" : "\n");

        public static bool Load(string[] parts)
        {
            bool near = parts.Length == PoolFields + 1 && parts[PoolFields] == "near";
            if ((parts.Length != PoolFields && !near) || parts[0] != "pool" || !int.TryParse(parts[1], out int dim)) return false;
            var c = parts[2].Split(',');
            if (c.Length == PoolCoordinates && int.TryParse(c[0], out int x) && int.TryParse(c[1], out int y) && int.TryParse(c[2], out int z))
            {
                // a save holds at most the list and the pools; a dam within SameDam of a kept one joins it
                if (Near(dim, x, y, z) == null && pending.Count >= MaxPending + MaxPools) loadDropped++;
                else
                {
                    Wait(dim, x, y, z, 0, null, 0, false, true);
                    if (near && Near(dim, x, y, z) is { } w && (w.x, w.y, w.z) == (x, y, z)) w.near = true;
                }
            }
            return true;
        }

        /// <summary>After a load: one line for the saved dams Load could not keep.</summary>
        public static void Loaded()
        {
            if (loadDropped > 0) Log?.Invoke($"Hydrology: {loadDropped} saved dams are not kept (more than {MaxPending + MaxPools})");
            loadDropped = 0;
        }
    }
}
