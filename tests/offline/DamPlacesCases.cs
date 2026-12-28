// HY-0069: two places where blocks were set on one river take their turns, and come to an end.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.MathTools;

namespace Issue20Tests
{
    public static partial class Suite
    {
        static string[] SavedPools() => Encoding.UTF8.GetString(PondDrains.Save()).Split('\n').Where(l => l.StartsWith("pool ")).ToArray();

        static void DamPlacesCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            int g0;
            bool streams = DamStreams.Enabled;
            var (poolLog, clock) = (H2DamPools.Log, HeldLevels.Clock);
            foreach (string land in new[] { "all loaded", "its upper part never loads", "it never loads beside the dam", "its upper part never loads, streams off", "Earth does not answer for half an hour" })
            foreach (string what in new[] { "two open places", "four open places", "an open place and a dam", "two dams" })
            {
                lines.Clear();
                DamStreams.Enabled = !land.EndsWith("streams off");
                LandLoader.ResetWorld();
                LandLoader.Load = null;
                var (w, sim, g) = StripRiver();
                HeldLevels.Clock = () => sim.Now;
                H2DamPools.Log = DamStreams.Log = l => lines.Add($"{sim.Now / 1000.0:0}: {l}");
                if (land.StartsWith("its upper part")) g.Unloaded = q => q.X < 32;
                if (land == "it never loads beside the dam") g.Unloaded = q => q.X < BlockedX - 33;
                void Dam(int x)
                {
                    for (int y = 7; y <= 13; y++) for (int z = StripZ0; z <= StripZ1; z++)
                        if (!w.IsSolid(x, y, z)) { sim.PlaceStone(x, y, z); DamMarks.Placed(g, new BlockPos(x, y, z)); }
                }
                void Post(int x) { sim.PlaceStone(x, BlockedPlain, 39); DamMarks.Placed(g, new BlockPos(x, BlockedPlain, 39)); }
                if (what == "two dams") Dam(BlockedX + 14); else Post(BlockedX + 14);
                if (what == "four open places") { Post(BlockedX + 28); Post(BlockedX + 42); }
                if (what.Contains("open places")) Post(BlockedX); else Dam(BlockedX);
                bool mute = land.StartsWith("Earth");
                if (mute) EarthRiverQuery.NoAnswer = _ => true;
                // over an hour and a half of server time; a dam's waiting for land counts up to 20 minutes
                int starts = 0, last = 0;
                string at = "";
                const int ticks = 11000;
                for (int t = 0; t < ticks; t++)
                {
                    if (mute && t == 3600) EarthRiverQuery.NoAnswer = null;
                    RoundTicks(sim, g, 1);
                    string now = H2DamPools.Running > 0 ? SavedPools()[0] : "";
                    if (now != at && now != "") { starts++; last = t; }
                    at = now;
                }
                Console.WriteLine($"places on one river, {land}, {what}: {starts} starts, the last after {last / 2} s; {SavedPools().Length} still listed; lake {Standing(w, Lake, 1, BlockedX - 1)}; parked {lines.Count(l => l.Contains("and waits") || l.Contains("stops"))}");
                Check(H2DamPools.Running == 0 && SavedPools().Length == 0 && last < ticks - 300, $"{what} on a river, {land}: they come to an end ({starts} starts, the last after {last / 2} s, {SavedPools().Length} still listed; {string.Join(" | ", lines.TakeLast(12))})");
                g.Unloaded = null;
            }
            // a save keeps a wall's first block: gone on with from its far end after a restart, the wall is two places until they meet
            g0 = 0;
            foreach (string land in new[] { "a strip", "a wide river" })
            foreach (string how in new[] { "no restart", "restarted half built, the far end first", "restarted half built, the far end only, then the rest" })
            {
                lines.Clear();
                DamStreams.Enabled = true;
                bool wide = land == "a wide river";
                var (w, sim, g) = wide ? WideRiver() : StripRiver();
                HeldLevels.Clock = () => sim.Now;
                H2DamPools.Log = DamStreams.Log = l => lines.Add($"{sim.Now / 1000.0:0}: {l}");
                var wall = wide ? WideWall(w, 1).ToList() : (from y in Enumerable.Range(7, 7) from z in Enumerable.Range(StripZ0, StripZ1 - StripZ0 + 1) where !w.IsSolid(BlockedX, y, z) select new BlockPos(BlockedX, y, z)).ToList();
                int z0 = wall.Min(b => b.Z), z1 = wall.Max(b => b.Z), cut = z0 + (z1 - z0) / 3;
                void Set(IEnumerable<BlockPos> some) { int n = 0; foreach (var b in some) { if (!w.IsSolid(b.X, b.Y, b.Z)) sim.PlaceStone(b.X, b.Y, b.Z); DamMarks.Placed(g, b); if (++n % 4 == 0) RoundTicks(sim, g, 1); } }
                Set(wall.Where(b => b.Z <= cut));
                if (how != "no restart")
                {
                    var save = PondDrains.Save();
                    H2DamPools.ResetWorld(); DamStreams.ResetWorld();
                    PondDrains.Load(save);
                    Set(wall.Where(b => b.Z > z1 - 4).Reverse());
                    if (how.EndsWith("then the rest")) RoundTicks(sim, g, 60);
                }
                Set(wall.Where(b => b.Z > cut).OrderByDescending(b => b.Z).ThenBy(b => b.Y));
                RoundTicks(sim, g, 1500);
                int end = Standing(w, Lake, 1, BlockedX - 1);
                if (how == "no restart") g0 = end;
                Check(H2DamPools.Running == 0 && SavedPools().Length == 0 && DamStreams.Count == 1 && DamStreams.Cells > 0 && end == g0 && end > 500, $"{land}, a wall {how}: the lake of a wall built at once, and one stream ({end} of {g0}, {DamStreams.Count} streams, {DamStreams.Cells} cells; {string.Join(" | ", lines)})");
            }
            DamStreams.Enabled = streams;
            DamStreams.Log = null;
            (H2DamPools.Log, HeldLevels.Clock) = (poolLog, clock);
            EarthRiverQuery.FlowAt = -1;
            DamCaseEnd();
        }
    }
}
