using System;
using System.Diagnostics;
using HarmonyLib;
using Hydrology.Engine;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hydrology.Rules
{
    /// <summary>H5: Hydrology keeps vanilla's <c>FiniteSpreadingLiquid</c> event model (a neighbour change schedules a delayed
    /// update of that cell) and hooks six of its methods (docs/design.md); still water is never ticked.</summary>
    public static class H5LiquidHooks
    {
        const string HarmonyId = "hydrology.liquids";
        static Harmony harmony;

        const string WaterRules = "Hydrology's water rules (H1-H4, H7)";
        const string LabelsFeature = "H7's fall label and H4's river flow labels";
        const string FeedFeature = "H7's side-feed rule";
        const string WakeFeature = "H7's wake on the fall label";
        static readonly Type[] LabelArgs = { typeof(IWorldAccessor), typeof(BlockPos), typeof(Block), typeof(int) };

        // a hook that keeps throwing switches off its feature only; the three refinements also stop when the water rules
        // stop, and their rule switches go off so the rest agrees with vanilla
        static readonly GamePatches.Breaker Water = new(WaterRules);
        static bool waterApplied;

        /// <summary>H2 release and retries rely on these rules (the guard on a draining pond's holes), so they stop with them.</summary>
        public static bool WaterRulesOn => waterApplied && !Water.Off;
        static readonly GamePatches.Breaker Labels = new(LabelsFeature, () => { H7Settling.FallLabel = false; H4Rapids.QueryFlowLabels = false; });
        // level relax counts feeders as the side-feed rule does; without that rule it would raise cells vanilla lowers (at
        // lake-ice edges), so it goes off with it
        static readonly GamePatches.Breaker Feed = new(FeedFeature, () => { H7Settling.NoSideFeedFromFalling = false; H7Settling.LevelRelax = false; });
        static readonly GamePatches.Breaker Wake = new(WakeFeature, () => H7Settling.WakeOnFallLabel = false);

        public static void Apply(ILogger log, Vintagestory.API.Server.ICoreServerAPI sapi = null, string chunkPackFix = "auto")
        {
            // a previous world whose Dispose never ran (the game skips it when a shutdown handler throws) left its patches
            if (harmony != null) Remove();
            harmony = new Harmony(HarmonyId);
            // each feature in its own try: a renamed or moved game class makes the method naming it fail to compile, which would
            // otherwise skip the features after it
            try { ApplyWaterRules(log); }
            catch (Exception e) { log.Error("Hydrology: its water rules could not be applied, water behaves as in vanilla in this world: {0}", e); }
            try { H8Wheels.Apply(harmony, log); }
            catch (Exception e) { log.Error("Hydrology: H8's wheels on rivers could not be applied: {0}", e); }
            if (sapi != null)
                try { EngineChunkPackFix.Apply(harmony, sapi, chunkPackFix, log); }
                catch (Exception e) { log.Error("Hydrology: the chunk pack fix could not be applied: {0}", e); }
        }

        static void ApplyWaterRules(ILogger log)
        {
            var t = typeof(BlockBehaviorFiniteSpreadingLiquid);
            var me = typeof(H5LiquidHooks);
            Water.Reset(log); Labels.Reset(log); Feed.Reset(log); Wake.Reset(log);
            waterApplied = false;
            // all or nothing: H2's and H4's sources survive only with H1's guards, and the update's prefix switches a rapid cell
            // to sheet spreading that its postfix switches back
            bool water = GamePatches.HasField(log, WaterRules, t, nameof(BlockBehaviorFiniteSpreadingLiquid.multiplySpread), typeof(bool), false)
                && GamePatches.HasField(log, WaterRules, t, nameof(BlockBehaviorFiniteSpreadingLiquid.ReplacableThreshold), typeof(int), true)
                && GamePatches.HasMethod(log, WaterRules, t, nameof(BlockBehaviorFiniteSpreadingLiquid.GetLiquidBlockId), LabelArgs, typeof(int))
                && GamePatches.Apply(harmony, log, WaterRules,
                    GamePatches.On(t, "TrySpreadDownwards", new[] { typeof(IWorldAccessor), typeof(Block), typeof(Block), typeof(BlockPos) }, typeof(bool),
                        me, prefix: nameof(TrySpreadDownwardsPrefix)),
                    GamePatches.On(t, "RemoveOtherLowerNeighbours", new[] { typeof(Block), typeof(BlockPos), typeof(BlockFacing), typeof(IWorldAccessor) }, typeof(void),
                        me, prefix: nameof(RemoveOtherLowerNeighboursPrefix)),
                    GamePatches.On(t, "OnDelayedWaterUpdateCheck", new[] { typeof(IWorldAccessor), typeof(BlockPos), typeof(float) }, typeof(void),
                        me, prefix: nameof(BeforeUpdate), postfix: nameof(AfterUpdate), finalizer: nameof(UpdateFinalizer)));
            if (!water)
            {
                log.Error("Hydrology: its water rules are not applied: water behaves as in vanilla in this world (see the warning above)");
                return;
            }
            waterApplied = true;
            if (!GamePatches.Apply(harmony, log, LabelsFeature,
                    GamePatches.On(t, "GetLiquidBlockId", LabelArgs, typeof(int), me, postfix: nameof(LabelPostfix))))
            {
                H7Settling.FallLabel = false;
                H4Rapids.QueryFlowLabels = false;
            }
            if (!GamePatches.Apply(harmony, log, FeedFeature,
                    GamePatches.On(t, "GetMaxNeighbourLiquidLevel", new[] { typeof(Block), typeof(IWorldAccessor), typeof(BlockPos), typeof(bool).MakeByRefType() }, typeof(int),
                        me, prefix: nameof(MaxNeighbourPrefix))))
            {
                H7Settling.NoSideFeedFromFalling = false;
                H7Settling.LevelRelax = false;
            }
            if (!GamePatches.Apply(harmony, log, WakeFeature,
                    GamePatches.On(t, "updateOwnFlowDir", new[] { typeof(Block), typeof(IWorldAccessor), typeof(BlockPos) }, typeof(void),
                        me, postfix: nameof(UpdateOwnFlowDirPostfix))))
                H7Settling.WakeOnFallLabel = false;
            log.Notification("Hydrology: liquid hooks applied");
        }

        public static void Remove()
        {
            harmony?.UnpatchAll(HarmonyId);
            harmony = null;
            waterApplied = false;
        }

        // each hook is a thin wrapper: the breaker, then its work in a method of its own inside a try (so even a failure to
        // compile that method after a game update lands in the catch), then vanilla's way on an error

        static bool TrySpreadDownwardsPrefix(IWorldAccessor world, Block ourBlock, BlockPos pos, ref bool __result)
        {
            if (world.Side != EnumAppSide.Server || Water.Off) return true;
            try { return SpreadDownwards(world, ourBlock, pos, ref __result); }
            catch (Exception e) { Water.Fault(e); return true; }
        }

        static bool SpreadDownwards(IWorldAccessor world, Block ourBlock, BlockPos pos, ref bool __result)
        {
            var below = world.BlockAccessor.GetBlock(Liquids.Below(pos), BlockLayersAccess.Fluid);
            if (!H1SourcesStay.WouldDrain(ourBlock, below)) return true;
            HydrologyStats.DrainsRefused++;
            // false: "nothing went down", so vanilla spreads the cell sideways as on the ground (H3); true: it stops there
            __result = !H3Flattening.SpreadsOnLowerWater;
            return false;
        }

        static bool RemoveOtherLowerNeighboursPrefix(Block liquidBlock, BlockPos pos, ref BlockFacing pathFacing, IWorldAccessor world)
        {
            if (Water.Off) return true;
            try
            {
                if (H1SourcesStay.RemovesUnfed(world, liquidBlock, pos, pathFacing))
                {
                    HydrologyStats.RemovalsRefused++;
                    return false;
                }
                if (!H1SourcesStay.RemovesSameLevel(liquidBlock, pathFacing)) return true;
                // vanilla removes same-level neighbours only for DOWN, and skips the neighbour on the path's side: UP is
                // neither, so only lower horizontal neighbours go
                pathFacing = BlockFacing.UP;
                HydrologyStats.RemovalsRefused++;
            }
            catch (Exception e) { Water.Fault(e); }
            return true;
        }

        public struct UpdateState
        {
            public bool Sheet;
            public Block Before;
            public bool Deferred;
        }

        static bool IsWater(BlockBehaviorFiniteSpreadingLiquid beh) => beh.block?.LiquidCode is "water" or "saltwater";

        static bool BeforeUpdate(BlockBehaviorFiniteSpreadingLiquid __instance, IWorldAccessor world, BlockPos pos, out UpdateState __state)
        {
            __state = default;
            if (world.Side == EnumAppSide.Server) GamePatches.AssertMainThread("a liquid update");
            // lava and boiling water use the same behaviour; vanilla's rivulet springs (liquid code water) stay Hydrology's
            if (world.Side != EnumAppSide.Server || Water.Off || !IsWater(__instance)) return true;
            try
            {
                if (DamStreams.Holds(world, pos)) { __state.Deferred = true; return false; }
                // Earth's answer for this column is not ready yet: the water stays as it is (vanilla's update too) and the update is
                // tried again a second later
                if (EarthRiverQuery.Defer(pos))
                {
                    __state.Deferred = true;
                    HydrologyStats.QueryWaits++;
                    TryAgainLater(world, pos);
                    return false;
                }
                Before(__instance, world, pos, ref __state);
            }
            catch (Exception e)
            {
                if (__state.Sheet) { __instance.multiplySpread = false; __state.Sheet = false; }
                __state.Deferred = false;
                Water.Fault(e);
            }
            return true;
        }

        static void TryAgainLater(IWorldAccessor world, BlockPos pos)
        {
            var p = pos.Copy();
            world.RegisterCallback(_ =>
            {
                if (Water.Off) return;
                try
                {
                    var f = world.BlockAccessor.GetBlock(p, BlockLayersAccess.Fluid);
                    if (Liquids.Handles(f)) f.OnNeighbourBlockChange(world, p, p);
                }
                catch (Exception e) { Water.Fault(e); }
            }, EarthRiverQuery.RetryMs);
        }

        static void Before(BlockBehaviorFiniteSpreadingLiquid __instance, IWorldAccessor world, BlockPos pos, ref UpdateState state)
        {
            var ba = world.BlockAccessor;
            state.Before = ba.GetBlock(pos, BlockLayersAccess.Fluid);
            if (__instance.multiplySpread) return;
            if (!H4Rapids.SpreadsAsSheet(ba, pos) && !H4Rapids.SourceSpreadsAsSheet(ba, pos)) return;
            __instance.multiplySpread = true; // the server's main thread runs one liquid update at a time
            state.Sheet = true;
        }

        /// <summary>When vanilla's update throws, the postfix does not run, and the rapid block type switched to sheet spreading
        /// (one behaviour per block variant) would spread as ordinary water until the server restarts.</summary>
        static void UpdateFinalizer(BlockBehaviorFiniteSpreadingLiquid __instance, UpdateState __state)
        {
            if (__state.Sheet) __instance.multiplySpread = false;
        }

        static void LabelPostfix(IWorldAccessor world, BlockPos pos, int liquidLevel, ref int __result)
        {
            if (world.Side != EnumAppSide.Server || Water.Off || Labels.Off) return;
            int vanilla = __result;
            try { __result = Label(world, pos, liquidLevel, __result); }
            catch (Exception e) { __result = vanilla; Labels.Fault(e); }
        }

        static int Label(IWorldAccessor world, BlockPos pos, int liquidLevel, int id) =>
            H4Rapids.RiverFlowLabel(world, pos, H7Settling.Label(world, pos, id, liquidLevel), liquidLevel);

        static bool MaxNeighbourPrefix(Block ourblock, IWorldAccessor world, BlockPos pos, out bool oneNeighbourFeedsThis, ref int __result)
        {
            oneNeighbourFeedsThis = false;
            if (world.Side != EnumAppSide.Server || Water.Off || Feed.Off || !H7Settling.NoSideFeedFromFalling || !Liquids.Handles(ourblock)) return true;
            try
            {
                __result = H7Settling.MaxNeighbourLevel(ourblock, world, pos, out oneNeighbourFeedsThis);
                return false;
            }
            catch (Exception e) { oneNeighbourFeedsThis = false; Feed.Fault(e); return true; }
        }

        static void UpdateOwnFlowDirPostfix(Block block, IWorldAccessor world, BlockPos pos)
        {
            if (world.Side != EnumAppSide.Server || Water.Off || Wake.Off) return;
            try { H7Settling.AfterLabel(world, pos, block); }
            catch (Exception e) { Wake.Fault(e); }
        }

        /// <summary>Vanilla wakes the sources beside a cell it lowers as unique callbacks, so a source whose last update ran
        /// while the cell still held a little water stayed beside an empty cell.</summary>
        [ThreadStatic] static BlockPos wakeBesideN;

        static void WakeSourcesBeside(IWorldAccessor world, BlockPos pos)
        {
            var n = wakeBesideN ??= new BlockPos(0);
            n.dimension = pos.dimension;
            foreach (var face in BlockFacing.HORIZONTALS)
            {
                n.Set(pos).Add(face);
                var f = world.BlockAccessor.GetBlock(n, BlockLayersAccess.Fluid);
                if (Liquids.Handles(f) && Liquids.IsSource(f)) f.OnNeighbourBlockChange(world, n.Copy(), pos);
            }
        }

        static void AfterUpdate(BlockBehaviorFiniteSpreadingLiquid __instance, IWorldAccessor world, BlockPos pos, UpdateState __state)
        {
            bool singleStream = !__instance.multiplySpread;
            if (__state.Sheet) __instance.multiplySpread = false;
            if (__state.Deferred || world.Side != EnumAppSide.Server || Water.Off || !IsWater(__instance)) return;
            long t0 = Stopwatch.GetTimestamp();
            try { After(__instance, world, pos, __state, singleStream); }
            catch (Exception e) { Water.Fault(e); }
            finally
            {
#if DEBUG
                if (HydrologyStats.Hot.Count < HydrologyStats.MaxHot || HydrologyStats.Hot.ContainsKey(pos.X + "," + pos.Y + "," + pos.Z))
                {
                    string key = pos.X + "," + pos.Y + "," + pos.Z;
                    HydrologyStats.Hot[key] = HydrologyStats.Hot.TryGetValue(key, out int hot) ? hot + 1 : 1;
                }
#endif
                HydrologyStats.Updates++;
                HydrologyStats.Ticks += Stopwatch.GetTimestamp() - t0;
            }
        }

        static void After(BlockBehaviorFiniteSpreadingLiquid __instance, IWorldAccessor world, BlockPos pos, UpdateState __state, bool singleStream)
        {
            DamWashout.WaterAt(pos);
            var b = world.BlockAccessor.GetBlock(pos, BlockLayersAccess.Fluid);
            if (Liquids.IsSource(b) && !(__state.Before is Block was0 && Liquids.IsSource(was0))) HeldLevels.Progress(pos);
            // vanilla makes sources in a draining pond's emptied cells (a source spreading down beside two sources, three source
            // neighbours), and behind a dam whose top course was taken away they closed the reach again
            if (PondDrains.Running > 0)
            {
                var under = Liquids.Below(pos).Copy();
                var u = world.BlockAccessor.GetBlock(under, BlockLayersAccess.Fluid);
                if (Liquids.IsSource(b) && Liquids.Same(u, b) && Liquids.IsSource(u) && PondDrains.Draining(under))
                {
                    Liquids.SetAndWake(world, under, 0);
                    HydrologyStats.DrainSourcesRefused++;
                }
                if (Liquids.IsSource(b) && __state.Before is Block was && !Liquids.IsSource(was) && PondDrains.Draining(pos))
                {
                    Liquids.SetAndWake(world, pos, 0);
                    HydrologyStats.DrainSourcesRefused++;
                    return;
                }
            }
            if (!Liquids.Handles(b))
            {
                H4Rapids.RecheckEdgesAbove(world, pos.UpCopy());
                WakeSourcesBeside(world, pos);
                return;
            }
            var before = __state.Before;
            if (Liquids.IsSource(b))
            {
                if (H7Settling.TrySurvival(__instance, world, pos, b)) return;
                if (before != null && !Liquids.IsSource(before))
                {
                    // vanilla's bulk commit wakes only the changed cell, and the cells its new source can support may have exhausted
                    // their callbacks
                    world.BlockAccessor.TriggerNeighbourBlockUpdate(pos);
                    H4Rapids.WakeEdgesOnNewSource(world, pos);
                }
                H4Rapids.CheckSource(world, pos, b);
                H4Rapids.Propagate(world, pos);
                return;
            }
            if (H3Flattening.FallsInAir(world, pos, b)) b = world.BlockAccessor.GetBlock(pos, BlockLayersAccess.Fluid);
            if (H2Filling.TryFill(world, pos, b)) return;
            if (!singleStream && H7Settling.TryRelax(__instance, world, pos, b, before)) return;
            H4Rapids.FollowFeeder(world, pos);
            H4Rapids.Propagate(world, pos);
            H4Rapids.RecheckEdgesAbove(world, pos);
        }
    }
}
