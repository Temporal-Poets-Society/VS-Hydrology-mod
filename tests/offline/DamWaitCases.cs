// F1 (HY-0035, HY-0029; design overview/proposals/2026-12-12-hydrology-f1-design.md section 3): a dam waits while
// Hydrology cannot ask Earth about its river, and spends its 20 minutes only on asked answers. The cases use only what
// hy-baseline-2 also has (the public API, the fake query, and H2DamPools' and DamMarks' state read by name), so they
// compile against its src, and each fails there. They run after the 72 cases of hy-baseline-2's probe.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Hydrology;
using Hydrology.Rules;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using WaterSim;

namespace Issue20Tests
{
    public static partial class Suite
    {
        const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        static IList DamPending => (IList)typeof(H2DamPools).GetField("pending", Hidden).GetValue(null);
        static IList DamPoolList => (IList)typeof(H2DamPools).GetField("pools", Hidden).GetValue(null);
        static HashSet<(int, int, int)> DammedColumns => HiddenField<HashSet<(int, int, int)>>(typeof(DamMarks), "dammed");
        static object Member(object o, string name) => o?.GetType().GetField(name, Instance)?.GetValue(o);
        static void SetMember(object o, string name, object value) => o.GetType().GetField(name, Instance).SetValue(o, value);

        /// <summary>A dam's counted waiting (ms), or -1 where the build keeps none.</summary>
        static long Budget(object o) => Member(o, "waitedMs") is long ms ? ms : -1;

        static bool Waits((int x, int y, int z) d) =>
            DamPending.Cast<object>().Any(e => (int)Member(e, "x") == d.x && (int)Member(e, "y") == d.y && (int)Member(e, "z") == d.z);

        static object WaitingEntry((int x, int y, int z) d) =>
            DamPending.Cast<object>().FirstOrDefault(e => (int)Member(e, "x") == d.x && (int)Member(e, "y") == d.y && (int)Member(e, "z") == d.z);

        static string DamSave() => Encoding.UTF8.GetString(PondDrains.Save());

        static bool Saved((int x, int y, int z) d) => DamSave().Contains($"pool 0 {d.x},{d.y},{d.z}\n");

        static void LoadDams(params (int x, int y, int z)[] dams) =>
            PondDrains.Load(Encoding.UTF8.GetBytes(PondDrains.SaveHeader + " 1\n" + string.Concat(dams.Select(d => $"pool 0 {d.x},{d.y},{d.z}\n"))));

        /// <summary>DamMarks' session set filled with columns of another dimension, as many river columns marked before.</summary>
        static void FillDammed(int count)
        {
            var d = DammedColumns;
            d.Clear();
            for (int i = 0; d.Count < count; i++) d.Add((7, i, 0));
        }

        /// <summary>The waiting list filled with dams far away whose next ask lies far ahead.</summary>
        static void FillPending(int count)
        {
            var list = DamPending;
            var type = list.GetType().GetGenericArguments()[0];
            for (int i = list.Count; i < count; i++)
            {
                var e = Activator.CreateInstance(type, true);
                SetMember(e, "dim", 0); SetMember(e, "x", 100_000 + i * 100); SetMember(e, "y", 64); SetMember(e, "z", 100_000);
                SetMember(e, "notBefore", long.MaxValue / 2);
                list.Add(e);
            }
        }

        /// <summary>Every line the pools and the release log while it is open, passed on to the sinks it replaced.</summary>
        sealed class LogTap : IDisposable
        {
            public readonly List<string> Lines = new();
            readonly Action<string> pools = H2DamPools.Log, release = PondRelease.Log;
            public LogTap()
            {
                H2DamPools.Log = l => { Lines.Add(l); pools?.Invoke(l); };
                PondRelease.Log = l => { Lines.Add(l); release?.Invoke(l); };
            }
            public int Count(string part) => Lines.Count(l => l.Contains(part));
            public void Dispose() { H2DamPools.Log = pools; PondRelease.Log = release; }
        }

        const int DamZ0 = 5, DamZ1 = 8, DamX = 40, DamSurface = 8;

        static bool DamRiverColumn(BlockPos q) => q.X >= 1 && q.X <= 60 && q.Z >= DamZ0 && q.Z <= DamZ1;

        /// <summary>
        /// A calm river x 1..60 (z 5..8, its water y 6..8, open to the bank), running out into a lowland beyond x 60; x 1..20
        /// stands at <paramref name="upstream"/>. A dam's courses at x 40 from the bed to the crest stand already: the cases
        /// ask the rule for it. The sim never runs, so only the pools change the water.
        /// </summary>
        static (World w, Sim sim, GameWorld g) DamRiver(int crest = 9, int bank = 10, int upstream = DamSurface)
        {
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
            int Surface(int x) => x <= 20 ? upstream : DamSurface;
            int fresh = F.Make(F.Water, F.Still, 7);
            var w = new World(100, 16, 20);
            w.FillSolid(0, 0, 0, 99, bank, 19);
            for (int x = 1; x <= 60; x++) for (int z = DamZ0; z <= DamZ1; z++)
                for (int y = 6; y <= bank; y++) { w.SetSolid(x, y, z, false); if (y <= Surface(x)) w.SetFluid(x, y, z, fresh); }
            w.FillSolid(61, 3, 1, 98, bank, 18, false);
            EarthRiverQuery.Active = true;
            EarthRiverQuery.IsRiver = DamRiverColumn;
            EarthRiverQuery.Surface = q => Surface(q.X);
            EarthRiverQuery.NoAnswer = null;
            EarthRiverQuery.NoAnswerAt = null;
            var r = RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1");
            r.WakeOnNewSource = true;
            var sim = new Sim(w, r, 1);
            var g = new GameWorld(sim);
            g.Config.Flooding = true;
            for (int y = 6; y <= crest; y++) for (int z = DamZ0; z <= DamZ1; z++) sim.PlaceStone(DamX, y, z);
            return (w, sim, g);
        }

        /// <summary>Sources standing above the river's surface (8) in <see cref="DamRiver"/>'s scene.</summary>
        static int DamRaised(World w, int y0 = DamSurface + 1, int y1 = 15, int x0 = 1, int x1 = 60)
        {
            int n = 0;
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = 0; z < w.SZ; z++) if (F.IsSource(w.Get(x, y, z))) n++;
            return n;
        }

        const int LongZ0 = 37, LongZ1 = 42, LongDamX = 220, LongCrest = 9;

