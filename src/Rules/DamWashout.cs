using System.Collections.Generic;
using System.IO;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>
    /// Soil dams wash out (decision 0012): a soil, sand or gravel block a player placed goes when water has run over it for
    /// a while. It must hold water back (a source beside it at its own height) and the water must drop past it. The lip goes
    /// first, then the blocks beside and below it sooner, so the breach grows down to the river's own level, where nothing
    /// drops any more. Natural ground never goes: only placed blocks are remembered.
    /// </summary>
    public static class DamWashout
    {
        /// <summary>Seconds water runs over a block before it goes; up to a quarter sooner where the dam is tall, later where it is low (0: never).</summary>
        public static double Seconds = HydrologyConfig.Defaults.DamWashSeconds;
        public static System.Action<string> Log;
        /// <summary>Blocks that hold whatever they are made of (the game's reinforcement).</summary>
        public static System.Func<BlockPos, bool> Reinforced;

        const double CheckSeconds = 2;
        /// <summary>A block's share of the time: the first plus the second over the placed blocks under it (at most
        /// <see cref="MaxTall"/>), so a dam goes first where it is tallest, over the river's bed.</summary>
        const double Shortest = 0.75, ForHeight = 0.5;
        const int MaxTall = 8;
        /// <summary>The share of its time a block beside or under a washed one has already spent.</summary>
        const double BreachShare = 0.75;
        /// <summary>Each washed block may start a pond search, so a long crest goes over several checks.</summary>
        const int MaxPerCheck = 4;
        /// <summary>Quiet time after which the next washed block is told in the log again.</summary>
        const double LogQuietSeconds = 600;
        /// <summary>At the cap every second block is forgotten: an old dam still breaches at the others.</summary>
        internal const int MaxPlaced = 1 << 18;
        const byte SaveVersion = 1;

        sealed class Wet
        {
            public double age;
            /// <summary>The pool stands level with this crest, at its lip, and would run over more edges than H2DamPools lets
            /// it (<see cref="H2DamPools.MaxSpillEdges"/>): that counts as water running over it while the pool stands beside it.</summary>
            public bool brim;
            /// <summary>The river's own course under a washed block: it holds the river back once the pool has run out, so it
            /// goes then (not saved: after a load it takes its time).</summary>
            public bool inRiver;
        }

        /// <summary>Loose blocks players placed, in dimension 0.</summary>
        static readonly HashSet<(int x, int y, int z)> placed = new();
        static readonly Dictionary<(int x, int y, int z), Wet> wet = new();

        static readonly BlockFacing[] H = BlockFacing.HORIZONTALS;
        static double sinceCheck, quiet;
        [System.ThreadStatic] static BlockReader reader;
        static readonly CellSet seen = new(), lips = new();
        static readonly Queue<(int x, int y, int z)> queue = new();
        static readonly List<(int x, int y, int z)> due = new();

        internal static int Remembered => placed.Count;
        internal static int Washing => wet.Count;

        public static void ResetWorld() { placed.Clear(); wet.Clear(); sinceCheck = 0; quiet = LogQuietSeconds; }

        public static void Placed(IWorldAccessor world, BlockPos pos)
        {
            if (pos.dimension != 0) return;
            var ba = world.BlockAccessor;
            if (!Liquids.Loose(Liquids.Placed(ba, pos))) { Forget(pos); return; }
            if (placed.Count >= MaxPlaced) Halve();
            placed.Add((pos.X, pos.Y, pos.Z));
            Wetted(ba, pos);
        }

        /// <summary>Water may stand on it already (a block put in under a stream), and then nothing there need change again.</summary>
        static void Wetted(IBlockAccessor ba, BlockPos pos)
        {
            if (Liquids.Fluid(ba, Liquids.Above(pos)).IsLiquid()) At((pos.X, pos.Y, pos.Z));
        }

        /// <summary>Did a player place the block that fell from <paramref name="from"/> (sand and gravel fall, and may slide, as
        /// an entity, which raises no place event)?</summary>
        public static bool Falls(BlockPos from) => from.dimension == 0 && placed.Contains((from.X, from.Y, from.Z));

        /// <summary>The block that fell from <paramref name="from"/> came to rest at <paramref name="to"/>.</summary>
        public static void Fell(IWorldAccessor world, BlockPos from, BlockPos to)
        {
            if (!Falls(from)) return;
            // another block put there meanwhile, or fallen after it, stays remembered
            if (!Liquids.Loose(Liquids.Placed(world.BlockAccessor, from))) Forget(from);
            Placed(world, to);
        }

        static void Halve()
        {
            bool odd = false;
            placed.RemoveWhere(c =>
            {
                odd = !odd;
                if (odd) wet.Remove(c);
                return odd;
            });
            Log?.Invoke($"Hydrology: {MaxPlaced} soil, sand and gravel blocks players placed are remembered; half are forgotten and will not wash out");
        }

        static void Forget(BlockPos pos) { placed.Remove((pos.X, pos.Y, pos.Z)); wet.Remove((pos.X, pos.Y, pos.Z)); }

        /// <summary>A player broke a block. A brim-full crest stays marked: once a spillway the player cut lowers the pool, no
        /// source stands beside the crest any more, so it holds nothing back and stays.</summary>
        public static void Broken(BlockPos pos)
        {
            if (pos.dimension == 0) Forget(pos);
        }

        static Wet At((int x, int y, int z) c) => wet.TryGetValue(c, out var w) ? w : wet[c] = new Wet();

        /// <summary>Liquid changed at <paramref name="pos"/>: a placed block under it starts to count. On every liquid update,
        /// so only a lookup.</summary>
        public static void WaterAt(BlockPos pos)
        {
            if (placed.Count == 0 || pos.dimension != 0) return;
            var c = (pos.X, pos.Y - 1, pos.Z);
            if (placed.Contains(c)) At(c);
        }

        /// <summary>A pool stands at <paramref name="y"/>, brim-full, and would go over at these columns. Kept also while
        /// washing out is switched off, so it starts where water stands when it is switched on.</summary>
        public static void Brim(int dim, List<(int x, int z)> cols, int y)
        {
            if (placed.Count == 0 || dim != 0) return;
            foreach (var (x, z) in cols) if (placed.Contains((x, y, z))) At((x, y, z)).brim = true;
        }

        /// <param name="washed">What a player's break of the block does: the pool behind it drains through the gap.</param>
        public static void Tick(IWorldAccessor world, double dt, System.Action<BlockPos> washed)
        {
            quiet += dt;
            if (wet.Count == 0 || Seconds <= 0) { sinceCheck = 0; return; }
            if ((sinceCheck += dt) < CheckSeconds) return;
            double step = sinceCheck;
            sinceCheck = 0;
            var ba = world.BlockAccessor;
            var p = new BlockPos(0);
            FindLips(ba, p);
            due.Clear();
            foreach (var (c, w) in wet)
            {
                if (!Liquids.Loaded(ba, p.Set(c.x, c.y, c.z))) continue;
                // the pool that stood brim-full beside it is gone
                if (w.brim && !HoldsBack(ba, c, p)) w.brim = false;
                if (!lips.Contains(c))
                {
                    w.age = System.Math.Max(0, w.age - step);
                    if (w.age == 0 && !w.brim && !RunsOver(ba, c, w, p)) due.Add(c);
                    continue;
                }
                w.age += step;
            }
            foreach (var c in due) wet.Remove(c);
            due.Clear();
            foreach (var (c, w) in wet) if (lips.Contains(c) && (w.age >= Time(c) || (w.inRiver && !PondDrains.RunningNear(p.Set(c.x, c.y, c.z))))) due.Add(c);
            // the longest over its time first
            due.Sort((a, b) => (wet[b].age - Time(b)).CompareTo(wet[a].age - Time(a)));
            for (int i = 0; i < due.Count && i < MaxPerCheck; i++)
                if (wet.ContainsKey(due[i]) && Counts(ba, due[i], p)) Wash(world, due[i], washed);
        }

        static double Time((int x, int y, int z) c)
        {
            int tall = 1;
            while (tall < MaxTall && placed.Contains((c.x, c.y - tall, c.z))) tall++;
            return Seconds * (Shortest + ForHeight / tall);
        }

        static void Wash(IWorldAccessor world, (int x, int y, int z) c, System.Action<BlockPos> washed)
        {
            if (quiet >= LogQuietSeconds) Log?.Invoke($"Hydrology: water running over a soil dam washes it out at {c.x},{c.y},{c.z}");
            quiet = 0;
            var p = new BlockPos(0);
            var through = Through(world.BlockAccessor, c);
            HydrologyStats.DamBlocksWashed += through.Count;
            foreach (var b in through) Forget(new BlockPos(b.x, b.y, b.z, 0));
            foreach (var b in through)
            {
                Sooner((b.x, b.y - 1, b.z));
                // the river goes on over what is left, also where its pool is not filled over it again
                if (wet.TryGetValue((b.x, b.y - 1, b.z), out var under))
                {
                    under.brim = true;
                    under.inRiver = EarthRiverQuery.RiverWater(p.Set(b.x, b.y - 1, b.z));
                }
                foreach (var f in H) { p.Set(b.x, b.y, b.z).Add(f); Sooner((p.X, p.Y, p.Z)); };
            }
            foreach (var b in through) Liquids.WashAway(world, new BlockPos(b.x, b.y, b.z, 0));
            // the pool's side first: the gap there is what lets it out
            foreach (var b in through) washed(new BlockPos(b.x, b.y, b.z, 0));
        }

        /// <summary>The shortest way from a lip through the wet blocks to one that holds the pool back, that one first: a
        /// layer opens through the whole dam at once (a gap in its outer side only let the water over the crest out).</summary>
        static List<(int x, int y, int z)> Through(IBlockAccessor ba, (int x, int y, int z) lip)
        {
            var from = new Dictionary<(int x, int y, int z), (int x, int y, int z)> { [lip] = lip };
            var way = new List<(int x, int y, int z)>();
            var p = new BlockPos(0);
            queue.Clear();
            queue.Enqueue(lip);
            while (queue.Count > 0)
            {
                var c = queue.Dequeue();
                if (HoldsBack(ba, c, p))
                {
                    for (; ; c = from[c]) { way.Add(c); if (c == lip) return way; }
                }
                foreach (var f in H)
                {
                    p.Set(c.x, c.y, c.z).Add(f);
                    var n = (p.X, p.Y, p.Z);
                    if (wet.ContainsKey(n) && !from.ContainsKey(n) && Counts(ba, n, p)) { from[n] = c; queue.Enqueue(n); }
                }
            }
            return way;
        }

        static void Sooner((int x, int y, int z) c)
        {
            if (placed.Contains(c)) { var w = At(c); w.age = System.Math.Max(w.age, BreachShare * Time(c)); }
        }

        /// <summary>The blocks the water drops past, of each run of wet blocks that holds water back somewhere. Runs are walked from
        /// a block with a drop beside it: the floor of a pond stays wet for ever and has none (HY-0042).</summary>
        static void FindLips(IBlockAccessor ba, BlockPos p)
        {
            seen.Clear();
            lips.Clear();
            var r = (reader ??= new BlockReader()).Start(ba);
            foreach (var start in wet.Keys)
            {
                if (seen.Contains(start) || !Drops(r, start, p) || !Counts(ba, start, p)) continue;
                bool holds = false;
                var run = new List<(int x, int y, int z)>();
                seen.Add(start);
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    var c = queue.Dequeue();
                    holds = holds || HoldsBack(ba, c, p);
                    if (Drops(r, c, p)) run.Add(c);
                    foreach (var f in H)
                    {
                        p.Set(c.x, c.y, c.z).Add(f);
                        var n = (p.X, p.Y, p.Z);
                        if (seen.Contains(n) || !wet.ContainsKey(n) || !Counts(ba, n, p)) continue;
                        seen.Add(n);
                        queue.Enqueue(n);
                    }
                }
                if (holds) foreach (var c in run) lips.Add(c);
            }
        }

        static bool Counts(IBlockAccessor ba, (int x, int y, int z) c, BlockPos p)
        {
            p.Set(c.x, c.y, c.z);
            return Liquids.Loaded(ba, p) && Liquids.Loose(Liquids.Placed(ba, p)) && Reinforced?.Invoke(p) != true && RunsOver(ba, c, wet[c], p);
        }

        static bool RunsOver(IBlockAccessor ba, (int x, int y, int z) c, Wet w, BlockPos p)
        {
            p.Set(c.x, c.y + 1, c.z);
            var f = Liquids.Fluid(ba, p);
            return Liquids.Handles(f) || (w.brim && Liquids.Floods(Liquids.Solid(ba, p), p));
        }

        static bool HoldsBack(IBlockAccessor ba, (int x, int y, int z) c, BlockPos p)
        {
            foreach (var face in H)
            {
                p.Set(c.x, c.y, c.z).Add(face);
                var f = Liquids.Fluid(ba, p);
                if (Liquids.Handles(f) && Liquids.IsSource(f)) return true;
            }
            return false;
        }

        static bool Drops(BlockReader r, (int x, int y, int z) c, BlockPos p)
        {
            foreach (var face in H)
            {
                p.Set(c.x, c.y, c.z).Add(face);
                if (!r.Loaded(p) || !Liquids.Floods(r.Solid(p, out var f), p) || Liquids.IsSource(f)) continue;
                p.Up();
                if (Liquids.Floods(r.Solid(p), p)) return true;
            }
            return false;
        }

        public static byte[] Save()
        {
            if (placed.Count == 0) return System.Array.Empty<byte>();
            using var m = new MemoryStream();
            using var w = new BinaryWriter(m);
            w.Write(SaveVersion);
            w.Write(placed.Count);
            foreach (var c in placed) { w.Write(c.x); w.Write((short)c.y); w.Write(c.z); }
            w.Write(wet.Count);
            foreach (var (c, e) in wet) { w.Write(c.x); w.Write((short)c.y); w.Write(c.z); w.Write((float)e.age); w.Write(e.brim); }
            w.Flush();
            return m.ToArray();
        }

        public static void Load(byte[] data)
        {
            ResetWorld();
            if (data == null || data.Length == 0) return;
            try
            {
                using var r = new BinaryReader(new MemoryStream(data));
                if (r.ReadByte() != SaveVersion) { Log?.Invoke("Hydrology: the saved soil dams are in a format this Hydrology does not read; they will not wash out"); return; }
                for (int n = r.ReadInt32(); n > 0; n--) placed.Add((r.ReadInt32(), r.ReadInt16(), r.ReadInt32()));
                for (int n = r.ReadInt32(); n > 0; n--) wet[(r.ReadInt32(), r.ReadInt16(), r.ReadInt32())] = new Wet { age = r.ReadSingle(), brim = r.ReadBoolean() };
            }
            catch (IOException) { Log?.Invoke("Hydrology: the saved soil dams end early; the blocks read so far are kept"); }
        }
    }
}
