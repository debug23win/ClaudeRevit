using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

public sealed class AnalysisJobs : IRevitTool
{
    public string Name => "analysis_jobs";
    public string Description => "Run up to 50 read-only steps in background with status, pause/resume between steps, cancel, result per step. Separate Revit calls yield between steps. Jobs continue after chat returns. After reopening, restart saved plan from scratch to avoid mixing revisions. Use run_checkpoint_job for persistent edits.";
    public InputSchema InputSchema => NativeToolUtil.Schema(new()
    {
        ["action"] = NativeToolUtil.Field("string", "team, brief, start, status, pause, resume, cancel, result, list, restart"),
        ["sheet_ids"] = NativeToolUtil.Array("integer","team: 1..240 explicit sheets. Collect warnings, quantities and sheet reviews. Use brief then result for evidence."),
        ["steps"] = NativeToolUtil.Array("object", "Each {tool,arguments}. Allowed: project_data (query/aggregate/compare/join/list), audit_drawings, audit_spds_schedule, get_model_statistics, filter_elements, find_tag_overlaps."),
        ["job_id"] = NativeToolUtil.Field("string", "ID returned by start"),
        ["step"] = NativeToolUtil.Field("integer", "1-based result step")
    }, "action");
    public bool RequiresTransaction => false;
    public string Execute(IReadOnlyDictionary<string, JsonElement> input, UIApplication app) => throw new ToolInputException("Use outside batches.");

