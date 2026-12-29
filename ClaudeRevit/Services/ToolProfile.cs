using System.Diagnostics;
using System.Text;

namespace ClaudeRevit.Services;

// Session aggregates only. Never retain arguments, model objects, or individual samples.
internal static class ToolProfile
{
    private sealed class Stats
    {
        public long Calls, Failed;
        public double Total, Max;
    }
    private static readonly Dictionary<string,Stats> Rows = new();

    internal static void Record(string tool, long start, bool ok)
    {
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        lock (Rows)
        {
            if (tool.Length > 128 || (Rows.Count >= 1024 && !Rows.ContainsKey(tool))) tool = "other";
            if (!Rows.TryGetValue(tool, out var row)) Rows[tool] = row = new();
            row.Calls++;
            if (!ok) row.Failed++;
            row.Total += ms;
            row.Max = Math.Max(ms, row.Max);
        }
    }

    internal static string Report()
    {
        var text = new StringBuilder("Tool | calls | failed | total ms | avg ms | max ms\n");
        lock (Rows)
            foreach (var (tool,s) in Rows.OrderByDescending(p => p.Value.Total))
                text.AppendLine($"{tool} | {s.Calls} | {s.Failed} | {s.Total:F1} | {s.Total/s.Calls:F1} | {s.Max:F1}");
        return text.ToString();
    }
}
