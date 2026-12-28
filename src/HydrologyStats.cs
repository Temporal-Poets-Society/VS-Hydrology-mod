namespace Hydrology
{
    /// <summary>Counters since the world started, for <c>/hydrology stats</c> and the server tests. Main thread only, but
    /// for <see cref="PackCommitsRefused"/> (chunk threads too, counted with Interlocked).</summary>
    public static class HydrologyStats
    {
        /// <summary>Zeroes every counter: a world started in the same process (singleplayer) counts from 0.</summary>
        public static void Reset()
        {
            foreach (var f in typeof(HydrologyStats).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
                if (f.FieldType == typeof(long)) f.SetValue(null, 0L);
#if DEBUG
            Hot.Clear();
#endif
        }

        /// <summary>Ticks are Stopwatch ticks.</summary>
        public static long Updates, Ticks;

        const double StatsMsPerSecond = 1000.0;
        public static long DrainsRefused, RemovalsRefused;
        public static long Filled;
        public static long FilledVessels;
        public static long VesselsRefused;
        public static long FilledPockets;
        public static long Unheld;
        public static long Unsupplied;
        public static long FedChannel;
        public static long DamsWoken;
        public static long DamLayers, DamSources, DamBlocksWashed, StreamCells, StreamSources;
        public static long EdgeWakes;
        public static long DrainSourcesRefused;
        public static long Released, ReleasedCells, ReleaseAbsorbed, ReleaseKept;
        public static long VesselsInRiverRefused, RapidSourcesByQuery, FlowLabelsKept, WheelsRaised;
        public static long QueryWaits, LabelsKeptWaiting;
        public static long PackCommitsRefused;
        public static long Refilled;
        public static long SourcesDrained, Labelled, Relaxed;
#if DEBUG
        /// <summary>Debug builds: updates per cell ("x,y,z"), for the server tests' list of the busiest cells.</summary>
        public static readonly System.Collections.Generic.Dictionary<string, int> Hot = new();
        public const int MaxHot = 65536;
#endif
        public static long MadeFalling;
        public static long RapidSources, RapidSourcesReverted, MadeRapid, MadeOrdinary;

        /// <summary>The counts kept elsewhere come as arguments, so the counters depend on no rule.</summary>
        public static string Summary(int drainsRunning, int poolsFilling, long queryReads, long queryCacheHits) =>
            $"since the world started: updates {Updates} ({Ticks * StatsMsPerSecond / System.Diagnostics.Stopwatch.Frequency:0.0} ms), filled {Filled} ({FilledVessels} on water, {VesselsRefused} refused as too shallow, {VesselsInRiverRefused} refused in river water, {FilledPockets} in pockets, {Unheld} refused as not held, {Unsupplied} as too little water, {FedChannel} channels fed by large water), ponds let out {Released} ({ReleasedCells} sources, {ReleaseAbsorbed} into large water; {ReleaseKept} kept their water; {drainsRunning} draining), reaches woken by placed blocks {DamsWoken}, dammed river pools {DamLayers} layers ({DamSources} sources, {poolsFilling} filling), dam blocks washed out {DamBlocksWashed}, streams round dams {StreamCells} cells ({StreamSources} sources into hollows), edge wakes {EdgeWakes}, sources refused in drains {DrainSourcesRefused}, made falling {MadeFalling}, " +
            $"rapid edges {RapidSources} (reverted {RapidSourcesReverted}), cells made rapid {MadeRapid} / ordinary {MadeOrdinary}, " +
            $"drains refused {DrainsRefused}, same-level removals refused {RemovalsRefused}, refilled {Refilled}, " +
            $"unsupported sources drained {SourcesDrained}, labelled falling {Labelled}, relaxed {Relaxed}; " +
            $"river query reads {queryReads} (+{queryCacheHits} cached), rapids-reach sources {RapidSourcesByQuery}, river flow labels {FlowLabelsKept}, wheel readings raised {WheelsRaised}, updates waiting for Earth {QueryWaits} (labels kept {LabelsKeptWaiting}); stale chunk packs refused {PackCommitsRefused}";
    }
}
