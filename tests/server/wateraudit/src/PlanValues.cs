using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace WaterAudit
{
    /// <summary>A plan's values, as built in a run (int, double, string, bool, int[]) or as read back from plan.json for a
    /// reload: numbers are read with Convert, so either form serves. No game types here, so a plain check can run it.</summary>
    public static class PlanValues
    {
        public static int Int(Dictionary<string, object> p, string k) => Convert.ToInt32(p[k], CultureInfo.InvariantCulture);

        public static double Double(Dictionary<string, object> p, string k, double otherwise) =>
            p.TryGetValue(k, out var v) && v != null ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : otherwise;

        public static bool Bool(Dictionary<string, object> p, string k) => p.TryGetValue(k, out var v) && v is true;

        /// <summary>An int array (a fresh run's int[], or a reload's object[] of ints), or null.</summary>
        public static int[] Ints(Dictionary<string, object> p, string k) => p.TryGetValue(k, out var v) switch
        {
            true when v is int[] a => a,
            true when v is object[] o => o.Select(x => Convert.ToInt32(x, CultureInfo.InvariantCulture)).ToArray(),
            _ => null
        };

        /// <summary>plan.json read back: a whole number as int, others as double, strings, bools, arrays as object[].</summary>
        public static List<Dictionary<string, object>> Read(string json)
        {
            var list = new List<Dictionary<string, object>>();
            using var doc = JsonDocument.Parse(json);
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var p = new Dictionary<string, object>();
                foreach (var f in e.EnumerateObject()) p[f.Name] = Value(f.Value);
                list.Add(p);
            }
            return list;
        }

        // each arm boxed on its own: a switch over int and double arms would make every number a double
        static object Value(JsonElement v) => v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetInt32(out int i) ? (object)i : (object)v.GetDouble(),
            JsonValueKind.String => v.GetString(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Array => v.EnumerateArray().Select(Value).ToArray(),
            _ => null
        };
    }
}
