using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Hydrology.Rules
{
    /// <summary>The streams' own water: drawn, checked when something beside it changes, dried up, and saved.</summary>
    public static partial class DamStreams
    {
        static void Run(IWorldAccessor world, Stream s, ref int budget)
        {
            var ba = world.BlockAccessor;
            var p = new BlockPos(s.dim);
            for (int i = 0; i < RunPerTick && budget > 0; i++)
            {
                if (s.wayNext >= s.way.Count)
                {
                    if (s.end != null) { End(world, s); return; }
                    s.head = s.next;
                    s.headOnWater = s.nextOnWater;
                    s.ownHollow = false;
                    s.state = State.Search;
                    return;
                }
                var node = s.way[s.wayNext];
                if (!Liquids.Loaded(ba, p.Set(node.x, node.y, node.z))) { LandLoader.AskAgain(world, s.dim, s.px, s.py, s.pz, node.x, node.z); return; }
                if (cells.TryGetValue((s.dim, node.x, node.y, node.z), out var at) && at.node < at.s.nodes.Count
                    && at.s.nodes[at.node].x == node.x && at.s.nodes[at.node].z == node.z)
                {
                    if (at.s != s) { s.join = (node.x, node.y, node.z); s.joins = true; s.end = "joins another stream"; End(world, s); return; }
                    s.wayNext++;
                    i--;
                    continue;
                }
                if (s.nodes.Count >= MaxNodes) { s.end = "ends, as long as a stream may be"; End(world, s); return; }
                if (!Fits(ba, s, node.x, node.z, node)) { Reroute(world, s, s.nodes.Count); return; }
                while (node.left < s.margin && Margin(ba, s, node, -node.left - 1)) node.left++;
                while (node.right < s.margin && Margin(ba, s, node, node.right + 1)) node.right++;
                s.nodes.Add(node);
                foreach (var (x, y, z, aside) in CellsOf(node))
                {
                    cells[(s.dim, x, y, z)] = (s, s.nodes.Count - 1);
                    budget -= WriteCost;
                    bool falls = y > node.y || node.onWater;
                    int level = falls ? FallLevel : (s.margin > 1 ? 6 : 4) - 2 * aside;
                    Liquids.Place(world, p.Set(x, y, z), Liquids.Flowing(falls ? -1 : 2 * node.dir, level, falls && node.top - node.y >= H4Rapids.RapidDrop));
                    HydrologyStats.StreamCells++;
                }
                s.wayNext++;
            }
        }

        static void End(IWorldAccessor world, Stream s)
        {
            s.state = State.Rest;
            s.way.Clear();
            // the hollow is as full as the pool: the water leaves the pool elsewhere
            if (s.shut && s.sources > s.sourcesAsked)
            {
                s.ask = true;
                s.askAt = 0;
                s.hasOutlet = false;
                return;
            }
            if (s.shut && s.lakeReach > 0 && !s.nearOn && !s.closedIn)
            {
                s.nearOn = true;
                H2DamPools.Again(world, s.dim, s.px, s.py, s.pz);
                return;
            }
            // no way out at this height: the hollows that kept the pool from rising are full now, or the pool rose near the dam only
            // and now rises over all the loaded land (ClosedIn)
            if (s.shut && (s.sources > s.sourcesRaised || !s.closedIn))
            {
                s.sourcesRaised = s.sources;
                s.closedIn = true;
                H2DamPools.Again(world, s.dim, s.px, s.py, s.pz);
                return;
            }
            // flat land: the pool rises once over it near the dam, a wide, shallow lake
            if (s.flat && s.flatLayer == 0)
            {
                s.flatLayer = s.level + 1;
                H2DamPools.Again(world, s.dim, s.px, s.py, s.pz);
                return;
            }
            if (s.nodes.Count + s.sources > 0)
                Log?.Invoke($"Hydrology: the river blocked at {s.px},{s.py},{s.pz} runs round its dam: {s.nodes.Count} blocks of stream, {s.sources} sources into hollows; it {s.end}");
            else if (!s.stayLogged)
            {
                s.stayLogged = true;
                Log?.Invoke($"Hydrology: the river blocked at {s.px},{s.py},{s.pz} finds no way round its dam: it {s.end}");
            }
        }

        static (int x, int z) Aside(in Node node, int k)
        {
            var right = H[(node.dir + 1) & 3].Normali;
            return (node.x + k * right.X, node.z + k * right.Z);
        }

        static bool Margin(IBlockAccessor ba, Stream s, in Node node, int k)
        {
            var (x, z) = Aside(node, k);
            for (int y = node.y; y <= node.top; y++) if (cells.ContainsKey((s.dim, x, y, z))) return false;
            return Fits(ba, s, x, z, node);
        }

        /// <summary>Can the column take the node's water, and does it rest on something there?</summary>
        static bool Fits(IBlockAccessor ba, Stream s, int x, int z, in Node node)
        {
            var p = new BlockPos(s.dim);
            for (int y = node.y; y <= node.top; y++)
                if (!Liquids.Loaded(ba, p.Set(x, y, z)) || !Liquids.CanFlood(ba, p)) return false;
            return Held(ba, s.dim, x, node.y, z);
        }

        static bool Held(IBlockAccessor ba, int dim, int x, int y, int z)
        {
            var p = new BlockPos(dim);
            if (Liquids.GroundBelow(ba, p.Set(x, y, z)) || Liquids.Tight(Liquids.Solid(ba, p), BlockFacing.DOWN, p)) return true;
            p.Y--;
            return !Liquids.Floods(Liquids.Solid(ba, p), p) || Standing(ba, p);
        }

        static IEnumerable<(int x, int y, int z, int aside)> CellsOf(Node node)
        {
            for (int k = -node.left; k <= node.right; k++)
            {
                var (x, z) = Aside(node, k);
                for (int y = node.y; y <= node.top; y++) yield return (x, y, z, System.Math.Abs(k));
            }
        }

        /// <summary>The records let a cell go that one of the nodes from <paramref name="from"/> on holds.</summary>
        static bool Let(Stream s, (int x, int y, int z, int) c, int from)
        {
            var key = (s.dim, c.x, c.y, c.z);
            return cells.TryGetValue(key, out var at) && at.s == s && at.node >= from && cells.Remove(key);
        }

        static void DryFrom(Stream s, int cut)
        {
            if (cut < s.nodes.Count && cut < s.cut) s.cut = s.dried = cut;
        }

        static bool AllLoaded(IBlockAccessor ba, int dim, in Node node, out (int x, int z) missing)
            => Liquids.Loaded(ba, At(missing = Aside(node, -node.left), node.y, dim)) && Liquids.Loaded(ba, At(missing = Aside(node, node.right), node.y, dim));

        static BlockPos At((int x, int z) c, int y, int dim) => new(c.x, y, c.z, dim);

        static void Dry(IWorldAccessor world, Stream s, ref int budget)
        {
            var ba = world.BlockAccessor;
            var p = new BlockPos(s.dim);
            for (int i = 0; i < DryPerTick && budget > 0 && s.dried < s.nodes.Count; i++, s.dried++)
            {
                var node = s.nodes[s.dried];
                if (!AllLoaded(ba, s.dim, node, out var missing)) { LandLoader.AskAgain(world, s.dim, s.px, s.py, s.pz, missing.x, missing.z); return; }
                foreach (var t in streams)
                    if (t.joins && t.blocked && t != s && t.dim == s.dim && t.join.x == node.x && t.join.z == node.z && t.join.y >= node.y && t.join.y <= node.top)
                    {
                        t.joins = false;
                        Reroute(world, t, System.Math.Min(t.cut, t.nodes.Count));
                    }
                foreach (var c in CellsOf(node))
                {
                    if (!Let(s, c, s.cut)) continue;
                    budget -= WriteCost;
                    var f = Liquids.Fluid(ba, p.Set(c.x, c.y, c.z));
                    if (Liquids.IsFresh(f) && !Liquids.IsSource(f)) Liquids.SetAndWake(world, p, 0);
                }
            }
            if (s.dried < s.nodes.Count) return;
            s.nodes.RemoveRange(s.cut, s.nodes.Count - s.cut);
            s.cut = int.MaxValue;
        }

        /// <summary>The stream finds its way again from the node before <paramref name="from"/>; later each time, if it has to again and
        /// again.</summary>
        static void Reroute(IWorldAccessor world, Stream s, int from)
        {
            long now = world.ElapsedMilliseconds;
            s.rerouteMs = now - s.lastReroute > QuietMs ? FirstRerouteMs : System.Math.Min(LastRerouteMs, 2 * s.rerouteMs);
            s.lastReroute = now;
            s.notBefore = now + s.rerouteMs;
            if (searching == s) Release();
            s.way.Clear();
            s.hollow.Clear();
            s.joins = false;
            DryFrom(s, from);
            if (from == 0)
            {
                s.state = State.Rest;
                s.hasOutlet = false;
                s.ask = true;
                s.askAt = s.notBefore;
                return;
            }
            var node = s.nodes[from - 1];
            s.head = (node.x, node.y, node.z);
            s.headOnWater = node.onWater;
            s.ownHollow = false;
            s.state = State.Search;
        }

        static void Check(IWorldAccessor world, Stream s, int i)
        {
            int count = System.Math.Min(s.cut, s.nodes.Count);
            if (i >= count) return;
            var ba = world.BlockAccessor;
            var node = s.nodes[i];
            bool held = Wet(ba, s.dim, node);
            for (int k = -node.left; held && k <= node.right; k++) { var (x, z) = Aside(node, k); held = !Liquids.Loaded(ba, At((x, z), node.y, s.dim)) || Held(ba, s.dim, x, node.y, z); }
            if (!held) { Reroute(world, s, i); return; }
            if (i > 0 && !Wet(ba, s.dim, s.nodes[i - 1])) { Reroute(world, s, i - 1); return; }
            if (i + 1 >= count) return;
            var after = s.nodes[i + 1];
            if (!Wet(ba, s.dim, after)) { Reroute(world, s, i + 1); return; }
            // has a lower way opened beside a level stretch?
            if (node.onWater || after.y != node.y) return;
            var p = new BlockPos(node.x, node.y, node.z, s.dim);
            var n = new BlockPos(s.dim);
            foreach (var face in H)
            {
                n.Set(p).Add(face);
                if (!Liquids.Loaded(ba, n) || Liquids.Fluid(ba, n).Id != 0 || !Liquids.Floods(Liquids.Solid(ba, n), n) || !Liquids.Passes(ba, p, n, face)) continue;
                if (!Held(ba, s.dim, n.X, n.Y, n.Z)) { Reroute(world, s, i + 1); return; }
            }
        }

        static bool Wet(IBlockAccessor ba, int dim, in Node node)
        {
            var p = new BlockPos(node.x, node.y, node.z, dim);
            return !Liquids.Loaded(ba, p) || Liquids.Handles(Liquids.Fluid(ba, p));
        }

        // ---- the save, a line each: stream dim x,y,z rate margin ask state level outlet head land join cut,sources,sourcesAsked nodes; state: rest,
        // runs, or gone (the dam no longer blocks the river). A drying stream keeps only the nodes not dried yet ----

        const string Word = "stream";
        const int Fields = 14, NodeFields = 8;

        public static void Save(StringBuilder sb)
        {
            foreach (var s in streams)
            {
                // a way half drawn is looked for again from its last place
                var head = (s.head, s.headOnWater, s.ownHollow);
                if (s.state == State.Run && s.wayNext > 0 && s.nodes.Count > 0) { var last = s.nodes[^1]; head = ((last.x, last.y, last.z), last.onWater, false); }
                // nothing drawn yet: the pool is asked for its way out again
                bool afresh = s.blocked && s.state != State.Rest && System.Math.Min(s.cut, s.nodes.Count) == 0;
                string line = string.Join(" ", Word, s.dim, $"{s.px},{s.py},{s.pz}", s.rate.ToString("R", CultureInfo.InvariantCulture), s.margin, s.ask || afresh ? 1 : 0,
                    !s.blocked ? "gone" : s.state == State.Rest || afresh ? "rest" : "runs", s.level, $"{s.outlet.x},{s.outlet.y},{s.outlet.z},{(s.hasOutlet && !afresh ? 1 : 0)}",
                    $"{head.head.x},{head.head.y},{head.head.z},{(head.headOnWater ? 1 : 0)},{(head.ownHollow ? 1 : 0)}",
                    $"{s.x0},{s.z0},{s.x1},{s.z1}", $"{s.join.x},{s.join.y},{s.join.z},{(s.joins ? 1 : 0)}", $"{(s.cut < s.nodes.Count ? s.cut : -1)},{s.sources},{s.sourcesAsked},{s.sourcesRaised},{(s.closedIn ? 1 : 0)},{s.flatLayer},{s.above.x},{s.above.z},{s.lakeLayer},{s.lakeReach},{(s.lakeWanted ? 1 : 0)}");
                sb.Append(line).Append(' ');
                for (int i = 0; i < s.nodes.Count; i++)
                {
                    if (i >= s.cut && i < s.dried) continue;
                    var n = s.nodes[i];
                    sb.Append($"{n.x},{n.z},{n.y},{n.top},{n.dir},{n.left},{n.right},{(n.onWater ? 1 : 0)};");
                }
                sb.Append('\n');
            }
        }

        static bool Numbers(string text, int count, out int[] numbers)
        {
            var parts = text.Split(',');
            numbers = new int[count];
            if (parts.Length != count) return false;
            for (int i = 0; i < count; i++) if (!int.TryParse(parts[i], out numbers[i])) return false;
            return true;
        }

        /// <summary>True: the line is a stream's (a damaged one is dropped).</summary>
        public static bool Load(string[] parts)
        {
            if (parts[0] != Word) return false;
            if (parts.Length != Fields || streams.Count >= MaxStreams || !int.TryParse(parts[1], out int dim) || !Numbers(parts[2], 3, out var dam)
                || !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double rate) || !double.IsFinite(rate)
                || !int.TryParse(parts[4], out int margin) || !int.TryParse(parts[7], out int level) || !Numbers(parts[8], 4, out var outlet)
                || !Numbers(parts[9], 5, out var head) || !Numbers(parts[10], 4, out var land) || !Numbers(parts[11], 4, out var join)
                || !(Numbers(parts[12], 11, out var counts) || Numbers(parts[12], 8, out counts) || Numbers(parts[12], 6, out counts) || Numbers(parts[12], 5, out counts) || Numbers(parts[12], 3, out counts))) return true;
            var s = new Stream
            {
                dim = dim, px = dam[0], py = dam[1], pz = dam[2], rate = rate, margin = System.Math.Clamp(margin, 0, 2), blocked = parts[6] != "gone", ask = parts[5] == "1",
                state = parts[6] == "runs" ? State.Search : State.Rest, level = level, askLevel = level, outlet = (outlet[0], outlet[1], outlet[2]), hasOutlet = outlet[3] == 1,
                head = (head[0], head[1], head[2]), headOnWater = head[3] == 1, ownHollow = head[4] == 1,
                x0 = land[0], z0 = land[1], x1 = land[2], z1 = land[3], join = (join[0], join[1], join[2]), joins = join[3] == 1,
                sources = counts[1], sourcesAsked = counts[2], sourcesRaised = counts.Length > 3 ? counts[3] : 0, closedIn = counts.Length > 3 && counts[4] == 1, flatLayer = counts.Length > 5 ? counts[5] : 0,
                above = counts.Length > 7 ? (counts[6], counts[7]) : default,
                lakeLayer = counts.Length > 10 ? counts[8] : 0, lakeReach = counts.Length > 10 ? counts[9] : 0, lakeWanted = counts.Length > 10 && counts[10] == 1,
            };
            foreach (var text in parts[13].Split(';', System.StringSplitOptions.RemoveEmptyEntries))
            {
                if (!Numbers(text, NodeFields, out var n) || n[4] < 0 || n[4] > 3 || s.nodes.Count >= MaxNodes) { s.ask = true; s.hasOutlet = false; break; }
                s.nodes.Add(new Node { x = n[0], z = n[1], y = n[2], top = n[3], dir = n[4], left = n[5], right = n[6], onWater = n[7] == 1 });
                foreach (var c in CellsOf(s.nodes[^1])) cells[(dim, c.x, c.y, c.z)] = (s, s.nodes.Count - 1);
            }
            if (counts[0] >= 0) DryFrom(s, counts[0]);
            streams.Add(s);
            return true;
        }
    }
}
