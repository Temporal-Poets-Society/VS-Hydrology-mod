using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace Hydrology.Engine
{
    /// <summary>
    /// The blocks an explosion took (HY-0071). The game raises its break event for a player's break only. An explosion takes its blocks in
    /// one commit of the world's bulk accessor and then sends "onexplosion" on the event bus, which names the place and the radius but no
    /// blocks: so the blocks of the last commit are kept until then.
    /// </summary>
    public static class Explosions
    {
        const string EventName = "onexplosion";

        /// <param name="gone">Called on the main thread once the blocks are gone.</param>
        public static void Listen(ICoreServerAPI api, Action<List<BlockPos>> gone)
        {
            var taken = new List<BlockPos>();
            api.World.BulkBlockAccessor.BeforeCommit += bulk =>
            {
                taken.Clear();
                foreach (var (pos, update) in bulk.StagedBlocks)
                    if (update.NewSolidBlockId == 0 && api.World.BlockAccessor.GetBlock(pos, BlockLayersAccess.Solid).Id != 0) taken.Add(pos.Copy());
            };
            api.Event.RegisterEventBusListener((string name, ref EnumHandling handling, IAttribute data) =>
            {
                if (taken.Count == 0) return;
                var blocks = new List<BlockPos>(taken);
                taken.Clear();
                gone(blocks);
            }, filterByEventName: EventName);
        }
    }
}
