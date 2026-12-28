using System;
using Hydrology.Client;
using Hydrology.Engine;
using Hydrology.Rules;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace Hydrology
{
    /// <summary>Hydrology (Earth decision 0024). Uses only vanilla's water blocks, so removing the mod leaves no unknown
    /// blocks. The rules run on the server; the client only throws less foam (C1).</summary>
    public class HydrologySystem : ModSystem
    {
        /// <summary>Mods that replace the same spreading behaviour (no license; their ideas were studied, not their code).</summary>
        static readonly string[] Incompatible = { "realisticwater", "realisticrapids" };

        public HydrologyConfig Config { get; private set; } = new();
        const string DrainsKey = "hydrology:drains";
        const string PlacedSoilKey = "hydrology:placedsoil";
        /// <summary>A landed block is placed by a main-thread task after the entity goes.</summary>
        const int FallSettleMs = 500;
        static readonly GamePatches.Breaker Release = new("H2 release (pond drains, dams, river pools)"), Retries = new("H2's timed retries"),
            RapidUnderBlocks = new("rapid sources under placed blocks"), Washout = new("soil dams washing out");
        ReleaseDriver driver;

        /// <summary>The driver's tick: drains, river pools, retries.</summary>
        const int TickIntervalMs = 500;

        /// <summary>A cross-mod contract (Earth decision 0027): Earth reads it by reflection as a public static int field of
        /// <c>Hydrology.HydrologySystem</c> and picks a new world's pool layout from it. 1: steps without sills (layout 8);
        /// 2: rapids reaches keep the flow label (layout 9); 3: every river column does (layout 11, Earth decision 0046).</summary>
        public const int EarthRiverQueryVersion = 3;

        /// <summary>Singleplayer runs one of each side in one process, sharing the statics.</summary>
        EnumAppSide? side;

        public override void StartPre(ICoreAPI api)
        {
            if (api is not ICoreServerAPI)
            {
                HydrologyConfig c;
                try { c = api.LoadModConfig<HydrologyConfig>("hydrology.json") ?? new HydrologyConfig(); }
                catch (Exception e) { Mod.Logger.Warning("Hydrology: hydrology.json unreadable, the client uses the default foam shares: {0}", e.Message); c = new HydrologyConfig(); }
                C1RapidFoam.SourceShare = c.RapidSourceFoam;
                C1RapidFoam.FlowingShare = c.RapidFlowingFoam;
                C1RapidFoam.CalmSourceShare = c.CalmSourceSpecks;
                return;
            }
            RuleState.ResetWorld();
            bool readable = true;
            try { Config = api.LoadModConfig<HydrologyConfig>("hydrology.json") ?? new HydrologyConfig(); }
            catch (Exception e)
            {
                // not stored back: the user's file keeps their settings for them to fix
                Mod.Logger.Error("Hydrology: ModConfig/hydrology.json unreadable, using defaults and leaving the file as it is: {0}", e.Message);
                Config = new HydrologyConfig();
                readable = false;
            }

            H2Filling.Enabled = Config.Fill;
            H2Filling.Vessels = Config.FillVessels;
            H2Filling.WorldMayFillVessels = Config.WorldMayFillVessels;
            H2Filling.VesselsDepth = Config.VesselsDepth;
            H2Filling.VesselsContained = Config.VesselsContained;
            H2Filling.Pockets = Config.FillPockets;
            H2Filling.RefillOnSource = Math.Max(0, Config.RefillOnSource);
            HeldLevels.SupplyFactor = Math.Max(0, Config.SupplyFactor);
            PondRelease.Enabled = Config.PondRelease;
            PondDrains.DrainRate = Math.Max(0, Config.PondDrainRate);
            PondRelease.UnlimitedSeconds = Math.Max(1, Config.PondUnlimitedSeconds);
            H2DamPools.Enabled = Config.DamFill;
            H2DamPools.FillPerCubic = Math.Max(0, Config.DamFillPerCubic);
            H2DamPools.FillMax = Math.Max(1, Config.DamFillMax);
            DamStreams.Enabled = Config.DamStreams;
            DamWashout.Seconds = Math.Max(0, Config.DamWashSeconds);
            H7Settling.Survival = Config.Survival;
            H7Settling.FallLabel = Config.FallLabel;
            H7Settling.NoSideFeedFromFalling = Config.NoSideFeedFromFalling;
            H7Settling.WakeOnFallLabel = Config.WakeOnFallLabel;
            H7Settling.LevelRelax = Config.LevelRelax;
            H4Rapids.RapidSourceSheets = Config.RapidSourceSheets;
            H4Rapids.WakeOnNewSource = Config.WakeEdgesOnNewSource;
            H4Rapids.LoneVertical = Config.LoneVertical;
            H4Rapids.QueryRapids = Config.QueryRapids;
            H4Rapids.QueryFlowLabels = Config.QueryFlowLabels;
            H8Wheels.Enabled = Config.QueryWheels;
            H8Wheels.PowerRef = Config.WheelPowerRef;
            H8Wheels.MaxBoost = Config.WheelMaxBoost;
            H3Flattening.SpreadsOnLowerWater = Config.Flatten;
            H4Rapids.Enabled = Config.Rapids;
            H4Rapids.MaxDropScan = Math.Max(H4Rapids.RapidDrop, Config.MaxDropScan);
            // written back so new keys appear in the file; a read-only file only costs that
            if (readable)
                try { api.StoreModConfig(Config, "hydrology.json"); }
                catch (Exception e) { Mod.Logger.Warning("Hydrology: could not write ModConfig/hydrology.json: {0}", e.Message); }
        }

        public override void Start(ICoreAPI api)
        {
            side = api.Side;
            if (api.Side == EnumAppSide.Server) H5LiquidHooks.Apply(Mod.Logger, api as ICoreServerAPI, Config.ChunkPackFix);
            else C1RapidFoam.Apply(Mod.Logger);
        }

        public override void StartServerSide(ICoreServerAPI api)
        {
            Liquids.Init(api.World);
            foreach (var id in Incompatible)
                if (api.ModLoader.IsModEnabled(id))
                    Mod.Logger.Warning("Hydrology: {0} is installed. Hydrology replaces the spreading of water, salt water and rapid water and is " +
                                       "not compatible with it: remove one of the two, or water will behave unpredictably.", id);
            Mod.Logger.Notification("Hydrology: rules H2 fill={0} (on water, vessels={1}, may the world turn them on={5}, depth={6}, contained={7}), " +
                "H3 flatten={2}, H4 rapids={3} (drops measured to {4} blocks)",
                Config.Fill, Config.FillVessels, Config.Flatten, Config.Rapids, H4Rapids.MaxDropScan,
                Config.WorldMayFillVessels, Config.VesselsDepth, Config.VesselsContained);
            Mod.Logger.Notification("Hydrology: H7 survival={0}, fall label={1}, no side feed from falling={2}, wake on fall label={3}, level relax={4}; " +
                "H2 refill on {5} sources, supply factor {9}, pond release={10} ({11} sources/s per cell and block, unlimited over {12} s a layer); H4 rapid source sheets={6}, wake edges on a new source={7}, lone vertical={8}",
                Config.Survival, Config.FallLabel, Config.NoSideFeedFromFalling, Config.WakeOnFallLabel, Config.LevelRelax,
                Config.RefillOnSource, Config.RapidSourceSheets, Config.WakeEdgesOnNewSource, Config.LoneVertical, HeldLevels.SupplyFactor,
                PondRelease.Enabled, PondDrains.DrainRate, PondRelease.UnlimitedSeconds);
            PondRelease.Log = line => Mod.Logger.Notification(line);
            PondRelease.LogKept = line => Mod.Logger.VerboseDebug(line);
            H2DamPools.Log = line => Mod.Logger.Notification(line);
            DamStreams.Log = line => Mod.Logger.Notification(line);
            LandLoader.Log = line => Mod.Logger.Notification(line);
            DamNews.Tell = (uid, key) =>
            {
                // in the tab the player looks at: a notice for the General tab opens that one, and what they write next goes to everybody (game 1.23.0-pre.5)
                if (api.World.PlayerByUid(uid) is IServerPlayer to) to.SendMessage(GlobalConstants.CurrentChatGroup, Lang.GetL(to.LanguageCode, key), EnumChatType.Notification);
            };
            // not KeepLoaded: the game's list of those is left only by UnloadChunkColumn, which unloads at once, also under a player
            LandLoader.Load = (cx, cz, done) => api.WorldManager.LoadChunkColumnPriority(cx, cz, new ChunkLoadOptions { OnLoaded = done });
            LandLoader.Refresh = (cx, cz) =>
            {
                var land = api.World.BlockAccessor.GetMapChunk(cx, cz);
                land?.MarkFresh();
                return land != null;
            };
            DamWashout.Log = line => Mod.Logger.Notification(line);
            var reinforcement = api.ModLoader.GetModSystem<Vintagestory.GameContent.ModSystemBlockReinforcement>();
            DamWashout.Reinforced = reinforcement == null ? null : reinforcement.IsReinforced;
            Release.Reset(Mod.Logger);
            Retries.Reset(Mod.Logger);
            RapidUnderBlocks.Reset(Mod.Logger);
            Washout.Reset(Mod.Logger);
            driver = new ReleaseDriver(Release, Retries, () => Config.Fill, () => H5LiquidHooks.WaterRulesOn,
                line => Mod.Logger.Warning(line), line => Mod.Logger.Error(line), RapidUnderBlocks, Washout, H8Wheels.CellsBreaker);
            // a player's sand or gravel falls (and may slide) as an entity; where it comes to rest is placed one task later
            api.Event.OnEntityDespawn += (entity, why) =>
            {
                if (entity is not Vintagestory.GameContent.EntityBlockFalling falling || falling.initialPos == null || !DamWashout.Falls(falling.initialPos)) return;
                var from = falling.initialPos.Copy();
                var at = entity.Pos.AsBlockPos;
                api.Event.RegisterCallback(_ =>
                {
                    if (Washout.Off) return;
                    try
                    {
                        foreach (var dy in new[] { 0, 1 })
                        {
                            var p = at.AddCopy(0, dy, 0);
                            if (Liquids.Loose(Liquids.Placed(api.World.BlockAccessor, p))) { DamWashout.Fell(api.World, from, p); return; }
                        }
                    }
                    catch (Exception e) { Washout.Fault(e); }
                }, FallSettleMs);
            };
            api.Event.DidBreakBlock += (player, oldBlockId, sel) =>
            {
                GamePatches.AssertMainThread("the break event");
                driver.OnBreak(api.World, sel?.Position);
            };
            Explosions.Listen(api, blocks =>
            {
                GamePatches.AssertMainThread("an explosion");
                driver.OnBlast(api.World, blocks);
            });
            api.Event.DidPlaceBlock += (player, oldBlockId, sel, stack) =>
            {
                GamePatches.AssertMainThread("the place event");
                driver.OnPlace(api.World, sel?.Position, player?.PlayerUID);
            };
            bool threadSet = false;
            api.Event.RegisterGameTickListener(dt =>
            {
                if (!threadSet) { GamePatches.SetMainThread(Mod.Logger); threadSet = true; }
                driver.OnTick(api.World, dt);
            }, TickIntervalMs);
            api.Event.SaveGameLoaded += () => PondDrains.Load(api.WorldManager.SaveGame.GetData(DrainsKey));
            api.Event.SaveGameLoaded += () => DamWashout.Load(api.WorldManager.SaveGame.GetData(PlacedSoilKey));
            // never unsubscribed: the server saves after the mods are disposed
            api.Event.GameWorldSave += () => api.WorldManager.SaveGame.StoreData(DrainsKey, PondDrains.Save());
            api.Event.GameWorldSave += () => api.WorldManager.SaveGame.StoreData(PlacedSoilKey, DamWashout.Save());
            // after every mod's SaveGameLoaded: Earth has fixed the world's query version by then
            api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () =>
            {
                BindQuery(api, Mod.Logger);
                // SaveGameLoaded's read (query not bound yet) would otherwise stand for up to a second
                H2Filling.ResetWorld();
                var written = H2Filling.WriteMissingFlooding(api.World);
                if (written.HasValue)
                    Mod.Logger.Notification("Hydrology: this world had no setting for canals and basins that fill with water ({0}); it is now set to {1}, as the legacy policy decided, and can be changed in the world settings",
                        H2Filling.FloodingKey, written.Value);
                LogWorldFlooding(api, H2Filling.VesselsActive(api.World));
                if (!EarthRiverQuery.Active) return;
                Mod.Logger.Notification("Hydrology: river query rules: no vessels in river water but enclosed pockets (always with the query), rapids by reach={0}, wheels on rivers={1} (x{2} at most, doubled at slope x discharge {3})",
                    Config.QueryRapids, Config.QueryWheels, Config.WheelMaxBoost, Config.WheelPowerRef);
            });

            api.ChatCommands.Create("hydrology")
                .WithDescription("Hydrology water rules")
                .RequiresPrivilege(Privilege.controlserver)
                .BeginSubCommand("stats")
                    .WithDescription("What the water rules did since the server started")
                    .HandleWith(_ => TextCommandResult.Success(StatsText()))
                .EndSubCommand();
        }

        /// <summary>The query's binding and the stats text in one place each, so the registry test calls what the game calls.</summary>
        public static void BindQuery(ICoreServerAPI api, ILogger logger) => EarthRiverQuery.Bind(api, logger, EarthRiverQueryVersion, H2Filling.ForgetWorldVessels);

        public static string StatsText() => HydrologyStats.Summary(PondDrains.Running, H2DamPools.Running, EarthRiverQuery.Reads, EarthRiverQuery.CacheHits);

        /// <summary>At RunGame Earth has set its world attributes and bound its query, so the line is true on a first start too.</summary>
        void LogWorldFlooding(ICoreServerAPI api, bool flooding)
        {
            var wc = api.World.Config;
            string why;
            if (wc?.HasAttribute(H2Filling.FloodingKey) == true)
            {
                bool asked = wc.GetAsBool(H2Filling.FloodingKey, false);
                why = "world setting " + H2Filling.FloodingKey + "=" + asked + ", which overrides the legacy vessels switches";
                if (asked && !flooding) why += "; kept off: the world asks for them only with Earth's river query (" + H2Filling.WorldVesselsWithQueryKey + "), which is not bound";
            }
            else if (Config.FillVessels) why = "config FillVessels=true";
            else if (flooding && wc?.GetAsBool(H2Filling.WorldVesselsKey, false) == true) why = "the world asks for them (" + H2Filling.WorldVesselsKey + ")";
            else if (flooding) why = "the world asks for them with Earth's river query (" + H2Filling.WorldVesselsWithQueryKey + ")";
            else if (!Config.WorldMayFillVessels && (wc?.GetAsBool(H2Filling.WorldVesselsKey, false) == true || wc?.GetAsBool(H2Filling.WorldVesselsWithQueryKey, false) == true))
                why = "the world asks for them, but config WorldMayFillVessels=false";
            else if (wc?.GetAsBool(H2Filling.WorldVesselsWithQueryKey, false) == true) why = "the world asks for them only with Earth's river query (" + H2Filling.WorldVesselsWithQueryKey + "), which is not bound";
            else why = "neither the world nor the config asks for them";
            Mod.Logger.Notification("Hydrology: canals and basins fill with water (Water flooding, H2's vessels case: deep channels fill layer by layer) is {0} in this world: {1}",
                flooding ? "on" : "off", why);
        }

        public override void Dispose()
        {
            // each side removes only its own patches: in singleplayer the client disposes while the server thread still
            // runs its last ticks and saves
            if (side == EnumAppSide.Server)
            {
                H5LiquidHooks.Remove();
                // let go of the world; the running drains and the soil dams stay, as the server saves after this
                EarthRiverQuery.Unbind();
                PondRelease.ResetWorld();
                Liquids.Forget();
                DamWashout.Reinforced = null;
            }
            else if (side == EnumAppSide.Client) C1RapidFoam.Remove();
        }
    }
}
