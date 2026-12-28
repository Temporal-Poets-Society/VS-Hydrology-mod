using System;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Hydrology.Client
{
    /// <summary>
    /// C1 (client): rapid water throws less foam. Earth's rapids reaches are thousands of foam emitters around the player,
    /// more particles than the async pool holds, and the foam pulsed. Only the look; numbers in docs/design.md (C1).
    /// </summary>
    public static class C1RapidFoam
    {
        /// <summary>Share of a rapid source's particle ticks that spawn foam (1: vanilla).</summary>
        public static double SourceShare = HydrologyConfig.Defaults.RapidSourceFoam;
        public static double FlowingShare = HydrologyConfig.Defaults.RapidFlowingFoam;
        /// <summary>The same for an ordinary source labelled with a flow (Earth's calm rivers, Earth decision 0046). The client
        /// cannot tell Earth's rivers from vanilla's few labelled sources, so it applies to those too.</summary>
        public static double CalmSourceShare = HydrologyConfig.Defaults.CalmSourceSpecks;

        const string HarmonyId = "hydrology.client";
        static Harmony harmony;

        const string Feature = "C1 (less foam on rapid water)";
        static readonly GamePatches.Breaker Breaker = new(Feature);

        public static void Apply(ILogger log)
        {
            // a previous world whose Dispose never ran left its patch and breaker: start afresh
            if (harmony != null) Remove();
            if (SourceShare >= 1 && FlowingShare >= 1 && CalmSourceShare >= 1) return;
            harmony = new Harmony(HarmonyId);
            Breaker.Reset(log);
            // declared on BlockWaterflowing with this exact signature: if the class stopped overriding it, a lookup through
            // the base class would patch every block's particle tick
            if (!GamePatches.Apply(harmony, log, Feature,
                    GamePatches.On(typeof(BlockWaterflowing), nameof(BlockWaterflowing.OnAsyncClientParticleTick),
                        new[] { typeof(IAsyncParticleManager), typeof(BlockPos), typeof(float), typeof(float) }, typeof(void), typeof(C1RapidFoam), prefix: nameof(Prefix))))
                return;
            log.Notification("Hydrology: C1 rapid water throws foam on {0:0%} of a source's particle ticks and {1:0%} of flowing water's; calm labelled sources throw specks on {2:0%}",
                SourceShare, FlowingShare, CalmSourceShare);
        }

        public static void Remove()
        {
            harmony?.UnpatchAll(HarmonyId);
            harmony = null;
        }

        /// <summary>Runs on the client's particle thread: no state but a thread-safe random (and the feature's breaker).</summary>
        static bool Prefix(BlockWaterflowing __instance)
        {
            if (Breaker.Off) return true;
            try { return Spawns(__instance); }
            catch (Exception e) { Breaker.Fault(e); return true; }
        }

        static bool Spawns(BlockWaterflowing __instance) =>
            __instance.Code.Path.StartsWith("rapidwater-", StringComparison.Ordinal)
                ? Random.Shared.NextDouble() < (__instance.LiquidLevel == Liquids.SourceLevel ? SourceShare : FlowingShare)
                : __instance.LiquidLevel != Liquids.SourceLevel || !__instance.Code.Path.StartsWith("water-", StringComparison.Ordinal)
                    || Random.Shared.NextDouble() < CalmSourceShare;
    }
}
