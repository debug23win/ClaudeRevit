using System;
using System.Collections.Generic;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ClaudeRevit.Tools;

// Runs ONE built-in tool many times in a single round and a single transaction. This is the fix
// for repetitive work (place 20 columns, create 10 walls, set a parameter on many elements): doing
// it one call per round re-sends the whole growing prompt every round — brutal on alt providers,
// which don't cache — whereas run_batch does the lot in one round. All items share the dispatcher's
// transaction and its failure suppression, so it's also one undo step.
public class RunBatch : IRevitTool
{
    public string Name => "run_batch";

    public string Description =>
        "Use tool=plan for up to 200 atomic mixed items {tool, arguments} with fixed inputs: create_level, create_wall, create_grid, create_floor, create_beam, create_structural_column. No references to earlier outputs. Otherwise runs one other tool repeatedly in a SINGLE round and transaction — the way to do repetitive " +
        "work cheaply (e.g. place 20 columns, create 10 walls/beams/grids/levels, place many family " +
        "instances, set a parameter on many elements). Pass 'tool' (the tool's name) and 'items' (an " +
        "array where each entry is exactly the arguments that tool takes for one call). Returns one " +
        "result per item; a failing item is reported but doesn't abort the others. MUCH cheaper and " +
        "faster than calling the tool once per element. Only wraps tools that create/modify through a " +
        "normal transaction — not execute_csharp / run_dynamo_python (call those directly).";

    public InputSchema InputSchema => new()
    {
        Properties = new Dictionary<string, JsonElement>
        {
            ["tool"] = JsonSerializer.SerializeToElement(new
            {
                type = "string",
                description = "Name of the tool to run for each item (e.g. \"create_structural_column\")."
            }),
            ["items"] = JsonSerializer.SerializeToElement(new
            {
                type = "array",
                items = new { type = "object" },
                description = "One object per call — each is the full argument set that 'tool' expects."
            })
        },
        Required = ["tool", "items"]
    };

    public bool RequiresTransaction => true;

    public string Execute(IReadOnlyDictionary<string, JsonElement> input, UIApplication app)
    {
        var toolName = input.TryGetValue("tool", out var t) && t.ValueKind == JsonValueKind.String
            ? t.GetString() : null;
        if (string.IsNullOrWhiteSpace(toolName))
            throw new InvalidOperationException("'tool' (the name of the tool to batch) is required.");

        if (toolName == "plan") return ExecutePlan(input, app);
        if (toolName is "run_batch" or "execute_csharp" or "run_dynamo_python")
            throw new InvalidOperationException($"run_batch can't wrap '{toolName}' — call it directly.");

        var inner = ToolRegistry.Instance.Get(toolName)
            ?? throw new InvalidOperationException($"Unknown tool '{toolName}'.");

        if (!inner.RequiresTransaction)
            throw new InvalidOperationException(
                $"run_batch only wraps tools that create/modify through a normal transaction. " +
                $"'{toolName}' manages its own — call it directly, once per item.");

        if (!ToolPolicy.IsEnabled(inner))
            throw new InvalidOperationException(inner.RequiresCodeExecutionOptIn ? ToolPolicy.CodeDisabledMessage : "The tool group is disabled: " + toolName);

        // Batching must not become a way around the user's Allow/Deny prompt: that prompt is raised
        // for the run_batch call itself, not for the wrapped tool, so a batched delete_elements
        // would otherwise run unconfirmed.
        if (inner.RequiresConfirmation && !inner.RequiresCodeExecutionOptIn && Services.SettingsStore.ConfirmOperations)
            throw new InvalidOperationException(
                $"'{toolName}' asks for confirmation before it runs, and the user has that enabled. " +
                "Call it directly (once per item) so each call can be confirmed.");

        if (!input.TryGetValue("items", out var itemsEl) || itemsEl.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("'items' must be an array of argument objects (one per call).");

        var doc = ToolContext.UiDocument(app)?.Document
            ?? throw new InvalidOperationException("No document is open.");

        var results = new List<object>();
        int ok = 0, index = 0;
        foreach (var item in itemsEl.EnumerateArray())
        {
            // Stop (or an MCP timeout) should end the batch here, not after every remaining item.
            ToolContext.ReportProgress(index,itemsEl.GetArrayLength(),toolName);

            index++;
            if (item.ValueKind != JsonValueKind.Object)
            {
                results.Add(new { index, ok = false, error = "item is not a JSON object" });
                continue;
            }

            var args = new Dictionary<string, JsonElement>();
            foreach (var p in item.EnumerateObject()) args[p.Name] = p.Value;

            // Each item gets its own SubTransaction. Without one, a half-applied item that then
            // throws leaves its partial edits in the outer transaction while being reported as
            // ok:false — so the model "retries" it and creates a duplicate.
            var sub = new SubTransaction(doc);
            try
            {
                sub.Start();
                var raw = Invoke(inner, args, app);
                var succeeded = Services.ToolResult.LooksSuccessful(raw);
                if (succeeded)
                {
                    succeeded = sub.Commit() == TransactionStatus.Committed;
                    if (succeeded) ok++;
                }
                else sub.RollBack();
                results.Add(new { index, ok = succeeded, rolled_back = !succeeded, result = AsJson(raw) });
            }
            catch (OperationCanceledException) { throw; }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex)
            {
                try { if (sub.HasStarted() && !sub.HasEnded()) sub.RollBack(); } catch { }
                results.Add(new { index, ok = false, error = ex.Message });
            }
            finally { try { sub.Dispose(); } catch { } }
        }

        return Services.Json.Serialize(new { tool = toolName, count = index, ok, failed = index - ok, results });
    }

