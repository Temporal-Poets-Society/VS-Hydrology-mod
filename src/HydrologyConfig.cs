namespace Hydrology
{
    /// <summary>ModConfig/hydrology.json. Each rule can be switched off on its own (H1 and H5 always apply).
    /// Bucket source transport is controlled entirely by vanilla's world setting.</summary>
    public class HydrologyConfig
    {
        /// <summary>What a new hydrology.json holds; the rules' statics start from it (one place for each default). Never
        /// changed; static, so not written to the file.</summary>
        internal static readonly HydrologyConfig Defaults = new();

        public bool Fill = true;
        /// <summary>H2, communicating vessels. Off by default: river steps without a sill would flood; Earth worlds with
        /// sills turn it on through the world-config attribute "hydrologyFillVessels".</summary>
        // When present, the user-facing world setting hydrologyFlooding overrides this and WorldMayFillVessels.
        // Neither fallback field is overwritten or saved with a world's override.
        public bool FillVessels = false;
        public bool WorldMayFillVessels = true;
        public bool VesselsDepth = true;
        public bool VesselsContained = true;

        // rules that read Earth's river query (Earth decision 0027); off by themselves where the world has no query.
        // QueryNoVessels went in 0.7.0 (always on with the query): an old file's key is ignored and dropped at the write-back.
        public bool FillPockets = true;
        public bool QueryRapids = true;
        public bool QueryFlowLabels = true;
        /// <summary>C1: share of particle ticks that spawn foam (1: vanilla); see C1RapidFoam.</summary>
        public double RapidSourceFoam = 0.2;
        public double RapidFlowingFoam = 0.5;
        public double CalmSourceSpecks = 0;
        public bool QueryWheels = true;
        /// <summary>H8: slope (block per block) × discharge (m³/s) that doubles a wheel's torque.</summary>
        public double WheelPowerRef = 10;
        public double WheelMaxBoost = 3;

        /// <summary>Workaround for VintageStory-Issues#10177. "auto": game versions up to 1.23.x; "on": any; "off": never.
        /// Harmless beside a fixed engine.</summary>
        public string ChunkPackFix = "auto";
        public bool Flatten = true;
        public bool Rapids = true;
        /// <summary>H4: the deepest drop measured below an edge, in blocks; also bounds H3's and H4's column walks.</summary>
        public int MaxDropScan = 384;

        // the settling rules: the water rules study in docs/
        public bool Survival = true;
        public bool FallLabel = true;
        public bool NoSideFeedFromFalling = true;
        public bool WakeOnFallLabel = true;
        public bool LevelRelax = true;
        public int RefillOnSource = 3;
        /// <summary>H2: a held space fills only when the water bounding it is at least 1/SupplyFactor of the space (decision
        /// 0006; 0: off).</summary>
        public int SupplyFactor = 2;
        public bool PondRelease = true;
        /// <summary>Sources per second per opened cell and per block of water over the opening's floor (decision 0008; 0: all
        /// at once).</summary>
        public double PondDrainRate = 1.0;
        /// <summary>Seconds: a body whose top layer takes longer to let out holds its water (2,880: a game day).</summary>
        public int PondUnlimitedSeconds = 2880;
        public bool DamFill = true;
        /// <summary>Sources per second per m³/s of discharge (from 1 to DamFillMax).</summary>
        public double DamFillPerCubic = 0.1;
        public int DamFillMax = 64;
        /// <summary>A river blocked by a dam runs round it to lower water (decision 0013), in worlds with Water flooding.</summary>
        public bool DamStreams = true;
        /// <summary>Seconds water runs over a soil, sand or gravel block of a player's dam before it washes out (0: never).</summary>
        public double DamWashSeconds = 180;
        public bool RapidSourceSheets = true;
        public bool WakeEdgesOnNewSource = true;
        public bool LoneVertical = true;
    }
}