        /// <summary>LongPoolCase's scene (a calm reach 260 long, the dam at x 220 built a course at a time through the rule) with
        /// <paramref name="unloaded"/> unloaded while it is built.</summary>
        static (World w, Sim sim, GameWorld g) LongRiver(Func<BlockPos, bool> unloaded)
        {
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
            int fresh = F.Make(F.Water, F.Still, 7);
            var w = new World(300, 16, 80);
            w.FillSolid(0, 0, 0, 299, 10, 79);
            for (int x = 1; x <= 260; x++) for (int z = LongZ0; z <= LongZ1; z++)
                for (int y = 6; y <= 10; y++) { w.SetSolid(x, y, z, false); if (y <= 8) w.SetFluid(x, y, z, fresh); }
            w.FillSolid(261, 3, 1, 298, 10, 78, false);
            EarthRiverQuery.Active = true;
            EarthRiverQuery.IsRiver = q => q.X >= 1 && q.X <= 260 && q.Z >= LongZ0 && q.Z <= LongZ1;
            EarthRiverQuery.Surface = q => 8;
            EarthRiverQuery.NoAnswer = null;
            EarthRiverQuery.NoAnswerAt = null;
            var sim = new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec + ",FillVessels=1,VesselsDepth=1,VesselsContained=1"), 1);
            var g = new GameWorld(sim);
            g.Config.Flooding = true;
            g.Unloaded = unloaded;
            for (int y = 6; y <= LongCrest; y++)
                for (int z = LongZ0; z <= LongZ1; z++)
                {
                    sim.PlaceStone(LongDamX, y, z);
                    DamMarks.Placed(g, new BlockPos(LongDamX, y, z));
                }
            return (w, sim, g);
        }

        static int LongRaised(World w)
        {
            int n = 0;
            for (int x = 1; x < LongDamX; x++) for (int z = LongZ0; z <= LongZ1; z++) if (F.IsSource(w.Get(x, LongCrest, z))) n++;
            return n;
        }

        static void DamCaseStart()
        {
            H2Filling.Enabled = true;
            H2Filling.Vessels = true;
            HeldLevels.SupplyFactor = 2;
            PondRelease.Enabled = true;
            H2DamPools.Enabled = true;
            PondDrains.DrainRate = 0;
            EarthRiverQuery.Discharge = 1200;
        }

        static void DamCaseEnd()
        {
            EarthRiverQuery.Surface = null;
            EarthRiverQuery.IsRiver = _ => false;
            EarthRiverQuery.Active = false;
            EarthRiverQuery.NoAnswer = null;
            EarthRiverQuery.NoAnswerAt = null;
            EarthRiverQuery.OnAt = null;
            EarthRiverQuery.Discharge = 1200;
            H2Filling.Vessels = false;
            PondDrains.DrainRate = 1;
            PondDrains.ResetWorld();
            H2Filling.ResetWorld();
            typeof(DamMarks).GetField("markCapLogged", Hidden).SetValue(null, false);
        }

        /// <summary>The control for the waiting entries: a dam loaded with the world at the crest of <see cref="DamRiver"/>'s
        /// dam, asked once with every answer there, then filled.</summary>
        static int[] DamControl()
        {
            var (w, sim, g) = DamRiver();
            LoadDams((DamX, 9, DamZ0));
            sim.Now += 5000;
            H2DamPools.Tick(g, 0.5f);
            H2DamPools.RunAll(g);
            Check(DamRaised(w) > 0, $"dam control: the saved dam's pool fills ({DamRaised(w)} raised)");
            return (int[])w.Fluid.Clone();
        }

        /// <summary>HY-0036: a waiting dam whose own block is broken waits at the wall's next block, and no more once the wall is gone.</summary>
        static void DamWaitBrokenCase()
        {
            DamCaseStart();
            var (w, sim, g) = DamRiver();
            LoadDams((DamX, 9, DamZ0));
            EarthRiverQuery.NoAnswer = DamRiverColumn;
            sim.Now += 5000;
            H2DamPools.Tick(g, 0.5f);
            var driver = new ReleaseDriver(new FakeFaults(), new FakeFaults(), () => true, () => true, _ => { }, _ => { });
            void Take(int y, int z) { w.SetSolid(DamX, y, z, false); driver.OnBreak(g, new BlockPos(DamX, y, z)); }
            Take(9, DamZ0);
            Check(!Waits((DamX, 9, DamZ0)) && Waits((DamX, 8, DamZ0)), $"dam wait broken: it waits at the block under it ({DamSave().Trim()})");
            for (int y = 9; y >= 6; y--) for (int z = DamZ0; z <= DamZ1; z++) if (w.IsSolid(DamX, y, z)) Take(y, z);
            Check(!H2DamPools.HasPending, $"dam wait broken: nothing waits once the wall is gone ({DamSave().Trim()})");
            // its block stood two over the water
            (w, sim, g) = DamRiver(11, 12);
            LoadDams((DamX, 11, DamZ0));
            Take(11, DamZ0);
            Check(Waits((DamX, 9, DamZ0)) || Waits((DamX, 8, DamZ0)), $"dam wait broken: a block over the water: it waits at the wall under it ({DamSave().Trim()})");
            EarthRiverQuery.NoAnswer = null;
            DamCaseEnd();
        }

        /// <summary>
        /// A dam saved with the world (one "pool" line) while Hydrology cannot ask: the query unbound, or no answer over the
        /// river. Ticked 25 minutes, it is kept and saved and stops nothing; answered again, one tick starts its pool, which
        /// fills as the control's. A column resting after a failure: asked again only after its 5 s. While unbound, a placed
        /// block makes no entry (a world without Earth is never bound).
        /// </summary>
        static void DamWaitUnboundCase()
        {
            DamCaseStart();
            using var tap = new LogTap();
            var dam = (DamX, 9, DamZ0);
            var control = DamControl();
            foreach (var shape in new[] { "unbound", "not ready" })
            {
                var (w, sim, g) = DamRiver();
                LoadDams(dam);
                tap.Lines.Clear();
                if (shape == "unbound") EarthRiverQuery.Active = false;
                else EarthRiverQuery.NoAnswer = DamRiverColumn;
                for (int i = 0; i < 300; i++) { sim.Now += 5000; H2DamPools.Tick(g, 0.5f); }
                Check(Waits(dam) && Saved(dam) && H2DamPools.Running == 0 && tap.Count("stops") == 0,
                    $"dam wait {shape}: 25 minutes on, the dam still waits and is saved ({Waits(dam)}, {Saved(dam)}, {H2DamPools.Running} filling, {tap.Count("stops")} stop lines)");
                EarthRiverQuery.Active = true;
                EarthRiverQuery.NoAnswer = null;
                sim.Now += 5000;
                H2DamPools.Tick(g, 0.5f);
                bool started = H2DamPools.Running == 1;
                H2DamPools.RunAll(g);
                Check(started && w.Fluid.SequenceEqual(control), $"dam wait {shape}: answered again, one tick starts the pool and it fills as the control's ({started}, {DamRaised(w)} raised)");
            }
            {
                var (w, sim, g) = DamRiver();
                LoadDams(dam);
                EarthRiverQuery.NoAnswer = DamRiverColumn;
                long t = sim.Now;
                H2DamPools.Tick(g, 0.5f);
                EarthRiverQuery.NoAnswer = null;
                sim.Now = t + 4999;
                H2DamPools.Tick(g, 0.5f);
                bool resting = Waits(dam) && Saved(dam) && H2DamPools.Running == 0;
                sim.Now = t + 5000;
                H2DamPools.Tick(g, 0.5f);
                bool started = H2DamPools.Running == 1;
                H2DamPools.RunAll(g);
                Check(resting && started && w.Fluid.SequenceEqual(control),
                    $"dam wait resting: not asked again before its 5 s, then started as the control ({resting}, {started}, {DamRaised(w)} raised)");
            }
            {
                var (_, _, g) = DamRiver();
                EarthRiverQuery.Active = false;
                DamMarks.Placed(g, new BlockPos(DamX, 9, DamZ0));
                Check(!H2DamPools.HasPending && H2DamPools.Running == 0, "dam wait placement while unbound: no entry, no pool (as without Earth)");
            }
            // the discharge read itself trips the breaker: the query unbinds mid-read, after the marks were answered
            foreach (var shape in new[] { "placement", "retry" })
            {
                var (w, sim, g) = DamRiver();
                tap.Lines.Clear();
                EarthRiverQuery.OnAt = _ => EarthRiverQuery.Active = false;
                if (shape == "placement") DamMarks.Placed(g, new BlockPos(DamX, 9, DamZ0));
                else { LoadDams(dam); sim.Now += 5000; H2DamPools.Tick(g, 0.5f); }
                EarthRiverQuery.OnAt = null;
                bool kept = Waits(dam) && Saved(dam) && H2DamPools.Running == 0 && tap.Count("1 dam waits: Earth's river query is not bound") == 1;
                EarthRiverQuery.Active = true;
                sim.Now += 5000;
                H2DamPools.Tick(g, 0.5f);
                bool started = H2DamPools.Running == 1;
                H2DamPools.RunAll(g);
                Check(kept && started && w.Fluid.SequenceEqual(control),
                    $"dam wait discharge unbinds ({shape}): no pool at 1 source a second, the dam waits with one 'not bound' line, bound again it fills as the control ({kept}, {started}, {DamRaised(w)} raised)");
            }
            Console.WriteLine("dam wait unbound: kept while unbound, not ready or resting");
            DamCaseEnd();
        }

        /// <summary>
        /// The session's cap on marked river columns (2^20) reached: a saved dam waits 25 minutes, kept, and starts at the
        /// first tick after the marks are cleared (a restart); a dam placed at the cap makes a waiting entry.
        /// </summary>
        static void DamWaitCapCase()
        {
            DamCaseStart();
            using var tap = new LogTap();
            var dam = (DamX, 9, DamZ0);
            var control = DamControl();
            {
                var (w, sim, g) = DamRiver();
                LoadDams(dam);
                FillDammed(1 << 20);
                for (int i = 0; i < 300; i++) { sim.Now += 5000; H2DamPools.Tick(g, 0.5f); }
                Check(Waits(dam) && Saved(dam) && H2DamPools.Running == 0 && tap.Count("stops") == 0,
                    $"dam cap entry: 25 minutes at the cap, the dam still waits and is saved ({Waits(dam)}, {H2DamPools.Running} filling)");
                DamMarks.ResetWorld();
                sim.Now += 5000;
                H2DamPools.Tick(g, 0.5f);
                bool started = H2DamPools.Running == 1;
                H2DamPools.RunAll(g);
                Check(started && w.Fluid.SequenceEqual(control), $"dam cap entry: the marks cleared, one tick starts it as the control ({started}, {DamRaised(w)} raised)");
            }
            {
                var (_, _, g) = DamRiver();
                FillDammed(1 << 20);
                DamMarks.Placed(g, new BlockPos(DamX, 9, DamZ0));
                Check(Waits(dam) && H2DamPools.Running == 0, $"dam cap placement: a dam placed at the cap waits ({Waits(dam)}, {H2DamPools.Running} filling)");
            }
            {
                // the same water, not a river: a block beside it is no dam, at the cap as below it
                var (_, _, g) = DamRiver();
                FillDammed(1 << 20);
                EarthRiverQuery.IsRiver = _ => false;
                DamMarks.Placed(g, new BlockPos(DamX, 9, DamZ0));
                EarthRiverQuery.IsRiver = DamRiverColumn;
                Check(!H2DamPools.HasPending && H2DamPools.Running == 0, $"dam cap not a river: a block beside other water at the cap makes no entry ({DamPending.Count} waiting)");
            }
            DamMarks.ResetWorld();
            Console.WriteLine("dam cap: waits at the cap, starts after it");
            DamCaseEnd();
        }

        /// <summary>
        /// A mark that cannot ask: no answer at the surface row (the ascent beside the dam's bottom course), on one upstream
        /// column (the walk), or the cap reached 3 columns into the walk. The dam waits and no pool, short or at the wrong
        /// level, starts; once answered (the cap: the marks cleared first) its retry fills as the control's.
        /// </summary>
        static void DamMarkCannotAskCase()
        {
            DamCaseStart();
            using var tap = new LogTap();
            foreach (var shape in new[] { "ascent", "partial walk", "cap mid-walk" })
            {
                var ask = shape == "ascent" ? new BlockPos(DamX, 6, DamZ0) : new BlockPos(DamX, 9, DamZ0);
                var (cw, _, cg) = DamRiver();
                DamMarks.Placed(cg, ask.Copy());
                H2DamPools.RunAll(cg);
                var control = (int[])cw.Fluid.Clone();
                var (w, sim, g) = DamRiver();
                switch (shape)
                {
                    case "ascent": EarthRiverQuery.NoAnswer = q => q.Y == DamSurface && DamRiverColumn(q); break;
                    case "partial walk": EarthRiverQuery.NoAnswer = q => q.X == 20 && q.Z == 6; break;
                    default: FillDammed((1 << 20) - 3); break;
                }
                DamMarks.Placed(g, ask.Copy());
                bool waits = Waits((ask.X, ask.Y, ask.Z)) && H2DamPools.Running == 0 && DamRaised(w) == 0;
                Check(waits, $"dam mark {shape}: the dam waits, no pool starts ({Waits((ask.X, ask.Y, ask.Z))}, {H2DamPools.Running} filling)");
                EarthRiverQuery.NoAnswer = null;
                if (shape == "cap mid-walk") DamMarks.ResetWorld();
                sim.Now += 5000;
                H2DamPools.Tick(g, 0.5f);
                bool started = H2DamPools.Running == 1;
                H2DamPools.RunAll(g);
                Check(started && w.Fluid.SequenceEqual(control), $"dam mark {shape}: answered, the retry fills as the control ({started}, {DamRaised(w)} of {DamRaised(cw)} raised)");
            }
            Console.WriteLine("dam mark: an unanswered ascent, walk or the cap waits");
            DamCaseEnd();
        }

        /// <summary>
        /// A mark whose walk marks no column although the ascent found the river (Earth's answer changing between the two
        /// reads): the saved dam beside the river's edge is kept, and starts once the walk finds the river.
        /// </summary>
        static void DamWaitEmptyMarksCase()
        {
            DamCaseStart();
            var (_, sim, g) = DamRiver();
            // a bank block beside the river's first row: its only river side reads twice (found, then confirmed) before the
            // walk reads the same column again
            var dam = (20, DamSurface, DamZ0 - 1);
            LoadDams(dam);
            int calls = 0;
            EarthRiverQuery.IsRiver = q => calls++ < 2 && DamRiverColumn(q);
            sim.Now += 5000;
            H2DamPools.Tick(g, 0.5f);
            bool kept = Waits(dam) && H2DamPools.Running == 0;
            Check(kept, $"dam empty marks: the dam is kept ({Waits(dam)}, {calls} reads)");
            EarthRiverQuery.IsRiver = DamRiverColumn;
            sim.Now += 5000;
            H2DamPools.Tick(g, 0.5f);
            Check(!kept || H2DamPools.Running == 1, $"dam empty marks: the next answered ask starts the pool ({H2DamPools.Running})");
            Console.WriteLine($"dam empty marks: kept {kept}");
            DamCaseEnd();
        }

        /// <summary>
        /// A filling pool that cannot ask: the discharge at its start, the source read in its planning (an upstream reach at
        /// 10, no answer at that height), a flowing hole in the river under the layer, and
        /// the query unbound mid-layer. While it cannot ask the pool stays, places nothing and does not hold (a lower column
        /// beside the layer and land that loads later need no answer); answered within 120 waits it ends as the control.
        /// Unanswered past 120 waits it gives its place back: its entry waits with the budget it had.
        /// </summary>
        static void DamPoolCannotAskCase()
        {
            DamCaseStart();
            using var tap = new LogTap();
            var crestAt = new BlockPos(DamX, 9, DamZ0);
            {
                // discharge
                (int[] fluid, bool waited) Run(bool fault)
                {
                    var (w, sim, g) = DamRiver();
                    if (fault) EarthRiverQuery.NoAnswerAt = _ => true;
                    DamMarks.Placed(g, crestAt.Copy());
                    bool waited = Waits((DamX, 9, DamZ0)) && H2DamPools.Running == 0;
                    EarthRiverQuery.NoAnswerAt = null;
                    sim.Now += 5000;
                    H2DamPools.Tick(g, 0.5f);
                    H2DamPools.RunAll(g);
                    return ((int[])w.Fluid.Clone(), waited);
                }
                var control = Run(false);
                var test = Run(true);
                Check(test.waited, "dam pool discharge: no answer for the discharge, the dam waits (no pool at 1 source a second)");
                Check(test.fluid.SequenceEqual(control.fluid), "dam pool discharge: answered, it fills as the control");
            }
            foreach (var shape in new[] { "source", "support", "outlet", "unbound" })
            {
                (int[] fluid, World w, bool stayed) Run(bool fault)
                {
                    bool high = shape == "source" || shape == "unbound";
                    var (w, sim, g) = high ? DamRiver(10, 11, shape == "source" ? 10 : DamSurface) : DamRiver();
                    var ask = high ? new BlockPos(DamX, 10, DamZ0) : crestAt.Copy();
                    if (shape == "source" && fault) EarthRiverQuery.NoAnswer = q => q.Y == 10 && q.X <= 20;
                    DamMarks.Placed(g, ask);
                    switch (shape)
                    {
                        case "support":
                            // two cells: one alone, shut in by still water, holds the layer up without an answer
                            for (int x = 20; x <= 21; x++) w.SetFluid(x, DamSurface, 6, F.Make(F.Water, F.E, 6));
                            if (fault) EarthRiverQuery.NoAnswer = q => q.X == 20 && q.Z == 6 && q.Y == DamSurface;
                            break;
                        case "outlet":
                            for (int y = 7; y <= 10; y++) w.SetSolid(20, y, DamZ1 + 1, false);
                            EarthRiverQuery.IsRiver = q => DamRiverColumn(q) || (q.X == 20 && q.Z == DamZ1 + 1);
                            if (fault) EarthRiverQuery.NoAnswer = q => q.X == 20 && q.Z == DamZ1 + 1;
                            break;
                    }
                    int before = 0;
                    if (shape == "unbound")
                    {
                        // mid-layer: two ticks place 64 of the 156 cells of layer 9
                        for (int i = 0; i < 2; i++) { sim.Now += 500; H2DamPools.Tick(g, 0.5f); }
                        before = DamRaised(w);
                        if (fault) EarthRiverQuery.Active = false;
                    }
                    tap.Lines.Clear();
                    // an open layer is planned again 3 times, 10 s apart, before the pool ends
                    for (int i = 0; i < (shape == "outlet" ? 80 : 20); i++) { sim.Now += 500; H2DamPools.Tick(g, 0.5f); }
                    int placed = DamRaised(w) - before;
                    // the source shape fills layer 9 before it reaches the unanswered height 10
                    bool quiet = shape == "source" ? DamRaised(w, 10, 10, 21, 39) == 0 && DamRaised(w, 9, 9, 21, 39) == 76 : placed == 0;
                    // HY-0031: a lower column beside the layer is an outlet by its own water, so Earth is not asked and the pool ends
                    bool stayed = shape == "outlet" ? H2DamPools.Running == 0 && quiet && tap.Count("holds") == 1
                        : H2DamPools.Running == 1 && quiet && tap.Count("holds") == 0;
                    if (fault) Console.WriteLine($"dam pool {shape}: {H2DamPools.Running} filling, {placed} placed, {tap.Count("holds")} hold lines");
                    EarthRiverQuery.Active = true;
                    EarthRiverQuery.NoAnswer = null;
                    H2DamPools.RunAll(g);
                    return ((int[])w.Fluid.Clone(), w, stayed);
                }
                var control = Run(false);
                var test = Run(true);
                Check(test.stayed, shape == "outlet"
                    ? "dam pool outlet: the lower column is an outlet without Earth's answer: nothing is placed and the pool holds"
                    : $"dam pool {shape}: while it cannot ask the pool stays, places nothing and does not hold");
                Check(test.fluid.SequenceEqual(control.fluid), $"dam pool {shape}: answered, it ends as the control ({DamRaised(test.w)} of {DamRaised(control.w)} raised)");
            }
            {
                // land that loads later, no answer at x 100: the pool fills over the river's columns by their own water (HY-0031)
                var (cw, _, cg) = LongRiver(null);
                H2DamPools.RunAll(cg);
                int control = LongRaised(cw);
                var (w, sim, g) = LongRiver(q => q.X < 160);
                for (int i = 0; i < 3; i++) { sim.Now += 1000; H2DamPools.Tick(g, 1f); }
                Check(H2DamPools.Running == 1 && LongRaised(w) == 0, $"dam pool land: the pool waits for its unloaded land ({H2DamPools.Running}, {LongRaised(w)} raised)");
                g.Unloaded = null;
                EarthRiverQuery.NoAnswer = q => q.X == 100;
                for (int i = 0; i < 40; i++) { sim.Now += 1000; H2DamPools.Tick(g, 1f); }
                Check(LongRaised(w) == control && control > 0, $"dam pool land: loaded, it fills as the control without Earth's answer at one column ({LongRaised(w)} of {control})");
                EarthRiverQuery.NoAnswer = null;
            }
            {
                // slot: unbound past 120 waits, after 8 counted land waits
                var (_, sim, g) = LongRiver(q => q.X < 160);
                for (int i = 0; i < 8; i++) { sim.Now += 1000; H2DamPools.Tick(g, 1f); }
                var pool = DamPoolList.Count == 1 ? DamPoolList[0] : null;
                var dam = pool == null ? (0, 0, 0) : ((int)Member(pool, "px"), (int)Member(pool, "py"), (int)Member(pool, "pz"));
                long budget = Budget(pool);
                EarthRiverQuery.Active = false;
                for (int i = 0; i < 125; i++) { sim.Now += 1000; H2DamPools.Tick(g, 1f); }
                long kept = Budget(WaitingEntry(dam));
                Check(pool != null && H2DamPools.Running == 0 && Waits(dam) && Saved(dam) && budget > 0 && kept == budget,
                    $"dam pool slot: unanswered past 120 waits the pool gives its place back and waits with its budget ({H2DamPools.Running} filling, {Waits(dam)}, {budget} ms then {kept} ms)");
            }
            DamCaseEnd();
        }

        /// <summary>
        /// 256 dams waiting and one pool filling: the pool going back to the list (after 120 waits for its land, after 120
        /// waits unanswered, or ended) is kept and saved; a new dam is refused, with the cap line; a save of 289 dams loads 288.
        /// </summary>
        static void DamQueueFullCase()
        {
            DamCaseStart();
            using var tap = new LogTap();
            int fresh = F.Make(F.Water, F.Still, 7);
            var dam = (2, 10, 2);
            GameWorld Scene()
            {
                PondDrains.ResetWorld();
                var w = new World(12, 12, 12);
                w.FillSolid(0, 0, 0, 11, 8, 11);
                w.SetSolid(1, 9, 1, false); w.SetFluid(1, 9, 1, fresh);
                w.SetSolid(5, 9, 5, false); w.SetFluid(5, 9, 5, fresh);
                var g = new GameWorld(new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1));
                EarthRiverQuery.Active = true;
                EarthRiverQuery.IsRiver = _ => false;
                H2DamPools.Dammed(g, new BlockPos(2, 10, 2), 9, new List<(int x, int z)> { (1, 1), (1, 2) }, new BlockPos(1, 9, 1));
                FillPending(256);
                return g;
            }
            foreach (var shape in new[] { "waits", "cannot ask", "ending" })
            {
                var g = Scene();
                bool started = H2DamPools.Running == 1;
                if (shape == "ending") H2DamPools.EndPools();
                else
                {
                    if (shape == "waits") g.Unloaded = q => q.X == 1;
                    else EarthRiverQuery.Active = false;
                    for (int i = 0; i < 125; i++) { g.Sim.Now += 500; H2DamPools.Tick(g, 0.5f); }
                }
                Check(started && H2DamPools.Running == 0 && Waits(dam) && Saved(dam) && DamPending.Count == 257,
                    $"dam queue full {shape}: the pool goes back to the list, kept and saved ({H2DamPools.Running} filling, {DamPending.Count} waiting, {Waits(dam)})");
            }
            {
                tap.Lines.Clear();
                var g = Scene();
                H2DamPools.Dammed(g, new BlockPos(6, 10, 6), 9, new List<(int x, int z)> { (5, 5), (5, 6) }, new BlockPos(5, 9, 5));
                Check(H2DamPools.Running == 1 && DamPending.Count == 256 && tap.Count("are waiting to fill their river pools") == 1,
                    $"dam queue full placement: a new dam is refused and logged ({H2DamPools.Running} filling, {DamPending.Count} waiting)");
            }
            {
                tap.Lines.Clear();
                LoadDams(Enumerable.Range(0, 289).Select(i => (i * 100, 64, 0)).ToArray());
                Check(DamPending.Count == 288 && tap.Count("saved dams are not kept") == 1,
                    $"dam queue full load: 288 of 289 saved dams kept, one line ({DamPending.Count}, {tap.Count("saved dams are not kept")})");
            }
            DamCaseEnd();
        }

        /// <summary>The planning budget of a tick. Pits half full (14 layers raised, as after a restart) are planned in turns: a
        /// tick climbs and plans no more columns than the budget and one layer more. With the budget at 1 column, one layer is
        /// climbed or planned a tick, and the pits, every second one with an overflow, end as full as without a budget. The same for
        /// the sources all pools place in a tick, and dams waiting since a restart are asked in turns.</summary>
        static void DamPlanBudgetCase()
        {
            DamCaseStart();
            using var tap = new LogTap();
            const int Floor = 9, Rim = 26;
            var budget = typeof(H2DamPools).GetField("PlanColumnsPerTick", Hidden);
            int usual = (int)budget.GetValue(null);
            var water = typeof(H2DamPools).GetField("WaterPerTick", Hidden);
            double usualWater = (double)water.GetValue(null);
            var ask = typeof(H2DamPools).GetField("AskColumnsPerTick", Hidden);
            int usualAsk = (int)ask.GetValue(null);
            int fresh = F.Make(F.Water, F.Still, 7);
            EarthRiverQuery.Active = true;
            EarthRiverQuery.IsRiver = _ => true;
            EarthRiverQuery.Surface = _ => Floor;
            var pools = HiddenField<System.Collections.IList>(typeof(H2DamPools), "pools");
            object Of(object pool, string field) => pool.GetType().GetField(field).GetValue(pool);

            (int[] filled, int most, int ticks, long placed, int started) Run(int columns, int pits, int side, int raised, bool overflows, double sources = double.MaxValue, bool waiting = false)
            {
                budget.SetValue(null, columns);
                water.SetValue(null, sources);
                PondDrains.ResetWorld();
                tap.Lines.Clear();
                int pitch = side + 5;
                var w = new World(pits * pitch, Rim + 4, side + 4);
                w.FillSolid(0, 0, 0, pits * pitch - 1, Rim, side + 3);
                for (int i = 0; i < pits; i++)
                {
                    int x0 = i * pitch + 2;
                    for (int x = 0; x < side; x++) for (int z = 0; z < side; z++)
                        for (int y = Floor; y <= Rim; y++) { w.SetSolid(x0 + x, y, 2 + z, false); if (y <= Floor + raised) w.SetFluid(x0 + x, y, 2 + z, fresh); }
                    if (overflows && i % 2 == 1)
                    {
                        w.SetSolid(x0 + side, Rim - 1, 3, false);
                        for (int y = Floor; y < Rim; y++) w.SetSolid(x0 + side + 1, y, 3, false);
                    }
                }
                var g = new GameWorld(new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1));
                var cols = Enumerable.Range(0, side * side).Select(n => (x: n % side, z: n / side)).ToArray();
                if (waiting) LoadDams(Enumerable.Range(0, pits).Select(i => (i * pitch + 1, Floor, 3)).ToArray());
                else for (int i = 0; i < pits; i++)
                    H2DamPools.Dammed(g, new BlockPos(i * pitch + 1, Floor, 3), Floor, cols.Select(c => (i * pitch + 2 + c.x, 2 + c.z)).ToList(), new BlockPos(i * pitch + 2, Floor, 3));
                int most = 0, ticks = 0, started = 0;
                long placed = 0;
                for (; ticks < 6000 && (H2DamPools.Running > 0 || H2DamPools.HasPending); ticks++)
                {
                    long sourcesBefore = HydrologyStats.DamSources;
                    int runningBefore = H2DamPools.Running;
                    // layers climbed and planned in this tick; a layer the pool filled (side * side sources) raises its level too
                    var before = pools.Cast<object>().ToDictionary(p => p, p => (level: (int)Of(p, "level"), raised: (int)Of(p, "raised")));
                    int lines = tap.Lines.Count(l => l.Contains(" fills layer "));
                    g.Sim.Now += 500;
                    H2DamPools.Tick(g, 0.5f);
                    placed = System.Math.Max(placed, HydrologyStats.DamSources - sourcesBefore);
                    started = System.Math.Max(started, H2DamPools.Running - runningBefore);
                    int climbed = before.Sum(b => System.Math.Max(0, (int)Of(b.Key, "level") - b.Value.level - ((int)Of(b.Key, "raised") / (side * side) - b.Value.raised / (side * side))));
                    most = System.Math.Max(most, (climbed + tap.Lines.Count(l => l.Contains(" fills layer ")) - lines) * side * side);
                }
                var filled = Enumerable.Range(0, pits).Select(i =>
                {
                    int n = 0;
                    for (int x = 0; x < side; x++) for (int z = 0; z < side; z++) for (int y = Floor; y <= Rim; y++)
                        if (Liquids.IsSource(g.Fluid(new BlockPos(i * pitch + 2 + x, y, 2 + z)))) n++;
                    return n;
                }).ToArray();
                return (filled, most, ticks, placed, started);
            }
            try
            {
                foreach (int raised in new[] { 0, 14 })
                {
                    var free = Run(int.MaxValue, 12, 5, raised, true);
                    var tight = Run(1, 12, 5, raised, true);
                    Check(tight.most == 25 && free.most > 25, $"dam plan budget, {raised} layers raised: past it one pool climbs or plans one layer a tick (at most {tight.most} columns, {free.most} without)");
                    Check(free.filled.Distinct().Count() == 2 && tight.filled.SequenceEqual(free.filled) && tight.ticks < 6000,
                        $"dam plan budget, {raised} layers raised: every pool still fills as far ({string.Join(",", free.filled)} in {free.ticks} ticks; {string.Join(",", tight.filled)} in {tight.ticks})");
                }
                var restart = Run(usual, 32, 30, 14, false);
                Check(restart.most <= usual + 900 && restart.ticks < 6000, $"dam plan budget: 32 half full pools climb and plan at most {restart.most} columns a tick (budget {usual})");

                EarthRiverQuery.Discharge = 10000;
                int eight = 4 * H2DamPools.FillMax;
                var open = Run(usual, 32, 12, 0, true);
                var shared = Run(usual, 32, 12, 0, true, usualWater);
                Check(open.placed > eight && shared.placed == eight, $"dam water budget: 32 pools place at most {shared.placed} sources a tick ({open.placed} without)");
                Check(shared.filled.SequenceEqual(open.filled) && open.filled.Distinct().Count() == 2 && shared.ticks < 6000,
                    $"dam water budget: every pool still fills as far (in {open.ticks} ticks, {shared.ticks} with it)");

                var together = Run(usual, 12, 5, 0, true, usualWater, true);
                ask.SetValue(null, 1);
                var turns = Run(usual, 12, 5, 0, true, usualWater, true);
                Check(together.started == 12 && turns.started == 1, $"dams asked in turns: past the columns of a tick one dam starts a tick ({turns.started}, {together.started} without)");
                Check(turns.filled.SequenceEqual(together.filled) && turns.ticks < 6000, $"dams asked in turns: every pool still fills as far (in {together.ticks} ticks, {turns.ticks} in turns)");
            }
            finally { budget.SetValue(null, usual); water.SetValue(null, usualWater); ask.SetValue(null, usualAsk); PondDrains.ResetWorld(); DamCaseEnd(); }
        }

        /// <summary>Closed pits in a row, each with river water on its floor and raised water over it.</summary>
        static GameWorld Pits(int pits, int side, int raised)
        {
            const int Floor = 9, Rim = 26;
            PondDrains.ResetWorld();
            int pitch = side + 5, fresh = F.Make(F.Water, F.Still, 7);
            var w = new World(pits * pitch, Rim + 4, side + 4);
            w.FillSolid(0, 0, 0, pits * pitch - 1, Rim, side + 3);
            for (int i = 0; i < pits; i++)
                for (int x = 0; x < side; x++) for (int z = 0; z < side; z++) for (int y = Floor; y <= Rim; y++)
                {
                    w.SetSolid(i * pitch + 2 + x, y, 2 + z, false);
                    if (y <= Floor + raised) w.SetFluid(i * pitch + 2 + x, y, 2 + z, fresh);
                }
            return new GameWorld(new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1));
        }

        /// <summary>Turns: no pool or waiting dam is left out while the others use up a tick's budget, also on a server whose ticks
        /// are seconds long; and a river narrower than its lake counts the whole lake it climbs through.</summary>
        static void DamTurnsCase()
        {
            DamCaseStart();
            const int Floor = 9;
            var plan = typeof(H2DamPools).GetField("PlanColumnsPerTick", Hidden);
            var water = typeof(H2DamPools).GetField("WaterPerTick", Hidden);
            var ask = typeof(H2DamPools).GetField("AskColumnsPerTick", Hidden);
            object usualPlan = plan.GetValue(null), usualWater = water.GetValue(null), usualAsk = ask.GetValue(null);
            EarthRiverQuery.Active = true;
            EarthRiverQuery.Surface = _ => Floor;
            EarthRiverQuery.IsRiver = _ => true;
            EarthRiverQuery.Discharge = 10000;
            object Of(object o, string field) => o.GetType().GetField(field).GetValue(o);
            List<T> All<T>(string list, string field) => HiddenField<System.Collections.IList>(typeof(H2DamPools), list).Cast<object>().Select(o => (T)Of(o, field)).ToList();
            void Dams(GameWorld g, int pits, int side, int wide)
            {
                for (int i = 0; i < pits; i++)
                    H2DamPools.Dammed(g, new BlockPos(i * (side + 5) + 1, Floor, 3), Floor,
                        Enumerable.Range(0, wide * side).Select(n => (i * (side + 5) + 2 + n % wide, 2 + n / wide)).ToList(), new BlockPos(i * (side + 5) + 2, Floor, 3));
            }
            void Ticks(GameWorld g, int count, float dt, Action<int> after = null)
            {
                for (int t = 0; t < count; t++) { g.Sim.Now += (long)(dt * 1000); H2DamPools.Tick(g, dt); after?.Invoke(t); }
            }
            try
            {
                {
                    const int Side = 30;
                    EarthRiverQuery.IsRiver = p => (p.X - 2) % (Side + 5) < 2;
                    var g = Pits(32, Side, 14);
                    Dams(g, 32, Side, 2);
                    int most = 0, before = All<int>("pools", "level").Sum();
                    Ticks(g, 20, 0.5f, _ => { int now = All<int>("pools", "level").Sum(); most = Math.Max(most, (now - before) * Side * Side); before = now; });
                    Check(most > 0 && most <= (int)usualPlan + Side * Side, $"dam turns: pools of a narrow river climb at most {most} cells of their lakes a tick (budget {usualPlan})");
                    EarthRiverQuery.IsRiver = _ => true;
                }
                {
                    var g = Pits(32, 30, 0);
                    Dams(g, 32, 30, 30);
                    double credit = 0;
                    Ticks(g, 64, 5f, _ => credit = Math.Max(credit, All<double>("pools", "credit").Max()));
                    var raised = All<int>("pools", "raised");
                    Check(raised.Min() > 0 && raised.Max() <= 4 * raised.Min(), $"dam turns: with ticks of 5 s every pool gets water ({raised.Min()} to {raised.Max()} sources)");
                    Check(credit <= H2DamPools.FillMax, $"dam turns: a pool put off saves no more than a second of its river ({credit:0})");
                }
                {
                    water.SetValue(null, 1.0 / H2DamPools.FillMax);
                    var g = Pits(12, 5, 0);
                    Dams(g, 12, 5, 5);
                    Ticks(g, 24, 0.5f);
                    var raised = All<int>("pools", "raised");
                    Check(raised.All(n => n == 2), $"dam turns: one source a tick goes round ({string.Join(",", raised)})");
                    water.SetValue(null, usualWater);
                }
                {
                    plan.SetValue(null, 1);
                    var g = Pits(12, 5, 6);
                    Dams(g, 12, 5, 5);
                    Ticks(g, 24, 0.5f);
                    var level = All<int>("pools", "level");
                    Check(level.All(y => y == Floor + 2), $"dam turns: one layer climbed a tick goes round ({string.Join(",", level)})");
                    g = Pits(12, 5, 0);
                    Dams(g, 12, 5, 5);
                    Ticks(g, 24, 0.5f);
                    var raised = All<int>("pools", "raised");
                    Check(raised.All(n => n == 50), $"dam turns: one layer planned a tick goes round ({string.Join(",", raised)})");
                    plan.SetValue(null, usualPlan);
                }
                {
                    water.SetValue(null, 0.0);
                    ask.SetValue(null, 1);
                    const int Waiting = 12;
                    var g = Pits(H2DamPools.MaxPools + Waiting, 5, 0);
                    Dams(g, H2DamPools.MaxPools, 5, 5);
                    for (int i = 0; i < Waiting; i++) H2DamPools.Dammed(g, new BlockPos((H2DamPools.MaxPools + i) * 10 + 1, Floor, 3), Floor, new() { ((H2DamPools.MaxPools + i) * 10 + 2, 3) }, new BlockPos((H2DamPools.MaxPools + i) * 10 + 2, Floor, 3));
                    g.Sim.Now += 5000;
                    var due = All<long>("pending", "notBefore");
                    Ticks(g, Waiting, 0.5f);
                    var now = All<long>("pending", "notBefore");
                    Check(due.Count == Waiting && now.Zip(due).All(p => p.First > p.Second), $"dam turns: {now.Zip(due).Count(p => p.First > p.Second)} of {Waiting} waiting dams asked in {Waiting} ticks, one a tick");

                    EarthRiverQuery.Active = false;
                    using var tap = new LogTap();
                    g.Sim.Now += 5000;
                    Ticks(g, 1, 0.5f);
                    Check(tap.Count($"{Waiting} dams wait") == 1, $"dam turns: dams that cannot be asked use no budget ({string.Join("; ", tap.Lines)})");
                }
            }
            finally { plan.SetValue(null, usualPlan); water.SetValue(null, usualWater); ask.SetValue(null, usualAsk); PondDrains.ResetWorld(); DamCaseEnd(); }
        }

        /// <summary>HY-0048: the cells of the layer a pool fills next take no places on the server's list of cells to ask again; its
        /// water still rises, and another player's cell gets its place.</summary>
        static void PoolRetryListCase()
        {
            const int Side = 90, Floor = 9;
            DamCaseStart();
            HeldLevels.ResetWorld();
            var clock = HeldLevels.Clock;
            try
            {
                EarthRiverQuery.Active = true;
                EarthRiverQuery.Surface = _ => Floor;
                EarthRiverQuery.IsRiver = _ => true;
                EarthRiverQuery.Discharge = 10000;
                var g = Pits(1, Side, 0);
                g.Config.Flooding = true;
                HeldLevels.Clock = () => g.Sim.Now;
                var cells = Enumerable.Range(0, Side * Side).Select(n => (x: 2 + n % Side, z: 2 + n / Side)).ToList();
                H2DamPools.Dammed(g, new BlockPos(1, Floor, 3), Floor, cells, new BlockPos(2, Floor, 3));
                var retries = HiddenField<Dictionary<(int, int, int, int), (long at, int tries, long born)>>(typeof(HeldLevels), "retries");
                int most = 0;
                LakeTicks(g.Sim, g, 600, _ => { HeldLevels.Retry(g); most = Math.Max(most, retries.Count); });
                int raised = cells.Count(c => F.IsSource(g.Sim.W.Get(c.x, Floor + 1, c.z)));
                Check(raised == Side * Side && most < 100, $"pool retry list: at most {most} cells of a filling lake wait on the list ({raised} raised)");
                typeof(HeldLevels).GetMethod("AskAgainLater", Hidden).Invoke(null, new object[] { new BlockPos(1, Floor + 2, 1), g.Sim.Now });
                Check(retries.ContainsKey((0, 1, Floor + 2, 1)), "pool retry list: a cell outside the lake waits as before");
            }
            finally { HeldLevels.Clock = clock; HeldLevels.ResetWorld(); PondDrains.ResetWorld(); DamCaseEnd(); }
        }

        /// <summary>A lake wider than a search's limit, over a full layer with a strip of ground: one refused cell refuses every
        /// other flowing cell over water that its walk saw, each would be refused alone too, and a block placed beside one
        /// forgets it.</summary>
        static void WideLakeCase()
        {
            DamCaseStart();
            const int Side = 80, L = 3;
            var w = new World(Side + 2, L + 3, Side + 2);
            w.FillSolid(0, 0, 0, Side + 1, L, Side + 1);
            int still = F.Make(F.Water, F.Still, 7), thin = F.Make(F.Water, F.Still, 3);
            for (int x = 1; x <= Side; x++) for (int z = 1; z <= Side; z++)
            {
                w.SetSolid(x, L, z, false);
                w.SetFluid(x, L, z, thin);
                if (x == 30) continue;
                w.SetSolid(x, L - 1, z, false);
                w.SetFluid(x, L - 1, z, still);
            }
            var g = new GameWorld(new Sim(w, RuleSet.Parse(Sweep.RecommendedSpec), 1));
            var ba = g.BlockAccessor;
            HeldLevels.ResetWorld();
            UnheldMemo.Clear();
            bool Held(int x, int z) { var p = new BlockPos(x, L, z); return HeldLevels.Held(ba, p, g.Fluid(p)); }
            bool first = Held(10, 10);
            var refused = UnheldMemo.Keys.ToList();
            Check(!first && refused.Count > 3500 && refused.All(c => c.Item2 != 30), $"wide lake: one search refuses {refused.Count} cells, none on ground");
            HeldLevels.ForgetAround(0, 10, L, 10);
            Check(UnheldMemo.Count == refused.Count - 9, $"wide lake: a block placed forgets the cells round it ({refused.Count - UnheldMemo.Count})");
            int held = 0;
            for (int i = 0; i < refused.Count; i += 97) { UnheldMemo.Clear(); if (Held(refused[i].Item2, refused[i].Item4)) held++; }
            Check(held == 0, $"wide lake: each would be refused alone too ({held} held)");
            UnheldMemo.Clear();
            DamCaseEnd();
        }

        /// <summary>
        /// The 20 minutes: a dam answered "no river" waits 239 counted tries and stops at the 240th, with one line; a pool
        /// cycling at the edge of unloaded land (LongPoolCase's scene, 1 s ticks) is there at 19 minutes and gone by 23, with
        /// one line; a restart starts the count again; a dam behind full pools does not count.
        /// </summary>
        static void DamDeadlineCase()
        {
            DamCaseStart();
            using var tap = new LogTap();
            var dam = (DamX, 9, DamZ0);
            {
                var (_, sim, g) = DamRiver();
                EarthRiverQuery.IsRiver = _ => false;
                LoadDams(dam);
                for (int i = 0; i < 239; i++) { sim.Now += 5000; H2DamPools.Tick(g, 0.5f); }
                bool waits = Waits(dam) && tap.Count("stops") == 0;
                sim.Now += 5000;
                H2DamPools.Tick(g, 0.5f);
                Check(waits && !Waits(dam) && tap.Count("stops waiting after 20 minutes") == 1,
                    $"dam deadline no river: waits at 239 tries, gone at 240 with one line ({waits}, {Waits(dam)}, {tap.Count("stops")})");
            }
            {
                tap.Lines.Clear();
                var (_, sim, g) = LongRiver(q => q.X < 160);
                for (int i = 0; i < 19 * 60; i++) { sim.Now += 1000; H2DamPools.Tick(g, 1f); }
                bool there = H2DamPools.Running + DamPending.Count == 1;
                for (int i = 0; i < 4 * 60; i++) { sim.Now += 1000; H2DamPools.Tick(g, 1f); }
                Check(there && H2DamPools.Running == 0 && !H2DamPools.HasPending && tap.Count("waited 20 minutes") == 1,
                    $"dam deadline pool cycles: there at 19 minutes, gone by 23 with one line ({there}, {H2DamPools.Running} filling, {DamPending.Count} waiting, {tap.Count("waited 20 minutes")})");
            }
            {
                tap.Lines.Clear();
                var (_, sim, g) = DamRiver();
                EarthRiverQuery.IsRiver = _ => false;
                LoadDams(dam);
                for (int i = 0; i < 120; i++) { sim.Now += 5000; H2DamPools.Tick(g, 0.5f); }
                PondDrains.Load(PondDrains.Save());
                for (int i = 0; i < 239; i++) { sim.Now += 5000; H2DamPools.Tick(g, 0.5f); }
                Check(Waits(dam) && tap.Count("stops") == 0, $"dam deadline restart: 10 minutes, a restart, 239 tries later it still waits ({Waits(dam)})");
            }
            {
                tap.Lines.Clear();
                var (_, sim, g) = DamRiver();
                LoadDams(dam);
                // as many pools as may fill, whose dams stand in unloaded land: they hold their places and never step
                g.Unloaded = q => q.Y == 15;
                for (int i = 0; i < H2DamPools.MaxPools; i++)
                    H2DamPools.Dammed(g, new BlockPos(70 + 2 * i, 15, 15), DamSurface, new List<(int x, int z)> { (70 + 2 * i, 15) }, new BlockPos(39, DamSurface, DamZ0));
                bool full = H2DamPools.Running == H2DamPools.MaxPools;
                for (int i = 0; i < 300; i++) { sim.Now += 5000; H2DamPools.Tick(g, 0.5f); }
                Check(full && Waits(dam) && tap.Count("stops") == 0, $"dam deadline capacity: behind full pools, 25 minutes on, it still waits ({full}, {Waits(dam)}, {tap.Count("stops")})");
            }
            DamCaseEnd();
        }
    }
}
