using System;
using System.Collections.Generic;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace Hydrology
{
    /// <summary>Earth's river flow query (Earth decision 0027; the contract is in docs/design.md), bound by reflection so
    /// Hydrology runs without Earth. Slope: fall per block; discharge: m³/s; flow: 0..7 for n..nw, -1 none. Answers are
    /// geography, so each column is asked once and kept. Only dimension 0 has rivers.</summary>
    public static class EarthRiverQuery
    {
        delegate bool RiverAtFn(int x, int z, out bool rapids, out double slope, out double discharge);
        delegate bool RiverSpanFn(int x, int z, out int bed, out int waterTop);

        static RiverAtFn riverAt;
        static System.Func<int, int, int> riverFlowAt;
        static RiverSpanFn riverSpanAt;
        static ILogger log;
        /// <summary>Drops the rules' cached vessels answer; given by Bind and kept through Unbind, which the failure handler
        /// runs before it.</summary>
        static Action forgetVessels;
        static bool failureLogged;
        /// <summary>One more at every unbind: what the last world's Earth says after that is not written down.</summary>
        static volatile int binding;

        public static int Version { get; private set; }

        public static bool Active => riverAt != null;

        public static long Reads, CacheHits;

        // every caller is on the server's main thread; the locks only keep that from mattering
        struct Answer { public bool River, Rapids; public double Slope, Discharge; public sbyte Flow; public int Bed, WaterTop; }

        /// <summary>With Earth's span, flowing-water rules apply up to this many blocks above the surface (the ramp below a step
        /// lies one above it, water spilt over a step's edge one more), source rules only up to the surface.</summary>
        const int SpanAbove = 2;
        /// <summary>A key's x half: the high 32 bits.</summary>
        const int HalfBits = 32;
        // answers kept per chunk column: 2 KB a chunk and 40 bytes a river column, for a hundred players' water at most about
        // 20 MB; past a limit the least recently used quarter goes
        sealed class ChunkAnswers
        {
            /// <summary>32 x 32 columns (2^5 a side).</summary>
            public const int Bits = 5, Mask = (1 << Bits) - 1, Columns = 1 << (2 * Bits);
            /// <summary>A column's place: not asked yet, no river, or its answer's index in <see cref="rivers"/> + <see cref="FirstRiver"/>.</summary>
            public const ushort Unknown = 0, NoRiver = 1, FirstRiver = 2;
            public readonly ushort[] places = new ushort[Columns];
            public readonly System.Collections.Generic.List<Answer> rivers = new();
            public long key, used;

            /// <summary>A column's place in its chunk's answers.</summary>
            public static int Slot(int x, int z) => ((z & Mask) << Bits) | (x & Mask);
        }
        static readonly Dictionary<long, ChunkAnswers> cache = new(new ColumnKey());
        const int MaxChunks = 4096, MaxRivers = 1 << 18;
        static int riversKept;
        static ChunkAnswers lastChunk;
        static long useClock;
        /// <summary>Not asked again until the time kept (ms): each throw costs more than an update.</summary>
        static readonly Dictionary<long, long> failedUntil = new(new ColumnKey());
        const long FailedRetryMs = 5000;
        const int MaxFailed = 1 << 18;
        /// <summary>50 errors within a minute unbind the query (the rules run as without Earth).</summary>
        static readonly GamePatches.Breaker Failures = new("Earth's river query", () =>
        {
            log?.Error("Hydrology: Earth's river query keeps failing: it is unbound for this world, and the water rules run as without Earth");
            Unbind();
            // the cached vessels answer goes at once (two field writes, safe inside a liquid update): a world whose vessels came
            // from Earth's "with the river query" flag must not fill the sill-less river steps once the river guards are off
            forgetVessels?.Invoke();
            unboundPending = true;
        });

        static volatile bool unboundPending;

        public static bool TakeUnbound()
        {
            if (!unboundPending) return false;
            unboundPending = false;
            return true;
        }

        /// <summary>A column's or a chunk's key: x in the high 32 bits, z in the low ones as unsigned, so no two share one.</summary>
        static long Key(int x, int z) => ((long)x << HalfBits) ^ (uint)z;

        static long ChunkKey(int x, int z) => Key(x >> ChunkAnswers.Bits, z >> ChunkAnswers.Bits);

        static bool CacheGet(int x, int z, out Answer a)
        {
            long ck = ChunkKey(x, z);
            int i = ChunkAnswers.Slot(x, z);
            a = NoRiverAnswer;
            // neighbouring columns are asked one after the other
            var c = lastChunk;
            if (c == null || c.key != ck)
            {
                if (!cache.TryGetValue(ck, out c)) return false;
                lastChunk = c;
            }
            int place = c.places[i];
            if (place == ChunkAnswers.Unknown) return false;
            c.used = ++useClock;
            if (place != ChunkAnswers.NoRiver) a = c.rivers[place - ChunkAnswers.FirstRiver];
            return true;
        }

        static Answer NoRiverAnswer => new() { Flow = -1, Bed = NoSpan };

        /// <summary>At least a quarter of the chunks and of the river answers, so that it is rare whichever limit was met.</summary>
        static void EvictOldest()
        {
            var byUse = new List<ChunkAnswers>(cache.Values);
            byUse.Sort((x, y) => x.used.CompareTo(y.used));
            for (int i = 0; i < byUse.Count && (i <= byUse.Count / 4 || riversKept > MaxRivers / 4 * 3); i++)
            {
                cache.Remove(byUse[i].key);
                riversKept -= byUse[i].rivers.Count;
            }
            lastChunk = null;
        }

        static void CachePut(int x, int z, Answer a)
        {
            long ck = ChunkKey(x, z);
            int i = ChunkAnswers.Slot(x, z);
            if (riversKept >= MaxRivers) EvictOldest();
            if (!cache.TryGetValue(ck, out var c))
            {
                if (cache.Count >= MaxChunks) EvictOldest();
                cache[ck] = c = new ChunkAnswers { key = ck };
            }
            if (!a.River) c.places[i] = ChunkAnswers.NoRiver;
            else
            {
                c.places[i] = (ushort)(c.rivers.Count + ChunkAnswers.FirstRiver);
                c.rivers.Add(a);
                riversKept++;
            }
            c.used = ++useClock;
        }

        /// <summary>Hashed with a multiply: long's own hash (X ^ Z) gives one bucket to every column on a diagonal.</summary>
        sealed class ColumnKey : IEqualityComparer<long>
        {
            /// <summary>2^64 divided by the golden ratio (Fibonacci hashing); the hash is the product's high 32 bits.</summary>
            const long Multiplier = unchecked((long)0x9E3779B97F4A7C15);
            const int HighBits = 32;
            public bool Equals(long a, long b) => a == b;
            public int GetHashCode(long k) => (int)((ulong)(k * Multiplier) >> HighBits);
        }

        /// <summary>Called once the game runs, after every mod's SaveGameLoaded, so Earth has fixed the world's version. Never
        /// throws: an Earth whose interface does not match stays unbound. <paramref name="newestVersion"/>: the newest query
        /// version this Hydrology reads; <paramref name="forgetVessels"/> runs when repeated failures unbind the query.</summary>
        public static void Bind(ICoreServerAPI api, ILogger logger, int newestVersion, Action forgetVessels)
        {
            EarthRiverQuery.forgetVessels = forgetVessels;
            Unbind();
            log = logger;
            Failures.Reset(logger);
            unboundPending = false;
            try
            {
                var earth = api.ModLoader.GetModSystem("EarthMap.EarthMapSystem");
                if (earth == null) return;
                var t = earth.GetType();
                var versionProp = t.GetProperty("RiverQueryVersion", BindingFlags.Public | BindingFlags.Instance);
                var dbl = typeof(double).MakeByRefType();
                var method = t.GetMethod("RiverAt", BindingFlags.Public | BindingFlags.Instance, null,
                    new[] { typeof(int), typeof(int), typeof(bool).MakeByRefType(), dbl, dbl }, null);
                if (versionProp == null || versionProp.PropertyType != typeof(int) || method == null || method.ReturnType != typeof(bool))
                {
                    log.Notification("Hydrology: Earth offers no river query; its sills keep the steps");
                    return;
                }
                int version;
                try { version = (int)versionProp.GetValue(earth); }
                catch (Exception e) { log.Warning("Hydrology: Earth's river query version unreadable: {0}", e.Message); return; }
                if (version < 1)
                {
                    log.Notification("Hydrology: this world's river query version is {0}: the steps have sills, the query rules are off", version);
                    return;
                }
                var at = (RiverAtFn)Delegate.CreateDelegate(typeof(RiverAtFn), earth, method);
                var flow = t.GetMethod("RiverFlowAt", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(int), typeof(int) }, null);
                System.Func<int, int, int> flowAt = null;
                // the optional methods each in their own try: one that cannot be bound costs only itself
                if (version >= 2 && flow != null && flow.ReturnType == typeof(int))
                    try { flowAt = (System.Func<int, int, int>)Delegate.CreateDelegate(typeof(System.Func<int, int, int>), earth, flow); }
                    catch (Exception e) { log.Warning("Hydrology: Earth's RiverFlowAt could not be bound, rivers keep no flow labels: {0}", e.Message); }
                int read = flowAt != null ? version : Math.Min(version, 1);
                if (read > newestVersion)
                {
                    log.Warning("Hydrology: this world's river query is version {0}, made for a newer Hydrology; this one reads it as version {1}. Install the Hydrology the world was made with.",
                        read, newestVersion);
                    read = newestVersion;
                }
                var span = t.GetMethod("RiverSpanAt", BindingFlags.Public | BindingFlags.Instance, null,
                    new[] { typeof(int), typeof(int), typeof(int).MakeByRefType(), typeof(int).MakeByRefType() }, null);
                RiverSpanFn spanAt = null;
                if (span != null && span.ReturnType == typeof(bool))
                    try { spanAt = (RiverSpanFn)Delegate.CreateDelegate(typeof(RiverSpanFn), earth, span); }
                    catch (Exception e) { log.Warning("Hydrology: Earth's RiverSpanAt could not be bound, river rules hold at any height: {0}", e.Message); }
                riverAt = at;
                riverFlowAt = flowAt;
                riverSpanAt = spanAt;
                Version = read;
                log.Notification("Hydrology: Earth's river query version {0} bound{1}{2}", Version, riverFlowAt != null ? " (with the river's flow)" : "",
                    riverSpanAt != null ? " (with its span: river rules only in the river's own water)" : " (no span: river rules at any height in a river column)");
            }
            catch (Exception e)
            {
                Unbind();
                log.Warning("Hydrology: Earth's river query could not be bound, the query rules are off: {0}", e.Message);
            }
        }

        public static void Unbind()
        {
            riverAt = null;
            riverFlowAt = null;
            riverSpanAt = null;
            // after them: a reader takes the number first, so it cannot have this one with the old world's query
            binding++;
            Version = 0;
            failureLogged = false;
            notReadyLogged = maxWaitLogged = false;
            lock (cache) { cache.Clear(); lastChunk = null; riversKept = 0; failedUntil.Clear(); }
            lock (notReady) { notReady.Clear(); notReadySweepAt = NotReadySweepAt; }
            Reads = CacheHits = 0;
        }

        /// <summary>Earth throws this (found by type name) where its drawn answer is not ready yet; the water there waits
        /// rather than being taken for no river, at most <see cref="MaxWaitMs"/> per column.</summary>
        public const string NotReadyException = "RiverQueryNotReadyException";
        public const int RetryMs = 1000;
        public const long MaxWaitMs = 60000;
        // column key -> when Earth last and first said "not ready" (ms, real time)
        const long NotReadyMemoMs = RetryMs;
        /// <summary>A column silent this long has stopped waiting: marked again, its wait starts anew. Longer than the memo,
        /// because a waiting column is asked again only every <see cref="RetryMs"/>, later when the server lags.</summary>
        const long NotReadyForgetMs = 10 * RetryMs;
        /// <summary>Past this many columns the memo drops those it has forgotten: one pass over a few thousand entries is
        /// cheap, and a wait needs only the columns asked in the last seconds.</summary>
        const int NotReadySweepAt = 4096;
        static int notReadySweepAt = NotReadySweepAt;
        static readonly Dictionary<long, (long last, long first)> notReady = new(new ColumnKey());
        static bool notReadyLogged, maxWaitLogged;

        static bool IsNotReady(Exception e)
        {
            for (var x = e; x != null; x = x.InnerException)
                if (x.GetType().Name == NotReadyException) return true;
            return false;
        }

        /// <param name="asked">When Earth was asked: a slow call is part of the wait.</param>
        static void MarkNotReady(long key, long asked, int bound)
        {
            lock (notReady)
            {
                if (bound != binding) return;
                long now = Environment.TickCount64;
                if (notReady.Count >= notReadySweepAt)
                {
                    var forgotten = new List<long>();
                    foreach (var kv in notReady) if (now - kv.Value.last >= NotReadyForgetMs) forgotten.Add(kv.Key);
                    foreach (long k in forgotten) notReady.Remove(k);
                    // while many columns still wait, the next sweep waits for the memo to double: no pass on every mark
                    notReadySweepAt = Math.Max(NotReadySweepAt, 2 * notReady.Count);
                }
                notReady[key] = notReady.TryGetValue(key, out var n) && asked - n.last < NotReadyForgetMs ? (now, n.first) : (now, asked);
            }
            if (notReadyLogged) return;
            notReadyLogged = true;
            log?.Notification("Hydrology: Earth's river answer is not ready yet in some columns (a height tile still to come); the water there waits for it (logged once)");
        }

        public static bool NotReady(BlockPos pos)
        {
            if (riverAt == null || pos.dimension != 0) return false;
            long key = Key(pos.X, pos.Z);
            lock (notReady) return notReady.Count > 0 && notReady.TryGetValue(key, out var n) && Environment.TickCount64 - n.last < NotReadyMemoMs;
        }

        public static bool Defer(BlockPos pos)
        {
            if (riverAt == null || pos.dimension != 0) return false;
            ColumnAnswer(pos, out _);
            long key = Key(pos.X, pos.Z), now = Environment.TickCount64;
            lock (notReady)
            {
                if (notReady.Count == 0 || !notReady.TryGetValue(key, out var n) || now - n.last >= NotReadyMemoMs) return false;
                if (now - n.first <= MaxWaitMs) return true;
            }
            if (!maxWaitLogged)
            {
                maxWaitLogged = true;
                log?.Warning("Hydrology: Earth's river answer has not been ready for a minute in some columns; the water there updates without the river rules until Earth answers (logged once)");
            }
            return false;
        }

        public static bool At(BlockPos pos, out bool rapids, out double slope, out double discharge, out int flow, int above = SpanAbove)
        {
            rapids = false; slope = 0; discharge = 0; flow = -1;
            if (!ColumnAnswer(pos, out var a) || !a.River || !InSpan(a, pos.Y, above)) return false;
            rapids = a.Rapids; slope = a.Slope; discharge = a.Discharge; flow = a.Flow;
            return true;
        }

        /// <summary>As <see cref="At(BlockPos, out bool, out double, out double, out int, int)"/>, and whether Earth answered:
        /// not when the query is unbound, the column rests after a failure, or RiverAt or RiverSpanAt threw.</summary>
        public static bool At(BlockPos pos, out bool rapids, out double slope, out double discharge, out int flow, out bool answered, int above = SpanAbove)
        {
            rapids = false; slope = 0; discharge = 0; flow = -1;
            answered = Answered(pos, out var a);
            if (!answered || !a.River || !InSpan(a, pos.Y, above)) return false;
            rapids = a.Rapids; slope = a.Slope; discharge = a.Discharge; flow = a.Flow;
            return true;
        }

        static bool InSpan(in Answer a, int y, int above) => a.Bed == NoSpan || (y >= a.Bed && y <= a.WaterTop + above);

        /// <summary>Only dimension 0 has rivers: elsewhere a bound query's "no river" is an answer.</summary>
        static bool Answered(BlockPos pos, out Answer a)
        {
            if (pos.dimension != 0 && riverAt != null) { a = default; a.Flow = -1; a.Bed = NoSpan; return true; }
            return ColumnAnswer(pos, out a);
        }

        /// <summary>With Earth's span the wheel must reach the river's own water: one in an aqueduct over a big river must not
        /// take its power.</summary>
        public static bool AtColumn(BlockPos pos, int reach, out bool rapids, out double slope, out double discharge)
        {
            rapids = false; slope = 0; discharge = 0;
            if (!ColumnAnswer(pos, out var a) || !a.River) return false;
            if (a.Bed != NoSpan && (pos.Y + reach < a.Bed || pos.Y - reach > a.WaterTop + SpanAbove)) return false;
            rapids = a.Rapids; slope = a.Slope; discharge = a.Discharge;
            return true;
        }

        const int NoSpan = int.MinValue;

        /// <summary>False: no answer (unbound, not ready, or failed). A river without its span is no answer either: it would
        /// be river at any height (HY-0037).</summary>
        static bool ColumnAnswer(BlockPos pos, out Answer a)
        {
            a = default;
            int bound = binding;
            var f = riverAt;
            var flowAt = riverFlowAt;
            var spanAt = riverSpanAt;
            if (f == null || pos.dimension != 0) return false;
            long key = Key(pos.X, pos.Z);
            lock (cache)
            {
                if (CacheGet(pos.X, pos.Z, out a))
                {
                    CacheHits++;
                    return true;
                }
                if (failedUntil.Count > 0 && failedUntil.TryGetValue(key, out long until))
                {
                    if (Environment.TickCount64 < until) return false;
                    failedUntil.Remove(key);
                }
            }
            Reads++;
            long asked = Environment.TickCount64;
            try { a.River = f(pos.X, pos.Z, out a.Rapids, out a.Slope, out a.Discharge); }
            catch (Exception e) { return NoAnswer("RiverAt", e, key, asked, bound); }
            a.Flow = -1;
            a.Bed = NoSpan;
            bool keep = true;
            if (a.River)
            {
                // a failing flow is not kept, so it is asked again
                if (flowAt != null)
                    try { a.Flow = (sbyte)flowAt(pos.X, pos.Z); }
                    catch (Exception e) { if (!IsNotReady(e)) Failed("RiverFlowAt", e, bound); keep = false; }
                if (spanAt != null)
                    try
                    {
                        // a span whose bed lies over its surface (Earth draws about one chute column in 8 so) is no span
                        if (!spanAt(pos.X, pos.Z, out a.Bed, out a.WaterTop) || a.Bed > a.WaterTop) a.Bed = NoSpan;
                    }
                    catch (Exception e) { return NoAnswer("RiverSpanAt", e, key, asked, bound); }
            }
            else a = NoRiverAnswer;
            if (notReady.Count > 0) lock (notReady) if (bound == binding) notReady.Remove(key);
            if (!keep) return true;
            lock (cache) if (bound == binding) CachePut(pos.X, pos.Z, a);
            return true;
        }

        static bool NoAnswer(string call, Exception e, long key, long asked, int bound)
        {
            if (IsNotReady(e)) { MarkNotReady(key, asked, bound); return false; }
            lock (cache)
                if (bound == binding)
                {
                    if (failedUntil.Count >= MaxFailed) failedUntil.Clear();
                    failedUntil[key] = Environment.TickCount64 + FailedRetryMs;
                }
            Failed(call, e, bound);
            return false;
        }

        static void Failed(string call, Exception e, int bound)
        {
            if (bound != binding) return;
            Failures.Fault(e);
            if (failureLogged) return;
            failureLogged = true;
            log?.Warning("Hydrology: Earth's river query ({0}) failed (the error is logged above); a failing column rests 5 s, and 50 failures within a minute unbind the query", call);
        }

        public static bool River(BlockPos pos) => At(pos, out _, out _, out _, out _);

        /// <summary>Water a dam holds above the generated surface is ordinary water that drains when the dam opens.</summary>
        public static bool RiverWater(BlockPos pos) => At(pos, out _, out _, out _, out _, 0);

        public static bool RiverWater(BlockPos pos, out bool answered) => At(pos, out _, out _, out _, out _, out answered, 0);

        public static bool RiverColumn(BlockPos pos) => ColumnAnswer(pos, out var a) && a.River;

        public static bool RiverColumn(BlockPos pos, out bool answered) => (answered = Answered(pos, out var a)) && a.River;

        public static bool Rapids(BlockPos pos, bool source = false) =>
            At(pos, out bool rapids, out _, out _, out _, source ? 0 : SpanAbove) && rapids;

        /// <summary>From this query version every river column's flow is a label; before, only a rapid column's.</summary>
        const int AllFlowLabelsVersion = 3;

        public static int LabelledFlow(BlockPos pos) =>
            At(pos, out bool rapids, out _, out _, out int flow, 0) && (rapids || Version >= AllFlowLabelsVersion) ? flow : -1;
    }
}