    private static string Invoke(IRevitTool tool, Dictionary<string, JsonElement> args, UIApplication app)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        bool ok = false;
        try
        {
            var result = tool.Execute(args, app);
            ok = Services.ToolResult.LooksSuccessful(result);
            return result;
        }
        finally { Services.ToolProfile.Record("batch/" + tool.Name, start, ok); }
    }

    // The dispatcher owns a single outer transaction. A failed step aborts all earlier writes.
    private static string ExecutePlan(IReadOnlyDictionary<string, JsonElement> input, UIApplication app)
    {
        if (!input.TryGetValue("items", out var items) || items.ValueKind != JsonValueKind.Array ||
            items.GetArrayLength() is < 1 or > 200) throw new ToolInputException("Expected 1–200 steps.");
        var steps = new List<(IRevitTool Tool, Dictionary<string, JsonElement> Args)>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("tool", out var id) ||
                id.ValueKind != JsonValueKind.String || !item.TryGetProperty("arguments", out var args) ||
                args.ValueKind != JsonValueKind.Object) throw new ToolInputException("Expected {tool, arguments}.");
            var tool = ToolRegistry.Instance.Get(id.GetString()!);
            if (tool is not (CreateWall or CreateGrid or CreateFloor or CreateBeam or CreateLevel or CreateStructuralColumn)
                || !tool.RequiresTransaction || tool.RequiresConfirmation || tool.IsScriptTool ||
                tool.RequiresCodeExecutionOptIn || tool.RequiresNoTurnGroup || !ToolPolicy.IsEnabled(tool))
                throw new ToolInputException("Step not available in an atomic plan: " + id.GetString());
            var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(args)!;
            tool.Preflight(values, app);
            steps.Add((tool, values));
        }
        var results = new List<object>();
        foreach (var (tool, args) in steps)
        {
            ToolContext.ThrowIfCancelled();
            ToolContext.ReportProgress(results.Count, steps.Count, tool.Name);
            var raw = Invoke(tool, args, app);
            if (!Services.ToolResult.LooksSuccessful(raw))
                throw new ToolInputException($"Plan step {results.Count + 1} ({tool.Name}) failed: {Services.ToolResult.ErrorMessage(raw)}");
            results.Add(new { tool = tool.Name, result = AsJson(raw) });
        }
        return Services.Json.Serialize(new { ok = true, results });
    }

    // Nest the inner tool's JSON result as structured data rather than an escaped string; fall back
    // to the raw text if it isn't valid JSON.
    private static object AsJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        try { using var d = JsonDocument.Parse(raw); return d.RootElement.Clone(); }
        catch { return raw; }
    }
}
