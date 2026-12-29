using System.Text.Json;

namespace ClaudeRevit.Services;

internal sealed record AnalysisStep(string Tool, Dictionary<string, JsonElement> Arguments);
internal static class AnalysisPlan
{
    internal static AnalysisStep[] Parse(JsonElement steps)
    {
        if (steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() is < 1 or > 50 || steps.GetRawText().Length > 64000)
            throw new ArgumentException("Provide 1..50 analysis steps, up to 64000 characters.");
        return steps.EnumerateArray().Select(step =>
        {
            var tool = step.GetProperty("tool").GetString();
            if (tool is not ("project_data" or "audit_drawings" or "audit_spds_schedule" or "get_model_statistics" or "filter_elements" or "find_tag_overlaps"))
                throw new ArgumentException("Unsupported analysis step: " + tool);
            var args = step.GetProperty("arguments").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
            if (tool == "project_data" && args.TryGetValue("action", out var action) && action.GetString() is not ("query" or "health" or "facts" or "aggregate" or "compare" or "join" or "list"))
                throw new ArgumentException("Background analytics are read-only.");
            if (tool == "filter_elements" && args.TryGetValue("select", out var select) && select.ValueKind != JsonValueKind.False)
                throw new ArgumentException("Background jobs cannot change selection.");
            return new AnalysisStep(tool, args);
        }).ToArray();
    }
}
