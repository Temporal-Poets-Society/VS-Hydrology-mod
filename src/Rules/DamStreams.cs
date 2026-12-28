using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>The way a blocked river takes round its dam (decision 0013): from the lowest place of the pool's banks down to a river, a
    /// lake or the sea, filling each hollow on the way to its rim. The stream's own cells are flowing water that these records
    /// hold in place (<see cref="Holds"/>), so without the record, or without this mod, they run dry like any water without a source.</summary>
    public static partial class DamStreams
    {
        public static bool Enabled = HydrologyConfig.Defaults.DamStreams;
        public static System.Action<string> Log;

        static readonly BlockFacing[] H = BlockFacing.HORIZONTALS;

        /// <summary>Blocked rivers kept; places of one stream; water one hollow may take.</summary>
        internal const int MaxStreams = 256, MaxNodes = 4096;
        internal static int MaxHollow = 262144;
        /// <summary>Columns all streams together look at in a tick.</summary>
        internal static int ColumnsPerTick = 8192;
        /// <summary>One stream in a tick: places it runs on, places that dry.</summary>
        const int RunPerTick = 4, DryPerTick = 16;
        /// <summary>What a block of water drawn or dried costs of <see cref="ColumnsPerTick"/>.</summary>
        const int WriteCost = 8;
        /// <summary>Sources a second a stream fills a hollow with, at least.</summary>
        const double MinRate = 4;
        const long RetryMs = 5000, LakeRetryMs = 60000, LookMs = 60000, PoolRetryMs = 30000, SettleMs = 5000, BreakingMs = 10000, FirstRerouteMs = 1000, LastRerouteMs = 120000, QuietMs = 600000;
        /// <summary>Blocks from a dam within which its river is looked at again when a block beside water goes, or another pool ends.</summary>
        const int Near = 256;
        /// <summary>Where the river goes on beyond a dam: this far to every side. The pool's height is read this near.</summary>
        const int BeyondDam = 12, BesideDam = 16;
        /// <summary>m³/s from which a stream is 3, and 5, blocks wide.</summary>
        const double Wide = 10, Widest = 100;
        const int FallLevel = 6;

        enum State { Search, Fill, Run, Rest }

        /// <summary>A column of the stream: water flowing on ground at y, falling above it up to top; over water only the fall. Margins:
        /// this many blocks to the left and right of its direction.</summary>
        struct Node { public int x, z, y, top, dir, left, right; public bool onWater; }

        sealed class Stream
        {
            public int dim, px, py, pz;
            /// <summary>Blocks on each side of the middle.</summary>
            public int margin;
            public double rate, credit;
            public State state = State.Rest;
            public long notBefore, askAt, lastReroute = -QuietMs, rerouteMs;
            /// <summary>When the last block near it was broken, not lower than its dam.</summary>
            public long brokenAt = -BreakingMs;
            /// <summary>Look at the dam again: does it still block the river, and where does the water leave the pool?</summary>
            public bool ask, blocked;
            public readonly List<Node> nodes = new();
            /// <summary>The nodes from this one on dry up.</summary>
            public int cut = int.MaxValue, dried;
            /// <summary>The stream's end, and where that will be once the way it now takes is drawn.</summary>
            public (int x, int y, int z) head, next;
            public bool headOnWater, nextOnWater, ownHollow;
            /// <summary>Where the water leaves the pool, and the pool's height then; askLevel: its height now.</summary>
            public (int x, int y, int z) outlet;
            public bool hasOutlet;
            /// <summary>The land its dammed reach lies in.</summary>
            public int x0, z0, x1, z1;
            /// <summary>The place in another stream that this one ends at.</summary>
            public (int x, int y, int z) join;
            public bool joins;
            /// <summary>The surface of the hollow being filled, beside its way out.</summary>
            public (int x, int y, int z) exit;
            public int level, askLevel;
            public readonly List<Node> way = new();
            public int wayNext;
            public readonly List<(int x, int z, int height)> hollow = new();
            public int hollowTop, fillY, fillNext, sources;
            /// <summary>Its sources when the pool was last asked for a way out.</summary>
            public int sourcesAsked;
            /// <summary>Its sources when the pool was last told to rise again.</summary>
            public int sourcesRaised;
            /// <summary>The pool found no way out while it rose near the dam only.</summary>
            public bool closedIn;
            /// <summary>The layer the pool rises over the flat land near the dam, once: the shallow lake; 0: none yet.</summary>
            public int flatLayer;
            /// <summary>The river's column just above the dam: the shallow lake grows from the river on that side only.</summary>
            public (int x, int z) above;
            public bool flat, shut, waitLogged, stayLogged;
            /// <summary>The level the pool was last asked to lay up to its outlet (HY-0052), and how far from the dam it did; 0: not.</summary>
            public int lakeLayer, lakeReach;
            /// <summary>The level laid near the dam only has no way out there: the next layers rise near the dam too.</summary>
            public bool nearOn;
            /// <summary>The pool is to lay <see cref="lakeLayer"/>, and the stream starts after it; the pool was asked for it (not since a load).</summary>
            public bool lakeWanted, lakeAsked;
            /// <summary>The land looked at for a level that was too open to lay, and when it was asked for; dug: a block went there since.</summary>
            public (int x0, int z0, int x1, int z1)? refused;
            public long lakeAskedAt = -LakeRetryMs;
            /// <summary>When its dam's own block is looked at next: gone without a break, it is asked about all the same.</summary>
            public long lookAt;
            public bool dug;
            /// <summary>The pool's search waited for land: once it loads, the pool plans again over it.</summary>
            public bool waitedLand;
            public (int x, int z) waitedAt;
            /// <summary>It came back to its own dammed river once: its searches leave that out.</summary>
            public bool cameBack;
            /// <summary>Why the stream ends where it does; null: it runs on once its way is drawn.</summary>
            public string end;
        }

        static readonly List<Stream> streams = new();
        static readonly Dictionary<(int dim, int x, int y, int z), (Stream s, int node)> cells = new();
        static readonly WaySearch search = new();
        static Stream searching, putOff;
        static bool searchingPool, capLogged, instant;
        static readonly List<(int x, int z, int height, int entry, bool water)> found = new();

        internal static int Count => streams.Count;
        internal static int Cells => cells.Count;
        public static int Running { get { int n = 0; foreach (var s in streams) if (Busy(s)) n++; return n; } }

        /// <summary>The offline cases: a stream's last place is one of these.</summary>
        internal static bool EndsIn(System.Predicate<BlockPos> place)
            => streams.Exists(s => s.nodes.Count > 0 && place(new BlockPos(s.nodes[^1].x, s.nodes[^1].y, s.nodes[^1].z, s.dim)));

        /// <summary>The offline cases: a stream's first place is one of these; a stream waits for its level.</summary>
        internal static bool StartsIn(System.Predicate<BlockPos> place)
            => streams.Exists(s => s.nodes.Count > 0 && place(new BlockPos(s.nodes[0].x, s.nodes[0].y, s.nodes[0].z, s.dim)));
        internal static bool RunsFrom(int level) => streams.Exists(s => s.nodes.Count > 0 && s.level == level);
        internal static bool WaitsForLevel => streams.Exists(s => s.lakeWanted);

        /// <summary>The stream of the dam here is at work, and not only on questions about the dam while nobody is there: the land loaded for it is
        /// needed.</summary>
        internal static bool NeedsLand(IBlockAccessor ba, int dim, int x, int y, int z) => streams.Exists(s => s.dim == dim && Busy(s)
            && System.Math.Abs(s.px - x) <= H2DamPools.SameDam && System.Math.Abs(s.py - y) <= H2DamPools.SameDam && System.Math.Abs(s.pz - z) <= H2DamPools.SameDam
            && (s.cut < s.nodes.Count || !(s.ask || s.lakeWanted) || Liquids.Loaded(ba, new BlockPos(s.px, s.py, s.pz, dim))));

        static bool Busy(Stream s) => s.ask || s.lakeWanted || s.cut < s.nodes.Count || s.state != State.Rest;

        public static void ResetWorld() { streams.Clear(); cells.Clear(); Release(); putOff = null; capLogged = false; }

        static void Release() { search.Done(); searching = null; }

        /// <summary>A liquid update in a stream's cell: its water stays as it is. The update says that something beside it changed, so the
        /// stream is checked there.</summary>
        public static bool Holds(IWorldAccessor world, BlockPos pos)
        {
            if (cells.Count == 0 || !cells.TryGetValue((pos.dimension, pos.X, pos.Y, pos.Z), out var at)) return false;
            var f = Liquids.Fluid(world.BlockAccessor, pos);
            if (!Liquids.IsFresh(f) || Liquids.IsSource(f)) return false;
            Check(world, at.s, at.node);
            return true;
        }

        /// <summary>Dams within <see cref="H2DamPools.SameDam"/> of each other are one pool (<c>H2DamPools.Near</c>), so one stream.</summary>
        internal static bool ClosedIn(int dim, int x, int y, int z) => streams.Exists(s => s.closedIn && s.dim == dim
            && System.Math.Abs(s.px - x) <= H2DamPools.SameDam && System.Math.Abs(s.py - y) <= H2DamPools.SameDam && System.Math.Abs(s.pz - z) <= H2DamPools.SameDam);

        /// <summary>A blocked river within <paramref name="reach"/> of here is still being looked at.</summary>
        internal static bool Looking(int dim, int x, int z, int reach) => streams.Exists(s => s.dim == dim && (s.ask || s.lakeWanted || s.state == State.Search)
            && System.Math.Abs(s.px - x) <= reach && System.Math.Abs(s.pz - z) <= reach);

        internal static bool RisesNear(int dim, int x, int y, int z) => streams.Exists(s => s.nearOn && !s.closedIn && s.dim == dim && (s.px, s.py, s.pz) == (x, y, z));

        /// <summary>The layer a pool fills over the flat land within <see cref="WaySearch.FlatReach"/> of its dam; 0: none.</summary>
        internal static int FlatLayer(int dim, int x, int y, int z, out (int x, int z) above)
        {
            var s = streams.Find(s => s.flatLayer > 0 && s.dim == dim
                && System.Math.Abs(s.px - x) <= H2DamPools.SameDam && System.Math.Abs(s.py - y) <= H2DamPools.SameDam && System.Math.Abs(s.pz - z) <= H2DamPools.SameDam);
            above = s?.above ?? default;
            return s?.flatLayer ?? 0;
        }

        /// <summary>The level a stream on this river waits for; 0: none.</summary>
        internal static int LakeLayer(int dim, HashSet<(int x, int z)> river, out (int x, int z) above, out (int x, int y, int z) at, out bool near)
        {
            var s = streams.Find(s => s.lakeWanted && s.dim == dim && river.Contains(s.above));
            above = s?.above ?? default;
            at = s == null ? default : (s.px, s.py, s.pz);
            near = s?.lakeReach > 0;
            return s?.lakeLayer ?? 0;
        }

        /// <summary>The pool lays that level, this far from its dam.</summary>
        internal static void LakeLaid(int dim, (int x, int y, int z) at, int reach)
        {
            var s = LakeStream(dim, at);
            if (s != null) s.lakeReach = reach;
        }

        /// <summary>The level is too open to lay, over the land in this box.</summary>
        internal static void LakeRefused(int dim, (int x, int y, int z) at, int x0, int z0, int x1, int z1)
        {
            var s = LakeStream(dim, at);
            if (s != null) s.refused = (x0, z0, x1, z1);
        }

        static Stream LakeStream(int dim, (int x, int y, int z) at) => streams.Find(s => s.lakeWanted && s.dim == dim && (s.px, s.py, s.pz) == at);

        /// <summary>A pool has risen as far as it does.</summary>
        internal static void Blocked(IWorldAccessor world, int dim, int x, int y, int z, double rate, double discharge)
        {
            if (!Enabled) return;
            var own = streams.Find(s => s.dim == dim && s.px == x && s.py == y && s.pz == z);
            if (own != null) LakeAgain(own);
            AskNear(dim, x, z, world.ElapsedMilliseconds);
            if (own != null) return;
            if (streams.Count >= MaxStreams)
            {
                if (!capLogged) { capLogged = true; Log?.Invoke($"Hydrology: {MaxStreams} blocked rivers have a stream already; the one at {x},{y},{z} gets none"); }
                return;
            }
            streams.Add(new Stream
            {
                dim = dim, px = x, py = y, pz = z, rate = System.Math.Max(MinRate, rate), margin = discharge >= Widest ? 2 : discharge >= Wide ? 1 : 0,
                blocked = true, ask = true, askAt = world.ElapsedMilliseconds, x0 = x, x1 = x, z0 = z, z1 = z
            });
        }

        /// <summary>A block is gone: beside water near a dam or its pool, the river may be open again or have a lower way out.</summary>
        public static void Broken(IWorldAccessor world, BlockPos pos)
        {
            if (!streams.Exists(s => IsNear(s, pos.dimension, pos.X, pos.Z))) return;
            // the wall's blocks above the water count too
            foreach (var s in streams) if (pos.Y >= s.py && IsNear(s, pos.dimension, pos.X, pos.Z)) s.brokenAt = world.ElapsedMilliseconds;
            var n = new BlockPos(pos.dimension);
            foreach (var face in BlockFacing.ALLFACES)
                if (Standing(world.BlockAccessor, n.Set(pos).Add(face)))
                {
                    foreach (var s in streams)
                    {
                        if (s.dim == pos.dimension && InLake(s, pos.X, pos.Z)) s.dug = true;
                        // it may be the dam: a level not begun yet is asked for again once the water has settled
                        if (s.lakeWanted && IsNear(s, pos.dimension, pos.X, pos.Z) && !H2DamPools.LakeBegun(s.dim, s.px, s.py, s.pz)) { s.lakeWanted = false; s.lakeLayer = 0; }
                    }
                    AskNear(pos.dimension, pos.X, pos.Z, world.ElapsedMilliseconds + SettleMs);
                    return;
                }
        }

        /// <summary>In or beside the land the level was looked for over (not known after a load: near the dam).</summary>
        static bool InLake(Stream s, int x, int z)
        {
            var (x0, z0, x1, z1) = s.refused ?? (s.px - BesideDam, s.pz - BesideDam, s.px + BesideDam, s.pz + BesideDam);
            return x >= x0 - 1 && x <= x1 + 1 && z >= z0 - 1 && z <= z1 + 1;
        }

        /// <summary>Its dam or land changed: a level that was too open to lay may have an outlet now.</summary>
        static void LakeAgain(Stream s) { if (!s.lakeWanted && s.lakeLayer > s.askLevel) s.lakeLayer = 0; }

        static bool IsNear(Stream s, int dim, int x, int z) => s.dim == dim && x >= s.x0 - Near && x <= s.x1 + Near && z >= s.z0 - Near && z <= s.z1 + Near;

        /// <summary>Land the water of this dam waited for has loaded: its search goes on at once.</summary>
        internal static void LandLoaded(IWorldAccessor world, int dim, int x, int y, int z)
        {
            long now = world.ElapsedMilliseconds;
            foreach (var s in streams)
                if (s.dim == dim && (s.px, s.py, s.pz) == (x, y, z)) (s.askAt, s.notBefore) = (System.Math.Min(s.askAt, now), System.Math.Min(s.notBefore, now));
        }

        static void AskNear(int dim, int x, int z, long when)
        {
            foreach (var s in streams)
            {
                if (!IsNear(s, dim, x, z)) continue;
                if (!s.ask || when < s.askAt) s.askAt = when;
                s.ask = true;
                if (searching == s) Release();
            }
        }

        internal static bool On(IWorldAccessor world)
            => Enabled && (EarthRiverQuery.Active ? H2Filling.VesselsActive(world) : world.Config?.GetAsBool(H2Filling.FloodingKey, true) ?? true);

        public static void Tick(IWorldAccessor world, float dt)
        {
            if (streams.Count == 0) return;
            bool earth = EarthRiverQuery.Active, on = On(world);
            // without Earth's answers nothing can be asked: the streams stay as they stand
            if (on && !earth) return;
            int budget = ColumnsPerTick;
            var all = streams.ToArray();
            // a search under way goes on first, then the stream the last tick had no more time for
            int first = System.Math.Max(0, System.Array.IndexOf(all, searching ?? putOff));
            putOff = null;
            for (int i = 0; i < all.Length; i++)
            {
                var s = all[(first + i) % all.Length];
                if (!on) { s.ask = s.blocked = s.lakeWanted = false; s.state = State.Rest; DryFrom(s, 0); }
                // someone digs: a level too open to lay is looked at again once a minute at most
                if (s.dug && !s.lakeWanted && (instant || world.ElapsedMilliseconds >= s.lakeAskedAt + LakeRetryMs))
                {
                    s.dug = false;
                    if (s.blocked && s.lakeLayer > s.askLevel) { LakeAgain(s); if (!s.ask) { s.ask = true; s.askAt = world.ElapsedMilliseconds; } }
                }
                if (s.blocked && !s.ask && world.ElapsedMilliseconds >= s.lookAt)
                {
                    s.lookAt = world.ElapsedMilliseconds + LookMs;
                    var dam = new BlockPos(s.px, s.py, s.pz, s.dim);
                    if (Liquids.Loaded(world.BlockAccessor, dam) && !Walled(world.BlockAccessor, dam)) { s.ask = true; s.askAt = world.ElapsedMilliseconds; }
                }
                if (!Busy(s)) { if (!s.blocked && s.nodes.Count == 0) Forget(s); continue; }
                if (budget <= 0) { putOff ??= s; break; }
                try { Step(world, s, dt, ref budget); }
                catch { Forget(s); throw; }
            }
        }

        static void Forget(Stream s)
        {
            streams.Remove(s);
            foreach (var node in s.nodes) foreach (var c in CellsOf(node)) Let(s, c, 0);
            if (searching == s) Release();
        }

        /// <summary>The offline cases: every stream to its end, without the server's time.</summary>
        internal static void RunAll(IWorldAccessor world, int rounds = 100000)
        {
            instant = true;
            try
            {
                for (int i = 0; i < rounds && Running > 0; i++)
                {
                    if (streams.Exists(s => s.lakeWanted)) { H2DamPools.Tick(world, 0); H2DamPools.RunAll(world); }
                    H2DamPools.NewTick();
                    Tick(world, 1000);
                }
                Tick(world, 1000);
            }
            finally { instant = false; }
        }

        static void Step(IWorldAccessor world, Stream s, float dt, ref int budget)
        {
            long now = world.ElapsedMilliseconds;
            if (s.cut < s.nodes.Count) { Dry(world, s, ref budget); return; }
            if (s.lakeWanted)
            {
                if (!s.lakeAsked && H2DamPools.Fill) { s.lakeAsked = true; H2DamPools.Again(world, s.dim, s.px, s.py, s.pz); return; }
                if (H2DamPools.Fills(s.dim, s.px, s.py, s.pz)) return;
                s.lakeWanted = false;
                s.ask = true;
                s.askAt = now;
            }
            if (s.ask)
            {
                if (instant || now >= s.askAt) Ask(world, s, now, ref budget);
                return;
            }
            if (!instant && now < s.notBefore) return;
            switch (s.state)
            {
                case State.Search: GoOn(world, s, now, ref budget); break;
                case State.Fill: Fill(world, s, dt, ref budget); break;
                case State.Run: Run(world, s, ref budget); break;
            }
        }

        // ---- the dam ----

        static readonly List<(int x, int z)> pool = new();
        static readonly CellSet marked = new(), side = new();

        enum Dam { Blocks, Open, Wait }

        /// <summary>Why <see cref="Upstream"/> last said Open.</summary>
        static string open;

        static void Ask(IWorldAccessor world, Stream s, long now, ref int budget)
        {
            if (searching != null && searching != s) { putOff ??= s; return; }
            var ba = world.BlockAccessor;
            if (searching == null || !searchingPool)
            {
                var dam = Upstream(world.BlockAccessor, s);
                budget -= marked.Count;
                if (dam == Dam.Wait) { s.askAt = now + RetryMs; Release(); return; }
                if (dam == Dam.Open)
                {
                    if (s.nodes.Count > 0) Log?.Invoke($"Hydrology: the dam at {s.px},{s.py},{s.pz} no longer blocks its river: the stream round it runs dry");
                    else if (s.blocked) Log?.Invoke($"Hydrology: the dam at {s.px},{s.py},{s.pz} does not close its river ({open}): no stream");
                    if (s.nodes.Count == 0 && s.blocked) DamNews.Say(DamNews.Kind.Open, s.dim, s.px, s.pz, now);
                    s.ask = s.blocked = s.hasOutlet = s.closedIn = s.nearOn = false;
                    s.flatLayer = s.lakeLayer = s.lakeReach = 0;
                    s.state = State.Rest;
                    DryFrom(s, 0);
                    Release();
                    return;
                }
                // the wall is being taken down: no new way until that stops
                if (now < s.brokenAt + BreakingMs && !instant) { s.askAt = s.brokenAt + BreakingMs; Release(); return; }
                // its shallow lake stands: the water spreads over the flat land past it, and goes nowhere else
                if (s.flatLayer > 0 && s.askLevel >= s.flatLayer)
                {
                    s.ask = false;
                    Release();
                    if (!s.stayLogged) { s.stayLogged = true; Log?.Invoke($"Hydrology: the river blocked at {s.px},{s.py},{s.pz} finds no way round its dam: it {s.end}"); }
                    return;
                }
                searching = s;
                searchingPool = true;
                search.FromPool(s.dim, pool, s.askLevel, ba, s.px, s.pz, s.lakeLayer == s.askLevel ? s.lakeReach : 0);
            }
            var end = search.Run(ba, ref budget);
            if (end == WaySearch.Found.More) return;
            if (end is WaySearch.Found.Unloaded or WaySearch.Found.CannotAsk)
            {
                if (end == WaySearch.Found.Unloaded)
                {
                    // the land it waited for has loaded, and the search waits farther on
                    if (s.waitedLand && Liquids.Loaded(ba, new BlockPos(s.waitedAt.x, s.py, s.waitedAt.z, s.dim))) H2DamPools.Again(world, s.dim, s.px, s.py, s.pz);
                    s.waitedLand = true;
                    s.waitedAt = search.Missing;
                    LandLoader.Ask(world, s.dim, s.px, s.py, s.pz, search.Missing.x, search.Missing.z);
                    if (LandLoader.Spent(s.dim, s.px, s.py, s.pz)) DamNews.Say(DamNews.Kind.Waits, s.dim, s.px, s.pz, now);
                }
                LogWait(s, end);
                s.askAt = now + PoolRetryMs;
                Release();
                return;
            }
            // a pool that stopped at land not loaded rises over it now (its layer may go on there)
            if (s.waitedLand) { s.waitedLand = false; H2DamPools.Again(world, s.dim, s.px, s.py, s.pz); }
            s.ask = false;
            search.Way(found);
            // the way out needs the water a layer higher: the pool covers that level first, and the stream starts from it
            if (end is WaySearch.Found.WayOut or WaySearch.Found.Drainage)
                if (H2DamPools.Fill && s.lakeLayer != s.askLevel + 1 && found.Exists(c => !c.water && c.height > s.askLevel))
                {
                    s.lakeLayer = s.askLevel + 1;
                    s.lakeReach = 0;
                    s.lakeWanted = true;
                    s.lakeAsked = false;
                    s.lakeAskedAt = now;
                    Release();
                    return;
                }
            var last = found.Count > 0 ? found[^1] : default;
            var outlet = (last.x, last.height, last.z);
            if (!s.hasOutlet || s.outlet != outlet || s.level != s.askLevel)
            {
                s.level = s.askLevel;
                s.outlet = outlet;
                s.hasOutlet = found.Count > 0;
                s.sourcesAsked = s.sources;
                DryFrom(s, 0);
                TakeWay(s, end);
                if (end is WaySearch.Found.WayOut or WaySearch.Found.Drainage) DamNews.Say(DamNews.Kind.Leaves, s.dim, s.px, s.pz, now);
                if (end == WaySearch.Found.Flat) DamNews.Say(DamNews.Kind.Spread, s.dim, s.px, s.pz, now);
            }
            Release();
        }

        /// <summary>The river on the dam's upstream side into <see cref="pool"/>, and its height. Open: the river passes the dam, or there is
        /// none.</summary>
        static Dam Upstream(IBlockAccessor ba, Stream s)
        {
            var p = new BlockPos(s.dim);
            var n = new BlockPos(s.dim);
            marked.Clear(); side.Clear(); pool.Clear();
            for (int dx = -GlobalConstants.ChunkSize; dx <= GlobalConstants.ChunkSize; dx += GlobalConstants.ChunkSize)
                for (int dz = -GlobalConstants.ChunkSize; dz <= GlobalConstants.ChunkSize; dz += GlobalConstants.ChunkSize)
                    if (!Liquids.Loaded(ba, p.Set(s.px + dx, s.py, s.pz + dz))) return Dam.Wait;
            var river = HeldRiver(ba, s, false, out int top, out int flow, out var up);
            if (river != Dam.Blocks) river = Through(ba, s, river, ref top, ref flow, ref up);
            if (river != Dam.Blocks) return river;
            s.above = up;
            bool runsOn = Beyond(s, flow, 1, out var down);
            side.Add(up.x, 0, up.z);
            int height = top;
            s.x0 = s.x1 = s.px;
            s.z0 = s.z1 = s.pz;
            for (int i = 0; i < side.Count; i++)
            {
                var (x, _, z) = side[i];
                pool.Add((x, z));
                s.x0 = System.Math.Min(s.x0, x); s.x1 = System.Math.Max(s.x1, x);
                s.z0 = System.Math.Min(s.z0, z); s.z1 = System.Math.Max(s.z1, z);
                if (System.Math.Abs(x - s.px) <= BesideDam && System.Math.Abs(z - s.pz) <= BesideDam)
                    for (int y = height + 1; Standing(ba, p.Set(x, y, z)); y++) height = y;
                foreach (var face in H)
                {
                    p.Set(x, top, z);
                    n.Set(p).Add(face);
                    if (marked.Contains(n.X, 0, n.Z) && !side.Contains(n.X, 0, n.Z) && Standing(ba, n) && Liquids.Passes(ba, p, n, face)) side.Add(n.X, 0, n.Z);
                }
            }
            if (runsOn && side.Contains(down.x, 0, down.z) && !InHole(ba, s, down, top, flow)) { open = $"flow {flow}, water passes from {up.x},{up.z} to {down.x},{down.z}"; return Dam.Open; }
            // a tunnel under the river's surface opens it as well
            for (int y = top; y >= System.Math.Max(1, top - DamMarks.DamDepth); y--) if (Gap(ba, s, y, top, flow)) { open = "its wall has a gap the river fills again"; return Dam.Open; }
            if (PondDrains.DrainingIn(s.dim, pool)) return Dam.Wait;
            s.askLevel = height;
            return Dam.Blocks;
        }

        /// <summary>The river beside the dam's block into <see cref="marked"/>, and its column just upstream.</summary>
        static Dam HeldRiver(IBlockAccessor ba, Stream s, bool look, out int top, out int flow, out (int x, int z) up)
        {
            marked.Clear();
            up = default;
            var river = DamMarks.RiverAt(ba, new BlockPos(s.px, s.py, s.pz, s.dim), look, out top, out var cols, out flow);
            if (river == DamMarks.Mark.CannotAsk) return Dam.Wait;
            if (river == DamMarks.Mark.NoRiver) { open = "no river beside it"; return Dam.Open; }
            foreach (var (x, z) in cols) marked.Add(x, 0, z);
            if (Beyond(s, flow, -1, out up)) return Dam.Blocks;
            open = $"flow {flow}, {marked.Count} columns, none upstream";
            return Dam.Open;
        }

        /// <summary>The columns of the wall, or of the gap in it, looked through.</summary>
        static readonly CellSet wall = new(), tried = new();
        /// <summary>For each column of the gap, the held river's column it was reached from.</summary>
        static readonly List<(int x, int z)> entries = new();

        /// <summary>A dam whose block here does not touch the held river (the far face of a thick wall, or a block on the bank it was begun
        /// from): through the wall, at the height of that block and then lower, to the nearest block at the held river, which is the stream's
        /// dam from then on. Each water beside the wall is asked once.</summary>
        static Dam Through(IBlockAccessor ba, Stream s, Dam was, ref int top, ref int flow, ref (int x, int z) up)
        {
            if (was == Dam.Wait) return was;
            string why = open;
            var (px, pz) = (s.px, s.pz);
            var p = new BlockPos(s.dim);
            int low = System.Math.Max(1, s.py - DamMarks.DamDepth);
            tried.Clear();
            tried.UnionWith(marked);
            for (int y = s.py; y >= low && Walled(ba, p.Set(px, y, pz)); y--)
            {
                wall.Clear();
                wall.Add(px, 0, pz);
                for (int i = 0; i < wall.Count; i++)
                {
                    var (x, _, z) = wall[i];
                    foreach (var face in H)
                    {
                        int nx = x + face.Normali.X, nz = z + face.Normali.Z;
                        if (System.Math.Abs(nx - px) > H2DamPools.SameDam || System.Math.Abs(nz - pz) > H2DamPools.SameDam || wall.Contains(nx, 0, nz)) continue;
                        if (Walled(ba, p.Set(nx, y, nz))) { wall.Add(nx, 0, nz); continue; }
                        if (!Standing(ba, p) || !tried.Add(nx, 0, nz)) continue;
                        (s.px, s.pz) = (x, z);
                        was = HeldRiver(ba, s, true, out top, out flow, out up);
                        if (was == Dam.Blocks && !streams.Exists(o => o != s && o.dim == s.dim && o.px == s.px && o.py == s.py && o.pz == s.pz)) return was;
                        (s.px, s.pz) = (px, pz);
                        if (was == Dam.Wait) return was;
                        tried.UnionWith(marked);
                    }
                }
            }
            open = why;
            return Dam.Open;
        }

        /// <summary>A waiting dam whose block touches no river, as inside a thick wall: the block of its wall at the held river, where its
        /// stream stands or would stand. False: none, or it is that block.</summary>
        internal static bool AtRiver(IBlockAccessor ba, int dim, int y, ref int x, ref int z)
        {
            var (px, pz) = (x, z);
            var s = streams.Find(o => o.dim == dim && (o.px != px || o.pz != pz) && System.Math.Abs(o.px - px) <= H2DamPools.SameDam
                && System.Math.Abs(o.py - y) <= H2DamPools.SameDam && System.Math.Abs(o.pz - pz) <= H2DamPools.SameDam);
            if (s == null)
            {
                s = new Stream { dim = dim, px = x, py = y, pz = z };
                int top = 0, flow = 0;
                (int x, int z) up = default;
                marked.Clear();
                if (Through(ba, s, Dam.Open, ref top, ref flow, ref up) != Dam.Blocks) return false;
            }
            (x, z) = (s.px, s.pz);
            return x != px || z != pz;
        }

        /// <summary>Farther along the flow than a wall is thick (a diagonal flow counts both ways).</summary>
        static bool Past(int dx, int dz, int fx, int fz)
        {
            int along = dx * fx + dz * fz;
            return along > 0 && along * along > H2DamPools.SameDam * H2DamPools.SameDam * (fx * fx + fz * fz);
        }

        /// <summary>The farthest water downstream stands in a hole that does not go through the wall.</summary>
        static bool InHole(IBlockAccessor ba, Stream s, (int x, int z) down, int top, int flow)
        {
            var (fx, fz) = Along(flow);
            return !Past(down.x - s.px, down.z - s.pz, fx, fz) && Walled(ba, new BlockPos(down.x + fx, top, down.z + fz, s.dim));
        }

        /// <summary>The held river (<see cref="side"/>) goes on downstream through a gap in its dam, at its own height and over its own columns,
        /// farther than a wall is thick: anywhere along the wall, however wide the river. The gap's cells may be air or flowing water still:
        /// the river fills them again, unless a stream takes them first.</summary>
        static bool Gap(IBlockAccessor ba, Stream s, int at, int top, int flow)
        {
            if (flow < 0) return false;
            var (fx, fz) = Along(flow);
            var p = new BlockPos(s.dim);
            wall.Clear(); entries.Clear();
            void Look(int x, int z, (int x, int z) entry)
            {
                foreach (var face in H)
                {
                    int nx = x + face.Normali.X, nz = z + face.Normali.Z;
                    if ((nx - entry.x) * fx + (nz - entry.z) * fz < 0 || side.Contains(nx, 0, nz) || wall.Contains(nx, 0, nz)) continue;
                    if (!EarthRiverQuery.RiverColumn(p.Set(nx, at, nz)) || Walled(ba, p)) continue;
                    wall.Add(nx, 0, nz);
                    entries.Add(entry);
                }
            }
            foreach (var (x, _, z) in side)
            {
                int dx = x - s.px, dz = z - s.pz;
                // the river's bed under its surface leads into no tunnel
                bool down = true;
                for (int y = at; y < top && down; y++) down = !Walled(ba, p.Set(x, y, z));
                if (!down) continue;
                // beside the wall, which may stand somewhat aslant to the flow
                if (System.Math.Abs(dx * fx + dz * fz) <= BeyondDam + System.Math.Abs(dx * fz - dz * fx) / 2) Look(x, z, (x, z));
            }
            for (int i = 0; i < wall.Count; i++)
            {
                var (x, _, z) = wall[i];
                if (Past(x - entries[i].x, z - entries[i].z, fx, fz)) return true;
                Look(x, z, entries[i]);
            }
            return false;
        }

        static bool Walled(IBlockAccessor ba, BlockPos p) => !Standing(ba, p) && !Liquids.Floods(Liquids.Solid(ba, p), p);

        static bool Standing(IBlockAccessor ba, BlockPos p)
        {
            var f = Liquids.Fluid(ba, p);
            return Liquids.Handles(f) && Liquids.IsSource(f);
        }

        static (int x, int z) Along(int flow) => (flow is >= 1 and <= 3 ? 1 : flow is >= 5 and <= 7 ? -1 : 0, flow is >= 3 and <= 5 ? 1 : flow is 7 or <= 1 ? -1 : 0);

        /// <summary>The river's column farthest along its flow from the dam (way 1: downstream, -1: upstream), and nearest to the line
        /// through the dam: at a bend that line alone may run into a bank.</summary>
        static bool Beyond(Stream s, int flow, int way, out (int x, int z) at)
        {
            at = default;
            if (flow < 0) return false;
            var (fx, fz) = Along(flow);
            (fx, fz) = (fx * way, fz * way);
            int best = 0;
            for (int dx = -BeyondDam; dx <= BeyondDam; dx++)
                for (int dz = -BeyondDam; dz <= BeyondDam; dz++)
                {
                    int along = dx * fx + dz * fz, score = along * 4 * BeyondDam - System.Math.Abs(dx * fz - dz * fx);
                    if (along <= 0 || score <= best || !marked.Contains(s.px + dx, 0, s.pz + dz)) continue;
                    best = score;
                    at = (s.px + dx, s.pz + dz);
                }
            return best > 0;
        }

        // ---- the way on ----

        static void GoOn(IWorldAccessor world, Stream s, long now, ref int budget)
        {
            if (searching != null && searching != s) { putOff ??= s; return; }
            if (searching == null || searchingPool)
            {
                searching = s;
                searchingPool = false;
                pool.Clear();
                if (s.cameBack && !OwnReach(world, s, now, ref budget)) return;
                search.FromStream(s.dim, s.head.x, s.head.y, s.head.z, s.headOnWater, s.ownHollow, s.level, pool);
            }
            var end = search.Run(world.BlockAccessor, ref budget);
            if (end == WaySearch.Found.More) return;
            if (end is WaySearch.Found.Unloaded or WaySearch.Found.CannotAsk)
            {
                if (end == WaySearch.Found.Unloaded) LandLoader.Ask(world, s.dim, s.px, s.py, s.pz, search.Missing.x, search.Missing.z);
                LogWait(s, end); s.notBefore = now + RetryMs; Release(); return;
            }
            search.Way(found);
            if (end == WaySearch.Found.Drainage && !s.cameBack)
            {
                if (!OwnReach(world, s, now, ref budget)) return;
                if (search.EndsInOwn(pool, ref budget)) { s.cameBack = true; Release(); return; }
            }
            TakeWay(s, end);
            Release();
        }

        /// <summary>The stream's dammed reach into <see cref="pool"/> and <see cref="side"/>. False: not now, or the dam is open.</summary>
        static bool OwnReach(IWorldAccessor world, Stream s, long now, ref int budget)
        {
            int level = s.askLevel;
            var dam = Upstream(world.BlockAccessor, s);
            s.askLevel = level;
            budget -= marked.Count;
            if (dam == Dam.Blocks) return true;
            if (dam == Dam.Wait) s.notBefore = now + RetryMs;
            else { s.ask = true; s.askAt = now; }
            Release();
            return false;
        }

        static void LogWait(Stream s, WaySearch.Found why)
        {
            if (s.waitLogged) return;
            s.waitLogged = true;
            Log?.Invoke($"Hydrology: the stream round the dam at {s.px},{s.py},{s.pz} waits after {s.nodes.Count} blocks, {s.sources} sources: " +
                $"{(why == WaySearch.Found.Unloaded ? "unloaded land" : "Earth cannot answer yet")} at {search.Missing.x},{search.Missing.z}");
        }

        /// <summary>The search's answer becomes the stream's next stretch: a hollow to fill, then the places to run over.</summary>
        static void TakeWay(Stream s, WaySearch.Found end)
        {
            s.end = end switch
            {
                WaySearch.Found.WayOut => null,
                WaySearch.Found.Drainage => "joins other water",
                WaySearch.Found.TooBig => "ends in a hollow too wide to fill",
                WaySearch.Found.Flat => "stands as a shallow lake on the flat land",
                _ => "ends where the land is closed",
            };
            s.shut = end == WaySearch.Found.Shut;
            s.flat = end == WaySearch.Found.Flat;
            bool runs = end is WaySearch.Found.WayOut or WaySearch.Found.Drainage;
            search.Hollow(s.hollow);
            s.hollowTop = search.Level - 1;
            long water = 0;
            for (int y = s.hollow.Count > 0 ? s.hollow[0].height : search.Level, under = 0; y < search.Level; y++)
            {
                while (under < s.hollow.Count && s.hollow[under].height <= y) under++;
                if ((water += under) <= MaxHollow) continue;
                s.hollowTop = y - 1;
                s.end = "ends in a hollow too deep to fill";
                runs = s.shut = false;
                break;
            }
            s.way.Clear();
            s.wayNext = 0;
            for (int i = 1; runs && i < found.Count; i++)
            {
                var c = found[i];
                bool last = i == found.Count - 1, onWater = c.water || (last && end == WaySearch.Found.Drainage);
                // the others lie under the filled hollow; a pool fills none: its stream crosses the land between its level and the outlet
                if ((!last && c.height < search.Level && s.hollow.Count > 0) || (onWater && c.entry <= c.height)) continue;
                if (s.way.Count == 0) s.exit = (found[i - 1].x, search.Level, found[i - 1].z);
                int dx = c.x - found[i - 1].x, dz = c.z - found[i - 1].z;
                s.way.Add(new Node
                {
                    x = c.x, z = c.z, y = c.height, top = System.Math.Max(c.entry, c.height), onWater = onWater,
                    dir = System.Array.FindIndex(H, f => f.Normali.X == dx && f.Normali.Z == dz)
                });
            }
            if (found.Count > 0) { s.next = (found[^1].x, found[^1].height, found[^1].z); s.nextOnWater = found[^1].water; }
            s.fillY = s.hollow.Count > 0 ? s.hollow[0].height : 0;
            s.fillNext = 0;
            s.credit = 0;
            s.joins = false;
            if (s.way.Count == 0 && s.hollow.Count > 0) s.exit = (s.hollow[0].x, s.hollowTop + 1, s.hollow[0].z);
            s.ownHollow |= s.hollow.Count > 0;
            s.state = s.hollow.Count > 0 ? State.Fill : State.Run;
        }

        static void Fill(IWorldAccessor world, Stream s, float dt, ref int budget)
        {
            var ba = world.BlockAccessor;
            var p = new BlockPos(s.dim);
            s.credit = instant ? MaxHollow : System.Math.Min(s.credit + s.rate * dt, 2 * s.rate);
            while (budget > 0)
            {
                budget--;
                if (s.fillY > s.hollowTop)
                {
                    s.hollow.Clear();
                    s.state = State.Run;
                    s.head = s.exit;
                    s.headOnWater = true;
                    return;
                }
                if (s.fillNext >= s.hollow.Count || s.hollow[s.fillNext].height > s.fillY) { s.fillY++; s.fillNext = 0; continue; }
                var (x, z, floor) = s.hollow[s.fillNext];
                // nothing over a roof in the hollow
                if (s.fillY > floor && !Standing(ba, p.Set(x, s.fillY - 1, z))) { s.fillNext++; continue; }
                p.Set(x, s.fillY, z);
                if (!Liquids.Loaded(ba, p)) { LandLoader.AskAgain(world, s.dim, s.px, s.py, s.pz, x, z); return; }
                if (!PondDrains.Draining(p) && Liquids.CanFlood(ba, p))
                {
                    if (!H2DamPools.SourcesLeft) putOff ??= s;
                    if (s.credit < 1 || !H2DamPools.SourcesLeft) return;
                    s.credit--;
                    s.sources++;
                    budget -= WriteCost;
                    H2DamPools.CountSource();
                    HydrologyStats.StreamSources++;
                    Liquids.SetAndWake(world, p, Liquids.WaterSource.Id);
                }
                s.fillNext++;
            }
        }
    }
}
