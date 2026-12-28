// K1, the output probe (plan 2026-12-11 section 2): two SHA-256 per top-level case. The first (the old column) covers
// every fake world the case made (size, solid and fluid cells after the case) and PondDrains.Save(). The second (R5's
// extension) covers the same, then the stub stats' counters after the case and every line the release family logged
// during it, so a moved log call or a counter bumped in the wrong branch shows too.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using WaterSim;

namespace Issue20Tests
{
    public static class Probe
    {
        static readonly List<Sim> sims = new();
        static readonly List<string> lines = new();
        static readonly Dictionary<string, int> seen = new();

        /// <summary>Only the cases of this name run (null: all).</summary>
        public static string Only;

        /// <summary>Called by GameWorld's constructor: every sim of the running case.</summary>
        public static void Register(Sim sim) { if (!sims.Contains(sim)) sims.Add(sim); }

        public static void Case(string name, Action run)
        {
            if (Only != null && name != Only) return;
            sims.Clear();
            var said = new List<string>();
            // each sink becomes a chain that keeps the line, then calls the sink it replaced; a case that swaps a sink for a
            // while restores the chain itself
            var log = Hydrology.Rules.PondRelease.Log;
            var logKept = Hydrology.Rules.PondRelease.LogKept;
            var poolLog = Hydrology.Rules.H2DamPools.Log;
            Hydrology.Rules.PondRelease.Log = l => { said.Add("log\t" + l); log?.Invoke(l); };
            Hydrology.Rules.PondRelease.LogKept = l => { said.Add("kept\t" + l); logKept?.Invoke(l); };
            Hydrology.Rules.H2DamPools.Log = l => { said.Add("pools\t" + l); poolLog?.Invoke(l); };
            run();
            Hydrology.Rules.PondRelease.Log = log;
            Hydrology.Rules.PondRelease.LogKept = logKept;
            Hydrology.Rules.H2DamPools.Log = poolLog;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var extended = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Both(byte[] data) { hash.AppendData(data); extended.AppendData(data); }
            foreach (var sim in sims)
            {
                var w = sim.W;
                Both(BitConverter.GetBytes(w.SX));
                Both(BitConverter.GetBytes(w.SY));
                Both(BitConverter.GetBytes(w.SZ));
                Both(w.Solid);
                var fluid = new byte[w.Fluid.Length * 4];
                Buffer.BlockCopy(w.Fluid, 0, fluid, 0, fluid.Length);
                Both(fluid);
            }
            Both(Hydrology.Rules.PondDrains.Save());
            // the stub's counters by name, in ordinal name order (they carry over from case to case)
            foreach (var f in typeof(Hydrology.HydrologyStats).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                         .Where(f => f.FieldType == typeof(long)).OrderBy(f => f.Name, StringComparer.Ordinal))
                extended.AppendData(Encoding.UTF8.GetBytes(f.Name + "=" + (long)f.GetValue(null) + "\n"));
            foreach (var l in said) extended.AppendData(Encoding.UTF8.GetBytes(l + "\n"));
            sims.Clear();
            // an ordinal only breaks ties between cases of one name
            seen[name] = seen.TryGetValue(name, out int n) ? n + 1 : 1;
            string key = seen[name] == 1 ? name : name + " #" + seen[name];
            lines.Add(key + "\t" + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()
                      + "\t" + Convert.ToHexString(extended.GetHashAndReset()).ToLowerInvariant());
        }

        public static void Write(string path) => File.WriteAllLines(path, lines);
    }
}