    internal sealed class Job(string document, string root, AnalysisStep[] steps)
    {
        public readonly string Id = Guid.NewGuid().ToString("N");
        public readonly string Document = document;
        public readonly string Root = root;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public readonly CancellationTokenSource Stop = new();
        public readonly int Total = steps.Length;
        private readonly object?[] briefs = new object?[steps.Length];
        public object Report() => new { job=Snapshot(), evidence=briefs.Take(Done).ToArray(), usable=Finished && !Stale && Stage=="completed" };
        public volatile int Done;
        public volatile bool Paused, Finished, Stale;
        public volatile string Stage = "queued";
        public volatile string? Error;
        public long Last = Environment.TickCount64;
        internal string FileName(int i) => Path.Combine(Root, Id + "-" + i + ".json");
        public object Snapshot() => new
        {
            job_id = Id,
            stage = Stage,
            paused = Paused,
            finished = Finished,
            stale = Stale,
            error = Error,
            completed = Done,
            total = Total,
            elapsed_s = (int)Clock.Elapsed.TotalSeconds,
            seconds_since_update = (Environment.TickCount64 - Interlocked.Read(ref Last)) / 1000
        };
        public async Task Run()
        {
            var token = Stop.Token;
            try
            {
                foreach (var step in steps)
                {
                    while (Paused) await Task.Delay(300, token);
                    token.ThrowIfCancellationRequested();
                    if (Stale || BenchmarkRunner.IsRunning) throw new InvalidOperationException("Document changed or benchmark started. Restart analysis.");
                    Stage = $"{Done+1}/{Total} · {AnalysisPlan.Specialist(step)} · {step.Tool}";
                    Interlocked.Exchange(ref Last, Environment.TickCount64);
                    var tool = ToolRegistry.Instance.Get(step.Tool);
                    if (tool is not (ProjectData or AuditDrawings or AuditSpdsSchedule or GetModelStatistics or FilterElements or FindTagOverlaps)
                        || !ToolPolicy.IsEnabled(tool)) throw new InvalidOperationException("Unavailable tool: " + step.Tool);
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromMinutes(10));
                    var raw = await ToolDispatcher.Instance.ExecuteAsync(step.Tool, step.Arguments, deadline.Token, Document);
                    if (!ToolResult.LooksSuccessful(raw)) throw new InvalidOperationException(ToolResult.ErrorMessage(raw) ?? "Step failed.");
                    if (Stale) throw new InvalidOperationException("Model changed during analysis. Restart.");
                    await File.WriteAllTextAsync(FileName(Done + 1), raw, token);
                    using (var data = JsonDocument.Parse(raw))
                        briefs[Done] = AnalysisPlan.Brief(step, data.RootElement, Done+1);
                    Done++;
                    await Task.Delay(100, token);
                }
                Stage = "completed";
            }
            catch (OperationCanceledException) { Stage = token.IsCancellationRequested ? "cancelled" : "timeout"; }
            catch (Exception ex) { Stage = "failed"; Error = ex.Message; }
            finally { Clock.Stop(); Interlocked.Exchange(ref Last, Environment.TickCount64); Paused = false; Finished = true; }
        }
    }
    private static readonly ConcurrentDictionary<string, Job> Jobs = new();
    internal static Job[] List(string doc) => Jobs.Values.Where(j => j.Document == doc).OrderByDescending(j => j.Last).ToArray();
    internal static void Changed(string key)
    {
        foreach (var job in Jobs.Values.Where(j => j.Document == key)) job.Stale = true;
    }
    internal static void Shutdown()
    {
        foreach (var j in Jobs.Values) j.Stop.Cancel();
    }
    internal static void Close(string key)
    {
        foreach (var job in List(key)) if (Jobs.TryRemove(job.Id, out _)) job.Stop.Cancel();
    }
    internal static string Control(string key, IReadOnlyDictionary<string, JsonElement> input)
    {
        var session = DocumentSessions.Current;
        if (key == "none" || session.DocumentKey != key || BenchmarkRunner.IsRunning || ToolDispatcher.ForceSuppress)
            throw new ToolInputException("Requires active document outside benchmarks.");
        var action = ToolInput.RequiredString(input, "action");
        var root = Path.Combine(session.Workspace.DirectoryPath, "analysis");
        Directory.CreateDirectory(root);
        if (action == "list") return Json.Serialize(new
        {
            jobs = List(key).Select(j => j.Snapshot()),
            saved_plans = Directory.EnumerateFiles(root, "*.plan").Select(Path.GetFileNameWithoutExtension).Take(32)
        });
        string id = NativeToolUtil.Text(input, "job_id");
        if (action is not ("start" or "team") && !Guid.TryParseExact(id, "N", out _)) throw new ToolInputException("Invalid job_id.");
        if (action is "start" or "restart" or "team")
        {
            var plan = action == "team" ? AnalysisPlan.Team(ToolInput.RequiredArray(input,"sheet_ids")) : action == "start" ? ToolInput.RequiredArray(input, "steps") :
                JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, id + ".plan")));
            var steps = AnalysisPlan.Parse(plan);
            lock (Jobs)
            {
                if (Jobs.Values.Count(j => !j.Finished) >= 3) throw new ToolInputException("Three jobs are already active.");
                var job = new Job(key, root, steps);
                File.WriteAllText(Path.Combine(root, job.Id + ".plan"), plan.GetRawText());
                Jobs[job.Id] = job;
                using (ExecutionContext.SuppressFlow()) _ = Task.Run(job.Run);
                foreach (var path in Directory.EnumerateFiles(root, "*.plan").OrderByDescending(File.GetLastWriteTimeUtc).Skip(32))
                {
                    var old = Path.GetFileNameWithoutExtension(path);
                    if (!Guid.TryParseExact(old, "N", out _) || Jobs.TryGetValue(old, out var prior) && !prior.Finished) continue;
                    Jobs.TryRemove(old, out _);
                    try { foreach (var f in Directory.EnumerateFiles(root, old + "-*.json")) File.Delete(f); File.Delete(path); } catch (IOException) { }
                }
                return Json.Serialize(job.Snapshot());
            }
        }
        if (!Jobs.TryGetValue(id, out var j) || j.Document != key) throw new ToolInputException("No current job. Use restart for a saved plan.");
        switch (action)
        {
            case "pause": j.Paused = !j.Finished; break;
            case "resume": j.Paused = false; break;
            case "cancel": j.Stop.Cancel(); break;
            case "status": break;
            case "brief": return Json.Serialize(j.Report());
            case "result":
                var step = ToolInput.RequiredInt(input, "step");
                if (step < 1 || step > j.Done) throw new ToolInputException("Step not ready.");
                var result = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(j.FileName(step)));
                return Json.Serialize(new { job = j.Snapshot(), step, result });
            default: throw new ToolInputException("Unknown action.");
        }
        return Json.Serialize(j.Snapshot());
    }
}
