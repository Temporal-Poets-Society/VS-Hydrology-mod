using System;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent.Mechanics;

namespace Hydrology.Rules
{
    /// <summary>H8 (Earth decision 0027): over natural river water a turning wheel's <c>flowRate</c> (its torque) is raised
    /// by × (1 + slope · discharge / <see cref="PowerRef"/>), at most <see cref="MaxBoost"/>. Server side; the client keeps
    /// vanilla's reading for the wheel's sound.</summary>
    public static class H8Wheels
    {
        public static bool Enabled = HydrologyConfig.Defaults.QueryWheels;
        /// <summary>slope (block per block) × discharge (m³/s) that doubles a wheel's torque.</summary>
        public static double PowerRef = HydrologyConfig.Defaults.WheelPowerRef;
        /// <summary>The most a river raises a wheel's torque.</summary>
        public static double MaxBoost = HydrologyConfig.Defaults.WheelMaxBoost;

        const string Feature = "H8 (wheels on rivers)";

        /// <summary>The least PowerRef divided by (a config of 0 does not divide by zero).</summary>
        const double MinPowerRef = 1e-9;

        // bound in Apply, never in a static initializer: a game without the field must not break the class (and with it the
        // config's assignments in StartPre); null while H8 is not patched
        static AccessTools.FieldRef<BEBehaviorMPWaterWheel, float> flowRate;

        static readonly GamePatches.Breaker Breaker = new(Feature);

        public static void Apply(Harmony harmony, ILogger log)
        {
            ApplyCells(harmony, log);
            Breaker.Reset(log);
            var field = GamePatches.Field<BEBehaviorMPWaterWheel, float>(log, Feature, "flowRate");
            if (field == null) return;
            flowRate = field;
            if (!GamePatches.Apply(harmony, log, Feature,
                    GamePatches.On(typeof(BEBehaviorMPWaterWheel), "CheckWater", new[] { typeof(float) }, typeof(void), typeof(H8Wheels), postfix: nameof(CheckWaterPostfix))))
                flowRate = null;
        }

        const string CellsFeature = "the wheel's own cells (H2, H4 and H7 leave what ReplaceRapidWater touched)";
        internal static readonly GamePatches.Breaker CellsBreaker = new(CellsFeature);

        /// <summary>P6 (1): its own feature, so a game without H8's field still keeps vanilla's rule at a wheel.</summary>
        static void ApplyCells(Harmony harmony, ILogger log)
        {
            CellsBreaker.Reset(log);
            GamePatches.Apply(harmony, log, CellsFeature,
                GamePatches.On(typeof(BEBehaviorMPWaterWheel), "ReplaceRapidWater", new[] { typeof(BlockPos) }, typeof(bool), typeof(H8Wheels),
                    prefix: nameof(ReplaceRapidWaterPrefix), postfix: nameof(ReplaceRapidWaterPostfix)));
        }

        /// <param name="__state">The cell holds rapid water, which vanilla is about to calm.</param>
        static void ReplaceRapidWaterPrefix(BEBehaviorMPWaterWheel __instance, BlockPos pos, out bool __state)
        {
            __state = false;
            if (pos == null || CellsBreaker.Off) return;
            try
            {
                var api = __instance.Api;
                __state = api?.Side == EnumAppSide.Server && Liquids.IsRapid(Liquids.Fluid(api.World.BlockAccessor, pos));
            }
            catch (Exception e) { CellsBreaker.Fault(e); }
        }

        /// <summary>Vanilla moves <paramref name="pos"/> through its faces loop, so only its coordinates are kept, at once.
        /// True: the cell holds water and vanilla's rule applies there, converted now or already ordinary.</summary>
        static void ReplaceRapidWaterPostfix(BEBehaviorMPWaterWheel __instance, BlockPos pos, bool __result, bool __state)
        {
            if (pos == null || CellsBreaker.Off) return;
            try
            {
                // 1.22.7 calls it on the client too; singleplayer shares the set
                var api = __instance.Api;
                if (api?.Side != EnumAppSide.Server) return;
                GamePatches.AssertMainThread("a wheel's ReplaceRapidWater");
                long now = api.World.ElapsedMilliseconds;
                WheelCells.Turns(__instance.Pos, now);
                if (__result) WheelCells.Touch(__instance.Pos, pos, __state, now);
            }
            catch (Exception e) { CellsBreaker.Fault(e); }
        }

        /// <summary>Blocks from a wheel's axle its rim may reach (a 3 m wheel's rim lies within 2; 3 leaves room for larger).</summary>
        const int WheelReach = 3;

        static void CheckWaterPostfix(BEBehaviorMPWaterWheel __instance)
        {
            var rate = flowRate;
            if (rate == null || Breaker.Off || !Enabled || !EarthRiverQuery.Active) return;
            try { Raise(__instance, rate); }
            catch (Exception e) { Breaker.Fault(e); }
        }

        static void Raise(BEBehaviorMPWaterWheel __instance, AccessTools.FieldRef<BEBehaviorMPWaterWheel, float> rate)
        {
            if (__instance.Api?.Side != EnumAppSide.Server) return;
            ref float flow = ref rate(__instance);
            if (flow <= 0f) return;
            if (!EarthRiverQuery.AtColumn(__instance.Pos, WheelReach, out _, out double slope, out double discharge)) return;
            double boost = 1 + Math.Clamp(slope * discharge / Math.Max(MinPowerRef, PowerRef), 0, Math.Max(0, MaxBoost - 1));
            if (boost <= 1) return;
            flow = (float)(flow * boost);
            HydrologyStats.WheelsRaised++;
        }
    }
}
