namespace Hydrology.Rules
{
    /// <summary>
    /// What a new world (or a second world in the same process) starts without, in one list: the rules' state is static.
    /// <see cref="Liquids.Init"/> runs when the world's blocks are known, and <see cref="PondDrains.Load"/> resets the
    /// drains, marks and pools again before it reads the save.
    /// </summary>
    public static class RuleState
    {
        public static void ResetWorld()
        {
            GamePatches.NewWorld();      // the "feature off" lines are logged again
            H2Filling.ResetWorld();      // held answers, refusals, retries, the world's vessels answer
            PondDrains.ResetWorld();     // drains, pending drains, dam marks, large bodies, river pools
            DamWashout.ResetWorld();     // placed soil, sand and gravel, and how long water has run over it (loaded after)
            H4Rapids.ResetWorld();       // the edge wake window
            WheelCells.ResetWorld();     // the cells wheels touched
            EarthRiverQuery.Unbind();    // the query, its caches and failures (bound again at RunGame)
            HydrologyStats.Reset();      // counters, the Debug hot map
        }
    }
}
