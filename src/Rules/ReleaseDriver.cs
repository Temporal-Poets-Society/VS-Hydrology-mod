using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>
    /// H2's release (pond drains, dams, river pools) and timed retries on a player's break, an explosion, a placement and the server's
    /// 500 ms tick, behind their gate, a placement's rapid source (P6 (2)) and the cells wheels let go (HY-0072); its own
    /// class so the offline suite drives the code the game runs.
    /// </summary>
    public sealed class ReleaseDriver
    {
        readonly IFaults release, retries, rapidSources, washout, wheelCells;
        readonly Func<bool> fillOn, waterRulesOn;
        readonly Action<string> warn, error;

        /// <param name="rapidSources">P6 (2)'s breaker; without one its errors count as the release's.</param>
        /// <param name="washout">Soil dams washing out (decision 0012): its errors stop it alone, not the drains and dam pools.</param>
        /// <param name="wheelCells">The wheel's own cells: their errors stop them alone.</param>
        public ReleaseDriver(IFaults release, IFaults retries, Func<bool> fillOn, Func<bool> waterRulesOn, Action<string> warn, Action<string> error,
            IFaults rapidSources = null, IFaults washout = null, IFaults wheelCells = null)
        {
            this.release = release;
            this.retries = retries;
            this.rapidSources = rapidSources ?? release;
            this.washout = washout ?? release;
            this.wheelCells = wheelCells ?? release;
            this.fillOn = fillOn;
            this.waterRulesOn = waterRulesOn;
            this.warn = warn;
            this.error = error;
            PondDrains.Fault = release.Fault;
        }

        public bool On => PondRelease.Enabled && fillOn() && !release.Off && waterRulesOn();

        public void OnBreak(IWorldAccessor world, BlockPos pos)
        {
            if (pos == null) return;
            if (!washout.Off)
                try { DamWashout.Broken(pos); }
                catch (Exception e) { washout.Fault(e); }
            Gone(world, pos);
        }

        /// <summary>An explosion took these blocks (HY-0071): each is a break, all of them gone already. The highest first, as the water over a
        /// lower opening is let out with it.</summary>
        public void OnBlast(IWorldAccessor world, List<BlockPos> blocks)
        {
            blocks.Sort((a, b) => b.Y.CompareTo(a.Y));
            foreach (var pos in blocks) OnBreak(world, pos);
        }

        /// <summary>A block beside water is gone, by a player, an explosion, or washed out.</summary>
        void Gone(IWorldAccessor world, BlockPos pos)
        {
            if (fillOn()) HeldLevels.ForgetAround(pos.dimension, pos.X, pos.Y, pos.Z);
            // a break joins water and never splits a body, so a remembered large body stays large (forgetting it here walked the
            // sea again at every shore break)
            if (!On) return;
            try { H2DamPools.Broken(world.BlockAccessor, pos); PondRelease.Opened(world, pos); DamStreams.Broken(world, pos); }
            catch (Exception e) { release.Fault(e); }
        }

        /// <param name="builder">The player's UID: told what the dam does (<see cref="DamNews"/>).</param>
        public void OnPlace(IWorldAccessor world, BlockPos pos, string builder = null)
        {
            if (pos == null) return;
            // first and ungated: a game rule (decision 2), not part of H2's filling or release
            if (!rapidSources.Off)
                try { RapidSources.ClearUnderPlaced(world, pos); }
                catch (Exception e) { rapidSources.Fault(e); }
            if (fillOn()) HeldLevels.ForgetAround(pos.dimension, pos.X, pos.Y, pos.Z);
            if (!washout.Off)
                try { DamWashout.Placed(world, pos); }
                catch (Exception e) { washout.Fault(e); }
            // only a placed block can wall a part of a remembered large body off (a bay closed, then opened again)
            PondRelease.ForgetLargeBodyNear(pos.dimension, pos.X, pos.Y, pos.Z);
            if (!On) return;
            DamNews.Hand = builder;
            try { DamMarks.Placed(world, pos); }
            catch (Exception e) { release.Fault(e); }
            finally { DamNews.Hand = null; }
        }

        public void OnTick(IWorldAccessor world, float dt)
        {
            PondRelease.ForgetOldLargeBodies(world.ElapsedMilliseconds);
            if (EarthRiverQuery.TakeUnbound()) H2Filling.ResetWorld();
            if (!waterRulesOn() || release.Off)
            {
                // the rules a drain keeps its volume with are gone: running drains and pools end once; waiting ones stay saved
                if (PondDrains.Running > 0 || H2DamPools.Running > 0)
                {
                    int drains = 0, pools = H2DamPools.Running;
                    try { drains = PondDrains.EndAll(world); H2DamPools.EndPools(); }
                    catch (Exception e) { error?.Invoke($"Hydrology: ending the drains failed: {e}"); }
                    warn?.Invoke($"Hydrology: the water rules are off: {drains} pond drains and {pools} river pools stop where they stand");
                }
                return;
            }
            if (!wheelCells.Off)
                try { WheelCells.GiveBack(world); }
                catch (Exception e) { wheelCells.Fault(e); }
            if (On)
            {
                try { PondDrains.Tick(world, dt); LandLoader.Tick(world); H2DamPools.Tick(world, dt); DamStreams.Tick(world, dt); DamNews.Tick(world.ElapsedMilliseconds); }
                catch (Exception e) { release.Fault(e); }
                if (!washout.Off)
                    try { DamWashout.Tick(world, dt, pos => Gone(world, pos)); }
                    catch (Exception e) { washout.Fault(e); }
            }
            if (!retries.Off)
                try { HeldLevels.Retry(world); }
                catch (Exception e) { retries.Fault(e); }
        }
    }
}
