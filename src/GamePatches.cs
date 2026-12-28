using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace Hydrology
{
    /// <summary>
    /// The one place where Hydrology reaches into the game's own code: every Harmony patch and every reflection on a
    /// non-public game member. Each feature names all its targets (name, exact parameter and return types), all looked up
    /// before any is patched, so a feature is patched whole or not at all; a missing or changed target switches off only
    /// that feature, logged once.
    /// </summary>
    public static class GamePatches
    {
        // the invariant every rule's scratch relies on: Hydrology's server code runs on the server's main thread, one liquid
        // update, event or tick at a time (game 1.22.7: liquid updates, the break and place events and the tick listener all
        // run there). Debug builds check it.
        static int mainThread;
        static ILogger threadLog;
        static int threadWarned;

        public static void SetMainThread(ILogger log)
        {
            mainThread = Environment.CurrentManagedThreadId;
            threadLog = log;
            threadWarned = 0;
        }

        [System.Diagnostics.Conditional("DEBUG")]
        public static void AssertMainThread(string where)
        {
            if (mainThread == 0 || Environment.CurrentManagedThreadId == mainThread) return;
            if (System.Threading.Interlocked.Exchange(ref threadWarned, 1) == 0)
                threadLog?.Error("Hydrology: {0} ran on thread {1}, not the server's main thread ({2}); the rules' scratch assumes the main thread", where, Environment.CurrentManagedThreadId, mainThread);
        }
        public sealed class Hook
        {
            public Type Type;
            public string Method;
            public Type[] Args;
            public Type Returns;
            public Type Patches;
            public string Prefix, Postfix, Finalizer;

            public override string ToString() =>
                $"{Type?.FullName ?? "?"}.{Method}({string.Join(", ", Args.Select(a => a.IsByRef ? "ref " + a.GetElementType().Name : a.Name))})";
        }

        public static Hook On(Type type, string method, Type[] args, Type returns, Type patches,
            string prefix = null, string postfix = null, string finalizer = null) =>
            new() { Type = type, Method = method, Args = args, Returns = returns, Patches = patches, Prefix = prefix, Postfix = postfix, Finalizer = finalizer };

        public static bool Apply(Harmony harmony, ILogger log, string feature, params Hook[] hooks)
        {
            var targets = new MethodInfo[hooks.Length];
            for (int i = 0; i < hooks.Length; i++)
            {
                var h = hooks[i];
                MethodInfo m = null;
                try { m = h.Type == null ? null : AccessTools.DeclaredMethod(h.Type, h.Method, h.Args); }
                catch (Exception) { } // an ambiguous match counts as changed
                if (m == null || m.ReturnType != h.Returns)
                {
                    Off(log, feature, h + (m == null ? " was not found" : " returns " + m.ReturnType.Name + ", not " + h.Returns.Name));
                    return false;
                }
                targets[i] = m;
            }
            var done = new List<(MethodInfo target, MethodInfo patch)>();
            try
            {
                for (int i = 0; i < hooks.Length; i++)
                {
                    var h = hooks[i];
                    var prefix = PatchMethod(h, h.Prefix);
                    var postfix = PatchMethod(h, h.Postfix);
                    var finalizer = PatchMethod(h, h.Finalizer);
                    harmony.Patch(targets[i], prefix: Wrap(prefix), postfix: Wrap(postfix), finalizer: Wrap(finalizer));
                    foreach (var p in new[] { prefix, postfix, finalizer }) if (p != null) done.Add((targets[i], p));
                }
                return true;
            }
            catch (Exception e)
            {
                foreach (var (target, patch) in done)
                    try { harmony.Unpatch(target, patch); } catch (Exception) { }
                Off(log, feature, "patching failed: " + e.Message);
                return false;
            }
        }

        /// <summary>A public game field the feature's compiled code uses directly: a game without it would fail only inside
        /// the game's tick, so it is checked before the feature is patched.</summary>
        public static bool HasField(ILogger log, string feature, Type type, string name, Type fieldType, bool isStatic)
        {
            var f = AccessTools.Field(type, name);
            if (f != null && f.FieldType == fieldType && f.IsStatic == isStatic) return true;
            Off(log, feature, type.FullName + "." + name + (f == null ? " was not found" : " is not a" + (isStatic ? " static" : "n instance") + " field of type " + fieldType.Name));
            return false;
        }

        public static bool HasMethod(ILogger log, string feature, Type type, string name, Type[] args, Type returns)
        {
            MethodInfo m = null;
            try { m = AccessTools.Method(type, name, args); } catch (Exception) { }
            if (m != null && m.ReturnType == returns) return true;
            Off(log, feature, On(type, name, args, returns, null) + (m == null ? " was not found" : " returns " + m.ReturnType.Name));
            return false;
        }

        static MethodInfo PatchMethod(Hook h, string name) =>
            name == null ? null : AccessTools.DeclaredMethod(h.Patches, name) ?? throw new MissingMethodException(h.Patches.FullName, name);

        static HarmonyMethod Wrap(MethodInfo m) => m == null ? null : new HarmonyMethod(m);

        public static AccessTools.FieldRef<T, F> Field<T, F>(ILogger log, string feature, string name)
        {
            var f = FindField(log, feature, typeof(T), name, typeof(F));
            if (f == null) return null;
            try { return AccessTools.FieldRefAccess<T, F>(f); }
            catch (Exception e) { Off(log, feature, typeof(T).FullName + "." + name + ": " + e.Message); return null; }
        }

        public static AccessTools.FieldRef<object, F> Field<F>(ILogger log, string feature, Type type, string name)
        {
            var f = FindField(log, feature, type, name, typeof(F));
            if (f == null) return null;
            try { return AccessTools.FieldRefAccess<object, F>(f); }
            catch (Exception e) { Off(log, feature, type.FullName + "." + name + ": " + e.Message); return null; }
        }

        static FieldInfo FindField(ILogger log, string feature, Type type, string name, Type fieldType)
        {
            var f = type == null ? null : AccessTools.Field(type, name);
            if (f != null && f.FieldType == fieldType && !f.IsStatic) return f;
            Off(log, feature, (type?.FullName ?? "?") + "." + name + (f == null ? " was not found" : " is not an instance field of type " + fieldType.Name));
            return null;
        }

        public static Type TypeByName(ILogger log, string feature, string name)
        {
            var t = AccessTools.TypeByName(name);
            if (t == null) Off(log, feature, name + " was not found");
            return t;
        }

        public const int MaxFaults = 50;
        /// <summary>Counted over a whole session, rare errors on a server that runs for days added up and switched the water
        /// rules off.</summary>
        public const long FaultWindowMs = 60000;

        /// <summary>
        /// A feature's runtime breaker. Hooks hand their exceptions here and let vanilla's code run for that call: an exception
        /// escaping a hook would end the server's whole tick on every call. After <see cref="MaxFaults"/> within a minute the
        /// feature is off until the world restarts: a game update that breaks a hook reaches that in seconds, scattered odd
        /// cases never do.
        /// </summary>
        public sealed class Breaker : Rules.IFaults
        {
            public readonly string Feature;
            readonly Action onOff;
            ILogger log;
            int faults, total;
            long windowStart;
            volatile bool off;

            public Breaker(string feature, Action onOff = null) { Feature = feature; this.onOff = onOff; }

            public bool Off => off;

            public void Reset(ILogger logger) { log = logger; faults = 0; total = 0; windowStart = Environment.TickCount64; off = false; lock (logged) logged.Clear(); }

            readonly HashSet<string> logged = new();

            /// <summary>Different errors logged in full per feature; the rest only count.</summary>
            const int MaxLoggedErrors = 5;

            public void Fault(Exception e)
            {
                long now = Environment.TickCount64;
                // a new window: the count starts again (a race here only shifts the window by a fault)
                if (now - System.Threading.Interlocked.Read(ref windowStart) > FaultWindowMs)
                {
                    System.Threading.Interlocked.Exchange(ref windowStart, now);
                    System.Threading.Interlocked.Exchange(ref faults, 0);
                }
                int n = System.Threading.Interlocked.Increment(ref faults);
                System.Threading.Interlocked.Increment(ref total);
                bool first;
                lock (logged) first = logged.Count < MaxLoggedErrors && logged.Add(e.GetType().FullName + ": " + e.Message);
                if (first) log?.Error("Hydrology: {0} threw an error; vanilla's code ran on for that call: {1}", Feature, e);
                if (n == MaxFaults && !off)
                {
                    off = true;
                    try { onOff?.Invoke(); } catch (Exception) { }
                    log?.Error("Hydrology: {0} switched off after {1} errors within a minute ({2} in all); vanilla's code runs instead until the world restarts", Feature, n, total);
                }
            }
        }

        /// <summary>The API's GameVersion constants are compiled into this assembly, so the running version is read from the
        /// loaded API assembly.</summary>
        public static string RunningGameVersion()
        {
            try
            {
                var f = typeof(GameVersion).GetField(nameof(GameVersion.ShortGameVersion), BindingFlags.Public | BindingFlags.Static);
                return f?.GetRawConstantValue() as string ?? GameVersion.ShortGameVersion;
            }
            catch (Exception) { return GameVersion.ShortGameVersion; }
        }

        static readonly HashSet<string> loggedOff = new();

        public static void NewWorld() { lock (loggedOff) loggedOff.Clear(); }

        public static void Off(ILogger log, string feature, string why)
        {
            lock (loggedOff) if (!loggedOff.Add(feature)) return;
            log.Warning("Hydrology: {0} switched off: {1} (game {2}; a game update may have changed it)", feature, why, RunningGameVersion());
        }
    }
}
