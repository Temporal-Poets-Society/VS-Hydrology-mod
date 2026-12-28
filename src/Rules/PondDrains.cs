using System.Collections.Generic;
using System.Linq;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>H2 release: the drains that let an opened pond's water out over time, their tick, and the save of drains
    /// and river pools. The search that starts a drain: PondRelease.</summary>
    public static class PondDrains
    {
        /// <summary>Sources a second per opened cell and per block of water over the opening's floor (a weir); 0: all at once.</summary>
        public static double DrainRate = HydrologyConfig.Defaults.PondDrainRate;

        const int MaxRounds = 8;

        /// <summary>Rounds that follow each other at once. The later ones wait, longer each time: thin water that still runs
        /// off fills a cell or two again, and rounds of one block would be used up before it is gone (HY-0055).</summary>
        const int QuickRounds = 4;

        /// <summary>RunAll's rounds at most.</summary>
        const int MaxDrainRunAllRounds = 64;

        const int DrainMsPerSecond = 1000;

        internal sealed class Drain
        {
            public int dim, sill, rounds;
            public Block liquid;
            public int sourceId;
            public readonly List<(int x, int y, int z)> openings = new();
            public (int x, int y, int z) origin;
            public CellSet body;
            public List<(int x, int y, int z)> drained, filled;
            public int next, placed, lost;
            public double credit, age;
            public string why;
        }

        static readonly List<Drain> jobs = new();

        /// <summary>Cells a drain has emptied, which H2 does not fill again while it runs (the pond's flowing water runs over
        /// them to the opening).</summary>
        static readonly HashSet<(int, int, int, int)> draining = new();

        static readonly List<(int dim, string liquid, List<(int x, int y, int z)> openings, int rounds, long notBefore, int tries)> pending = new();

        /// <summary>A saved drain whose body reaches unloaded land is asked again this often (ms), this many times.</summary>
        const long PendingRetryMs = 5000;

        const int PendingTries = 60;

        /// <summary>The same for a body that reaches land loaded for its dam before and given back since: it comes within a second or two.</summary>
        const long LandRetryMs = 1000;

        /// <summary>A drain that ended looks once more after this long (ms).</summary>
        const long LookAgainMs = 10000;

        /// <summary>Seconds between a running drain's progress lines.</summary>
        const int ProgressLogSeconds = 30;

        /// <summary>A saved drain's line: dimension, liquid, rounds, openings; an opening is x,y,z.</summary>
        const int DrainFields = 4, OpeningCoordinates = 3;

        /// <summary>Resets the whole release family: drains, dam marks, large bodies and river pools.</summary>
        public static void ResetWorld() { jobs.Clear(); draining.Clear(); pending.Clear(); DamMarks.ResetWorld(); PondRelease.ResetWorld(); H2DamPools.ResetWorld(); DamStreams.ResetWorld(); LandLoader.ResetWorld(); DamNews.ResetWorld(); }

        public static bool Draining(BlockPos pos) => draining.Count > 0 && draining.Contains((pos.dimension, pos.X, pos.Y, pos.Z));

        public static int Running => jobs.Count;

        /// <summary>Does a drain run out through a gap near here?</summary>
        internal static bool RunningNear(BlockPos pos)
        {
            foreach (var j in jobs)
                if (j.dim == pos.dimension)
                    foreach (var (x, _, z) in j.openings)
                        if (System.Math.Abs(x - pos.X) <= PondRelease.MaxRun && System.Math.Abs(z - pos.Z) <= PondRelease.MaxRun) return true;
            return false;
        }

        public static int Pending => pending.Count;

        /// <summary>A drain here runs or waits: the land loaded for its dam is needed.</summary>
        internal static bool NeedsLand(int dim, int x, int y, int z)
        {
            bool Near((int x, int y, int z) o) => System.Math.Abs(o.x - x) <= H2DamPools.SameDam && System.Math.Abs(o.y - y) <= H2DamPools.SameDam && System.Math.Abs(o.z - z) <= H2DamPools.SameDam;
            return jobs.Exists(j => j.dim == dim && (Near(j.origin) || j.openings.Exists(Near))) || pending.Exists(w => w.dim == dim && w.openings.Exists(Near));
        }

        /// <summary>An opened dam's lake reaches land that was loaded for a dam and given back since (HY-0067): it is loaded again, and the drain waits
        /// for it. False: it is no such land, and the water stays.</summary>
        internal static bool WaitForLand(IWorldAccessor world, BlockPos pos, (int x, int z)? missing)
        {
            if (missing is not var (mx, mz)) return false;
            var o = (x: pos.X, y: pos.Y, z: pos.Z);
            // the wall's other blocks go with the first one's
            var wait = pending.Find(w => w.dim == pos.dimension && w.openings.Count > 0 && System.Math.Abs(w.openings[0].x - o.x) <= H2DamPools.SameDam
                && System.Math.Abs(w.openings[0].y - o.y) <= H2DamPools.SameDam && System.Math.Abs(w.openings[0].z - o.z) <= H2DamPools.SameDam).openings;
            var key = wait?[0] ?? o;
            if (!LandLoader.AskAgain(world, pos.dimension, key.x, key.y, key.z, mx, mz)) return false;
            if (wait == null) pending.Add((pos.dimension, Liquids.WaterSource.LiquidCode, new() { o }, 0, world.ElapsedMilliseconds + LandRetryMs, 0));
            else if (!wait.Contains(o)) wait.Add(o);
            return true;
        }

        /// <summary>Null: the exception is rethrown after every other drain has had its tick (the offline suite).</summary>
        public static System.Action<System.Exception> Fault;

        /// <summary>The water rules went off: every drain ends where it stands, without the layer it was draining (H5's guard
        /// on its holes is gone), and is kept as a saved one, so the rules going off loses nothing from the save.</summary>
        public static int EndAll(IWorldAccessor world)
        {
            int n = jobs.Count;
            foreach (var job in jobs.ToArray())
            {
                pending.Add((job.dim, job.liquid.LiquidCode, new List<(int x, int y, int z)>(job.openings), job.rounds, 0, 0));
                Finish(world, job, false);
            }
            draining.Clear();
            return n;
        }

        public static bool DrainingIn(int dim, List<(int x, int z)> cols)
        {
            if (draining.Count == 0) return false;
            var set = new HashSet<(int, int)>(cols);
            foreach (var (d, x, y, z) in draining) if (d == dim && set.Contains((x, z))) return true;
            return false;
        }

        /// <summary>A break beside a running drain's pond joins it as one more opening (true) rather than starting another.</summary>
        internal static bool Join(BlockPos pos, BlockPos start)
        {
            var key = (start.X, start.Y, start.Z);
            var opening = (pos.X, pos.Y, pos.Z);
            foreach (var j in jobs)
            {
                if (j.dim != pos.dimension || !(j.body.Contains(key) || Beside(j, pos))) continue;
                if (!j.openings.Contains(opening)) { j.openings.Add(opening); draining.Add((j.dim, pos.X, pos.Y, pos.Z)); }
                if (pos.Y < j.sill) j.sill = pos.Y;
                return true;
            }
            return false;
        }

        /// <summary>The source found beside a break may stand in the gap itself (the next block of a dam dug away): not the
        /// pond's water, but the same pond. Two drains over one pond fill each other's emptied cells when the first ends.</summary>
        static bool Beside(Drain j, BlockPos pos)
        {
            foreach (var f in BlockFacing.ALLFACES)
            {
                var n = pos.AddCopy(f);
                if (j.body.Contains((n.X, n.Y, n.Z)) || j.openings.Contains((n.X, n.Y, n.Z))) return true;
            }
            return false;
        }

        /// <summary>A new drain's openings are guarded from H2 from now on, and a river pool filling over its body stops.</summary>
        internal static void Begin(Drain job, List<(int x, int y, int z)> outs)
        {
            H2DamPools.Stop(job.dim, job.body);
            foreach (var o in outs)
            {
                job.openings.Add(o);
                draining.Add((job.dim, o.x, o.y, o.z));
            }
            HydrologyStats.Released++;
        }

        /// <summary>At rate 0 a drain runs to its end at once; otherwise the tick runs it.</summary>
        internal static void Run(IWorldAccessor world, Drain job)
        {
            if (DrainRate <= 0)
            {
                Step(world, job, int.MaxValue);
                Finish(world, job, false);
            }
            else jobs.Add(job);
        }

        static void Step(IWorldAccessor world, Drain job, int k)
        {
            var ba = world.BlockAccessor;
            var p = new BlockPos(job.dim);
            for (int i = 0; i < k && job.next < job.drained.Count; i++)
            {
                var (x, y, z) = job.drained[job.next];
                if (!Liquids.Loaded(ba, p.Set(x, y, z))) { LandLoader.AskAgain(world, job.dim, job.origin.x, job.origin.y, job.origin.z, x, z); break; }
                // the cell this source will stand at is in an unloaded chunk: wait, the source stays in the pond
                if (job.placed < job.filled.Count)
                {
                    var (wx, wy, wz) = job.filled[job.placed];
                    if (!Liquids.Loaded(ba, p.Set(wx, wy, wz))) { LandLoader.AskAgain(world, job.dim, job.origin.x, job.origin.y, job.origin.z, wx, wz); break; }
                    p.Set(x, y, z);
                }
                job.next++;
                var f = Liquids.Fluid(ba, p);
                if (!Liquids.IsSource(f) || !Liquids.Same(f, job.liquid)) continue;
                Liquids.SetAndWake(world, p, 0);
                draining.Add((job.dim, x, y, z));
                HeldLevels.ForgetAround(job.dim, x, y, z);
                HydrologyStats.ReleasedCells++;
                if (job.placed >= job.filled.Count) { HydrologyStats.ReleaseAbsorbed++; continue; }
                var (fx, fy, fz) = job.filled[job.placed++];
                p.Set(fx, fy, fz);
                if (!Liquids.Loaded(ba, p) || !Liquids.CanTake(ba, p, job.liquid))
                {
                    job.lost++;
                    continue;
                }
                Liquids.SetAndWake(world, p, job.sourceId);
                HeldLevels.ForgetAround(job.dim, fx, fy, fz);
            }
        }

        static void Finish(IWorldAccessor world, Drain job, bool again)
        {
            jobs.Remove(job);
            var ba = world.BlockAccessor;
            var p = new BlockPos(job.dim);
            foreach (var (x, y, z) in job.openings) draining.Remove((job.dim, x, y, z));
            draining.Remove((job.dim, job.origin.x, job.origin.y, job.origin.z));
            // what H2 remembered about these cells while the drain guarded them is stale
            var box = HeldLevels.BoxAt(job.origin.x, job.origin.y, job.origin.z);
            foreach (var (x, y, z) in job.drained) HeldLevels.Grow(ref box, x, y, z);
            HeldLevels.ForgetHeldNear(job.dim, box, PondRelease.MaxRun);
            foreach (var (x, y, z) in job.drained)
            {
                draining.Remove((job.dim, x, y, z));
                // flowing water left in an emptied cell is asked again: what still holds it there (a dam's lower course, a lake
                // feeding a channel) fills it
                var f = Liquids.Fluid(ba, p.Set(x, y, z));
                if (Liquids.Handles(f) && !Liquids.IsSource(f)) f.OnNeighbourBlockChange(world, p.Copy(), p.Copy());
            }
            PondRelease.Log?.Invoke($"Hydrology: a pond opened at {job.origin.x},{job.origin.y},{job.origin.z} has let out {job.next} sources" +
                        (job.lost > 0 ? $" ({job.lost} reached cells the stream had filled already)" : ""));
            if (!again || job.rounds + 1 >= MaxRounds) return;
            if (job.rounds + 1 >= QuickRounds)
            {
                LookAgain(world, job, LookAgainMs / 4 << (job.rounds + 1 - QuickRounds));
                return;
            }
            // the first opening that finds water above it starts the round; the others join it
            int more = 0;
            foreach (var (x, y, z) in job.openings) more += PondRelease.Opened(world, new BlockPos(x, y, z, job.dim), job.rounds + 1, true, job.openings, out _);
            // the cells round the opening have only just been emptied: what is left farther up reaches it in a few seconds
            if (more == 0) LookAgain(world, job, LookAgainMs);
        }

        static void LookAgain(IWorldAccessor world, Drain job, long ms)
        {
            if (job.openings.Count > 0) pending.Add((job.dim, job.liquid.LiquidCode, new List<(int x, int y, int z)>(job.openings), job.rounds + 1, world.ElapsedMilliseconds + ms, 0));
        }

        public static void Tick(IWorldAccessor world, float dt)
        {
            var ba = world.BlockAccessor;
            var p = new BlockPos(0);
            long now = world.ElapsedMilliseconds;
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                var (dim, liquid, openings, rounds, notBefore, tries) = pending[i];
                if (now < notBefore) continue;
                p.dimension = dim;
                var (x, y, z) = openings[0];
                if (!Liquids.Loaded(ba, p.Set(x, y, z))) continue;
                pending.RemoveAt(i);
                bool started = false, unknown = false, asked = false;
                try
                {
                    foreach (var o in openings)
                    {
                        if (PondRelease.Opened(world, new BlockPos(o.x, o.y, o.z, dim), rounds, true, openings, out bool notLoaded) > 0) started = true;
                        unknown |= notLoaded;
                        if (!notLoaded || PondRelease.missing is not var (mx, mz) || !LandLoader.AskAgain(world, dim, x, y, z, mx, mz)) continue;
                        asked = true;
                        break;
                    }
                }
                catch (System.Exception e)
                {
                    if (Fault != null) { Fault(e); continue; }
                    throw;
                }
                // the land round the pond is still loading (it would be measured smaller than it is, and a lake could drain): ask
                // again in a few seconds
                if (!started && unknown)
                {
                    if (tries + 1 < PendingTries) pending.Add((dim, liquid, openings, rounds, now + (asked ? LandRetryMs : PendingRetryMs), tries + 1));
                    else PondRelease.LogKept?.Invoke($"Hydrology: a saved drain at {x},{y},{z} gives up: its pond's land did not load within {PendingTries * PendingRetryMs / DrainMsPerSecond} s");
                }
            }
            System.Exception failed = null;
            foreach (var job in jobs.ToArray())
            {
                try { TickJob(world, job, dt, p); }
                catch (System.Exception e)
                {
                    jobs.Remove(job);
                    foreach (var (x, y, z) in job.drained) draining.Remove((job.dim, x, y, z));
                    foreach (var (x, y, z) in job.openings) draining.Remove((job.dim, x, y, z));
                    draining.Remove((job.dim, job.origin.x, job.origin.y, job.origin.z));
                    if (Fault != null) Fault(e); else failed ??= e;
                }
            }
            if (failed != null) throw failed;
        }

        static void TickJob(IWorldAccessor world, Drain job, float dt, BlockPos p)
        {
            var ba = world.BlockAccessor;
            p.dimension = job.dim;
            var (ox, oy, oz) = job.origin;
            if (!Liquids.Loaded(ba, p.Set(ox, oy, oz))) return;
            job.openings.RemoveAll(o => !Liquids.Open(ba, p.Set(o.x, o.y, o.z)));
            if (job.openings.Count == 0)
            {
                // the layer it was draining goes all the same (its holes would fill again from the sources left, an endless supply):
                // volume is kept to the layer
                if (job.next < job.drained.Count)
                {
                    int y = job.drained[job.next].y, rest = 0;
                    for (int i = job.next; i < job.drained.Count && job.drained[i].y == y; i++) rest++;
                    Step(world, job, rest);
                }
                Finish(world, job, false);
                return;
            }
            int top = job.next < job.drained.Count ? job.drained[job.next].y : job.sill;
            job.credit += DrainRate * Width(job.openings) * System.Math.Max(1, top - job.sill + 1) * dt;
            int k = (int)job.credit;
            job.credit -= k;
            if (k > 0) Step(world, job, k);
            if ((int)((job.age + dt) / ProgressLogSeconds) > (int)(job.age / ProgressLogSeconds))
                PondRelease.LogKept?.Invoke($"Hydrology: the pond opened at {ox},{oy},{oz} has let out {job.next} of {job.drained.Count} sources through {job.openings.Count} cells ({job.placed} stood below)");
            job.age += dt;
            if (job.next >= job.drained.Count) Finish(world, job, true);
        }

        static readonly HashSet<(int, int)> widthColumns = new();

        /// <summary>The columns an outlet's open cells span (a breach 2 wide and 2 deep is 2 wide; the depth is the head).</summary>
        internal static int Width(List<(int x, int y, int z)> openings)
        {
            var columns = widthColumns;
            columns.Clear();
            foreach (var o in openings) columns.Add((o.x, o.z));
            return System.Math.Max(1, columns.Count);
        }

        public static void RunAll(IWorldAccessor world)
        {
            for (int guard = 0; jobs.Count > 0 && guard < MaxDrainRunAllRounds; guard++)
                foreach (var job in jobs.ToArray())
                {
                    Step(world, job, int.MaxValue);
                    if (job.next >= job.drained.Count) Finish(world, job, true);
                }
        }

        /// <summary>The first line of the saved data, "hydrology-drains 1"; a save without it is the same format. A later
        /// format bumps the number, so an older Hydrology refuses it on purpose.</summary>
        public const string SaveHeader = "hydrology-drains";
        public const int SaveVersion = 1;

        /// <summary>The drains to keep with the world: a version line, then one line each, "dimension liquid rounds
        /// x,y,z;x,y,z" (and the river pools' "pool dimension x,y,z").</summary>
        public static byte[] Save()
        {
            if (jobs.Count == 0 && pending.Count == 0 && H2DamPools.Running == 0 && !H2DamPools.HasPending && DamStreams.Count == 0) return System.Array.Empty<byte>();
            var sb = new StringBuilder();
            sb.Append(SaveHeader).Append(' ').Append(SaveVersion).Append('\n');
            H2DamPools.Save(sb);
            DamStreams.Save(sb);
            foreach (var j in jobs)
                sb.Append(j.dim).Append(' ').Append(j.liquid.LiquidCode).Append(' ').Append(j.rounds).Append(' ')
                  .Append(string.Join(";", j.openings.Select(o => $"{o.x},{o.y},{o.z}"))).Append('\n');
            foreach (var (dim, liquid, openings, rounds, _, _) in pending)
                sb.Append(dim).Append(' ').Append(liquid).Append(' ').Append(rounds).Append(' ')
                  .Append(string.Join(";", openings.Select(o => $"{o.x},{o.y},{o.z}"))).Append('\n');
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        public static void Load(byte[] data)
        {
            ResetWorld();
            if (data == null) return;
            var lines = Encoding.UTF8.GetString(data).Split('\n');
            if (lines.Length > 0 && lines[0].StartsWith(SaveHeader + " ", System.StringComparison.Ordinal))
            {
                if (!int.TryParse(lines[0].Substring(SaveHeader.Length + 1), out int version) || version > SaveVersion)
                {
                    PondRelease.Log?.Invoke($"Hydrology: the saved pond drains and river pools are in a format this Hydrology does not read ({lines[0]}); they do not restart and are dropped at the next save");
                    return;
                }
            }
            foreach (var line in lines)
            {
                if (line.StartsWith(SaveHeader, System.StringComparison.Ordinal)) continue;
                var parts = line.Split(' ');
                if (H2DamPools.Load(parts) || DamStreams.Load(parts)) continue;
                if (parts.Length != DrainFields || !int.TryParse(parts[0], out int dim) || !int.TryParse(parts[2], out int rounds)) continue;
                var openings = new List<(int x, int y, int z)>();
                foreach (var o in parts[DrainFields - 1].Split(';'))
                {
                    var c = o.Split(',');
                    if (c.Length == OpeningCoordinates && int.TryParse(c[0], out int x) && int.TryParse(c[1], out int y) && int.TryParse(c[2], out int z)) openings.Add((x, y, z));
                }
                if (openings.Count > 0) pending.Add((dim, parts[1], openings, rounds, 0, 0));
            }
            H2DamPools.Loaded();
        }
    }
}
