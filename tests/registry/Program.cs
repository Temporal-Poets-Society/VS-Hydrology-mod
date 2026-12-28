// The game-patch registry (Hydrology's src/GamePatches.cs) against the installed game's own DLLs: every real target
// resolves and is patched (H5's water rules and refinements, H8, C1), the chunk-pack fix's targets resolve, and a
// missing, changed or refused target switches off only its feature, logged once, with nothing left half-patched.
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Diagnostics;
using System.Globalization;
using HarmonyLib;
using Newtonsoft.Json;
using Hydrology;
using Hydrology.Client;
using Hydrology.Rules;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using Vintagestory.GameContent.Mechanics;

namespace RegistryTests
{
    sealed class TestLogger : LoggerBase
    {
        public readonly List<(EnumLogType type, string text)> Lines = new();
        protected override void LogImpl(EnumLogType logType, string format, params object[] args) =>
            Lines.Add((logType, args == null || args.Length == 0 ? format : string.Format(format, args)));
        public int Warnings(string about) => Lines.Count(l => l.type == EnumLogType.Warning && l.text.Contains(about));
    }

    public class Target
    {
        [MethodImpl(MethodImplOptions.NoInlining)] public int A(int x) => x + 1;
        [MethodImpl(MethodImplOptions.NoInlining)] public int B(int y) => y * 2;
    }

    public static class FakePatches
    {
        public static void PrefixA(int x) { }
        public static void PrefixB(int y) { }
        // binds a parameter the target does not have: Harmony refuses the patch
        public static void PrefixRenamed(int notAParameter) { }
    }

    /// <summary>R5: the game's API as Bind sees it: only ModLoader answers; any other member throws. P2: Event answers
    /// for the chunk pack fix, which only subscribes to ChunkDirty.</summary>
    public class FakeApi : DispatchProxy
    {
        public object Loader, Events;
        protected override object Invoke(MethodInfo method, object[] args) => method.Name switch
        {
            "get_ModLoader" => Loader,
            "get_Event" when Events != null => Events,
            _ => throw new NotSupportedException("the fake API has no " + method.Name),
        };
    }

    /// <summary>The server's events: subscribing does nothing; any other member throws.</summary>
    public class FakeEvents : DispatchProxy
    {
        protected override object Invoke(MethodInfo method, object[] args) =>
            method.Name.StartsWith("add_") || method.Name.StartsWith("remove_") ? null : throw new NotSupportedException("the fake events have no " + method.Name);
    }

