using System;
using System.Collections.Generic;

namespace Hydrology.Rules
{
    /// <summary>What a dam does, told in the chat to the player who built it (HY-0068): a dam that works out of sight, or not at all, says
    /// so. Kept for the session only.</summary>
    public static class DamNews
    {
        /// <summary>Open: the river runs past the wall. Rises: the first raised water. Leaves: the way out is found. Spread: a shallow lake
        /// on flat land. Stands: as high as it gets, in a world without streams. Waits: for land nobody has loaded.</summary>
        internal enum Kind { Open, Rises, Leaves, Spread, Stands, Waits }

        /// <summary>Tells a player (UID) the line of this language key; null: nobody is told.</summary>
        public static Action<string, string> Tell;
        /// <summary>Whose block is being placed; null: not a player's.</summary>
        internal static string Hand;

        /// <summary>Blocks from a dam within which its builder is looked for; blocks beside a river that make a wall: fewer are a pier or a
        /// post, whose river is not called open.</summary>
        const int Reach = 64, WallBlocks = 8, MaxBuilders = 64;
        /// <summary>A builder is told for this long after the last block; the same line again after <see cref="QuietMs"/> at the earliest.</summary>
        const long KeepMs = 1200000, QuietMs = 120000;
        /// <summary>A river is called open only this long after the last block: a player still building knows it is.</summary>
        const long PauseMs = 8000;

        sealed class Builder
        {
            public string who;
            public int dim, x, z, blocks;
            public long last;
            public bool open;
            public readonly long[] told = new long[Enum.GetValues<Kind>().Length];
        }
        static readonly List<Builder> builders = new();

        public static void ResetWorld() { builders.Clear(); Hand = null; }

        static bool Near(Builder b, int dim, int x, int z) => b.dim == dim && Math.Abs(b.x - x) <= Reach && Math.Abs(b.z - z) <= Reach;

        /// <summary>A block was placed beside a river.</summary>
        internal static void Placed(int dim, int x, int z, long now)
        {
            if (Hand == null || Tell == null) return;
            builders.RemoveAll(b => now - b.last > KeepMs);
            var b = builders.Find(b => b.who == Hand && Near(b, dim, x, z));
            if (b == null)
            {
                if (builders.Count >= MaxBuilders) builders.RemoveAt(0);
                builders.Add(b = new Builder { who = Hand, dim = dim });
                Array.Fill(b.told, now - QuietMs);
            }
            (b.x, b.z, b.last, b.open) = (x, z, now, false);
            b.blocks++;
        }

        internal static void Say(Kind what, int dim, int x, int z, long now)
        {
            foreach (var b in builders)
            {
                if (!Near(b, dim, x, z) || now - b.last > KeepMs || now - b.told[(int)what] < QuietMs) continue;
                b.open = what == Kind.Open && b.blocks >= WallBlocks;
                if (what != Kind.Open) TellBuilder(b, what, now);
            }
        }

        internal static void Tick(long now)
        {
            foreach (var b in builders)
                // (another place on this river may be the dam: HY-0069)
                if (b.open && now - b.last >= PauseMs && !H2DamPools.AtWork(b.dim, b.x, b.z, Reach) && !DamStreams.Looking(b.dim, b.x, b.z, Reach)) { b.open = false; TellBuilder(b, Kind.Open, now); }
        }

        static void TellBuilder(Builder b, Kind what, long now)
        {
            b.told[(int)what] = now;
            Tell?.Invoke(b.who, "hydrology:dam-" + what.ToString().ToLowerInvariant());
        }
    }
}
