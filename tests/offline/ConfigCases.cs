// R4 (plan 2026-12-11, section 2): every rule static that StartPre copies from hydrology.json starts at the config's own
// default, so the suite (which runs on the statics) tests what a new hydrology.json gives. H3, H8 and C1 are not compiled
// here; the registry test checks those against the built mod.
using System;
using Hydrology;
using Hydrology.Rules;

namespace Issue20Tests
{
    public static partial class Suite
    {
        /// <summary>Runs before any case changes a static.</summary>
        static void ConfigDefaultsCase()
        {
            var c = new HydrologyConfig();
            var pairs = new (string name, object rule, object config)[]
            {
                ("H2Filling.Enabled / Fill", H2Filling.Enabled, c.Fill),
                ("H2Filling.Vessels / FillVessels", H2Filling.Vessels, c.FillVessels),
                ("H2Filling.WorldMayFillVessels", H2Filling.WorldMayFillVessels, c.WorldMayFillVessels),
                ("H2Filling.VesselsDepth", H2Filling.VesselsDepth, c.VesselsDepth),
                ("H2Filling.VesselsContained", H2Filling.VesselsContained, c.VesselsContained),
                ("H2Filling.Pockets / FillPockets", H2Filling.Pockets, c.FillPockets),
                ("H2Filling.RefillOnSource", H2Filling.RefillOnSource, c.RefillOnSource),
                ("HeldLevels.SupplyFactor", HeldLevels.SupplyFactor, c.SupplyFactor),
                ("PondRelease.Enabled / PondRelease", PondRelease.Enabled, c.PondRelease),
                ("PondDrains.DrainRate / PondDrainRate", PondDrains.DrainRate, c.PondDrainRate),
                ("PondRelease.UnlimitedSeconds / PondUnlimitedSeconds", PondRelease.UnlimitedSeconds, c.PondUnlimitedSeconds),
                ("H2DamPools.Enabled / DamFill", H2DamPools.Enabled, c.DamFill),
                ("H2DamPools.FillPerCubic / DamFillPerCubic", H2DamPools.FillPerCubic, c.DamFillPerCubic),
                ("H2DamPools.FillMax / DamFillMax", H2DamPools.FillMax, c.DamFillMax),
                ("DamStreams.Enabled / DamStreams", DamStreams.Enabled, c.DamStreams),
                ("DamWashout.Seconds / DamWashSeconds", DamWashout.Seconds, c.DamWashSeconds),
                ("H7Settling.Survival", H7Settling.Survival, c.Survival),
                ("H7Settling.FallLabel", H7Settling.FallLabel, c.FallLabel),
                ("H7Settling.NoSideFeedFromFalling", H7Settling.NoSideFeedFromFalling, c.NoSideFeedFromFalling),
                ("H7Settling.WakeOnFallLabel", H7Settling.WakeOnFallLabel, c.WakeOnFallLabel),
                ("H7Settling.LevelRelax", H7Settling.LevelRelax, c.LevelRelax),
                ("H4Rapids.Enabled / Rapids", H4Rapids.Enabled, c.Rapids),
                ("H4Rapids.RapidSourceSheets", H4Rapids.RapidSourceSheets, c.RapidSourceSheets),
                ("H4Rapids.WakeOnNewSource / WakeEdgesOnNewSource", H4Rapids.WakeOnNewSource, c.WakeEdgesOnNewSource),
                ("H4Rapids.LoneVertical", H4Rapids.LoneVertical, c.LoneVertical),
                ("H4Rapids.QueryRapids", H4Rapids.QueryRapids, c.QueryRapids),
                ("H4Rapids.QueryFlowLabels", H4Rapids.QueryFlowLabels, c.QueryFlowLabels),
                ("H4Rapids.MaxDropScan", H4Rapids.MaxDropScan, c.MaxDropScan),
            };
            int wrong = 0;
            foreach (var (name, rule, config) in pairs)
            {
                // the same type too: an int static against a double default would be a different setting
                bool same = rule.GetType() == config.GetType() && rule.Equals(config);
                if (!same) wrong++;
                Check(same, $"config default: {name} starts at {rule} ({rule.GetType().Name}), the config's default is {config} ({config.GetType().Name})");
            }
            Console.WriteLine($"config defaults: {pairs.Length - wrong} of {pairs.Length} rule statics start at HydrologyConfig's default");
        }
    }
}