    /// <summary>GetModSystem(string) records the name asked and returns <see cref="Earth"/>; any other member throws.</summary>
    public class FakeLoader : DispatchProxy
    {
        public readonly List<string> Asked = new();
        public ModSystem Earth;
        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name == "GetModSystem" && args.Length == 1 && args[0] is string name) { Asked.Add(name); return Earth; }
            throw new NotSupportedException("the fake mod loader has no " + method.Name);
        }
    }

    /// <summary>Earth's query as Bind reflects it: a river at x 10, its bed at 96 and its surface at 114.</summary>
    public class FakeEarth : ModSystem
    {
        public int Version = 3;
        public bool ThrowVersion, ThrowRiver;
        public int RiverCalls;
        public int RiverQueryVersion => ThrowVersion ? throw new InvalidOperationException("version unreadable") : Version;
        public bool RiverAt(int x, int z, out bool rapids, out double slope, out double discharge)
        {
            RiverCalls++;
            if (ThrowRiver) throw new InvalidOperationException("Earth broke");
            rapids = false; slope = 0.001; discharge = 100;
            return x == 10;
        }
        public int RiverFlowAt(int x, int z) => x == 10 ? 2 : -1;
        public bool RiverSpanAt(int x, int z, out int bed, out int waterTop) { bed = 96; waterTop = 114; return x == 10; }
    }

    /// <summary>An Earth with only the version and RiverAt (before the flow labels).</summary>
    public class FakeEarthNoFlow : ModSystem
    {
        public int RiverQueryVersion => 3;
        public bool RiverAt(int x, int z, out bool rapids, out double slope, out double discharge)
        {
            rapids = false; slope = 0.001; discharge = 100;
            return x == 10;
        }
    }

    public static class Program
    {
        static int checks, failures;
        static void Check(bool ok, string name)
        {
            checks++;
            if (!ok) { failures++; Console.WriteLine("FAIL " + name); }
        }

        static Patches Info(MethodBase m) => Harmony.GetPatchInfo(m);
        static bool PatchedBy(MethodBase m, string owner, string kind)
        {
            var p = Info(m);
            if (p == null) return false;
            var list = kind switch { "prefix" => p.Prefixes, "postfix" => p.Postfixes, _ => p.Finalizers };
            return list.Any(x => x.owner == owner);
        }

        // -Game <folder>: the game this run was built against (run.ps1 builds and passes it); -Record: write the IL hashes
        static string gameFolder;
        static bool record;

        public static int Main(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Equals("-Game", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) gameFolder = args[++i];
                else if (args[i].Equals("-Record", StringComparison.OrdinalIgnoreCase)) record = true;
                else { Console.WriteLine("usage: RegistryTests [-Game <game folder>] [-Record]"); return 2; }
            }
            if (!GameUnderTest()) return 2;
            // first: RealTargets and the cases after it change the rule statics
            ConfigDefaults();
            ConfigJson();
            EarthContract();
            WorldSettingRow();
            RealTargets();
            ChunkFixClock();
            Failures();
            RiverSpan();
            RiverAnswers();
            QueryFailures();
            NotReadyMemo();
            CacheCases();
            BindCases();
            SummaryCase();
            BlockReaderCase.Run(Check);
            Console.WriteLine($"{checks - failures}/{checks} checks passed; {failures} failed");
            return failures == 0 ? 0 : 1;
        }

        /// <summary>
        /// R4: every static StartPre copies from hydrology.json starts at HydrologyConfig's default, read from the built mod
        /// before anything has changed a static (the offline suite checks the rules it compiles; this adds H3, H8 and C1).
        /// </summary>
        static void ConfigDefaults()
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
                ("H3Flattening.SpreadsOnLowerWater / Flatten", H3Flattening.SpreadsOnLowerWater, c.Flatten),
                ("H8Wheels.Enabled / QueryWheels", H8Wheels.Enabled, c.QueryWheels),
                ("H8Wheels.PowerRef / WheelPowerRef", H8Wheels.PowerRef, c.WheelPowerRef),
                ("H8Wheels.MaxBoost / WheelMaxBoost", H8Wheels.MaxBoost, c.WheelMaxBoost),
                ("C1RapidFoam.SourceShare / RapidSourceFoam", C1RapidFoam.SourceShare, c.RapidSourceFoam),
                ("C1RapidFoam.FlowingShare / RapidFlowingFoam", C1RapidFoam.FlowingShare, c.RapidFlowingFoam),
                ("C1RapidFoam.CalmSourceShare / CalmSourceSpecks", C1RapidFoam.CalmSourceShare, c.CalmSourceSpecks),
            };
            foreach (var (name, rule, config) in pairs)
                Check(rule.GetType() == config.GetType() && rule.Equals(config),
                    $"config default: {name} starts at {rule} ({rule.GetType().Name}), the config's default is {config} ({config.GetType().Name})");
        }

        /// <summary>
        /// R4: hydrology.json as the game writes it back (APIBase.StoreModConfig: JsonConvert.SerializeObject with
        /// Formatting.Indented, File.WriteAllText's UTF-8 without a BOM), for the default config and one with every value
        /// changed, equal to the files written from the base (config-default.json, config-custom.json): names, order,
        /// types and defaults. The line ending is the platform's (the game's own), so both sides compare with "\n". A missing
        /// file is written and the run fails; commit it and run again.
        /// </summary>
        static void ConfigJson()
        {
            var custom = new HydrologyConfig();
            foreach (var f in typeof(HydrologyConfig).GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                object v = f.GetValue(custom);
                f.SetValue(custom, v switch
                {
                    bool b => !b,
                    int i => i + 7,
                    double d => d + 0.25,
                    string _ => "on",
                    _ => throw new InvalidOperationException("config field of a new type: " + f.Name),
                });
            }
            ConfigFile("config-default.json", new HydrologyConfig());
            ConfigFile("config-custom.json", custom);
            // the load and store StartPre runs: a file read back is written unchanged
            var read = JsonConvert.DeserializeObject<HydrologyConfig>(JsonConvert.SerializeObject(custom, Formatting.Indented));
            Check(JsonConvert.SerializeObject(read, Formatting.Indented) == JsonConvert.SerializeObject(custom, Formatting.Indented),
                "config json: a customised hydrology.json read and stored again is unchanged");
            // P7 removed QueryNoVessels: an older file's key must load without error (the game's plain DeserializeObject)
            // and be gone after the write-back
            HydrologyConfig old = null;
            try { old = JsonConvert.DeserializeObject<HydrologyConfig>("{ \"Fill\": false, \"QueryNoVessels\": false }"); } catch { }
            Check(old != null && !old.Fill && !JsonConvert.SerializeObject(old).Contains("QueryNoVessels"),
                "config json: a removed key (QueryNoVessels) in an older hydrology.json is ignored and not written back");
        }

        static void ConfigFile(string name, HydrologyConfig config)
        {
            string file = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", name));
            byte[] written = new UTF8Encoding(false).GetBytes(JsonConvert.SerializeObject(config, Formatting.Indented).Replace(Environment.NewLine, "\n"));
            if (!File.Exists(file))
            {
                File.WriteAllBytes(file, written);
                Check(false, $"config json: {file} written; commit it and run again");
                return;
            }
            byte[] expected = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(File.ReadAllBytes(file)).Replace("\r\n", "\n"));
            Check(written.AsSpan().SequenceEqual(expected), $"config json: {name} is the hydrology.json the game writes ({written.Length} and {expected.Length} bytes)");
        }

        /// <summary>
        /// What Earth reads from Hydrology at start (Earth RequiredMods.Problem, decisions Earth 0027 and 0046), looked up the
        /// way Earth looks it up: the mod by its ID "hydrology" (its version against Earth's minimum), its mod system by full
        /// name (ModLoader.GetModSystem, case-insensitive), and EarthRiverQueryVersion by GetField(Public | Static) read as an
        /// int. A property, a rename or a non-public field reads as 0 there, and Earth refuses every world (the server stops).
        /// Change the version only with an Earth decision; this pins today's 3.
        /// </summary>
        /// <summary>SU-0025: the setting's row, by the game's own classes: in a tab the game itself has, for new worlds and existing ones, with a name and a
        /// help text; an existing world's own value is read, and a world without one shows the default.</summary>
        static void WorldSettingRow()
        {
            const string Key = "hydrologyFlooding";
            string root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "worldconfig.json"))) root = Path.GetDirectoryName(root);
            var ours = JsonConvert.DeserializeObject<ModWorldConfiguration>(File.ReadAllText(Path.Combine(root, "worldconfig.json")));
            var survival = JsonConvert.DeserializeObject<ModWorldConfiguration>(typeof(BEBehaviorMPWaterWheel).Assembly.GetCustomAttribute<ModInfoAttribute>().WorldConfig);
            var row = ours.WorldConfigAttributes.Single();
            Check(row.Code == Key && row.DataType == EnumDataType.Bool && (bool)row.TypedDefault, $"world setting: {Key}, a switch, on by default");
            Check(survival.WorldConfigAttributes.Any(a => a.Category == row.Category && a.Code == "saplingGrowthRate"), $"world setting: in the game's tab with the tree growth ({row.Category})");
            Check(row.OnCustomizeScreen && !row.OnlyDuringWorldCreate, "world setting: shown, and open to change in an existing world");
            var lang = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(Path.Combine(root, "assets/game/lang/worldconfig-en.json")));
            Check(lang.TryGetValue("worldattribute-" + Key, out var name) && lang.TryGetValue("worldattribute-" + Key + "-desc", out var help) && name.Length > 0 && help.Length > 0, "world setting: a name and a help text");
            // the screen reads an existing world's values by this class; a mod container needs a file to be made, so only its settings are filled in
            var mods = new[] { survival, ours }.Select(c =>
            {
                var mod = (Vintagestory.Common.ModContainer)RuntimeHelpers.GetUninitializedObject(typeof(Vintagestory.Common.ModContainer));
                typeof(Mod).GetProperty("WorldConfig").SetValue(mod, c);
                return mod;
            }).ToList();
            var world = new Vintagestory.Common.WorldConfig(mods);
            foreach (bool saved in new[] { false, true })
            {
                world.loadWorldConfigValues(new Vintagestory.API.Datastructures.JsonObject(Newtonsoft.Json.Linq.JToken.Parse($"{{\"{Key}\": {(saved ? "true" : "false")}}}")), world.WorldConfigsCustom);
                Check(world[Key]?.Value is bool v && v == saved, $"world setting: an existing world that has it {(saved ? "on" : "off")} shows it so");
            }
            world.loadWorldConfigValues(new Vintagestory.API.Datastructures.JsonObject(Newtonsoft.Json.Linq.JToken.Parse("{}")), world.WorldConfigsCustom);
            Check(world[Key] == null, "world setting: a world without it shows the default");
        }

        static void EarthContract()
        {
            var assembly = typeof(GamePatches).Assembly;
            var system = assembly.GetTypes().FirstOrDefault(t => string.Equals(t.FullName, "Hydrology.HydrologySystem", StringComparison.InvariantCultureIgnoreCase));
            Check(system != null && typeof(ModSystem).IsAssignableFrom(system), "Earth: Hydrology.HydrologySystem is a mod system (GetModSystem by full name)");
            var field = system?.GetField("EarthRiverQueryVersion", BindingFlags.Public | BindingFlags.Static);
            Check(field != null && field.FieldType == typeof(int), "Earth: HydrologySystem.EarthRiverQueryVersion is a public static int field");
            Check(field?.GetValue(null) is int version && version == 3, "Earth: EarthRiverQueryVersion reads 3 (Earth 2.0.0's RiverQueryMinimum; found "
                + (field?.GetValue(null) ?? "nothing") + ")");
            string modinfo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "modinfo.json"));
            string modid = null;
            if (File.Exists(modinfo))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(modinfo), new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (string.Equals(p.Name, "modid", StringComparison.OrdinalIgnoreCase)) modid = p.Value.GetString();
            }
            Check(modid == "hydrology", $"Earth: the mod ID is \"hydrology\" (Earth checks that mod's version; {modinfo} says {modid ?? "nothing"})");
        }

        /// <summary>
        /// P2: the mod was built against the game's API this process loaded, and the game DLLs loaded are those of -Game, or
        /// of the folder this test was built against (run.ps1 builds both against -Game). A mismatch exits 2.
        /// </summary>
        static bool GameUnderTest()
        {
            // before anything calls into the mod: built against another game it cannot load its API
            var api = typeof(GameVersion).Assembly.GetName();
            var built = typeof(GamePatches).Assembly.GetReferencedAssemblies().FirstOrDefault(a => a.Name == api.Name);
            Check(built?.Version == api.Version, $"Hydrology.dll was built against this game's API ({built?.Version}, loaded {api.Version}; build the mod with -p:VintageStoryPath, or use run.ps1)");
            if (built?.Version != api.Version) return false;
            Assembly.Load("VintagestoryLib");
            // without -Game: the folder this test was built against (RegistryTests.csproj); every 1.23 build shares 1.23.0.0
            gameFolder ??= typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "VintageStoryPath")?.Value;
            Console.WriteLine($"game {GamePatches.RunningGameVersion()}, checked against {gameFolder ?? "no folder"}");
            if (string.IsNullOrEmpty(gameFolder)) { Console.WriteLine("FAIL no game folder to check against"); return false; }
            bool same = true;
            static string Sha(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
            foreach (var (assembly, file) in new[] { (typeof(GameVersion).Assembly, "VintagestoryAPI.dll"), (Assembly.Load("VintagestoryLib"), "VintagestoryLib.dll"),
                (Assembly.Load("VSEssentials"), Path.Combine("Mods", "VSEssentials.dll")),
                (Assembly.Load("VSSurvivalMod"), Path.Combine("Mods", "VSSurvivalMod.dll")), (typeof(Harmony).Assembly, Path.Combine("Lib", "0Harmony.dll")) })
            {
                string expected = Path.Combine(gameFolder, file);
                bool ok = File.Exists(expected) && Sha(assembly.Location) == Sha(expected);
                Check(ok, $"game folder: {file} loaded is {expected} (build with -p:VintageStoryPath, or use run.ps1)");
                same &= ok;
            }
            return same;
        }

        /// <summary>
        /// HY-0015: the bodies of the vanilla methods Hydrology patches or re-implements (H7's feed check replaces
        /// GetMaxNeighbourLiquidLevel; H5's prefixes encode vanilla's control flow; the chunk pack fix relies on Pack and
        /// TryCommitPackAndFree as they are). A game update can keep a signature and change what a method does: each body's
        /// IL is hashed and compared with il-hashes.txt for the running game version. P2: an unknown body fails the run;
        /// -Record writes this version's hashes, only after the bodies were read in devtools/vs-ref (notes in tests/KIT.md).
        /// </summary>
        static void ILBodies((MethodInfo m, string name)[] methods)
        {
            string version = GamePatches.RunningGameVersion();
            string file = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "il-hashes.txt"));
            var lines = File.Exists(file) ? File.ReadAllLines(file).ToList() : new List<string>();
            var known = new Dictionary<string, string>();
            foreach (var line in lines)
            {
                var parts = line.Split(' ');
                if (parts.Length == 3 && parts[0] == version) known[parts[1]] = parts[2];
            }
            var hashes = new List<(string name, string hash)>();
            foreach (var (m, name) in methods)
            {
                Check(m != null, $"game {version}: {name} found to hash");
                if (m == null) continue;
                var il = m.GetMethodBody()?.GetILAsByteArray();
                Check(il != null, $"game {version}: {name} has an IL body to hash");
                if (il == null) continue;
                hashes.Add((name, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(il)).ToLowerInvariant()));
            }
            if (record)
            {
                var names = hashes.Select(h => h.name).ToHashSet();
                lines.RemoveAll(l => l.Split(' ') is var p && p.Length == 3 && p[0] == version && names.Contains(p[1]));
                lines.AddRange(hashes.Select(h => $"{version} {h.name} {h.hash}"));
                File.WriteAllLines(file, lines);
                int changed = hashes.Count(h => !known.TryGetValue(h.name, out var k) || k != h.hash);
                Console.WriteLine($"game {version}: {hashes.Count} method bodies recorded in {file} ({changed} new or changed); commit it with a note on what was read");
                return;
            }
            foreach (var (name, hash) in hashes)
            {
                if (known.TryGetValue(name, out var expected))
                    Check(expected == hash, $"game {version}: {name}'s body is the one Hydrology was written against" +
                        (expected == hash ? "" : $" (it changed: re-read {name} in devtools/vs-ref, then run with -Record)"));
                else
                    Check(false, $"game {version}: {name}'s body is unknown ({hash}); read it in devtools/vs-ref, then run with -Record");
            }
        }

        static void RealTargets()
        {
            var log = new TestLogger();
            var t = typeof(BlockBehaviorFiniteSpreadingLiquid);
            MethodInfo M(string name, params Type[] args) => AccessTools.DeclaredMethod(t, name, args);
            var spread = M("TrySpreadDownwards", typeof(IWorldAccessor), typeof(Block), typeof(Block), typeof(BlockPos));
            var remove = M("RemoveOtherLowerNeighbours", typeof(Block), typeof(BlockPos), typeof(BlockFacing), typeof(IWorldAccessor));
            var update = M("OnDelayedWaterUpdateCheck", typeof(IWorldAccessor), typeof(BlockPos), typeof(float));
            var label = M("GetLiquidBlockId", typeof(IWorldAccessor), typeof(BlockPos), typeof(Block), typeof(int));
            var feed = M("GetMaxNeighbourLiquidLevel", typeof(Block), typeof(IWorldAccessor), typeof(BlockPos), typeof(bool).MakeByRefType());
            var flowDir = M("updateOwnFlowDir", typeof(Block), typeof(IWorldAccessor), typeof(BlockPos));
            var wheel = AccessTools.DeclaredMethod(typeof(BEBehaviorMPWaterWheel), "CheckWater", new[] { typeof(float) });
            var replace = AccessTools.DeclaredMethod(typeof(BEBehaviorMPWaterWheel), "ReplaceRapidWater", new[] { typeof(BlockPos) });
            Check(replace?.ReturnType == typeof(bool), "P6: ReplaceRapidWater returns bool");
            foreach (var (m, n) in new[] { (spread, "TrySpreadDownwards"), (remove, "RemoveOtherLowerNeighbours"), (update, "OnDelayedWaterUpdateCheck"),
                         (label, "GetLiquidBlockId"), (feed, "GetMaxNeighbourLiquidLevel"), (flowDir, "updateOwnFlowDir"), (wheel, "CheckWater"),
                         (replace, "ReplaceRapidWater") })
                Check(m != null, $"game {GamePatches.RunningGameVersion()}: {n} exists with the signature Hydrology patches");

            H5LiquidHooks.Apply(log);
            const string Id = "hydrology.liquids";
            Check(PatchedBy(spread, Id, "prefix"), "H5: TrySpreadDownwards prefix");
            Check(PatchedBy(remove, Id, "prefix"), "H5: RemoveOtherLowerNeighbours prefix");
            Check(PatchedBy(update, Id, "prefix") && PatchedBy(update, Id, "postfix") && PatchedBy(update, Id, "finalizer"),
                "H5: OnDelayedWaterUpdateCheck prefix, postfix and finalizer");
            Check(PatchedBy(label, Id, "postfix"), "H5: GetLiquidBlockId postfix");
            Check(PatchedBy(feed, Id, "prefix"), "H5: GetMaxNeighbourLiquidLevel prefix");
            Check(PatchedBy(flowDir, Id, "postfix"), "H5: updateOwnFlowDir postfix");
            Check(PatchedBy(wheel, Id, "postfix"), "H8: CheckWater postfix (flowRate bound)");
            Check(PatchedBy(replace, Id, "postfix"), "P6: ReplaceRapidWater postfix (the wheel's cells)");
            Check(!log.Lines.Any(l => l.type == EnumLogType.Warning || l.type == EnumLogType.Error), "no warning or error on this game: " +
                string.Join(" | ", log.Lines.Where(l => l.type != EnumLogType.Notification).Select(l => l.text)));
            Check(log.Lines.Any(l => l.text.Contains("liquid hooks applied")), "the start-up line says the hooks are applied");
            Check(H7Settling.FallLabel && H7Settling.NoSideFeedFromFalling && H7Settling.WakeOnFallLabel && H4Rapids.QueryFlowLabels,
                "every refinement's switch stays on");
            // HY-0015: the side-feed hook's breaker trips: level relax goes off with it
            var feedBreaker = (GamePatches.Breaker)typeof(H5LiquidHooks).GetField("Feed", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            H7Settling.LevelRelax = true;
            for (int i = 0; i < GamePatches.MaxFaults; i++) feedBreaker.Fault(new InvalidOperationException("test"));
            Check(!H7Settling.NoSideFeedFromFalling && !H7Settling.LevelRelax, "HY-0015: with the side-feed rule off, level relax is off too");
            H7Settling.NoSideFeedFromFalling = true; H7Settling.LevelRelax = true;
            Check(H5LiquidHooks.WaterRulesOn, "HY-0012: the water rules are on once applied");
            // their breaker trips (50 errors within a minute): H2 release, which relies on them, sees them off
            var water = (GamePatches.Breaker)typeof(H5LiquidHooks).GetField("Water", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            for (int i = 0; i < GamePatches.MaxFaults; i++) water.Fault(new InvalidOperationException("test"));
            Check(water.Off && !H5LiquidHooks.WaterRulesOn, "HY-0012: the water rules' breaker tripped: they read as off");
            H5LiquidHooks.Apply(log);
            Check(H5LiquidHooks.WaterRulesOn, "HY-0012: a new world's apply resets the breaker");
            H5LiquidHooks.Remove();
            Check(!H5LiquidHooks.WaterRulesOn, "HY-0012: removed, the water rules read as off");
            Check(new[] { spread, remove, update, label, feed, flowDir, wheel, replace }.All(m => !PatchedBy(m, Id, "prefix") && !PatchedBy(m, Id, "postfix")),
                "Remove unpatches every server hook");

            var tick = AccessTools.DeclaredMethod(typeof(BlockWaterflowing), nameof(BlockWaterflowing.OnAsyncClientParticleTick),
                new[] { typeof(Vintagestory.API.Client.IAsyncParticleManager), typeof(BlockPos), typeof(float), typeof(float) });
            C1RapidFoam.Apply(log);
            Check(PatchedBy(tick, "hydrology.client", "prefix"), "C1: BlockWaterflowing.OnAsyncClientParticleTick prefix");
            C1RapidFoam.Remove();
            Check(!PatchedBy(tick, "hydrology.client", "prefix"), "C1: Remove unpatches it");

            // the chunk pack fix's targets (applying it needs a running server's events); the game has the engine assembly
            // loaded, this process loads it first
            Assembly.Load("VintagestoryLib");
            var chunk = GamePatches.TypeByName(log, "chunk test", "Vintagestory.Common.WorldChunk");
            Check(chunk != null, "chunk fix: WorldChunk found");
            Check(chunk != null && AccessTools.DeclaredMethod(chunk, "Pack", Type.EmptyTypes)?.ReturnType == typeof(void)
                && AccessTools.DeclaredMethod(chunk, "TryCommitPackAndFree", new[] { typeof(int) })?.ReturnType == typeof(bool)
                && AccessTools.DeclaredMethod(chunk, "MarkModified", Type.EmptyTypes) != null, "chunk fix: Pack, TryCommitPackAndFree, MarkModified");
            Check(chunk != null && GamePatches.Field<object>(log, "chunk test", chunk, "packUnpackLock") != null
                && GamePatches.Field<long>(log, "chunk test", chunk, "lastReadOrWrite") != null
                && new[] { "blocksCompressedTmp", "lightCompressedTmp", "lightSatCompressedTmp", "fluidsCompressedTmp" }
                    .All(f => GamePatches.Field<byte[]>(log, "chunk test", chunk, f) != null), "chunk fix: its six fields");
            Check(log.Warnings("chunk test") == 0, "chunk fix: nothing logged off");

            // P2: the chunk fix applied ("on", as P3 may leave "auto" off on this version) and removed again
            var chunkLog = new TestLogger();
            var chunkHarmony = new Harmony("hydrology.registrytest.chunk");
            var api = DispatchProxy.Create<Vintagestory.API.Server.ICoreServerAPI, FakeApi>();
            ((FakeApi)(object)api).Events = DispatchProxy.Create<Vintagestory.API.Server.IServerEventAPI, FakeEvents>();
            Hydrology.Engine.EngineChunkPackFix.Apply(chunkHarmony, api, "on", chunkLog);
            var pack = chunk == null ? null : AccessTools.DeclaredMethod(chunk, "Pack", Type.EmptyTypes);
            var commit = chunk == null ? null : AccessTools.DeclaredMethod(chunk, "TryCommitPackAndFree", new[] { typeof(int) });
            var marked = chunk == null ? null : AccessTools.DeclaredMethod(chunk, "MarkModified", Type.EmptyTypes);
            string cid = chunkHarmony.Id;
            Check(pack != null && PatchedBy(pack, cid, "prefix") && PatchedBy(pack, cid, "finalizer")
                && commit != null && PatchedBy(commit, cid, "prefix") && PatchedBy(commit, cid, "finalizer")
                && marked != null && PatchedBy(marked, cid, "postfix"), "chunk fix: Pack, TryCommitPackAndFree and MarkModified patched");
            Check(chunkLog.Lines.Any(l => l.text.Contains("chunk pack fix applied")) && !chunkLog.Lines.Any(l => l.type == EnumLogType.Warning || l.type == EnumLogType.Error),
                "chunk fix: applied with no warning or error: " + string.Join(" | ", chunkLog.Lines.Select(l => l.text)));
            chunkHarmony.UnpatchAll(cid);
            Check(new[] { pack, commit, marked }.All(m => m == null || Info(m) == null || !Info(m).Owners.Contains(cid)), "chunk fix: removed again");

            ILBodies(new[] { (spread, "TrySpreadDownwards"), (remove, "RemoveOtherLowerNeighbours"), (update, "OnDelayedWaterUpdateCheck"),
                (label, "GetLiquidBlockId"), (feed, "GetMaxNeighbourLiquidLevel"), (flowDir, "updateOwnFlowDir"), (wheel, "CheckWater"),
                (replace, "ReplaceRapidWater"), (pack, "WorldChunk.Pack"), (commit, "WorldChunk.TryCommitPackAndFree"), (marked, "WorldChunk.MarkModified"), (tick, "OnAsyncClientParticleTick") });
            Console.WriteLine("real targets: H5 water rules and refinements, H8 and the wheel's cells, C1 and the chunk fix patched and removed; IL bodies compared");
        }

        /// <summary>
        /// P3: "auto" applies the chunk fix on this game, and its idle check against the real WorldChunk. The game stores
        /// Environment.TickCount (1.22) or TickCount64 (1.23) in lastReadOrWrite; each case is tried in both forms at pack
        /// ticks around TickCount's wraps (24.8 and 49.7 days of uptime).
        /// </summary>
        static void ChunkFixClock()
        {
            var fix = typeof(Hydrology.Engine.EngineChunkPackFix);
            var applies = fix.GetMethod("AutoApplies", BindingFlags.Public | BindingFlags.Static);
            var versions = new (string v, bool on)[] { ("1.21.6", true), ("1.22.7", true), ("1.23.0-pre.3", true), ("1.23.0", true),
                ("1.23.9", true), ("1.24.0", false), ("2.0.0", false), ("2.22.0", false), ("x", false) };
            Check(applies != null && versions.All(c => (bool)applies.Invoke(null, new object[] { c.v }) == c.on),
                "chunk fix: \"auto\" applies up to game 1.23.x" + (applies == null ? " (no AutoApplies)" : ": " +
                string.Join(", ", versions.Where(c => (bool)applies.Invoke(null, new object[] { c.v }) != c.on).Select(c => c.v + " wrong"))));

            var log = new TestLogger();
            var harmony = new Harmony("hydrology.registrytest.chunkclock");
            var api = DispatchProxy.Create<Vintagestory.API.Server.ICoreServerAPI, FakeApi>();
            ((FakeApi)(object)api).Events = DispatchProxy.Create<Vintagestory.API.Server.IServerEventAPI, FakeEvents>();
            Hydrology.Engine.EngineChunkPackFix.Apply(harmony, api, "auto", log);
            Check(log.Lines.Any(l => l.text.Contains("chunk pack fix applied")), $"chunk fix: \"auto\" applies it on game {GamePatches.RunningGameVersion()}: " +
                string.Join(" | ", log.Lines.Select(l => l.text)));

            var type = Assembly.Load("VintagestoryLib").GetType("Vintagestory.Server.ServerChunk");
            var world = type?.BaseType;
            var chunk = type == null ? null : RuntimeHelpers.GetUninitializedObject(type);
            var pack = world?.GetMethod("Pack", Type.EmptyTypes);
            var commit = world?.GetMethod("TryCommitPackAndFree", new[] { typeof(int) });
            var marked = world?.GetMethod("MarkModified", Type.EmptyTypes);
            var last = world?.GetField("lastReadOrWrite");
            if (chunk == null || pack == null || commit == null || marked == null || last == null || Info(pack)?.Owners.Contains(harmony.Id) != true)
            {
                Check(false, "chunk fix clock: a server chunk to try it on, with the fix applied");
                harmony.UnpatchAll(harmony.Id);
                return;
            }
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            world.GetField("packUnpackLock", any).SetValue(chunk, new object());
            var stampType = fix.GetNestedType("Stamp", BindingFlags.NonPublic);
            var stamps = fix.GetField("stamps", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            object Stamp() { var a = new object[] { chunk, null }; stamps.GetType().GetMethod("TryGetValue").Invoke(stamps, a); return a[1]; }
            var packTick = stampType.GetField("PackTick");
            long PackTick() => Convert.ToInt64(packTick.GetValue(Stamp()));

            long t0 = Environment.TickCount64;
            pack.Invoke(chunk, null);
            long t1 = Environment.TickCount64;
            Check(Stamp() != null && packTick.FieldType == typeof(long) && PackTick() >= t0 && PackTick() <= t1,
                $"chunk fix clock: Pack notes Environment.TickCount64 ({packTick.FieldType.Name} {PackTick()}, clock {t0}-{t1})");

            // arms a packed copy and commits it; true when the fix refused it (vanilla's own idle check is off: chunkTTL 0)
            bool Refused(long tick, long lastStored)
            {
                foreach (var f in new[] { "blocksCompressedTmp", "lightCompressedTmp", "lightSatCompressedTmp", "fluidsCompressedTmp" })
                    world.GetField(f).SetValue(chunk, new byte[1]);
                var s = Stamp();
                stampType.GetField("PackWrites").SetValue(s, stampType.GetField("Writes").GetValue(s));
                stampType.GetField("Packed").SetValue(s, true);
                packTick.SetValue(s, packTick.FieldType == typeof(long) ? tick : (object)unchecked((int)tick));
                last.SetValue(chunk, lastStored);
                long before = HydrologyStats.PackCommitsRefused;
                bool committed = (bool)commit.Invoke(chunk, new object[] { 0 });
                return HydrologyStats.PackCommitsRefused == before + 1 && !committed;
            }

            // the game's own clock: a MarkModified after the pack is a use; a pack 5 s after it is not
            marked.Invoke(chunk, null);
            long stored = (long)last.GetValue(chunk);
            Check(Refused(PackTick(), stored), $"chunk fix clock: a write after the pack (game clock {stored}) drops the copy");
            Check(!Refused(Environment.TickCount64 + 5000, stored), $"chunk fix clock: a write 5 s before the pack (game clock {stored}) keeps it");

            var ticks = new long[] { 5_000_000, int.MaxValue - 300L, uint.MaxValue - 300L, 30L * 86_400_000, 60L * 86_400_000 + 123 };
            foreach (var (form, store) in new (string, System.Func<long, long>)[] { ("TickCount64 (1.23)", t => t), ("TickCount (1.22)", t => unchecked((int)t)) })
            {
                var wrong = new List<string>();
                foreach (long p in ticks)
                {
                    if (!Refused(p, store(p + 600))) wrong.Add($"{p}: a use 600 ms after kept the copy");
                    if (!Refused(p, store(p - 500))) wrong.Add($"{p}: a use 500 ms before (inside the margin) kept it");
                    if (Refused(p, store(p - 2000))) wrong.Add($"{p}: a use 2 s before dropped it");
                }
                Check(wrong.Count == 0, $"chunk fix clock: the idle check with lastReadOrWrite from {form}, across the int wrap: " + string.Join("; ", wrong));
            }
            harmony.UnpatchAll(harmony.Id);
            HydrologyStats.Reset();
            Console.WriteLine("chunk fix clock: \"auto\" applied and the idle check tried on this game's WorldChunk");
        }

        // Earth's query, bound by hand: a river column (x 10) with its bed at 96 and its water surface at 114
        delegate bool RiverAtFn(int x, int z, out bool rapids, out double slope, out double discharge);
        delegate bool RiverSpanFn(int x, int z, out int bed, out int waterTop);
        static bool FakeRiverAt(int x, int z, out bool rapids, out double slope, out double discharge)
        { rapids = false; slope = 0.001; discharge = 100; return x == 10; }
        static int FakeFlowAt(int x, int z) => x == 10 ? 2 : -1;
        static bool FakeSpanAt(int x, int z, out int bed, out int waterTop) { bed = 96; waterTop = 114; return x == 10; }
        static int spanCalls;
        // fails on its first call only (a transient error in Earth)
        static bool FlakySpanAt(int x, int z, out int bed, out int waterTop)
        {
            if (spanCalls++ == 0) throw new InvalidOperationException("transient");
            return FakeSpanAt(x, z, out bed, out waterTop);
        }
        // a chute column whose bed Earth puts over its surface
        static bool InvertedSpanAt(int x, int z, out int bed, out int waterTop) { bed = 115; waterTop = 114; return x == 10; }
        // Earth 2.0.0-rc.3's "not ready yet", matched by name (Earth's is EarthMap.Core.RiverQueryNotReadyException)
        sealed class RiverQueryNotReadyException : InvalidOperationException { public RiverQueryNotReadyException() : base("not ready") { } }
        static int notReadyCalls;
        // not ready on its first two calls, then answers
        static bool NotReadyThenRiverAt(int x, int z, out bool rapids, out double slope, out double discharge)
        {
            if (notReadyCalls++ < 2) throw new RiverQueryNotReadyException();
            return FakeRiverAt(x, z, out rapids, out slope, out discharge);
        }
        static bool NeverReadyAt(int x, int z, out bool rapids, out double slope, out double discharge) => throw new RiverQueryNotReadyException();
        static bool SlowNotReadyAt(int x, int z, out bool rapids, out double slope, out double discharge)
        {
            System.Threading.Thread.Sleep(1500);
            throw new RiverQueryNotReadyException();
        }
        static bool NoRiverAt(int x, int z, out bool rapids, out double slope, out double discharge) { rapids = false; slope = discharge = 0; return false; }
        static string lateEnd;
        static Action meanwhile;
        static bool LateAt(int x, int z, out bool rapids, out double slope, out double discharge)
        {
            meanwhile();
            if (lateEnd == "not ready") throw new RiverQueryNotReadyException();
            if (lateEnd == "an error") throw new InvalidOperationException("Earth broke");
            rapids = false; slope = 0; discharge = 100;
            return true;
        }
        static bool NotReadySpanAt(int x, int z, out int bed, out int waterTop) => throw new RiverQueryNotReadyException();
        static bool ThrowingSpanAt(int x, int z, out int bed, out int waterTop) => throw new InvalidOperationException("Earth broke");

        /// <summary>
        /// F1: the reads that say whether Earth answered (RiverWater, RiverColumn and At with "answered"). Each says not
        /// answered for a not-ready RiverAt, a column resting after a failure, an unbound query and a not-ready or failing
        /// RiverSpanAt, and answered for a column Earth answered, river or not. The old reads take none of these for a river
        /// (HY-0037), and water over an unready span waits. The answered reads count Reads and CacheHits as the old ones do.
        /// </summary>
        static void RiverAnswers()
        {
            var q = typeof(EarthRiverQuery);
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;
            void Set(string field, object value) => q.GetField(field, hidden).SetValue(null, value);
            void Bind(string riverAt, string spanAt)
            {
                EarthRiverQuery.Unbind();
                Set("riverAt", Delegate.CreateDelegate(q.GetNestedType("RiverAtFn", BindingFlags.NonPublic), typeof(Program).GetMethod(riverAt, hidden)));
                Set("riverSpanAt", Delegate.CreateDelegate(q.GetNestedType("RiverSpanFn", BindingFlags.NonPublic), typeof(Program).GetMethod(spanAt, hidden)));
                q.GetProperty("Version").SetValue(null, 3);
            }
            var log = new TestLogger();
            Set("log", log);
            var breaker = (GamePatches.Breaker)q.GetField("Failures", hidden).GetValue(null);
            // each read as (its answer, answered), beside the old read it extends
            var reads = new (string name, System.Func<BlockPos, (bool value, bool answered)> read, System.Func<BlockPos, bool> old)[]
            {
                ("RiverWater", p => (EarthRiverQuery.RiverWater(p, out bool a), a), EarthRiverQuery.RiverWater),
                ("RiverColumn", p => (EarthRiverQuery.RiverColumn(p, out bool a), a), EarthRiverQuery.RiverColumn),
                ("At", p => (EarthRiverQuery.At(p, out _, out _, out _, out _, out bool a), a), p => EarthRiverQuery.At(p, out _, out _, out _, out _)),
            };
            var river = new BlockPos(10, 114, 0);
            foreach (var (name, read, _) in reads)
            {
                breaker.Reset(log);
                Bind(nameof(NeverReadyAt), nameof(FakeSpanAt));
                Check(!read(river).answered, $"answered {name}: a not-ready RiverAt is no answer");
                Bind(nameof(FailingColumnAt), nameof(ColumnSpanAt));
                var failing = new BlockPos(7, 60, 7);
                bool failed = read(failing).answered, rested = read(failing).answered;
                Check(!failed && !rested, $"answered {name}: a failing column, then the same column resting, is no answer ({failed}, {rested})");
                EarthRiverQuery.Unbind();
                Check(!read(river).answered, $"answered {name}: an unbound query is no answer");
                Bind(nameof(FakeRiverAt), nameof(NotReadySpanAt));
                Check(!read(river).answered, $"answered {name}: a not-ready span is no answer");
                Bind(nameof(FakeRiverAt), nameof(ThrowingSpanAt));
                Check(!read(river).answered, $"answered {name}: a failing span is no answer");
                Bind(nameof(FakeRiverAt), nameof(FakeSpanAt));
                var (no, noAnswered) = read(new BlockPos(11, 114, 0));
                var (yes, yesAnswered) = read(river);
                Check(!no && noAnswered && yes && yesAnswered, $"answered {name}: an answered column, no river and river ({no}/{noAnswered}, {yes}/{yesAnswered})");
            }
            foreach (string span in new[] { nameof(NotReadySpanAt), nameof(ThrowingSpanAt) })
            {
                Bind(nameof(FakeRiverAt), span);
                foreach (int y in new[] { 114, 130 })
                    Check(!EarthRiverQuery.RiverWater(new BlockPos(10, y, 0)) && !EarthRiverQuery.River(new BlockPos(10, y, 0)), $"{span}: no river at {y} without the span");
                Check(EarthRiverQuery.Defer(new BlockPos(10, 130, 0)) == (span == nameof(NotReadySpanAt)), $"{span}: water waits for a span that is not ready, not for one that fails");
            }
            // the counts: the same columns asked twice, by the old read and by the answered one
            foreach (var (name, read, old) in reads)
            {
                (long reads, long hits) Count(System.Func<BlockPos, bool> ask)
                {
                    Bind(nameof(ColumnRiverAt), nameof(ColumnSpanAt));
                    for (int round = 0; round < 2; round++) for (int x = -40; x < 40; x += 3) for (int z = -5; z < 5; z++) ask(new BlockPos(x, 55, z));
                    return (EarthRiverQuery.Reads, EarthRiverQuery.CacheHits);
                }
                var before = Count(old);
                var after = Count(p => read(p).value);
                Check(before == after && before.reads > 0 && before.hits > 0, $"answered {name}: Reads and CacheHits as the old read's ({before}, {after})");
            }
            EarthRiverQuery.Unbind();
            breaker.Reset(log);
            Set("log", null);
            Console.WriteLine("answered reads: no answer for not ready, resting, unbound and a failed span; the counts as before");
        }

        /// <summary>With Earth's RiverSpanAt the query answers only in the river's own water: for flowing water from its
        /// bed to two blocks above its surface (the ramp and a block of slack), for a source only up to the surface (rc.4);
        /// a wheel's answer needs its rim to reach that water (rc.4); a span that failed is asked again, not kept (rc.4); a
        /// span whose bed lies over its surface is no span (rc.4); without the span every height of a river column answers,
        /// as before.</summary>
        static int throwCalls;
        static bool ThrowingRiverAt(int x, int z, out bool rapids, out double slope, out double discharge)
        {
            throwCalls++;
            throw new InvalidOperationException("Earth broke");
        }
        static int countCalls;
        static bool CountingRiverAt(int x, int z, out bool rapids, out double slope, out double discharge)
        {
            countCalls++;
            rapids = false; slope = 0; discharge = 1;
            return true;
        }

        /// <summary>
        /// HY-0016: a column whose RiverAt throws is not asked again for a few seconds; 50 failures within a minute unbind the
        /// query (the rules run as without Earth), logged once; answers are kept per chunk and the least recently used chunk
        /// goes past the cache's size, so a wide area no longer empties the whole cache.
        /// </summary>
        static void QueryFailures()
        {
            var q = typeof(EarthRiverQuery);
            void Set(string field, object value) => q.GetField(field, BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, value);
            var riverAtType = q.GetNestedType("RiverAtFn", BindingFlags.NonPublic);
            var log = new TestLogger();
            EarthRiverQuery.Unbind();
            Set("log", log);
            Set("forgetVessels", (Action)H2Filling.ForgetWorldVessels);
            ((GamePatches.Breaker)q.GetField("Failures", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null)).Reset(log);
            Set("riverAt", Delegate.CreateDelegate(riverAtType, typeof(Program).GetMethod(nameof(ThrowingRiverAt), BindingFlags.NonPublic | BindingFlags.Static)));
            throwCalls = 0;
            for (int i = 0; i < 10; i++) EarthRiverQuery.River(new BlockPos(5, 100, 5));
            Check(throwCalls == 1, $"query failure: a throwing column is asked once, then rests ({throwCalls} calls for 10 questions)");
            Check(EarthRiverQuery.Active, "query failure: one failing column leaves the query bound");
            // Fable re-review: the legacy vessels answer (a world without hydrologyFlooding, vessels from Earth's "with the
            // river query" flag) is read again when the query is unbound, not kept on without the river guards
            var h2 = typeof(Hydrology.Rules.H2Filling);
            h2.GetField("worldVessels", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, true);
            h2.GetField("worldVesselsCheckedMs", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, 0L);
            for (int x = 0; x < GamePatches.MaxFaults; x++) EarthRiverQuery.River(new BlockPos(100 + x, 100, 5));
            Check(!EarthRiverQuery.Active, "query failure: 50 failures within a minute unbind the query");
            Check(!(bool)h2.GetField("worldVessels", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null)
                && (long)h2.GetField("worldVesselsCheckedMs", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null) == long.MinValue,
                "query failure: the cached vessels answer is dropped at once (the third re-review); the memo reset waits for the tick");
            Check(EarthRiverQuery.TakeUnbound() && !EarthRiverQuery.TakeUnbound(),
                "query failure: the game's next tick learns once that the query was unbound (it re-reads the vessels answer)");
            Hydrology.Rules.H2Filling.ResetWorld();
            Check(!(bool)h2.GetField("worldVessels", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null),
                "query failure: the reset the tick runs drops the remembered vessels answer");
            Check(log.Lines.Count(l => l.text.Contains("keeps failing")) == 1, "query failure: the unbinding is logged once");

            EarthRiverQuery.Unbind();
            Set("riverAt", Delegate.CreateDelegate(riverAtType, typeof(Program).GetMethod(nameof(CountingRiverAt), BindingFlags.NonPublic | BindingFlags.Static)));
            countCalls = 0;
            // 4 columns in each of more chunks than the cache keeps
            int chunks = (int)typeof(EarthRiverQuery).GetField("MaxChunks", BindingFlags.NonPublic | BindingFlags.Static).GetRawConstantValue() + 44;
            for (int c = 0; c < chunks; c++) for (int k = 0; k < 4; k++) EarthRiverQuery.River(new BlockPos(c * 32 + k, 100, 0));
            int first = countCalls;
            EarthRiverQuery.River(new BlockPos((chunks - 1) * 32, 100, 0));
            Check(countCalls == first, "cache: a recent chunk is still answered from the cache");
            EarthRiverQuery.River(new BlockPos(0, 100, 0));
            Check(countCalls == first + 1, "cache: the least recently used chunk was evicted and is asked again");
            // 70,000 columns in a few chunks no longer empty the cache: 4 x 4 chunks hold 16,384 columns
            countCalls = 0;
            EarthRiverQuery.Unbind();
            Set("riverAt", Delegate.CreateDelegate(riverAtType, typeof(Program).GetMethod(nameof(CountingRiverAt), BindingFlags.NonPublic | BindingFlags.Static)));
            for (int x = 0; x < 128; x++) for (int z = 0; z < 128; z++) EarthRiverQuery.River(new BlockPos(x, 100, z));
            int filled = countCalls;
            for (int x = 0; x < 128; x++) for (int z = 0; z < 128; z++) EarthRiverQuery.River(new BlockPos(x, 100, z));
            Check(filled == 16384 && countCalls == filled, $"cache: 16,384 columns asked once each ({filled}, then {countCalls - filled} more)");
            EarthRiverQuery.Unbind();
        }

        /// <summary>
        /// F3 (HY-0033): a column marked not ready again long after its last mark starts a new wait instead of counting from
        /// its old first mark; a late retry inside a wait keeps counting; past a few thousand columns the forgotten ones are
        /// swept; a new world logs the dam-mark cap again. Time is set through the memo's own entries.
        /// </summary>
        static void NotReadyMemo()
        {
            var q = typeof(EarthRiverQuery);
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;
            var log = new TestLogger();
            EarthRiverQuery.Unbind();
            q.GetField("log", hidden).SetValue(null, log);
            q.GetField("riverAt", hidden).SetValue(null, Delegate.CreateDelegate(q.GetNestedType("RiverAtFn", BindingFlags.NonPublic),
                typeof(Program).GetMethod(nameof(NeverReadyAt), hidden)));
            q.GetProperty("Version").SetValue(null, 3);
            var waiting = (System.Collections.IDictionary)q.GetField("notReady", hidden).GetValue(null);
            static long Key(BlockPos p) => ((long)p.X << 32) ^ (uint)p.Z;
            long now = Environment.TickCount64, longAgo = now - 2 * EarthRiverQuery.MaxWaitMs;

            var at = new BlockPos(20, 114, 0);
            waiting[Key(at)] = (longAgo, longAgo - 1000);
            Check(EarthRiverQuery.Defer(at), "not-ready memo: a column marked again long after waits anew, not past the minute at once");
            Check(log.Warnings("not been ready for a minute") == 0, "not-ready memo: no minute warning for a new wait");
            var late = new BlockPos(21, 114, 0);
            waiting[Key(late)] = (now - EarthRiverQuery.RetryMs - 500, now - EarthRiverQuery.MaxWaitMs - 1000);
            Check(!EarthRiverQuery.Defer(late), "not-ready memo: a retry a little late still counts the wait from its first mark");

            // HY-0039: a call as long as the rest of the ten seconds is part of the wait
            q.GetField("riverAt", hidden).SetValue(null, Delegate.CreateDelegate(q.GetNestedType("RiverAtFn", BindingFlags.NonPublic),
                typeof(Program).GetMethod(nameof(SlowNotReadyAt), hidden)));
            var slow = new BlockPos(23, 114, 0);
            now = Environment.TickCount64;
            waiting[Key(slow)] = (now - 9 * EarthRiverQuery.RetryMs, now - EarthRiverQuery.MaxWaitMs - 1000);
            Check(!EarthRiverQuery.Defer(slow), "not-ready memo: slow calls do not start the minute again");

            // HY-0039: the next world is bound while the last one's answer is still under way
            foreach (string end in new[] { "an answer", "not ready", "an error" })
            {
                void Bind(string at)
                {
                    EarthRiverQuery.Unbind();
                    q.GetField("riverAt", hidden).SetValue(null, Delegate.CreateDelegate(q.GetNestedType("RiverAtFn", BindingFlags.NonPublic), typeof(Program).GetMethod(at, hidden)));
                    q.GetProperty("Version").SetValue(null, 3);
                }
                lateEnd = end;
                meanwhile = () => Bind(nameof(NoRiverAt));
                Bind(nameof(LateAt));
                var col = new BlockPos(24, 114, 0);
                EarthRiverQuery.River(col);
                var failed = (System.Collections.IDictionary)q.GetField("failedUntil", hidden).GetValue(null);
                Check(waiting.Count == 0 && failed.Count == 0 && !EarthRiverQuery.River(col) && EarthRiverQuery.Reads == 1,
                    $"a new world: {end} of the last one's Earth is not kept ({waiting.Count} waiting, {failed.Count} failed, {EarthRiverQuery.Reads} reads)");
            }

            EarthRiverQuery.Unbind();
            q.GetField("riverAt", hidden).SetValue(null, Delegate.CreateDelegate(q.GetNestedType("RiverAtFn", BindingFlags.NonPublic),
                typeof(Program).GetMethod(nameof(NeverReadyAt), hidden)));
            var live = new BlockPos(-5, 114, -5);
            waiting[Key(live)] = (now, now);
            for (int i = 0; i < 5000; i++) waiting[Key(new BlockPos(1000 + i, 114, 3))] = (longAgo, longAgo);
            EarthRiverQuery.Defer(new BlockPos(22, 114, 0));
            Check(waiting.Count == 2 && waiting.Contains(Key(live)) && waiting.Contains(Key(new BlockPos(22, 114, 0))),
                $"not-ready memo: past the cap, forgotten columns are swept and waiting ones kept ({waiting.Count} left of 5,002)");
            EarthRiverQuery.Unbind();
            q.GetField("log", hidden).SetValue(null, null);

            var capLogged = typeof(DamMarks).GetField("markCapLogged", hidden);
            capLogged.SetValue(null, true);
            PondDrains.ResetWorld();
            Check(!(bool)capLogged.GetValue(null), "dam marks: a new world logs the mark cap again");
            Console.WriteLine("not-ready memo: a late mark starts anew, forgotten columns swept; the mark cap logged per world");
        }

        // R3: a column's answer as Earth would give it, different in every field from its neighbours'
        static int cacheCalls;
        static bool ColumnAnswer(int x, int z, out bool rapids, out double slope, out double discharge)
        {
            rapids = ((x ^ z) & 1) == 0; slope = x * 0.001 + z * 1e-7; discharge = z * 2.5 - x;
            return ((x + 3 * z) % 5 + 5) % 5 != 0;
        }
        static bool ColumnRiverAt(int x, int z, out bool rapids, out double slope, out double discharge)
        {
            cacheCalls++;
            return ColumnAnswer(x, z, out rapids, out slope, out discharge);
        }
        static int ColumnFlowAt(int x, int z) => ((x * 7 + z) % 8 + 8) % 8;
        static bool ColumnSpanAt(int x, int z, out int bed, out int waterTop) { bed = 50 + ((x + z) & 7); waterTop = bed + 10; return true; }
        static bool FailingColumnAt(int x, int z, out bool rapids, out double slope, out double discharge)
        {
            cacheCalls++;
            if (x == 7 && z == 7) throw new InvalidOperationException("Earth broke here");
            return ColumnAnswer(x, z, out rapids, out slope, out discharge);
        }

        const int RiverFarX = 1 << 20;

        static bool RiverFarAt(int x, int z, out bool rapids, out double slope, out double discharge) =>
            AllRiverAt(x, z, out rapids, out slope, out discharge) && x >= RiverFarX;

        static bool AllRiverAt(int x, int z, out bool rapids, out double slope, out double discharge)
        {
            rapids = false; slope = 0.01; discharge = 5;
            return true;
        }

        /// <summary>
        /// R3: the real EarthRiverQuery cache before its column and chunk keys go through one helper. Every field of a column's
        /// answer comes back from the cache as Earth gave it, for columns on both sides of 0 and of chunk edges, and none takes
        /// another's answer; the cache holds so many chunks and river answers and evicts the least recently used quarter past that; a column
        /// whose RiverAt threw rests 5 s (its neighbour in the same chunk is still asked), is asked again when the rest is
        /// over, and the list of resting columns is cleared past 256 x 1,024 entries.
        /// </summary>
        static void CacheCases()
        {
            var q = typeof(EarthRiverQuery);
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;
            void Set(string field, object value) => q.GetField(field, hidden).SetValue(null, value);
            void Bind(string riverAt)
            {
                EarthRiverQuery.Unbind();
                Set("riverAt", Delegate.CreateDelegate(q.GetNestedType("RiverAtFn", BindingFlags.NonPublic), typeof(Program).GetMethod(riverAt, hidden)));
                Set("riverFlowAt", (System.Func<int, int, int>)ColumnFlowAt);
                Set("riverSpanAt", Delegate.CreateDelegate(q.GetNestedType("RiverSpanFn", BindingFlags.NonPublic), typeof(Program).GetMethod(nameof(ColumnSpanAt), hidden)));
                q.GetProperty("Version").SetValue(null, 3);
            }
            var log = new TestLogger();
            Set("log", log);
            ((GamePatches.Breaker)q.GetField("Failures", hidden).GetValue(null)).Reset(log);

            // round trip
            Bind(nameof(ColumnRiverAt));
            var columns = new List<(int x, int z)>();
            foreach (int x in new[] { -30_000_001, -65, -33, -32, -31, -1, 0, 1, 31, 32, 33, 1023, 1024, 30_000_001 })
                foreach (int z in new[] { -32, -1, 0, 1, 31, 32, 40_000 })
                    columns.Add((x, z));
            // the cached answer of a column against Earth's own: false if any field differs
            bool Same(int x, int z)
            {
                bool river = ColumnAnswer(x, z, out bool rapids, out double slope, out double discharge);
                ColumnSpanAt(x, z, out int bed, out _);
                bool got = EarthRiverQuery.At(new BlockPos(x, bed + 1, z), out bool r, out double s, out double d, out int flow);
                return got == river && (!river || r == rapids && s == slope && d == discharge && flow == ColumnFlowAt(x, z));
            }
            int wrong = columns.Count(c => !Same(c.x, c.z));
            int calls = cacheCalls;
            long hits = EarthRiverQuery.CacheHits;
            int changed = columns.Count(c => !Same(c.x, c.z));
            Check(wrong == 0 && changed == 0, $"cache: every column's answer is Earth's and comes back the same ({wrong} wrong, {changed} changed of {columns.Count})");
            Check(cacheCalls == calls && EarthRiverQuery.CacheHits - hits == columns.Count,
                $"cache: the second round is answered from the cache ({cacheCalls - calls} asked again, {EarthRiverQuery.CacheHits - hits} hits)");

            // eviction at the limit: the least recently used quarter goes
            Bind(nameof(ColumnRiverAt));
            var cache = (System.Collections.IDictionary)q.GetField("cache", hidden).GetValue(null);
            int limit = (int)q.GetField("MaxChunks", hidden).GetRawConstantValue(), gone = limit / 4 + 1;
            void Ask(int c) => EarthRiverQuery.River(new BlockPos(c * 32 - 4096, 60, -40));
            int AskedAgain(int from, int to)
            {
                int before = cacheCalls;
                for (int c = from; c < to; c++) Ask(c);
                return cacheCalls - before;
            }
            for (int c = 0; c < limit; c++) Ask(c);
            int again = AskedAgain(0, limit);
            Check(again == 0 && cache.Count == limit, $"cache: {limit} chunks are all kept ({again} asked again, {cache.Count} chunks)");
            // a read refreshes its chunk: least recently used, not first in
            Ask(0);
            Ask(limit);
            Check(cache.Count == limit + 1 - gone, $"cache: one more chunk evicts a quarter ({cache.Count} chunks)");
            again = AskedAgain(gone + 1, limit + 1) + AskedAgain(0, 1);
            Check(again == 0, $"cache: the newest chunks and the one read again stay ({again} asked again)");
            again = AskedAgain(1, gone + 1);
            Check(again == gone, $"cache: the chunks read longest ago are the ones evicted ({again} of {gone} asked again)");
            // full of rivers: the river answers have a limit of their own
            Bind(nameof(AllRiverAt));
            int rivers = (int)q.GetField("MaxRivers", hidden).GetRawConstantValue(), most = 0;
            for (int c = 0; c < rivers / 1024 + 64; c++)
                for (int n = 0; n < 1024; n++)
                {
                    EarthRiverQuery.River(new BlockPos(c * 32 + (n & 31), 60, n >> 5));
                    most = Math.Max(most, (int)q.GetField("riversKept", hidden).GetValue(null));
                }
            int kept = 0;
            foreach (var c in cache.Values) kept += ((System.Collections.ICollection)c.GetType().GetField("rivers").GetValue(c)).Count;
            Check(most == rivers && kept == (int)q.GetField("riversKept", hidden).GetValue(null), $"cache: at most {rivers} river answers are kept (most {most}, now {kept})");
            // every chunk kept, the oldest without a river: making room frees river answers too, so the next reads need none
            Bind(nameof(RiverFarAt));
            int full = rivers / 1024, dry = limit - full;
            for (int c = 0; c < dry; c++) EarthRiverQuery.River(new BlockPos(c * 32, 60, 0));
            for (int c = 0; c < full; c++)
                for (int n = 0; n < 1024; n++) EarthRiverQuery.River(new BlockPos(RiverFarX + c * 32 + (n & 31), 60, n >> 5));
            int before = (int)q.GetField("riversKept", hidden).GetValue(null);
            EarthRiverQuery.River(new BlockPos(-32, 60, 0));
            int after = (int)q.GetField("riversKept", hidden).GetValue(null);
            Check(before == rivers && after <= rivers * 3 / 4, $"cache: full of both, making room frees river answers ({before} to {after})");

            // a failed column rests
            Bind(nameof(FailingColumnAt));
            ((GamePatches.Breaker)q.GetField("Failures", hidden).GetValue(null)).Reset(log);
            var failed = (Dictionary<long, long>)q.GetField("failedUntil", hidden).GetValue(null);
            long key = ((long)7 << 32) ^ (uint)7;
            calls = cacheCalls;
            long t0 = Environment.TickCount64;
            EarthRiverQuery.River(new BlockPos(7, 60, 7));
            long t1 = Environment.TickCount64;
            Check(failed.TryGetValue(key, out long until) && until >= t0 + 5000 && until <= t1 + 5000, $"failed column: it rests 5 s ({until - t0} ms)");
            for (int i = 0; i < 5; i++) EarthRiverQuery.River(new BlockPos(7, 60, 7));
            Check(cacheCalls == calls + 1, $"failed column: not asked while it rests ({cacheCalls - calls} calls)");
            EarthRiverQuery.River(new BlockPos(8, 60, 7));
            Check(cacheCalls == calls + 2 && EarthRiverQuery.Active, "failed column: its neighbour in the same chunk is asked");
            failed[key] = Environment.TickCount64 - 1;
            EarthRiverQuery.River(new BlockPos(7, 60, 7));
            Check(cacheCalls == calls + 3 && failed.TryGetValue(key, out until) && until > Environment.TickCount64, "failed column: asked again once the rest is over, and rests again");
            foreach (int dummies in new[] { 256 * 1024 - 1, 256 * 1024 })
            {
                failed.Clear();
                for (int i = 0; i < dummies; i++) failed[((long)(i + 1_000_000) << 32) ^ (uint)i] = long.MaxValue;
                EarthRiverQuery.River(new BlockPos(7, 60, 7));
                int expect = dummies == 256 * 1024 ? 1 : 256 * 1024;
                Check(failed.Count == expect && failed.ContainsKey(key), $"failed column: {dummies} resting, one more: {failed.Count} kept (expected {expect})");
            }
            Check(EarthRiverQuery.Active, "failed column: a few failures leave the query bound");
            EarthRiverQuery.Unbind();
            Set("log", null);
            Console.WriteLine("cache: answers come back whole, the newest chunks kept, a failed column rests 5 s");
        }

        /// <summary>
        /// R5: EarthRiverQuery.Bind through HydrologySystem.BindQuery, the call the game makes at RunGame, against fake Earth
        /// mod systems: the mod system asked by name, the version read and capped, the optional flow and span bound or not,
        /// the unbinding, and the cached vessels answer dropped when 50 failures unbind the query.
        /// </summary>
        static void BindCases()
        {
            var loader = DispatchProxy.Create<IModLoader, FakeLoader>();
            var api = DispatchProxy.Create<Vintagestory.API.Server.ICoreServerAPI, FakeApi>();
            ((FakeApi)(object)api).Loader = loader;
            var fake = (FakeLoader)(object)loader;
            var at = new BlockPos(10, 100, 0);
            TestLogger Bind(ModSystem earth)
            {
                var log = new TestLogger();
                fake.Earth = earth;
                fake.Asked.Clear();
                HydrologySystem.BindQuery(api, log);
                return log;
            }
            int Warnings(TestLogger log) => log.Lines.Count(l => l.type == EnumLogType.Warning);

            var none = Bind(null);
            Check(fake.Asked.SequenceEqual(new[] { "EarthMap.EarthMapSystem" }), $"bind: Earth's mod system is asked by its full name ({string.Join(", ", fake.Asked)})");
            Check(!EarthRiverQuery.Active && Warnings(none) == 0, "bind: without Earth the query is not bound, with no warning");

            var earth = new FakeEarth();
            var log3 = Bind(earth);
            Check(EarthRiverQuery.Active && EarthRiverQuery.Version == 3, $"bind: Earth's version 3 binds as 3 ({EarthRiverQuery.Version})");
            Check(log3.Lines.Any(l => l.type == EnumLogType.Notification && l.text.Contains("(with the river's flow)") && l.text.Contains("(with its span")),
                "bind: the line says the flow and the span are bound");
            Check(EarthRiverQuery.River(at) && earth.RiverCalls == 1, $"bind: a question reaches Earth's RiverAt ({earth.RiverCalls} calls)");

            Bind(new FakeEarthNoFlow());
            Check(EarthRiverQuery.Active && EarthRiverQuery.Version == 1, $"bind: an Earth without RiverFlowAt reads as version 1 ({EarthRiverQuery.Version})");

            var log4 = Bind(new FakeEarth { Version = 4 });
            Check(EarthRiverQuery.Active && EarthRiverQuery.Version == 3 && Warnings(log4) == 1,
                $"bind: a newer version 4 reads as 3, with one warning ({EarthRiverQuery.Version}, {Warnings(log4)} warnings)");

            Bind(new FakeEarth { Version = 0 });
            Check(!EarthRiverQuery.Active, "bind: version 0 leaves the query unbound");
            var thrown = Bind(new FakeEarth { ThrowVersion = true });
            Check(!EarthRiverQuery.Active && Warnings(thrown) == 1, $"bind: an unreadable version leaves it unbound, with one warning ({Warnings(thrown)})");

            earth = new FakeEarth();
            Bind(earth);
            EarthRiverQuery.River(at);
            EarthRiverQuery.River(at);
            Check(EarthRiverQuery.Reads == 1 && EarthRiverQuery.CacheHits == 1, $"bind: one read, then the cache ({EarthRiverQuery.Reads}, {EarthRiverQuery.CacheHits})");
            EarthRiverQuery.Unbind();
            int calls = earth.RiverCalls;
            Check(!EarthRiverQuery.Active && EarthRiverQuery.Version == 0 && EarthRiverQuery.Reads == 0 && EarthRiverQuery.CacheHits == 0,
                "unbind: not active, version 0, the counts at 0");
            Check(!EarthRiverQuery.River(at) && earth.RiverCalls == calls, "unbind: a later question does not reach Earth");

            // the vessels callback: 50 failures within a minute unbind the query and drop the cached vessels answer
            var h2 = typeof(H2Filling);
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;
            earth = new FakeEarth();
            Bind(earth);
            h2.GetField("worldVessels", hidden).SetValue(null, true);
            h2.GetField("worldVesselsCheckedMs", hidden).SetValue(null, 0L);
            earth.ThrowRiver = true;
            for (int x = 0; x < GamePatches.MaxFaults; x++) EarthRiverQuery.River(new BlockPos(100 + x, 100, 5));
            Check(!EarthRiverQuery.Active, "bind: 50 failures within a minute unbind the query");
            Check(!(bool)h2.GetField("worldVessels", hidden).GetValue(null) && (long)h2.GetField("worldVesselsCheckedMs", hidden).GetValue(null) == long.MinValue,
                "bind: the unbinding drops the cached vessels answer");
            Check(EarthRiverQuery.TakeUnbound() && !EarthRiverQuery.TakeUnbound(), "bind: the next tick learns once that the query was unbound");

            // the parameters themselves: the newest version read and the callback the failure unbinding runs
            var plain = new FakeEarth();
            fake.Earth = plain;
            int forgot = 0;
            EarthRiverQuery.Bind(api, new TestLogger(), 2, () => forgot++);
            Check(EarthRiverQuery.Active && EarthRiverQuery.Version == 2, $"bind: with 2 the newest it reads, version 3 reads as 2 ({EarthRiverQuery.Version})");
            EarthRiverQuery.Unbind();
            Check(forgot == 0, "bind: a plain unbind does not run the callback");
            EarthRiverQuery.Bind(api, new TestLogger(), 2, () => forgot++);
            plain.ThrowRiver = true;
            for (int x = 0; x < GamePatches.MaxFaults; x++) EarthRiverQuery.River(new BlockPos(200 + x, 100, 5));
            Check(!EarthRiverQuery.Active && forgot == 1, $"bind: the failure unbinding runs the callback once ({forgot})");
            EarthRiverQuery.TakeUnbound();
            EarthRiverQuery.Unbind();
            H2Filling.ResetWorld();
            Console.WriteLine("bind: Earth's query bound through HydrologySystem against fake Earths, unbound, and the vessels answer dropped");
        }

        /// <summary>
        /// R5: /hydrology stats' text (HydrologySystem.StatsText), every counter set to its own value, two drains running and
        /// three river pools filling. The drains and pools are found by their nested types' names, so the case names none of
        /// the types that own them.
        /// </summary>
        static void SummaryCase()
        {
            var culture = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var values = new Dictionary<string, long>
            {
                ["Updates"] = 101, ["Ticks"] = 3 * Stopwatch.Frequency / 2, ["DrainsRefused"] = 103, ["RemovalsRefused"] = 104,
                ["Filled"] = 105, ["FilledVessels"] = 106, ["VesselsRefused"] = 107, ["FilledPockets"] = 108, ["Unheld"] = 109,
                ["Unsupplied"] = 110, ["FedChannel"] = 111, ["DamsWoken"] = 112, ["DamLayers"] = 113, ["DamSources"] = 114, ["DamBlocksWashed"] = 137, ["StreamCells"] = 138, ["StreamSources"] = 139,
                ["EdgeWakes"] = 115, ["DrainSourcesRefused"] = 116, ["Released"] = 117, ["ReleasedCells"] = 118,
                ["ReleaseAbsorbed"] = 119, ["ReleaseKept"] = 120, ["VesselsInRiverRefused"] = 121, ["RapidSourcesByQuery"] = 122,
                ["FlowLabelsKept"] = 123, ["WheelsRaised"] = 124, ["QueryWaits"] = 125, ["LabelsKeptWaiting"] = 126,
                ["PackCommitsRefused"] = 127, ["Refilled"] = 128, ["SourcesDrained"] = 129, ["Labelled"] = 130, ["Relaxed"] = 131,
                ["MadeFalling"] = 132, ["RapidSources"] = 133, ["RapidSourcesReverted"] = 134, ["MadeRapid"] = 135, ["MadeOrdinary"] = 136,
            };
            var counters = typeof(HydrologyStats).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.FieldType == typeof(long)).ToList();
            Check(counters.Count == values.Count && counters.All(f => values.ContainsKey(f.Name)),
                $"summary: the table has every counter ({counters.Count} counters, {values.Count} in the table)");
            foreach (var f in counters) f.SetValue(null, values.TryGetValue(f.Name, out long v) ? v : 0L);
            EarthRiverQuery.Reads = 77;
            EarthRiverQuery.CacheHits = 88;
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;
            var drain = typeof(HydrologySystem).Assembly.GetTypes().Single(t => t.Name == "Drain" && t.DeclaringType?.Namespace == "Hydrology.Rules");
            var jobs = (System.Collections.IList)drain.DeclaringType.GetField("jobs", hidden).GetValue(null);
            var pool = typeof(H2DamPools).GetNestedType("Pool", BindingFlags.NonPublic);
            var pools = (System.Collections.IList)typeof(H2DamPools).GetField("pools", hidden).GetValue(null);
            for (int i = 0; i < 2; i++) jobs.Add(Activator.CreateInstance(drain, true));
            for (int i = 0; i < 3; i++) pools.Add(Activator.CreateInstance(pool, true));
            const string golden = "since the world started: updates 101 (1500.0 ms), filled 105 (106 on water, 107 refused as too shallow, " +
                "121 refused in river water, 108 in pockets, 109 refused as not held, 110 as too little water, 111 channels fed by large water), " +
                "ponds let out 117 (118 sources, 119 into large water; 120 kept their water; 2 draining), reaches woken by placed blocks 112, " +
                "dammed river pools 113 layers (114 sources, 3 filling), dam blocks washed out 137, streams round dams 138 cells (139 sources into hollows), edge wakes 115, sources refused in drains 116, made falling 132, " +
                "rapid edges 133 (reverted 134), cells made rapid 135 / ordinary 136, drains refused 103, same-level removals refused 104, " +
                "refilled 128, unsupported sources drained 129, labelled falling 130, relaxed 131; river query reads 77 (+88 cached), " +
                "rapids-reach sources 122, river flow labels 123, wheel readings raised 124, updates waiting for Earth 125 (labels kept 126); " +
                "stale chunk packs refused 127";
            string text = HydrologySystem.StatsText();
            Check(text == golden, "summary: /hydrology stats reads as before: " + text);
            drain.DeclaringType.GetMethod("ResetWorld", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
            HydrologyStats.Reset();
            EarthRiverQuery.Unbind();
            CultureInfo.CurrentCulture = culture;
            Console.WriteLine("summary: the stats text is unchanged");
        }

        static void RiverSpan()
        {
            var q = typeof(EarthRiverQuery);
            void Set(string field, object value) => q.GetField(field, BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, value);
            var riverAtType = q.GetNestedType("RiverAtFn", BindingFlags.NonPublic);
            var spanType = q.GetNestedType("RiverSpanFn", BindingFlags.NonPublic);
            EarthRiverQuery.Unbind();
            Set("riverAt", Delegate.CreateDelegate(riverAtType, typeof(Program).GetMethod(nameof(FakeRiverAt), BindingFlags.NonPublic | BindingFlags.Static)));
            Set("riverFlowAt", (System.Func<int, int, int>)FakeFlowAt);
            Set("riverSpanAt", Delegate.CreateDelegate(spanType, typeof(Program).GetMethod(nameof(FakeSpanAt), BindingFlags.NonPublic | BindingFlags.Static)));
            q.GetProperty("Version").SetValue(null, 3);
            Check(EarthRiverQuery.River(new BlockPos(10, 114, 0)) && EarthRiverQuery.River(new BlockPos(10, 97, 0)), "span: the river's own water is river water");
            Check(EarthRiverQuery.River(new BlockPos(10, 115, 0)) && EarthRiverQuery.River(new BlockPos(10, 116, 0)), "span: a ramp and one block of slack above the surface count");
            Check(!EarthRiverQuery.River(new BlockPos(10, 117, 0)) && EarthRiverQuery.LabelledFlow(new BlockPos(10, 130, 0)) == -1, "span: a channel on a bridge above the river is no river water");
            Check(!EarthRiverQuery.River(new BlockPos(10, 90, 0)), "span: a cave pool under the bed is no river water");
            Check(EarthRiverQuery.LabelledFlow(new BlockPos(10, 114, 0)) == 2, "span: the river's surface keeps its label");
            Check(EarthRiverQuery.LabelledFlow(new BlockPos(10, 115, 0)) == -1, "span: a source one block over the surface (a bridge deck's water) takes no label");
            Check(EarthRiverQuery.AtColumn(new BlockPos(10, 117, 0), 3, out _, out _, out _), "span: a wheel whose rim reaches the river answers");
            Check(!EarthRiverQuery.AtColumn(new BlockPos(10, 130, 0), 3, out _, out _, out _), "span: a wheel in an aqueduct high over the river does not");
            Check(!EarthRiverQuery.River(new BlockPos(11, 114, 0)), "span: another column is no river");
            EarthRiverQuery.Unbind();
            spanCalls = 0;
            Set("riverAt", Delegate.CreateDelegate(riverAtType, typeof(Program).GetMethod(nameof(FakeRiverAt), BindingFlags.NonPublic | BindingFlags.Static)));
            Set("riverSpanAt", Delegate.CreateDelegate(spanType, typeof(Program).GetMethod(nameof(FlakySpanAt), BindingFlags.NonPublic | BindingFlags.Static)));
            q.GetProperty("Version").SetValue(null, 3);
            Check(!EarthRiverQuery.River(new BlockPos(10, 130, 0)) && !EarthRiverQuery.River(new BlockPos(10, 114, 0)), "span: a span that failed is no answer, and its column rests");
            var resting = (System.Collections.IDictionary)q.GetField("failedUntil", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            resting[(10L << 32) ^ 0L] = Environment.TickCount64 - 1;
            Check(EarthRiverQuery.River(new BlockPos(10, 114, 0)) && !EarthRiverQuery.River(new BlockPos(10, 130, 0)), "span: it is asked again after that");
            EarthRiverQuery.Unbind();
            Set("riverAt", Delegate.CreateDelegate(riverAtType, typeof(Program).GetMethod(nameof(FakeRiverAt), BindingFlags.NonPublic | BindingFlags.Static)));
            Set("riverSpanAt", Delegate.CreateDelegate(spanType, typeof(Program).GetMethod(nameof(InvertedSpanAt), BindingFlags.NonPublic | BindingFlags.Static)));
            q.GetProperty("Version").SetValue(null, 3);
            Check(EarthRiverQuery.River(new BlockPos(10, 114, 0)) && EarthRiverQuery.River(new BlockPos(10, 130, 0)), "span: a bed over the surface is no span (any height)");
            EarthRiverQuery.Unbind();
            Set("riverAt", Delegate.CreateDelegate(riverAtType, typeof(Program).GetMethod(nameof(FakeRiverAt), BindingFlags.NonPublic | BindingFlags.Static)));
            q.GetProperty("Version").SetValue(null, 3);
            Check(EarthRiverQuery.River(new BlockPos(10, 130, 0)), "no span (an older Earth): every height of the column answers, as before");
            EarthRiverQuery.Unbind();

            // rc.5: Earth 2.0.0-rc.3's "not ready yet" (found by its type name): no answer and nothing kept, no failure
            // logged, the column's water waits; Earth's next answer is used and kept; a column waits a minute at most
            var qlog = new TestLogger();
            notReadyCalls = 0;
            Set("riverAt", Delegate.CreateDelegate(riverAtType, typeof(Program).GetMethod(nameof(NotReadyThenRiverAt), BindingFlags.NonPublic | BindingFlags.Static)));
            Set("log", qlog);
            q.GetProperty("Version").SetValue(null, 3);
            var at = new BlockPos(10, 114, 0);
            Check(!EarthRiverQuery.River(at) && EarthRiverQuery.NotReady(at), "not ready: no answer, and the column is noted as not ready");
            Check(EarthRiverQuery.Defer(at), "not ready: the column's water update waits");
            Check(qlog.Lines.Count(l => l.text.Contains("failed")) == 0 && qlog.Lines.Count(l => l.text.Contains("not ready yet")) == 1,
                "not ready: no failure logged, one note");
            Check(EarthRiverQuery.River(at) && !EarthRiverQuery.NotReady(at) && !EarthRiverQuery.Defer(at), "not ready: Earth's next answer is used and the water updates again");
            int calls = notReadyCalls;
            Check(EarthRiverQuery.River(at) && notReadyCalls == calls, "not ready: that answer is kept");
            EarthRiverQuery.Unbind();
            Set("riverAt", Delegate.CreateDelegate(riverAtType, typeof(Program).GetMethod(nameof(NeverReadyAt), BindingFlags.NonPublic | BindingFlags.Static)));
            Set("log", qlog);
            q.GetProperty("Version").SetValue(null, 3);
            Check(EarthRiverQuery.Defer(at), "never ready: waits at first");
            var waiting = (System.Collections.IDictionary)q.GetField("notReady", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            long key = ((long)at.X << 32) ^ (uint)at.Z;
            var since = ((long last, long first))waiting[key];
            waiting[key] = (since.last, since.first - EarthRiverQuery.MaxWaitMs - 1000);
            Check(!EarthRiverQuery.Defer(at) && qlog.Warnings("not been ready for a minute") == 1, "never ready: after a minute the water updates again, with one warning");
            EarthRiverQuery.Unbind();
            Set("log", null);
            Console.WriteLine("river span: the query answers only in the river's own water when Earth gives its span");
        }

        static void Failures()
        {
            var log = new TestLogger();
            var h = new Harmony("hydrology.registrytest");
            var a = AccessTools.DeclaredMethod(typeof(Target), nameof(Target.A));
            var b = AccessTools.DeclaredMethod(typeof(Target), nameof(Target.B));
            var fp = typeof(FakePatches);

            // a missing target: nothing patched, logged once per feature
            Check(!GamePatches.Apply(h, log, "feature gone",
                GamePatches.On(typeof(Target), nameof(Target.A), new[] { typeof(int) }, typeof(int), fp, prefix: nameof(FakePatches.PrefixA)),
                GamePatches.On(typeof(Target), "Renamed", new[] { typeof(int) }, typeof(int), fp, prefix: nameof(FakePatches.PrefixB))), "missing target: false");
            Check(!PatchedBy(a, h.Id, "prefix"), "missing target: the other hook of the feature is not patched either");
            GamePatches.Apply(h, log, "feature gone",
                GamePatches.On(typeof(Target), "Renamed", new[] { typeof(int) }, typeof(int), fp, prefix: nameof(FakePatches.PrefixB)));
            Check(log.Warnings("feature gone") == 1, "missing target: one warning, however often asked");
            Check(log.Lines.Any(l => l.text.Contains("feature gone switched off") && l.text.Contains("Renamed")), "the warning names the feature and the target");

            // a changed signature or return type
            Check(!GamePatches.Apply(h, log, "signature changed",
                GamePatches.On(typeof(Target), nameof(Target.A), new[] { typeof(long) }, typeof(int), fp, prefix: nameof(FakePatches.PrefixA))), "changed parameters: false");
            Check(!GamePatches.Apply(h, log, "return changed",
                GamePatches.On(typeof(Target), nameof(Target.A), new[] { typeof(int) }, typeof(long), fp, prefix: nameof(FakePatches.PrefixA))), "changed return type: false");

            // Harmony refuses the second hook (a renamed parameter): the first one, already patched, is removed again
            Check(!GamePatches.Apply(h, log, "parameter renamed",
                GamePatches.On(typeof(Target), nameof(Target.A), new[] { typeof(int) }, typeof(int), fp, prefix: nameof(FakePatches.PrefixA)),
                GamePatches.On(typeof(Target), nameof(Target.B), new[] { typeof(int) }, typeof(int), fp, prefix: nameof(FakePatches.PrefixRenamed))), "refused patch: false");
            Check(!PatchedBy(a, h.Id, "prefix") && !PatchedBy(b, h.Id, "prefix"), "refused patch: the feature's earlier hook is rolled back");
            Check(log.Warnings("parameter renamed") == 1, "refused patch: logged");

            // a feature whose targets are all there is patched whole
            Check(GamePatches.Apply(h, log, "all there",
                GamePatches.On(typeof(Target), nameof(Target.A), new[] { typeof(int) }, typeof(int), fp, prefix: nameof(FakePatches.PrefixA)),
                GamePatches.On(typeof(Target), nameof(Target.B), new[] { typeof(int) }, typeof(int), fp, prefix: nameof(FakePatches.PrefixB))), "all targets: true");
            Check(PatchedBy(a, h.Id, "prefix") && PatchedBy(b, h.Id, "prefix"), "all targets: both patched");
            h.UnpatchAll(h.Id);

            // HY-0019: errors spread over two one-minute windows never switch a feature off
            int spreadOffs = 0;
            var spread2 = new GamePatches.Breaker("breaker spread", () => spreadOffs++);
            spread2.Reset(log);
            var window = typeof(GamePatches.Breaker).GetField("windowStart", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < 40; i++) spread2.Fault(new InvalidOperationException("test"));
            window.SetValue(spread2, (long)window.GetValue(spread2) - GamePatches.FaultWindowMs - 1);
            for (int i = 0; i < 40; i++) spread2.Fault(new InvalidOperationException("test"));
            Check(!spread2.Off && spreadOffs == 0, "breaker: 80 errors over two windows leave the feature on");

            // fields and members a feature's own code uses
            Check(GamePatches.Field<BEBehaviorMPWaterWheel, float>(log, "field gone", "flowRateRenamed") == null && log.Warnings("field gone") == 1, "missing field: null, logged");
            Check(GamePatches.Field<BEBehaviorMPWaterWheel, double>(log, "field retyped", "flowRate") == null && log.Warnings("field retyped") == 1, "retyped field: null, logged");
            Check(GamePatches.HasField(log, "member", typeof(BlockBehaviorFiniteSpreadingLiquid), "multiplySpread", typeof(bool), false)
                && GamePatches.HasField(log, "member", typeof(BlockBehaviorFiniteSpreadingLiquid), "ReplacableThreshold", typeof(int), true), "the water rules' public fields exist");
            Check(!GamePatches.HasField(log, "member gone", typeof(BlockBehaviorFiniteSpreadingLiquid), "multiplySpread", typeof(bool), true), "a field that became static is refused");
            Check(GamePatches.TypeByName(log, "type gone", "Vintagestory.Common.WorldChunkRenamed") == null && log.Warnings("type gone") == 1, "missing type: null, logged");

            // the runtime breaker: the first error logged with its stack, the feature off (once) after MaxFaults
            int offs = 0;
            var breaker = new GamePatches.Breaker("breaker test", () => offs++);
            breaker.Reset(log);
            for (int i = 0; i < GamePatches.MaxFaults - 1; i++) breaker.Fault(new InvalidOperationException("test " + i));
            Check(!breaker.Off && offs == 0, "breaker: still on below the limit");
            // each distinct error once, five at most (Fable's pass: only the very first was logged)
            Check(log.Lines.Count(l => l.type == EnumLogType.Error && l.text.Contains("breaker test threw")) == 5
                && log.Lines.Any(l => l.text.Contains("InvalidOperationException")), "breaker: distinct errors are logged once each, five at most, with their exceptions");
            var same = new GamePatches.Breaker("breaker same", null);
            same.Reset(log);
            for (int i = 0; i < 10; i++) same.Fault(new InvalidOperationException("the same"));
            Check(log.Lines.Count(l => l.text.Contains("breaker same threw")) == 1, "breaker: the same error is logged once");
            breaker.Fault(new InvalidOperationException("last"));
            breaker.Fault(new InvalidOperationException("after"));
            Check(breaker.Off && offs == 1, "breaker: off at the limit, its switch-off action run once");
            Check(log.Lines.Count(l => l.type == EnumLogType.Error && l.text.Contains("breaker test switched off")) == 1, "breaker: the switch-off is logged once");
            // rc.4: the errors are counted per minute: as many again after the window has passed leave it on
            var spread = new GamePatches.Breaker("window test");
            spread.Reset(log);
            for (int i = 0; i < GamePatches.MaxFaults - 1; i++) spread.Fault(new InvalidOperationException("early " + i));
            typeof(GamePatches.Breaker).GetField("windowStart", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(spread, Environment.TickCount64 - GamePatches.FaultWindowMs - 1);
            for (int i = 0; i < GamePatches.MaxFaults - 1; i++) spread.Fault(new InvalidOperationException("late " + i));
            Check(!spread.Off, "breaker: errors spread over two minutes do not add up");
            breaker.Reset(log);
            Check(!breaker.Off, "breaker: a new world starts it on again");
            Console.WriteLine("failures: missing, changed and refused targets switch off only their feature, logged once, rolled back");
        }
    }
}
