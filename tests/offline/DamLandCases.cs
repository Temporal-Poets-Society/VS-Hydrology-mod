// HY-0067: the land loaded for a dam goes back when the dam is done, so any number of dams in a session get theirs.
using System;
using System.Collections.Generic;
using System.Linq;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        /// <summary>The server's chunk columns as the game keeps them: one loaded on request comes a second later, and goes 12 s after it was
        /// last kept fresh.</summary>
        sealed class FakeLand
        {
            public readonly Dictionary<(int cx, int cz), long> Fresh = new();
            readonly List<(long at, int cx, int cz, Action done)> coming = new();
            readonly Sim sim;
            public int Loads;

            public FakeLand(Sim sim)
            {
                this.sim = sim;
                LandLoader.ResetWorld();
                LandLoader.Load = (cx, cz, done) => { Loads++; coming.Add((sim.Now + 1000, cx, cz, done)); };
                LandLoader.Refresh = (cx, cz) => { if (!Fresh.ContainsKey((cx, cz))) return false; Fresh[(cx, cz)] = this.sim.Now; return true; };
            }

            public bool Has(int x, int z) => Fresh.ContainsKey((x >> 5, z >> 5));

            public void Tick()
            {
                foreach (var c in coming.Where(c => c.at <= sim.Now).ToList()) { coming.Remove(c); Fresh[(c.cx, c.cz)] = sim.Now; c.done(); }
                foreach (var c in Fresh.Where(f => sim.Now - f.Value > 12000).Select(f => f.Key).ToList()) Fresh.Remove(c);
            }
        }

        static void DamLandCases()
        {
            DamCaseStart();
            var lines = new List<string>();
            var (poolLog, clock, rate) = (H2DamPools.Log, HeldLevels.Clock, PondDrains.DrainRate);
            LandLoader.Log = lines.Add;
            // the lake reaches land nobody has loaded, or the stream does, below a lower plain; with all the land taken by earlier dams, or not
            foreach (string far in new[] { "lake", "stream" })
            foreach (bool taken in new[] { false, true })
            {
                string name = $"a dam's {far} on land not loaded{(taken ? ", after dams that took all of it" : "")}";
                lines.Clear();
                PondDrains.DrainRate = 0;
                var (w, sim, g) = far == "lake" ? StripRiver(true) : BlockedRiver(hollow: false);
                HeldLevels.Clock = () => sim.Now;
                H2DamPools.Log = DamStreams.Log = PondRelease.Log = l => lines.Add($"{sim.Now / 1000.0:0.0}: {l}");
                var land = new FakeLand(sim);
                g.Unloaded = q => (far == "lake" ? q.X < 32 : q.Z >= 96) && !land.Has(q.X, q.Z) || q.X >= 10000; // nobody is at the earlier dams any more
                void Ticks(int n) { for (int i = 0; i < n; i++) { land.Tick(); LandLoader.Tick(g); RoundTicks(sim, g, 1); } }
                if (taken)
                {
                    // four earlier dams, done long ago
                    for (int i = 0; i < LandLoader.MaxKept; i++) { LandLoader.Ask(g, 0, 10000 * (1 + i / LandLoader.MaxPerDam), 9, 0, 50000 + 32 * i, 0); Ticks(4); }
                }
                int loads = land.Loads;
                var (z0, z1) = far == "lake" ? (StripZ0 + 1, StripZ1) : (1, 74);
                for (int y = 7; y <= 13; y++) for (int z = z0; z <= z1; z++)
                    if (!w.IsSolid(BlockedX, y, z)) { sim.PlaceStone(BlockedX, y, z); DamMarks.Placed(g, new BlockPos(BlockedX, y, z)); if (z % 2 == 0) Ticks(1); }
                Ticks(300);
                int lake = Standing(w, Lake, 1, 31), cells = DamStreams.Cells, kept = LandLoader.Kept;
                string log = string.Join(" | ", lines);
                Check(land.Loads > loads && cells > 0 && DamStreams.Running == 0 && (far == "lake" ? lake > 500 : DamStreams.EndsIn(q => q.Z >= 96)),
                    $"{name}: it comes ({land.Loads - loads} chunk columns, {lake} of lake there, {cells} stream cells; {log})");
                Ticks(200);
                Check(LandLoader.Kept == 0 && land.Fresh.Count == 0, $"{name}: when it is done the land goes back ({kept} columns at its end, then {LandLoader.Kept} kept and {land.Fresh.Count} loaded; {string.Join(" | ", lines)})");
                Ticks(400);
                Check(land.Fresh.Count == 0 && DamStreams.Cells == cells && DamStreams.Running == 0, $"{name}: and nothing asks for it again ({land.Fresh.Count} loaded, {DamStreams.Cells} of {cells} stream cells)");

                // the dam is opened: lake and stream go on the far land too
                PondDrains.DrainRate = 1;
                lines.Clear();
                loads = land.Loads;
                OpenDam(w, sim, g);
                for (int i = 0; i < 40 && (i == 0 || PondDrains.Running + PondDrains.Pending + DamStreams.Count > 0); i++) Ticks(100);
                Ticks(300);
                g.Unloaded = null;
                PondDrains.DrainRate = 0;
                // what the stream left of its own runs dry by the game's rules; nothing raised stays
                sim.Settle(600_000, 3_000_000);
                int left = far == "lake" ? Standing(w, Lake, 1, 140) : DamStreams.Cells + StreamWet(w, 75, 99, false);
                Check(land.Loads > loads && left == 0 && DamStreams.Count == 0, $"{name}, opened: its water goes there too ({left} left, {land.Loads - loads} chunk columns, {DamStreams.Count} records; {string.Join(" | ", lines)})");
                Check(LandLoader.Kept == 0 && land.Fresh.Count == 0, $"{name}, opened: the land goes back ({LandLoader.Kept} kept, {land.Fresh.Count} loaded; {string.Join(" | ", lines)})");
            }
            PondRelease.Log = null;
            DamStreams.Log = null;
            (H2DamPools.Log, HeldLevels.Clock, PondDrains.DrainRate) = (poolLog, clock, rate);
            EarthRiverQuery.FlowAt = -1;
            LandTurnsCase();
            LandLoader.Log = null;
            LandLoader.Load = null;
            LandLoader.Refresh = null;
            LandLoader.ResetWorld();
            DamCaseEnd();
        }

        /// <summary>Dams that are all at work and need more than there is: each gets its turn, none takes land in quick turns, and a column two
        /// dams asked for stays until both are done.</summary>
        static void LandTurnsCase()
        {
            var (w, sim, g) = StripRiver();
            var land = new FakeLand(sim);
            // they wait for a river that never answers, so they are at work for 20 minutes
            var save = new System.Text.StringBuilder();
            const int Dams = 7;
            for (int i = 0; i < Dams; i++) save.Append($"pool 0 {4 + 20 * i},11,60\n");
            PondDrains.Load(System.Text.Encoding.UTF8.GetBytes(save.ToString()));
            var got = new int[Dams];
            var loads = new List<int>();
            var load = LandLoader.Load;
            int asking = 0, shared = 0, most = 0;
            LandLoader.Load = (cx, cz, done) => { got[asking]++; load(cx, cz, done); };
            for (int t = 0; t < 2000; t++)
            {
                land.Tick();
                LandLoader.Tick(g);
                most = Math.Max(most, LandLoader.Kept);
                // each asks for its next column as soon as it has the last, and for 40 in all
                for (asking = 0; asking < Dams && t % 4 == 0; asking++) LandLoader.Ask(g, 0, 4 + 20 * asking, 11, 60, 32 * (1000 * asking + got[asking] % 40), 0);
                sim.Run(500);
                if (t % 200 == 199) loads.Add(land.Loads);
            }
            Check(got.All(n => n >= LandLoader.MaxPerDam) && most <= LandLoader.MaxKept,
                $"{Dams} dams that need more land than there is: each gets its turn ({string.Join(", ", got)} columns, at most {most} at one time)");
            Check(land.Loads < 2 * Dams * LandLoader.MaxPerDam * 2, $"{Dams} dams that need more land than there is: they do not take it in quick turns ({string.Join(", ", loads)} loads)");

            // two dams on one column: the first is done, the second at work
            LandLoader.ResetWorld();
            PondDrains.Load(System.Text.Encoding.UTF8.GetBytes("pool 0 4,11,60\n"));
            LandLoader.Load = load;
            bool both = LandLoader.Ask(g, 0, 900, 11, 60, 32000, 0) && LandLoader.Ask(g, 0, 4, 11, 60, 32000, 0);
            for (int t = 0; t < 300; t++) { land.Tick(); LandLoader.Tick(g); sim.Run(500); }
            shared = LandLoader.Kept;
            H2DamPools.ResetWorld();
            for (int t = 0; t < 300; t++) { land.Tick(); LandLoader.Tick(g); sim.Run(500); }
            Check(both && shared == 1 && LandLoader.Kept == 0 && !land.Has(32000, 0), $"a chunk column of two dams stays until both are done ({shared}, then {LandLoader.Kept})");
        }
    }
}
