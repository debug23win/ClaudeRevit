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

    // Expand before persistence so restart replays the same explicit scope.
    internal static JsonElement Team(JsonElement sheets)
    {
        if (sheets.ValueKind != JsonValueKind.Array || sheets.GetArrayLength() is < 1 or > 240)
            throw new ArgumentException("Provide 1..240 sheet IDs.");
        var ids = sheets.EnumerateArray().Select(i => i.GetInt64()).Distinct().ToArray();
        if (ids.Any(id => id <= 0)) throw new ArgumentException("Invalid sheet ID.");
        var steps = new List<object>
        {
            new { tool = "project_data", arguments = new { action = "facts", dataset = "warnings", limit = 100 } },
            new { tool = "project_data", arguments = new { action = "aggregate", group = "category", limit = 200 } }
        };
        foreach (var group in ids.Chunk(5))
            steps.Add(new { tool = "audit_drawings", arguments = new { sheet_ids = group } });
        return JsonSerializer.SerializeToElement(steps);
    }

    internal static AnalysisStep[] Split(AnalysisStep step)
    {
        if(step.Tool!="audit_drawings" || !step.Arguments.TryGetValue("sheet_ids",out var ids)
            || ids.ValueKind!=JsonValueKind.Array || ids.GetArrayLength() is <2 or >50
            || step.Arguments.Keys.Any(k=>k is "offset" or "limit" or "finding_offset"))return [];
        return ids.EnumerateArray().Chunk((ids.GetArrayLength()+1)/2)
            .Select(group=>new AnalysisStep(step.Tool,new(step.Arguments){["sheet_ids"]=JsonSerializer.SerializeToElement(group)})).ToArray();
    }

    internal static string Specialist(AnalysisStep step) => step.Tool switch
    {
        "audit_drawings" or "find_tag_overlaps" => "drawing",
        "audit_spds_schedule" => "schedule",
        "project_data" when step.Arguments.TryGetValue("action", out var a) && a.GetString()=="aggregate" => "quantities",
        _ => "model"
    };

    internal static object Brief(AnalysisStep step, JsonElement result, int index)
    {
        int? Number(string name) => result.TryGetProperty(name,out var n) && n.ValueKind==JsonValueKind.Number && n.TryGetInt32(out var v) ? v : null;
        return new { step=index, specialist=Specialist(step), tool=step.Tool,
            sheets=step.Arguments.TryGetValue("sheet_ids",out var ids) && ids.ValueKind==JsonValueKind.Array
                ? ids.EnumerateArray().Take(50).Select(i=>i.GetInt64()).ToArray() : null,
            findings=Number("count"), incomplete=Number("incomplete_checks"),
            rows=result.TryGetProperty("rows",out var rows)&&rows.ValueKind==JsonValueKind.Array ? (int?)rows.GetArrayLength() : null,
            next_offset=Number("next_offset"), next_finding_offset=Number("next_finding_offset") };
    }
}
