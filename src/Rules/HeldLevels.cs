using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>H2 filling: held levels (decision 0005), supply (0006), fed channels (0008), remembered answers, retries.</summary>
    public static class HeldLevels
    {
        static readonly BlockFacing[] H = BlockFacing.HORIZONTALS;

        /// <summary>Milliseconds, real time; the offline suite runs it on its simulated time.</summary>
        internal static System.Func<long> Clock = () => System.Environment.TickCount64;

        /// <summary>Two limits, so a long canal opened whole is not refused for its unfilled depths.</summary>
        const int MaxHeldLevel = 4096, MaxHeldSpace = 16384;

        /// <summary>Milliseconds. A held answer covers every cell its search saw: one search per cell cost millions of block
        /// reads for a large layer. A refused cell is not searched again at once, as when the vessels case and the uneven
        /// basin both ask about it in one update.</summary>
        const long HeldMemoMs = 20000, UnheldMemoMs = 2000;

        /// <summary>Milliseconds: a refusal younger than this was given in the same update.</summary>
        const long SameUpdateMs = 100;

        [System.ThreadStatic] static BlockReader reader;

        [System.ThreadStatic] static CellSet heldSeen;

        // (dimension and liquid, x, y, z) -> (until, world generation, search). The liquid is part of the key (salt and fresh
        // water must not share answers); a held answer carries the search that made it, so a break or placement beside any
        // of its cells forgets the whole search rather than the answer standing while the space is open.
        static readonly Dictionary<(int, int, int, int), (long until, int gen, int search)> heldMemo = new();

        static readonly Dictionary<(int, int, int, int), (long until, int gen)> unheldMemo = new();

        static readonly HashSet<int> liveSearches = new();
        /// <summary>Searches that share a remembered cell: forgotten together (a T-junction searched from two branches).</summary>
        static readonly Dictionary<int, HashSet<int>> linked = new();

        static void Link(int a, int b)
        {
            if (!linked.TryGetValue(a, out var la)) linked[a] = la = new HashSet<int>();
            if (!linked.TryGetValue(b, out var lb)) linked[b] = lb = new HashSet<int>();
            la.Add(b); lb.Add(a);
        }

        static readonly Stack<int> searchStack = new();

        /// <summary>Iterative: a chain of linked searches 20,000 long overflowed the stack when it recursed.</summary>
        static void Kill(int search)
        {
            searchStack.Clear();
            searchStack.Push(search);
            while (searchStack.Count > 0)
            {
                int s = searchStack.Pop();
                if (!liveSearches.Remove(s)) continue;
                if (!linked.TryGetValue(s, out var others)) continue;
                linked.Remove(s);
                foreach (var o in others) if (liveSearches.Contains(o)) searchStack.Push(o);
            }
        }

        [System.ThreadStatic] static BlockPos heldP, heldN, channelP, channelN, supplyP, supplyN, traceP, traceN;

        static BlockPos Pos(ref BlockPos s, int dim) { s ??= new BlockPos(0); s.dimension = dim; return s; }

        static int heldGeneration, nextSearch;

        /// <summary>Remembered held cells, and live searches, at most: room for a hundred players' water (some 7 MB when
        /// full, 34 MB if every cell were a search of its own linked to the next). At the limit the answers that no longer count
        /// go, and all of them when that frees too little.</summary>
        const int MaxHeldMemo = 131072;

        /// <summary>Remembered refusals at most, made room for in the same way: room for 32 wide lakes filling at once.</summary>
        const int MaxUnheldMemo = 131072;

        /// <summary>The share of a limit that may stay taken, so that making room is rare.</summary>
        const double KeptShare = 0.75;

        static readonly HashSet<int> keptSearches = new();

        /// <summary>A search linked to one that still counts stays even without a cell of its own: a change reaches the others
        /// through it.</summary>
        static void MakeRoomForHeld(int cells, long now)
        {
            keptSearches.Clear();
            foreach (var (key, held) in heldMemo)
                if (held.until > now && held.gen == heldGeneration && liveSearches.Contains(held.search)) keptSearches.Add(held.search);
                else heldMemo.Remove(key);
            foreach (int search in keptSearches) searchStack.Push(search);
            while (searchStack.Count > 0)
                if (linked.TryGetValue(searchStack.Pop(), out var others))
                    foreach (int other in others) if (liveSearches.Contains(other) && keptSearches.Add(other)) searchStack.Push(other);
            liveSearches.IntersectWith(keptSearches);
            foreach (int search in linked.Keys) if (!liveSearches.Contains(search)) linked.Remove(search);
            if (heldMemo.Count + cells <= KeptShare * MaxHeldMemo && liveSearches.Count <= KeptShare * MaxHeldMemo) return;
            heldMemo.Clear(); liveSearches.Clear(); linked.Clear();
        }

        static void RememberUnheld((int, int, int, int) cell, long now, int gen)
        {
            if (unheldMemo.Count > MaxUnheldMemo)
            {
                foreach (var (key, refused) in unheldMemo) if (refused.until <= now || refused.gen != heldGeneration) unheldMemo.Remove(key);
                if (unheldMemo.Count > KeptShare * MaxUnheldMemo) unheldMemo.Clear();
            }
            unheldMemo[cell] = (now + UnheldMemoMs, gen);
        }

        /// <summary>A walk that ended at <see cref="MaxChannel"/> ends so from each cell it saw, and all lie in one space over the
        /// limits: one search refuses them all, or every flowing cell on a filling lake pays for its own. Not the cells on ground,
        /// which are asked again with lower water as an edge.</summary>
        static void RememberWide(BlockReader r, int dim, Block b, long now, int gen)
        {
            int md = MemoDim(dim, b);
            var p = Pos(ref channelP, dim);
            foreach (var (x, y, z) in channelSeen)
                if (!r.GroundBelow(p.Set(x, y, z))) RememberUnheld((md, x, y, z), now, gen);
        }

        static int MemoDim(int dim, Block b) => dim * 2 + (Liquids.IsSalt(b) ? 1 : 0);

        static void RememberHeld(CellSet cells, int dim, Block b, long until, int gen)
        {
            long now = Clock();
            if (heldMemo.Count + cells.Count > MaxHeldMemo || liveSearches.Count >= MaxHeldMemo) MakeRoomForHeld(cells.Count, now);
            int search = ++nextSearch;
            liveSearches.Add(search);
            int md = MemoDim(dim, b);
            foreach (var (x, y, z) in cells)
            {
                // a cell remembered by an older live search links the two, so the older search's other cells cannot outlive a change
                // next to this one; linked once, and only to an answer that still counts, or chains grow without end
                if (heldMemo.TryGetValue((md, x, y, z), out var old) && old.search != search && old.until > now && old.gen == gen
                    && liveSearches.Contains(old.search))
                    Link(old.search, search);
                heldMemo[(md, x, y, z)] = (until, gen, search);
            }
        }

        public static void ForgetAround(int dim, int x, int y, int z)
        {
            if (heldMemo.Count == 0 && unheldMemo.Count == 0) return;
            for (int salt = 0; salt <= 1; salt++)
            {
                int md = dim * 2 + salt;
                for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
                {
                    var key = (md, x + dx, y + dy, z + dz);
                    if (heldMemo.TryGetValue(key, out var held)) { Kill(held.search); heldMemo.Remove(key); }
                    unheldMemo.Remove(key);
                }
            }
        }

        /// <summary>Water stands at the cell's level only where walls and sources close the space at and below it within the
        /// limits (decision 0005); without this a source spilt into the sea made the sea climb to it. A held space must also be
        /// fed (<see cref="Supplied"/>).</summary>
        internal static bool Held(IBlockAccessor ba, BlockPos pos, Block b)
        {
            int top = pos.Y;
            long now = Clock();
            int gen = heldGeneration;
            var key = (MemoDim(pos.dimension, b), pos.X, pos.Y, pos.Z);
            if (heldMemo.TryGetValue(key, out var held) && held.gen == gen && held.until > now && liveSearches.Contains(held.search)) return true;
            if (unheldMemo.TryGetValue(key, out var unheld) && unheld.gen == gen && unheld.until > now)
            {
                HydrologyStats.Unheld++;
                // what feeds the cell may have changed since, and this may be the water's last update here (HY-0031)
                if (unheld.until - now <= UnheldMemoMs - SameUpdateMs) AskAgainLater(pos, now);
                return false;
            }
            var r = (reader ??= new BlockReader()).Start(ba);
            var seen = heldSeen ??= new CellSet();
            seen.Clear();
            seen.Add(pos.X, pos.Y, pos.Z);
            var seeds = heldSeeds ??= new List<(int x, int y, int z)>();
            seeds.Clear();
            var traces = heldTraces ??= new List<(int x, int y, int z)>();
            traces.Clear();
            int atLevel = pos.Y == top ? 1 : 0, floor = pos.Y;
            var p = Pos(ref heldP, pos.dimension);
            var n = Pos(ref heldN, pos.dimension);
            for (int next = 0; next < seen.Count; next++)
            {
                var (x, y, z) = seen[next];
                p.Set(x, y, z);
                var ps = r.Solid(p); // read once for the six faces
                foreach (var face in BlockFacing.ALLFACES)
                {
                    n.Set(p).Add(face);
                    // nothing above the level, but flowing water running onto it is a feed to follow upstream; a liquid-tight face is a wall
                    if (n.Y > top)
                    {
                        if (traces.Count < MaxTraces && r.Passes(ps, p, n, face, out var fa))
                        {
                            if (Liquids.Same(fa, b) && !Liquids.IsSource(fa)) traces.Add((n.X, n.Y, n.Z));
                        }
                        continue;
                    }
                    if (n.Y < 0 || seen.Contains(n.X, n.Y, n.Z) || !r.Passes(ps, p, n, face, out var f)) continue;
                    // a source of the liquid is water already held (and may feed the space); a source of another liquid is a wall
                    if (Liquids.IsSource(f))
                    {
                        if (Liquids.Same(f, b) && seeds.Count < MaxSeeds) seeds.Add((n.X, n.Y, n.Z));
                        continue;
                    }
                    if ((n.Y == top && ++atLevel > MaxHeldLevel) || seen.Count >= MaxHeldSpace)
                    {
                        // open at or below the level; a channel fed by a large body still carries its water
                        if (FedChannel(r, pos, b, now, gen)) return true;
                        RememberUnheld(key, now, gen);
                        if (channelTooWide) RememberWide(r, pos.dimension, b, now, gen);
                        HydrologyStats.Unheld++;
                        return false;
                    }
                    seen.Add(n.X, n.Y, n.Z);
                    if (n.Y < floor) floor = n.Y;
                }
            }
            if (SupplyFactor > 0 && !Supplied(r, b, pos.dimension, seeds, traces, floor, (seen.Count + SupplyFactor - 1) / SupplyFactor))
            {
                RememberUnheld(key, now, gen);
                HydrologyStats.Unsupplied++;
                return false;
            }
            // every cell the search covered is held at its own height too: what it reaches below that is part of this space
            RememberHeld(seen, pos.dimension, b, now + HeldMemoMs, gen);
            return true;
        }

        const int MaxChannel = 4096, UnlimitedBody = 4096;

        /// <summary>A terrace whose rim is all edge holds no water at its level; flowing water runs over it.</summary>
        const int MaxChannelEdges = 8;

        [System.ThreadStatic] static CellSet channelSeen, channelHeld;

        /// <summary>The last question's walk over lower water ended at <see cref="MaxChannel"/>; channelSeen holds its cells.</summary>
        [System.ThreadStatic] static bool channelTooWide;

        [System.ThreadStatic] static Queue<(int x, int y, int z, bool ground)> channelQueue;

        [System.ThreadStatic] static List<(int x, int y, int z)> channelSeeds, channelTraces, channelLips;

        /// <summary>Asked again after 3, 6, 12 and 24 s, then left: (dimension, x, y, z) -> (when, tries, first asked).</summary>
        static readonly Dictionary<(int, int, int, int), (long at, int tries, long born)> retries = new();

        /// <summary>Cells out of tries (and when they were first asked), or their last refusal would start them over.</summary>
        static readonly Dictionary<(int, int, int, int), long> spent = new();

        const int MaxRetries = 4;

        /// <summary>Milliseconds: the first wait, doubled for each try after it.</summary>
        const long FirstRetryMs = 3000;

        /// <summary>Cells waiting at most; a new one past it is not asked again.</summary>
        const int MaxRetrying = 16384;

        /// <summary>Waiting cells asked in one tick: each may search thousands of cells. A long queue (many players' water) is
        /// asked faster, its 1/<see cref="RetryTicks"/> a tick: a cell that waits too long is dropped.</summary>
        const int MinRetriesPerTick = 32, MaxRetriesPerTick = 128, RetryTicks = 8;

        /// <summary>Milliseconds after its first refusal that a cell, waiting or out of tries, is dropped.</summary>
        const int RetryForgetMs = 120000;

        /// <summary>A source appeared at <paramref name="pos"/>: the cells beside and above it that ran out of tries may be
        /// asked again, as the water they wait for is still coming (a reach filling on a slow server, HY-0031).</summary>
        internal static void Progress(BlockPos pos)
        {
            if (spent.Count == 0) return;
            spent.Remove((pos.dimension, pos.X, pos.Y + 1, pos.Z));
            foreach (var f in BlockFacing.HORIZONTALS) spent.Remove((pos.dimension, pos.X + f.Normali.X, pos.Y, pos.Z + f.Normali.Z));
        }

        static void AskAgainLater(BlockPos pos, long now)
        {
            var key = (pos.dimension, pos.X, pos.Y, pos.Z);
            // one question waits at a time: more refusals before it is asked are the same one
            if (retries.TryGetValue(key, out var r) ? r.at != long.MaxValue : spent.ContainsKey(key) || retries.Count >= MaxRetrying) return;
            // the pool lays water there itself, and a wide lake's cells would take every place (HY-0048)
            if (H2DamPools.FillsNext(pos)) return;
            retries[key] = (now + (FirstRetryMs << r.tries), r.tries + 1, r.tries == 0 ? now : r.born);
        }

        public static void Retry(IWorldAccessor world)
        {
            if (retries.Count == 0 && spent.Count == 0) return;
            long now = Clock();
            List<(int, int, int, int)> due = null, old = null;
            foreach (var (key, r) in retries)
            {
                if (r.at <= now) (due ??= new()).Add(key);
                else if (now - r.born > RetryForgetMs) (old ??= new()).Add(key);
            }
            if (old != null) foreach (var key in old) retries.Remove(key);
            if (spent.Count > 0)
            {
                old?.Clear();
                foreach (var (key, born) in spent) if (now - born > RetryForgetMs) (old ??= new()).Add(key);
                if (old != null) foreach (var key in old) spent.Remove(key);
            }
            if (due == null) return;
            int ask = System.Math.Clamp(due.Count / RetryTicks, MinRetriesPerTick, MaxRetriesPerTick);
            if (due.Count > ask)
            {
                due.Sort((a, b) => retries[a].at.CompareTo(retries[b].at));
                due.RemoveRange(ask, due.Count - ask);
            }
            var ba = world.BlockAccessor;
            foreach (var key in due)
            {
                var r = retries[key];
                if (r.tries < MaxRetries) retries[key] = (long.MaxValue, r.tries, r.born);
                else
                {
                    retries.Remove(key);
                    if (spent.Count >= MaxRetrying) spent.Clear();
                    spent[key] = r.born;
                }
                var p = new BlockPos(key.Item2, key.Item3, key.Item4, key.Item1);
                if (!Liquids.Loaded(ba, p)) continue;
                var f = Liquids.Fluid(ba, p);
                if (Liquids.Handles(f) && !Liquids.IsSource(f)) f.OnNeighbourBlockChange(world, p, p);
            }
        }

        /// <summary>A channel at the level of a large body carries its water to where it falls, though the space below its level
        /// is open (decision 0008). Every edge must be a lip of ground: water over water that runs out below stands no higher.
        /// A pond's channel stays flowing water (decision 0006). A channel may run on over deeper water of its own that is
        /// still filling, so water one lower is walked over first; where that fails (the last reach above a river, whose
        /// whole surface the walk ran out over), it is asked again with that water as an edge like any lower ground. Water below
        /// the level then feeds nothing: a pond joined below to the lower lake would count the lake as its own.</summary>
        static bool FedChannel(BlockReader r, BlockPos pos, Block b, long now, int gen) =>
            FedChannel(r, pos, b, now, gen, false, out bool metLowerWater)
            || (metLowerWater && r.GroundBelow(pos) && FedChannel(r, pos, b, now, gen, true, out _));

        /// <param name="metLowerWater">The answer may depend on <paramref name="lowerWaterIsEdge"/>: the walk came over lower water,
        /// or ended at the supply. Without it a second walk would be the first one again.</param>
        static bool FedChannel(BlockReader r, BlockPos pos, Block b, long now, int gen, bool lowerWaterIsEdge, out bool metLowerWater)
        {
            metLowerWater = false;
            channelTooWide = false;
            var seen = channelSeen ??= new CellSet();
            var queue = channelQueue ??= new Queue<(int x, int y, int z, bool ground)>();
            // its own lists: it runs inside Held's search
            var seeds = channelSeeds ??= new List<(int x, int y, int z)>();
            var traces = channelTraces ??= new List<(int x, int y, int z)>();
            seen.Clear();
            queue.Clear();
            seeds.Clear();
            traces.Clear();
            seen.Add(pos.X, pos.Y, pos.Z);
            queue.Enqueue((pos.X, pos.Y, pos.Z, true));
            var p = Pos(ref channelP, pos.dimension);
            var n = Pos(ref channelN, pos.dimension);
            int edges = 0;
            var lips = channelLips ??= new List<(int x, int y, int z)>();
            lips.Clear();
            bool first = true;
            while (queue.Count > 0)
            {
                var (x, y, z, fromGround) = queue.Dequeue();
                p.Set(x, y, z);
                n.Set(p).Down();
                var ground = r.Solid(n, out var under);
                var ps = r.Solid(p); // read once for its faces
                bool onGround = Liquids.Tight(ground, BlockFacing.UP, n) || Liquids.Tight(ps, BlockFacing.DOWN, p);
                bool resting = onGround, overWater = Liquids.IsSource(under) && Liquids.Same(under, b);
                if (overWater && !onGround) metLowerWater = true;
                if (overWater && (onGround || !lowerWaterIsEdge))
                {
                    if (seeds.Count < MaxSeeds) seeds.Add((n.X, n.Y, n.Z));
                    resting = true;
                }
                // a guard: every caller of Held asks only about a cell on the ground or on a source of its liquid
                if (first && !resting) return false;
                first = false;
                n.Set(p).Add(BlockFacing.UP);
                if (traces.Count < MaxTraces && r.Passes(ps, p, n, BlockFacing.UP, out var above))
                {
                    if (Liquids.Same(above, b) && !Liquids.IsSource(above)) traces.Add((n.X, n.Y, n.Z));
                }
                if (!resting)
                {
                    // the layer below may still be filling (as behind a new dam), so the cell is asked again
                    if (!fromGround) { AskAgainLater(pos, now); return false; }
                    if (++edges > MaxChannelEdges) return false;
                    lips.Add((x, y, z));
                    continue;
                }
                foreach (var face in H)
                {
                    n.Set(p).Add(face);
                    if (seen.Contains(n.X, n.Y, n.Z) || !r.Passes(ps, p, n, face, out var f)) continue;
                    if (Liquids.IsSource(f))
                    {
                        if (Liquids.Same(f, b) && seeds.Count < MaxSeeds) seeds.Add((n.X, n.Y, n.Z));
                        continue;
                    }
                    if (seen.Count >= MaxChannel) { channelTooWide = !lowerWaterIsEdge; return false; }
                    seen.Add(n.X, n.Y, n.Z);
                    queue.Enqueue((n.X, n.Y, n.Z, onGround));
                }
            }
            metLowerWater = true;
            if (seeds.Count + traces.Count == 0 || !Supplied(r, b, pos.dimension, seeds, traces, lowerWaterIsEdge ? pos.Y : 0, UnlimitedBody)) { AskAgainLater(pos, now); return false; }
            // an edge is not held itself: over lower water a source would stand out past the lip
            var held = channelHeld ??= new CellSet();
            held.Clear();
            foreach (var c in seen) if (!lips.Contains(c)) held.Add(c);
            RememberHeld(held, pos.dimension, b, now + HeldMemoMs, gen);
            HydrologyStats.FedChannel++;
            return true;
        }

        /// <summary>Decision 0006. Sources stay endless, as in vanilla, so this bounds what one opening floods; it does not
        /// balance volumes. 0 turns it off.</summary>
        public static int SupplyFactor = HydrologyConfig.Defaults.SupplyFactor;

        const int MaxSeeds = 1024;

        /// <summary>Flowing cells a search starts its traces from: above its own space, then beside the sources it counts. Each
        /// filled reach of a stepped channel brings some twenty of its own (the thin water running out over it), so the limit
        /// is on the flowing cells followed in all; 16 traces stopped a lake's supply at the fourth step (HY-0031).</summary>
        const int MaxTraces = 16, MaxFeeds = 1024, MaxTracedCells = 4096;

        [System.ThreadStatic] static List<(int x, int y, int z)> heldSeeds, heldTraces, supplyTraces;

        [System.ThreadStatic] static Queue<(int x, int y, int z)> traceQueue;

        [System.ThreadStatic] static CellSet traceSeen, bodySeen;

        [System.ThreadStatic] static HashSet<(int, int)> bodyColumns;

        [System.ThreadStatic] static Queue<(int x, int y, int z)> bodyQueue;

        /// <summary>A reach below a drop is fed by the lake its channel comes from, not the few sources under the fall, so the
        /// count follows the flowing water upstream when the sources joined directly are too few.</summary>
        static bool Supplied(BlockReader r, Block b, int dim, List<(int x, int y, int z)> seeds, List<(int x, int y, int z)> traces, int floor, int need)
        {
            var seen = bodySeen ??= new CellSet();
            var columns = bodyColumns ??= new HashSet<(int, int)>();
            var queue = bodyQueue ??= new Queue<(int x, int y, int z)>();
            var feeds = supplyTraces ??= new List<(int x, int y, int z)>();
            var traced = traceSeen ??= new CellSet();
            seen.Clear();
            columns.Clear();
            queue.Clear();
            feeds.Clear();
            traced.Clear();
            bool river = EarthRiverQuery.Active && dim == 0;
            foreach (var c in seeds) if (c.y >= floor && seen.Add(c)) queue.Enqueue(c);
            foreach (var c in traces) feeds.Add(c);
            var p = Pos(ref supplyP, dim);
            var n = Pos(ref supplyN, dim);
            int nextFeed = 0;
            while (true)
            {
                while (queue.Count > 0)
                {
                    if (seen.Count >= need) return true;
                    var (x, y, z) = queue.Dequeue();
                    p.Set(x, y, z);
                    if (river && columns.Add((x, z)) && EarthRiverQuery.River(p)) return true;
                    var ps = r.Solid(p); // read once for the six faces
                    foreach (var face in BlockFacing.ALLFACES)
                    {
                        n.Set(p).Add(face);
                        if (n.Y < floor || seen.Contains(n.X, n.Y, n.Z) || !r.Passes(ps, p, n, face, out var f)) continue;
                        if (!Liquids.Same(f, b)) continue;
                        if (!Liquids.IsSource(f))
                        {
                            if (face != BlockFacing.DOWN && feeds.Count < MaxFeeds && !traced.Contains(n.X, n.Y, n.Z)) feeds.Add((n.X, n.Y, n.Z));
                            continue;
                        }
                        seen.Add(n.X, n.Y, n.Z);
                        queue.Enqueue((n.X, n.Y, n.Z));
                    }
                }
                if (seen.Count >= need) return true;
                if (nextFeed >= feeds.Count || traced.Count >= MaxTracedCells) return false;
                var start = feeds[nextFeed++];
                TraceUp(r, b, dim, start, floor, seen, queue, traced);
            }
        }

        /// <summary>At its height or above only: water does not run uphill.</summary>
        static void TraceUp(BlockReader r, Block b, int dim, (int x, int y, int z) start, int floor,
            CellSet seen, Queue<(int x, int y, int z)> queue, CellSet traced)
        {
            if (!traced.Add(start)) return;
            var q = traceQueue ??= new Queue<(int x, int y, int z)>();
            q.Clear();
            q.Enqueue(start);
            var p = Pos(ref traceP, dim);
            var n = Pos(ref traceN, dim);
            while (q.Count > 0)
            {
                var (x, y, z) = q.Dequeue();
                p.Set(x, y, z);
                var ps = r.Solid(p);
                foreach (var face in BlockFacing.ALLFACES)
                {
                    if (face == BlockFacing.DOWN) continue;
                    n.Set(p).Add(face);
                    var key = (n.X, n.Y, n.Z);
                    if (n.Y < start.y || seen.Contains(key) || traced.Contains(key) || !r.Passes(ps, p, n, face, out var f)) continue;
                    if (!Liquids.Same(f, b)) continue;
                    if (Liquids.IsSource(f))
                    {
                        if (n.Y >= floor) { seen.Add(key); queue.Enqueue(key); }
                        continue;
                    }
                    if (traced.Count >= MaxTracedCells) continue;
                    traced.Add(key);
                    q.Enqueue(key);
                }
            }
        }

        internal static void ResetWorld() { System.Threading.Interlocked.Increment(ref heldGeneration); retries.Clear(); spent.Clear(); liveSearches.Clear(); linked.Clear(); }

        /// <summary>The box a set of cells spans, grown from a first cell.</summary>
        internal static (int x0, int y0, int z0, int x1, int y1, int z1) BoxAt(int x, int y, int z) => (x, y, z, x, y, z);

        internal static void Grow(ref (int x0, int y0, int z0, int x1, int y1, int z1) b, int x, int y, int z)
        {
            if (x < b.x0) b.x0 = x; if (x > b.x1) b.x1 = x;
            if (y < b.y0) b.y0 = y; if (y > b.y1) b.y1 = y;
            if (z < b.z0) b.z0 = z; if (z > b.z1) b.z1 = z;
        }

        /// <summary>The remembered answers in the box and <paramref name="margin"/> blocks round it.</summary>
        internal static void ForgetHeldNear(int dim, (int x0, int y0, int z0, int x1, int y1, int z1) b, int margin) =>
            ForgetHeldNear(dim, b.x0 - margin, b.y0 - margin, b.z0 - margin, b.x1 + margin, b.y1 + margin, b.z1 + margin);

        static readonly List<(int, int, int, int)> forgetDrop = new();

        /// <summary>Only the box: forgetting every answer would change fills elsewhere that still run on remembered answers.</summary>
        public static void ForgetHeldNear(int dim, int x0, int y0, int z0, int x1, int y1, int z1)
        {
            // a small box is looked up cell by cell: the answers remembered may be many players' water
            long volume = (x1 - x0 + 1L) * (y1 - y0 + 1L) * (z1 - z0 + 1L);
            if (volume * 2 < heldMemo.Count + unheldMemo.Count)
            {
                for (int md = dim * 2; md <= dim * 2 + 1; md++)
                    for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
                    {
                        heldMemo.Remove((md, x, y, z));
                        unheldMemo.Remove((md, x, y, z));
                    }
                return;
            }
            bool In((int, int, int, int) key) => key.Item1 >> 1 == dim && key.Item2 >= x0 && key.Item2 <= x1 && key.Item3 >= y0 && key.Item3 <= y1
                && key.Item4 >= z0 && key.Item4 <= z1;
            var drop = forgetDrop;
            drop.Clear();
            foreach (var key in heldMemo.Keys) if (In(key)) drop.Add(key);
            foreach (var key in drop) heldMemo.Remove(key);
            drop.Clear();
            foreach (var key in unheldMemo.Keys) if (In(key)) drop.Add(key);
            foreach (var key in drop) unheldMemo.Remove(key);
            drop.Clear();
        }
    }
}
