using System;
using System.Collections.Generic;
using Vintagestory.API.Common;

namespace Hydrology.Rules
{
    /// <summary>Loads land that a dammed river's water reaches and no player has loaded, so the water goes on to its drainage instead
    /// of stopping there (HY-0050). A few chunk columns at once, and so many per dam and on the server at one time; past that the water
    /// waits for players as before. Each column belongs to the dams that asked for it, and stays as long as one of them is at work
    /// (HY-0067). Nothing is unloaded here: a column is only kept from growing old (<see cref="Refresh"/>), and the game unloads it
    /// itself once nobody does that and no player is near.</summary>
    public static class LandLoader
    {
        /// <summary>Loads a chunk column (dimension 0) and calls back once it is loaded; null: no server, the water waits.</summary>
        public static Action<int, int, Action> Load;
        /// <summary>Keeps a loaded column from growing old; false: it is not loaded.</summary>
        public static System.Func<int, int, bool> Refresh;
        public static Action<string> Log;

        /// <summary>MaxPerDam, MaxKept: columns at one time. MaxLoading: columns loading at once on the whole server; a dam waits for one
        /// at a time.</summary>
        internal const int MaxPerDam = 16, MaxKept = 64, MaxLoading = 4;
        /// <summary>RefreshMs: the game unloads a column 12 s after the last refresh, so well below that. IdleMs: a dam that has done nothing
        /// for this long gives its land back (its water has settled, and what comes next has begun). StuckMs: longer than the pause between
        /// two asks of a dam that waits for land. TurnMs: a dam that gave its land to another takes nobody's for this long.</summary>
        const long TimeoutMs = 30000, RefreshMs = 1000, IdleMs = 60000, StuckMs = 45000, TurnMs = 600000;
        const int ChunkShift = 5;

        /// <summary>A column kept for its dams; loading: asked for at that time and not there yet.</summary>
        sealed class Column { public bool loading; public long since; public readonly List<(int dim, int x, int y, int z)> dams = new(); }

        /// <summary>A dam that has asked for land: when it was last at work, when it was last refused land, and when it had to give its own to
        /// another dam.</summary>
        sealed class Dam { public long worked, refused = -StuckMs - 1, gave = -TurnMs - 1; }

        static readonly Dictionary<(int cx, int cz), Column> columns = new();
        static readonly Dictionary<(int dim, int x, int y, int z), Dam> dams = new();
        static readonly Queue<(int dim, int x, int y, int z)> loaded = new();
        /// <summary>Columns loaded for a dam in this session: one given back is loaded again for a dam that still needs it.</summary>
        static readonly HashSet<(int cx, int cz)> had = new();
        /// <summary>A column asked for in an older world tells nobody.</summary>
        static int session;
        static long refreshAt;
        static bool capLogged;

        internal static int Kept => columns.Count;

        public static void ResetWorld()
        {
            lock (loaded) { session++; columns.Clear(); dams.Clear(); loaded.Clear(); had.Clear(); refreshAt = 0; }
            capLogged = false;
        }

        /// <summary>No more land is loaded for the dam at (x, y, z) now: its water waits for players there.</summary>
        internal static bool Spent(int dim, int x, int y, int z)
        {
            lock (loaded) return Load == null || dim != 0 || columns.Count >= MaxKept || Held((dim, x, y, z)) >= MaxPerDam;
        }

        static int Held((int, int, int, int) dam)
        {
            int n = 0;
            foreach (var c in columns.Values) if (c.dams.Contains(dam)) n++;
            return n;
        }

        /// <summary>The water of the dam at (x, y, z) waits for land at (bx, bz). True: that land is asked for.</summary>
        public static bool Ask(IWorldAccessor world, int dim, int x, int y, int z, int bx, int bz)
        {
            if (Load == null || dim != 0) return false;
            long now = world.ElapsedMilliseconds;
            var c = (bx >> ChunkShift, bz >> ChunkShift);
            var dam = (dim, x, y, z);
            int asks;
            lock (loaded)
            {
                asks = session;
                if (!dams.TryGetValue(dam, out var who)) dams[dam] = who = new();
                who.worked = now;
                if (columns.TryGetValue(c, out var under))
                {
                    if (!under.loading) return false;
                    if (!under.dams.Contains(dam)) under.dams.Add(dam);
                    return true;
                }
                // one that takes too long holds up nobody; it still tells its dams when it comes
                int busy = 0;
                foreach (var other in columns.Values)
                {
                    if (!other.loading || now - other.since >= TimeoutMs) continue;
                    if (++busy >= MaxLoading || other.dams.Contains(dam)) return false;
                }
                if (Held(dam) >= MaxPerDam) { who.refused = now; return false; }
                if (columns.Count >= MaxKept && (now - who.gave <= TurnMs || !MakeRoom(world, dam, now)))
                {
                    who.refused = now;
                    if (!capLogged) { capLogged = true; Log?.Invoke($"Hydrology: {columns.Count} chunk columns are loaded for dammed rivers; the water of others waits until some are given back, or for players"); }
                    return false;
                }
                columns[c] = new Column { loading = true, since = now, dams = { dam } };
                had.Add(c);
            }
            Log?.Invoke($"Hydrology: the water of the dam at {x},{y},{z} reaches land not loaded at {bx},{bz}: it is loaded");
            Load(c.Item1, c.Item2, () => Loaded(asks, c));
            return true;
        }

