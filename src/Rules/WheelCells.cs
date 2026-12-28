using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>
    /// The cells a water wheel's <c>ReplaceRapidWater</c> touched lately (plan 2026-12-11 P6 (1), decision 1): at a wheel
    /// vanilla's rule wins, so H2, H4 and H7 leave these cells alone. Turning them rapid again flipped a cell about twice a
    /// second on 1.23 (G3). Rapid water a wheel calmed and then let go is given back (<see cref="GiveBack"/>, HY-0072). Main
    /// thread only, as the rules' other state.
    /// </summary>
    public static class WheelCells
    {
        /// <summary>A turning wheel touches its cells every second (its tick); 2 s after it stops they are Hydrology's again.</summary>
        public const long LifeMs = 2000;

        /// <summary>How often a turning wheel is given the same cell back: one it takes again each time is its own, and giving it
        /// back for ever would make it flicker. More than once, as the wheel also takes cells while the water still arrives.</summary>
        public const int MaxReturns = 3;

        /// <summary>A wheel touches about ten cells; at this many the set starts again rather than grow.</summary>
        public const int MaxCells = 65536;

        struct Cell
        {
            /// <summary>The wheel's until then.</summary>
            public long Until;
            /// <summary>The wheel that touched it last.</summary>
            public (int dim, int x, int y, int z) Wheel;
            /// <summary>It was rapid before a wheel calmed it, and has not been given back since.</summary>
            public bool Taken;
            public int Returns;
        }

        static readonly Dictionary<(int dim, int x, int y, int z), Cell> cells = new();
        /// <summary>Until when each wheel counts as turning. The cells it calmed stay in <see cref="cells"/> as long, with
        /// their returns.</summary>
        static readonly Dictionary<(int dim, int x, int y, int z), long> turning = new();
        static readonly List<(int dim, int x, int y, int z)> lapsed = new(), stopped = new();

        public static int Count => cells.Count;

        /// <summary>The wheel turns: it reaches for the cells by its driving cell every second, with water in them or not. At a
        /// drop they are mostly dry, so the cells touched alone do not say that a wheel has stopped.</summary>
        public static void Turns(BlockPos wheel, long now) => turning[(wheel.dimension, wheel.X, wheel.Y, wheel.Z)] = now + LifeMs;

        /// <param name="calmed">The wheel turned rapid water ordinary there just now.</param>
        public static void Touch(BlockPos wheel, BlockPos pos, bool calmed, long now)
        {
            if (cells.Count >= MaxCells) ResetWorld();
            var at = (pos.dimension, pos.X, pos.Y, pos.Z);
            cells.TryGetValue(at, out var c); // a new cell starts with none returned
            c.Until = now + LifeMs;
            c.Wheel = (wheel.dimension, wheel.X, wheel.Y, wheel.Z);
            c.Taken |= calmed;
            cells[at] = c;
        }

        public static bool Touched(IWorldAccessor world, BlockPos pos)
        {
            if (cells.Count == 0) return false;
            return cells.TryGetValue((pos.dimension, pos.X, pos.Y, pos.Z), out var c) && c.Until > world.ElapsedMilliseconds;
        }

        /// <summary>
        /// Gives back the rapid water no wheel has touched for <see cref="LifeMs"/>. While the water arrives a wheel also calms
        /// cells it leaves alone once it is steady, and nothing made them rapid again: still water is not updated, and H4 does not
        /// make a source under other water rapid. On 1.23.0-pre.5 one such cell drove the wheel, which stayed 30 % weaker.
        /// </summary>
        public static void GiveBack(IWorldAccessor world)
        {
            if (cells.Count == 0 && turning.Count == 0) return;
            long now = world.ElapsedMilliseconds;
            lapsed.Clear(); // an error left some
            stopped.Clear();
            foreach (var kv in turning) if (kv.Value <= now) stopped.Add(kv.Key);
            foreach (var k in stopped) turning.Remove(k);
            foreach (var kv in cells) if (kv.Value.Until <= now) lapsed.Add(kv.Key);
            foreach (var at in lapsed)
            {
                var c = cells[at];
                bool turns = turning.ContainsKey(c.Wheel), back = c.Taken && (!turns || c.Returns < MaxReturns);
                if (!turns || (!c.Taken && c.Returns == 0)) cells.Remove(at);
                else if (back) { c.Taken = false; c.Returns++; cells[at] = c; }
                if (back) H4Rapids.GiveBack(world, new BlockPos(at.x, at.y, at.z, at.dim));
            }
        }

        public static void ResetWorld()
        {
            cells.Clear();
            turning.Clear();
        }
    }
}
