using System;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace Hydrology.Engine
{
    /// <summary>
    /// Not a water rule: a workaround for an engine bug that loses block edits (VintageStory-Issues#10177;
    /// docs/upstream/chunk-pack-commit-lost-edits.md). The server packs an idle chunk on its compression thread and commits
    /// the packed copy later, checking only that the chunk has been idle; a write between the two is lost when the commit
    /// comes late. The patch counts each chunk's writes (MarkModified and ChunkDirty), notes the count and time in
    /// <c>Pack</c> under the chunk's pack lock, and at <c>TryCommitPackAndFree</c> drops the copy if the count moved or the
    /// chunk was used since a second before the pack began; the chunk is packed again at a later scan.
    ///
    /// Not covered (as in vanilla): a write by another thread under way while the main thread commits, and worldgen writing
    /// into a loaded chunk without marking it. "auto" is a version cap rather than detecting the game's fix, which its code
    /// shape cannot show reliably; the patch is harmless beside a fixed engine.
    /// </summary>
    public static class EngineChunkPackFix
    {
        public const string IssueUrl = "https://github.com/anegostudios/VintageStory-Issues/issues/10177";
        /// <summary>A read or write this long before the pack began still drops its copy (writes happen outside the lock).</summary>
        public const int MarginMs = 1000;
        /// <summary>"auto" applies the fix through this game version (major.minor): the last one on which the bug is seen
        /// (1.23.0-pre.5's commit still checks idle time only; G2 tested it on pre.3).</summary>
        public const string AutoThrough = "1.23";

        static AccessTools.FieldRef<object, object> lockRef;
        static AccessTools.FieldRef<object, long> lastReadOrWriteRef;
        static AccessTools.FieldRef<object, byte[]> blocksTmp, lightTmp, lightSatTmp, fluidsTmp;

        sealed class Stamp
        {
            public long Writes;
            public long PackWrites;
            public long PackTick;
            public bool Packed;
        }
        static readonly ConditionalWeakTable<object, Stamp> stamps = new();

        const string Feature = "the chunk pack fix (VintageStory-Issues#10177)";

        public static void Apply(Harmony harmony, ICoreServerAPI api, string mode, ILogger log)
        {
            mode = (mode ?? "auto").Trim().ToLowerInvariant();
            if (mode is "false" or "no" or "0" or "disabled") mode = "off";
            else if (mode is "true" or "yes" or "1" or "enabled") mode = "on";
            else if (mode is not ("off" or "on" or "auto"))
            {
                log.Warning("Hydrology: config ChunkPackFix \"{0}\" is none of \"auto\", \"on\" or \"off\"; using \"auto\"", mode);
                mode = "auto";
            }
            if (mode == "off") { log.Notification("Hydrology: chunk pack fix off (config ChunkPackFix)"); return; }
            Breaker.Reset(log);
            try
            {
                string running = GamePatches.RunningGameVersion();
                if (mode == "auto" && !AutoApplies(running))
                {
                    log.Notification("Hydrology: chunk pack fix not applied on game {0} (\"auto\" applies up to {1}.x); set ChunkPackFix to \"on\" if {2} is still open",
                        running, AutoThrough, IssueUrl);
                    return;
                }
                var t = GamePatches.TypeByName(log, Feature, "Vintagestory.Common.WorldChunk");
                if (t == null) return;
                var lockR = GamePatches.Field<object>(log, Feature, t, "packUnpackLock");
                var lastR = lockR == null ? null : GamePatches.Field<long>(log, Feature, t, "lastReadOrWrite");
                var blocksR = lastR == null ? null : GamePatches.Field<byte[]>(log, Feature, t, "blocksCompressedTmp");
                var lightR = blocksR == null ? null : GamePatches.Field<byte[]>(log, Feature, t, "lightCompressedTmp");
                var lightSatR = lightR == null ? null : GamePatches.Field<byte[]>(log, Feature, t, "lightSatCompressedTmp");
                var fluidsR = lightSatR == null ? null : GamePatches.Field<byte[]>(log, Feature, t, "fluidsCompressedTmp");
                if (fluidsR == null) return;
                // bound before the patches: the compression thread may enter them at once
                lockRef = lockR; lastReadOrWriteRef = lastR;
                blocksTmp = blocksR; lightTmp = lightR; lightSatTmp = lightSatR; fluidsTmp = fluidsR;
                var me = typeof(EngineChunkPackFix);
                // writes the ChunkDirty event does not report (exchanges, lighting); without it the fix still counts
                // ChunkDirty and checks vanilla's lastReadOrWrite
                GamePatches.Apply(harmony, log, "the chunk pack fix's count of MarkModified writes",
                    GamePatches.On(t, "MarkModified", Type.EmptyTypes, typeof(void), me, postfix: nameof(MarkModifiedPostfix)));
                if (!GamePatches.Apply(harmony, log, Feature,
                        GamePatches.On(t, "Pack", Type.EmptyTypes, typeof(void), me, prefix: nameof(PackPrefix), finalizer: nameof(PackFinalizer)),
                        GamePatches.On(t, "TryCommitPackAndFree", new[] { typeof(int) }, typeof(bool), me, prefix: nameof(CommitPrefix), finalizer: nameof(CommitFinalizer))))
                    return;
                api.Event.ChunkDirty += (coord, chunk, reason) =>
                {
                    if (chunk == null || Breaker.Off) return;
                    try { Interlocked.Increment(ref stamps.GetValue(chunk, _ => new Stamp()).Writes); }
                    catch (Exception e) { Breaker.Fault(e); }
                };
                log.Notification("Hydrology: chunk pack fix applied on game {0} ({1}): a packed chunk copy is dropped if the chunk changed or was used after packing began",
                    running, IssueUrl);
            }
            catch (Exception e)
            {
                log.Warning("Hydrology: chunk pack fix not applied: {0}", e.Message);
            }
        }

        /// <summary>Whether "auto" applies the fix on this game version ("1.23.0-pre.3" and the like).</summary>
        public static bool AutoApplies(string gameVersion)
        {
            var cap = Version.Parse(AutoThrough);
            return Version.TryParse((gameVersion ?? "").Split('-')[0], out var v) && (v.Major, v.Minor).CompareTo((cap.Major, cap.Minor)) <= 0;
        }

        // an error in these hooks (main, compression or save thread) leaves vanilla's pack and commit as they are; the
        // finalizers still release the lock
        static readonly GamePatches.Breaker Breaker = new(Feature);

        static void MarkModifiedPostfix(object __instance)
        {
            if (Breaker.Off) return;
            try { Interlocked.Increment(ref stamps.GetValue(__instance, _ => new Stamp()).Writes); }
            catch (Exception e) { Breaker.Fault(e); }
        }

        // holds the chunk's pack lock through the pack, so the note belongs to the copy this pack makes
        static void PackPrefix(object __instance, out bool __state)
        {
            __state = false;
            if (Breaker.Off) return;
            try
            {
                var gate = lockRef(__instance);
                if (gate == null) return;
                Monitor.Enter(gate, ref __state);
                var s = stamps.GetValue(__instance, _ => new Stamp());
                s.PackWrites = Interlocked.Read(ref s.Writes);
                s.PackTick = Environment.TickCount64;
                s.Packed = true;
            }
            catch (Exception e) { Breaker.Fault(e); }
        }

        static Exception PackFinalizer(object __instance, bool __state, Exception __exception)
        {
            if (__state) Monitor.Exit(lockRef(__instance));
            return __exception;
        }

        // main thread, chunk database thread, and in singleplayer the client's chunks too
        static bool CommitPrefix(object __instance, ref bool __result, out bool __state)
        {
            __state = false;
            if (Breaker.Off) return true;
            try { return Commit(__instance, ref __result, ref __state); }
            catch (Exception e) { Breaker.Fault(e); return true; }
        }

        static bool Commit(object __instance, ref bool __result, ref bool __state)
        {
            var gate = lockRef(__instance);
            if (gate == null) return true;
            Monitor.Enter(gate, ref __state);
            if (blocksTmp(__instance) == null || !stamps.TryGetValue(__instance, out var s) || !s.Packed) return true;
            bool written = Interlocked.Read(ref s.Writes) != s.PackWrites;
            // the game stores Environment.TickCount (1.22) or TickCount64 (1.23) in this long; their low 32 bits agree, so the
            // int difference is right on both, also across TickCount's wrap
            bool used = unchecked((int)(lastReadOrWriteRef(__instance) - s.PackTick)) > -MarginMs;
            if (!written && !used) return true;
            blocksTmp(__instance) = null;
            lightTmp(__instance) = null;
            lightSatTmp(__instance) = null;
            fluidsTmp(__instance) = null;
            s.Packed = false;
            Interlocked.Increment(ref HydrologyStats.PackCommitsRefused);
            __result = false;
            return false;
        }

        static Exception CommitFinalizer(object __instance, bool __state, Exception __exception)
        {
            if (__state) Monitor.Exit(lockRef(__instance));
            return __exception;
        }
    }
}