        /// <summary>The dam's work stops at land that has been unloaded since. Land that was loaded for a dam before is loaded again; other land
        /// is the players', and the dam waits for them: false.</summary>
        internal static bool AskAgain(IWorldAccessor world, int dim, int x, int y, int z, int bx, int bz)
        {
            if (Load == null || dim != 0) return false;
            bool ours;
            lock (loaded)
            {
                ours = had.Contains((bx >> ChunkShift, bz >> ChunkShift));
                if (!ours && dams.TryGetValue((dim, x, y, z), out var who)) who.refused = world.ElapsedMilliseconds;
            }
            if (ours) Ask(world, dim, x, y, z, bx, bz);
            return ours;
        }

        /// <summary>Land for one more dam: a dam that is done gives its own at once; else one that waits for more land than it gets, and so
        /// does nothing with what it has. Dams that need more than there is take turns.</summary>
        static bool MakeRoom(IWorldAccessor world, (int, int, int, int) asking, long now)
        {
            foreach (bool stuck in new[] { false, true })
                foreach (var (dam, who) in dams)
                {
                    if (dam == asking || (stuck ? now - who.refused > StuckMs : AtWork(world, dam))) continue;
                    if (!GiveBack(dam, now, stuck ? "waits for more land than it gets, and another dam needs some" : "is done")) continue;
                    if (stuck) who.gave = now;
                    if (columns.Count < MaxKept) return true;
                }
            return false;
        }

        /// <summary>The dam's columns that no other dam needs are kept no longer. False: it had none of those.</summary>
        static bool GiveBack((int dim, int x, int y, int z) dam, long now, string why)
        {
            int n = 0;
            foreach (var (c, column) in columns)
            {
                // one still loading leaves when it is there, or is given up
                if (!column.dams.Remove(dam) || column.dams.Count > 0 || (column.loading && now - column.since < TimeoutMs)) continue;
                columns.Remove(c);
                n++;
            }
            if (n > 0) Log?.Invoke($"Hydrology: the dam at {dam.x},{dam.y},{dam.z} {why}: {n} chunk columns loaded for it are given back");
            return n > 0;
        }

        static bool AtWork(IWorldAccessor world, (int dim, int x, int y, int z) dam)
            => H2DamPools.NeedsLand(world.BlockAccessor, dam.dim, dam.x, dam.y, dam.z) || DamStreams.NeedsLand(world.BlockAccessor, dam.dim, dam.x, dam.y, dam.z)
            || PondDrains.NeedsLand(dam.dim, dam.x, dam.y, dam.z);

        static void Loaded(int asks, (int, int) c)
        {
            lock (loaded)
                if (asks == session && columns.TryGetValue(c, out var column) && column.loading)
                {
                    column.loading = false;
                    foreach (var dam in column.dams) loaded.Enqueue(dam);
                    if (column.dams.Count == 0) columns.Remove(c);
                }
        }

        /// <summary>The dams whose land has loaded plan again over it. The land of dams at work stays, that of the others is given back.</summary>
        public static void Tick(IWorldAccessor world)
        {
            if (loaded.Count == 0 && dams.Count == 0) return;
            lock (loaded)
            {
                while (loaded.Count > 0)
                {
                    var d = loaded.Dequeue();
                    H2DamPools.Again(world, d.dim, d.x, d.y, d.z);
                    DamStreams.LandLoaded(world, d.dim, d.x, d.y, d.z);
                }
                long now = world.ElapsedMilliseconds;
                if (now < refreshAt) return;
                refreshAt = now + RefreshMs;
                foreach (var (dam, who) in dams)
                {
                    if (AtWork(world, dam)) { who.worked = now; continue; }
                    if (now - who.worked < IdleMs) continue;
                    GiveBack(dam, now, "is done");
                    dams.Remove(dam);
                }
                // another mod or a command may have unloaded it: it can be asked for again
                foreach (var (c, column) in columns) if (!column.loading && Refresh?.Invoke(c.cx, c.cz) == false) columns.Remove(c);
            }
        }
    }
}
