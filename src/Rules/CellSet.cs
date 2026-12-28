using System;

namespace Hydrology.Rules
{
    /// <summary>The cells a search has seen, in the order they were added (so it is also the queue of a breadth-first walk).
    /// About 20 bytes a cell, less than a HashSet of tuples, and several times faster. Emptying it costs nothing: a slot
    /// holds <see cref="first"/> + the cell's index, and what an older round left lies below <see cref="first"/>.</summary>
    public sealed class CellSet
    {
        /// <summary>Cells it starts with; past <see cref="KeptCells"/> it is made small again when emptied, as one search of a
        /// lake would otherwise keep its memory for good.</summary>
        const int FirstCells = 128, KeptCells = 16384;

        (int x, int y, int z)[] cells = new (int x, int y, int z)[FirstCells];
        /// <summary>Twice as many as cells, so a free one is near.</summary>
        int[] slots = new int[2 * FirstCells];
        int first = 1;

        public int Count { get; private set; }

        public (int x, int y, int z) this[int i] => cells[i];

        public ArraySegment<(int x, int y, int z)>.Enumerator GetEnumerator() => new ArraySegment<(int x, int y, int z)>(cells, 0, Count).GetEnumerator();

        /// <summary>The slot that holds the cell, or the free one it would take.</summary>
        int Find(int x, int y, int z)
        {
            var s = slots;
            var c = cells;
            int mask = s.Length - 1;
            // each number spread over the bits by a large odd one; the high bits are the well mixed ones
            ulong hash = ((ulong)(uint)x * 0x9E3779B97F4A7C15UL) ^ ((ulong)(uint)z * 0xC2B2AE3D27D4EB4FUL) ^ ((ulong)(uint)y * 0x165667B19E3779F9UL);
            int i = (int)(hash >> 32) & mask;
            while (true)
            {
                int n = s[i] - first;
                if (n < 0) return i;
                ref var at = ref c[n];
                if (at.x == x && at.z == z && at.y == y) return i;
                i = i + 1 & mask;
            }
        }

        public bool Contains((int x, int y, int z) c) => Contains(c.x, c.y, c.z);

        public bool Contains(int x, int y, int z) => slots[Find(x, y, z)] >= first;

        public bool Add((int x, int y, int z) c) => Add(c.x, c.y, c.z);

        /// <returns>False when the cell was in it.</returns>
        public bool Add(int x, int y, int z)
        {
            int i = Find(x, y, z);
            if (slots[i] >= first) return false;
            if (Count == cells.Length)
            {
                Grow();
                i = Find(x, y, z);
            }
            slots[i] = first + Count;
            cells[Count++] = (x, y, z);
            return true;
        }

        public void UnionWith(CellSet other) { foreach (var c in other) Add(c); }

        public void Clear()
        {
            first += Count;
            Count = 0;
            if (cells.Length > KeptCells)
            {
                cells = new (int x, int y, int z)[FirstCells];
                slots = new int[2 * FirstCells];
                first = 1;
            }
            else if (first > int.MaxValue / 2)
            {
                Array.Clear(slots);
                first = 1;
            }
        }

        void Grow()
        {
            Array.Resize(ref cells, cells.Length * 2);
            slots = new int[cells.Length * 2];
            first = 1;
            for (int n = 0; n < Count; n++) slots[Find(cells[n].x, cells[n].y, cells[n].z)] = first + n;
        }
    }
}
