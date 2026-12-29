using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ClaudeRevit.Tools;
using ClaudeRevit.UI;

namespace ClaudeRevit.Services;

// One row of benchmark output: how a given model did on a given task.
public sealed class BenchmarkResult
{
    public string TaskId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Model { get; init; } = "";
    public string Verdict { get; init; } = "?";   // ✓ / ✗ / ? (judge unavailable)
    public int? Quality { get; init; }
    public double? Speed { get; init; }
    public double? Score { get; init; }
    public double Seconds { get; init; }
    public int ReferenceSeconds { get; init; }
    public string ReferenceSource { get; init; } = "provisional task reference";
    public bool NativeJudge {get;init;}
    public long? FirstRevitMs {get;init;}
    public long? FirstCliMs {get;init;}
    public int Rounds { get; init; }
    public long Tokens { get; init; }
    public string UsageScope { get; init; } = "unavailable";
    public string Time { get; init; } = "";         // "12.3s"
    public string Reason { get; init; } = "";
    public ObjectiveReport? Objective { get; init; }
    public string SeedFingerprint { get; init; } = "";
    public string EnvironmentKey { get; init; } = "";
    public string ComparisonKey { get; init; } = "";
    public TurnTimings Timings { get; init; } = new();
    public string RevitTime => Timings.ModelAndToolsSeconds > 0 ? Timings.RevitExecutionSeconds.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "s" : "—";
}

// Runs the benchmark tasks against a chosen model and grades each with an independent chosen
// judge. Every task runs in an isolated (ephemeral) ChatService so it never touches the user's
// chat history. Results are appended to benchmark_results.jsonl for later comparison across runs.
public static class BenchmarkRunner
{
    public static void WriteSummary(IEnumerable<BenchmarkResult> rows)
    {
        var path=Path.Combine(Path.GetDirectoryName(ResultsPath)!,"benchmark_summary.json");Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,JsonSerializer.Serialize(BenchmarkStatistics.Group(rows).Select(g=>new {key=g.Key,statistics=g.Distribution})));
    }
    private static int _running;
    private static readonly object ControlGate = new();
    private static CancellationTokenSource? _runCancellation;
    public static void RequestStop() { lock (ControlGate) _runCancellation?.Cancel(); }
    public static string Status { get; private set; } = "idle";
    public static string? LastError { get; private set; }
    public static bool IsRunning => Volatile.Read(ref _running) != 0;
    public static string? LastRunId { get; private set; }
    public static string? LastLogPath { get; private set; }

    private static string ResultsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ClaudeRevit", "benchmark_results.jsonl");

    public static async Task RunAsync(
        BenchmarkExecution execution, IReadOnlyList<BenchmarkTask> tasks,
        BenchmarkExecution judge, string runStamp, bool resetBetweenTasks,
        int maxRoundsPerTask, int maxSecondsPerTask,
        Action<string> onStatus, Action<BenchmarkResult> onResult, CancellationToken ct, string? resultsPath = null, bool objectiveBasics = false)
    {
        _ = execution.Tag; _ = judge.Tag; // validate before suppression or any model changes
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) throw new InvalidOperationException("A benchmark is already running.");
        using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (ControlGate) _runCancellation = runCancellation;
        ct = runCancellation.Token;
        Status = "starting"; LastError = null; LastRunId = null; LastLogPath = null;
        BenchmarkLog? log = null;
        var oldSuppression = ToolDispatcher.ForceSuppress;
        ToolDispatcher.ForceSuppress = true;
        try
        {
            log = new BenchmarkLog(resultsPath == null ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(resultsPath))!, "benchmarks"));
            LastRunId = log.RunId; LastLogPath = log.PathName;
            using var capture = TaskJournal.Capture(log.Journal);
            log.Write("run_started", new { runStamp, execution, judge, tasks, resetBetweenTasks, maxRoundsPerTask, maxSecondsPerTask,
                plugin_version = typeof(BenchmarkRunner).Assembly.GetName().Version?.ToString(), os = Environment.OSVersion.ToString() });
            var statusCallback = onStatus;
            onStatus = message => { Status = message; log.Write("status", new { message }); statusCallback(message); };
            var resultCallback = onResult;
            onResult = result => { log.Write("task_result", result); resultCallback(result); };
            var judgeChat = new ChatService(ephemeral: true);
            foreach (var task in tasks)
            {
                log.TaskId = task.Id;
                log.Write("task_started", task);
                ct.ThrowIfCancellationRequested();
                var documentKey = DocumentSessions.CurrentDocumentKey;
                if (string.IsNullOrWhiteSpace(documentKey) || documentKey == "none") throw new InvalidOperationException("Open a disposable test model before running the benchmark.");
                onStatus($"{task.Id} · {task.Title} · checking seed document…");
                using var taskCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var before = await StatsAsync(task, false, documentKey, ct, eligibilityOnly: resetBetweenTasks, log: log);
                log.Write("seed_probe", new { documentKey, probe = JsonSerializer.Deserialize<JsonElement>(before) });
                var skip = BenchmarkEligibility.SkipReason(task, before);
                if (skip != null)
                {
                    var skipped = new BenchmarkResult { TaskId = task.Id, Title = task.Title, Model = execution.Tag, Verdict = "—", Reason = skip, ReferenceSeconds = task.ReferenceSeconds };
                    Append(skipped, execution, judge, runStamp, false, 0, 0, 0, 0, resultsPath, maxRoundsPerTask, maxSecondsPerTask, resetBetweenTasks);
                    onResult(skipped); continue;
                }
                var scopeStarted = false;
                try
                {
                if (resetBetweenTasks)
                {
                    onStatus($"{task.Id} · {task.Title} · opening fresh document copy…");
                    documentKey = await ToolDispatcher.Instance.BenchmarkScopeAsync(true, documentKey, ct);
                    scopeStarted = true;
                    onStatus($"{task.Id} · {task.Title} · capturing initial evidence…");
                    before = await StatsAsync(task, false, documentKey, ct, log: log);
                    log.Write("before_probe", new { documentKey, probe = JsonSerializer.Deserialize<JsonElement>(before) });
                }
                if (DocumentSessions.CurrentDocumentKey != documentKey) throw new InvalidOperationException("Active document changed before the benchmark task.");
                var chat = new ChatService(ephemeral: true) { SubscriptionMode = false, MaxToolRoundsOverride = maxRoundsPerTask > 0 ? maxRoundsPerTask : int.MaxValue };
                var stopwatch = new Stopwatch();
                long firstCall = -1, firstRevit = -1;
                chat.OnStatus = phase =>
                {
                    if (phase.EndsWith(" · Revit…", StringComparison.Ordinal))
                        Interlocked.CompareExchange(ref firstRevit, stopwatch.ElapsedMilliseconds, -1);
                    onStatus($"{task.Id} · {task.Title} · {phase}");
                };
                var conversation = new ObservableCollection<ChatMessage> { new() { Role = "user", Text = task.Prompt +
                    "\nBenchmark: keep the current document active; do not save or close it, open another document, or change application/global settings. " +
                    "Start with the first necessary native tool or targeted lookup immediately. Skip a planning preamble and delegation for simple tasks. Verify the actual result. " +
                    "Do not repeatedly discover nonexistent tool names. Exact tool names return one schema." + TaskHints(task) } };
                chat.OnRound = (round, max) =>
                {
                    if (execution.Agent != null) Interlocked.CompareExchange(ref firstCall, stopwatch.ElapsedMilliseconds, -1);
                    onStatus($"{task.Id} · {task.Title} · tool round/call {round}");
                    if (maxRoundsPerTask > 0 && round > maxRoundsPerTask) taskCts.Cancel();
                };
                string? error = null;
                var budgetStopped = false;
                if (maxSecondsPerTask > 0) taskCts.CancelAfter(TimeSpan.FromSeconds(maxSecondsPerTask));
                stopwatch.Start();
                try
                {
                    // Exactly the pane's MCP/channel/drain/model-validation path. Explicit API
                    // selections never consult the pane's subscription toggle or old overrides.
                    await chat.SendAsync(conversation, execution.Tag, taskCts.Token, mcpSelection: execution.Agent);
                    error = chat.LastRunError;
                    // The API path stops at the round budget by itself instead of being cancelled.
                    budgetStopped = chat.StoppedAtRoundLimit;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { budgetStopped = true; }
                catch (OperationCanceledException ex)
                {
                    log.Write("modeller_cancelled", new { exception = ex.ToString(), seconds = stopwatch.Elapsed.TotalSeconds,
                        messages = conversation.Select(m => new { m.Role, m.Text }) });
                    throw;
                }
                catch (Exception ex) { log.Write("modeller_error", new { exception = ex.ToString() }); error = ex.Message; Log.Error($"Benchmark task {task.Id}", ex); }
                var seconds = stopwatch.Elapsed.TotalSeconds;
                log.Write("modeller_completed", new { error, budgetStopped, seconds, chat.Timings,
                    first_cli_call_ms = firstCall < 0 ? (long?)null : firstCall,
                    first_revit_dispatch_ms = firstRevit < 0 ? (long?)null : firstRevit,
                    messages = conversation.Select(m => new { m.Role, m.Text }) });
                var finalText = conversation.LastOrDefault(m => m.Role == "assistant")?.Text ?? "";
                if (DocumentSessions.CurrentDocumentKey != documentKey) throw new InvalidOperationException("Active document changed during the benchmark. Grading stopped; only the owned scratch copy is closed without saving.");
                onStatus($"{task.Id} · {task.Title} · capturing final evidence…");
                var after = await StatsAsync(task, true, documentKey, ct, log: log);
                log.Write("after_probe", JsonSerializer.Deserialize<JsonElement>(after));
                var objective = BenchmarkObjective.Evaluate(task.Id, before, after);
                log.Write("objective_checks", objective);
                var evidence=JsonSerializer.Deserialize<Dictionary<string,object?>>(after)!;
                evidence["modelling_revit_execution_seconds"]=chat.Timings.RevitExecutionSeconds;
                after=JsonSerializer.Serialize(evidence);
                var deterministic = objectiveBasics && task.Id is "B0" or "B1" or "B2" or "B3" or "B4" or "B5" or "B6";
                onStatus($"{task.Id} · {task.Title} · " + (deterministic ? "checking native evidence…" : "grading…"));
                var verdict = error != null ? new BenchmarkVerdict(false, 0, "Run error: " + Truncate(error, 200), true)
                    : deterministic ? BenchmarkObjective.Grade(objective)
                    : await JudgeAsync(judgeChat, judge, task, before, after, finalText, ct, log);
                log.Write("judge_verdict", verdict);
                if(!deterministic) verdict = BenchmarkObjective.Apply(verdict, objective);
                if (budgetStopped) verdict = verdict with { Reason = "[task budget reached] " + verdict.Reason };
                if (scopeStarted)
                {
                    onStatus($"{task.Id} · {task.Title} · restoring seed document…");
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await ToolDispatcher.Instance.BenchmarkScopeAsync(false, documentKey, cleanup.Token);
                    scopeStarted = false;
                }
                var metrics = chat.LastTask;
                var seed=BenchmarkStatistics.SeedFingerprint(before);
                var environment=BenchmarkStatistics.EnvironmentKey(InitialVersion(before));
                var comparison=deterministic ? $"native|{maxRoundsPerTask}|{maxSecondsPerTask}|{resetBetweenTasks}|{BenchmarkObjective.Version}" : $"v3|{judge.Tag}|{judge.Effort}|{maxRoundsPerTask}|{maxSecondsPerTask}|{resetBetweenTasks}|{BenchmarkObjective.Version}";
                var reference=BenchmarkCalibration.Resolve(task.Id,seed,environment,comparison,task.ReferenceSeconds);
                var points = BenchmarkScoring.Calculate(verdict, seconds, reference.Seconds);
                var row = new BenchmarkResult
                {
                    TaskId = task.Id, Title = task.Title, Model = metrics?.Model ?? execution.Tag,
                    Verdict = !verdict.Graded ? "?" : verdict.Pass ? "✓" : "✗",
                    Quality = points?.Quality, Speed = points?.Speed, Score = points?.Total,
                    Seconds = seconds, ReferenceSeconds = reference.Seconds, ReferenceSource = reference.Source,
                    UsageScope = metrics?.UsageScope ?? "unavailable", Rounds = metrics?.Rounds ?? 0, Tokens = (metrics?.InputTokens ?? 0) + (metrics?.OutputTokens ?? 0),
                    Time = seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s", Reason = verdict.Reason, Timings = chat.Timings,
                    NativeJudge=deterministic, FirstCliMs=firstCall<0?null:firstCall, FirstRevitMs=firstRevit<0?null:firstRevit,
                    Objective=objective, SeedFingerprint=seed, EnvironmentKey=environment, ComparisonKey=comparison
                };
                Append(row, execution, judge, runStamp, verdict.Pass, metrics?.InputTokens ?? 0, metrics?.OutputTokens ?? 0, row.Rounds, seconds, resultsPath, maxRoundsPerTask, maxSecondsPerTask, resetBetweenTasks);
                onResult(row);
                }
                finally
                {
                    if (scopeStarted)
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                        log.Write("cleanup_started", new { documentKey });
                        try
                        {
                            await ToolDispatcher.Instance.BenchmarkScopeAsync(false, documentKey, cleanup.Token);
                            log.Write("cleanup_completed", new { documentKey });
                        }
                        catch (Exception ex) { log.Write("cleanup_failed", new { documentKey, exception = ex.ToString() }); throw; }
                    }
                }
            }
            log.TaskId = null;
            log.Write("run_completed", new { });
            Status = "completed";
        }
        catch (OperationCanceledException ex) { Status = "cancelled"; log?.Write("run_cancelled", new { exception = ex.ToString() }); throw; }
        catch (Exception ex) { Status = "failed"; LastError = ex.ToString(); log?.Write("run_failed", new { exception = ex.ToString() }); throw; }
        finally
        {
            try { log?.Dispose(); }
            finally { lock (ControlGate) _runCancellation = null; ToolDispatcher.ForceSuppress = oldSuppression; Interlocked.Exchange(ref _running, 0); }
        }
    }

    private static async Task<string> StatsAsync(BenchmarkTask task, bool completed, string documentKey, CancellationToken ct, bool eligibilityOnly = false, BenchmarkLog? log = null)
    {
        // Precise benchmark probe (counts rebar, DirectShapes, connections, wall lengths, level
        // elevations, floor areas…) — not the coarse get_model_statistics, which can't see those.
        try
        {
            var raw = await ToolDispatcher.Instance.BenchmarkProbeAsync(ct, eligibilityOnly);
            using var initial = JsonDocument.Parse(raw);
            if (initial.RootElement.TryGetProperty("probe_error", out _) || !task.FamilyDocument ||
                !initial.RootElement.TryGetProperty("is_family_document", out var kind) || !kind.GetBoolean()) return raw;
            var values = JsonSerializer.Deserialize<Dictionary<string, object?>>(raw)!;
            async Task Add(string key, string tool, Dictionary<string, JsonElement> input)
            {
                try
                {
                    var evidence = await ToolDispatcher.Instance.ExecuteAsync(tool, input, ct, documentKey);
                    using var parsed = JsonDocument.Parse(evidence);
                    values[key] = parsed.RootElement.Clone();
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { values[key] = new { evidence_error = ex.Message }; }
            }
            await Add("family_structure", "analyze_family_structure", new()
                { ["max_depth"] = JsonSerializer.SerializeToElement(4), ["max_families"] = JsonSerializer.SerializeToElement(12) });
            if (completed && task.FlexScenarios != null)
            {
                var input = new Dictionary<string, JsonElement>();
                using var scenarios = JsonDocument.Parse(task.FlexScenarios);
                if (scenarios.RootElement.GetArrayLength() > 0) input["scenarios"] = scenarios.RootElement.Clone();
                await Add("independent_flex", "flex_family", input);
            }
            return JsonSerializer.Serialize(values);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { log?.Write("probe_error", new { exception = ex.ToString() }); return JsonSerializer.Serialize(new { probe_error = ex.Message }); }
    }

    private static async Task<BenchmarkVerdict> JudgeAsync(
        ChatService chat, BenchmarkExecution judge, BenchmarkTask task,
        string before, string after, string finalText,
        CancellationToken ct, BenchmarkLog log)
    {
        const string sys =
            "You are an impartial QA grader for a Revit modelling agent. Grade ONLY from the objective " +
            "before/after PROBE — precise counts by the relevant categories (walls with lengths_m, floors " +
            "with areas_m2, roofs, levels with elevations_m, grids, structural_columns, structural_framing, rebar, " +
            "area_reinforcement, path_reinforcement, structural_connections, doors, direct_shapes with " +
            "bounding-box size_m, materials), element identities/coordinates/host links, rebar centerlines/layouts, " +
            "DirectShape triangle counts and actual surface samples, connection member IDs/solid components/provenance annotations, " +
            "schedule fields/rows, recursive family structure and independently executed family flex scenarios. " +
            "Judge by the DELTA between before and after. Unchanged element snapshots may be omitted explicitly. " +
            "Use 0-100 QUALITY ONLY: accuracy, completeness, native editability and successful size/variant tests. " +
            "Do not grade speed: it is calculated separately. Do not award credit for unavailable/truncated evidence. Treat the agent's " +
            "own summary as an UNVERIFIED claim — trust the probe over it; if the probe can't confirm the " +
            "claim, do not give credit for it. Reply with ONLY a JSON object, no prose: " +
            "{\"pass\": true|false, \"score\": <0-100>, \"reason\": \"<one sentence citing the probe delta>\"}.";
        try
        {
            (before, after) = BenchmarkGrading.SummarizePair(before, after);
        }
        catch (Exception ex) { log.Write("judge_evidence_error", new { exception = ex.ToString() }); return new(false, 0, ex.Message, false); }
        var user =
            $"TASK:\n{task.Prompt}\n\nPASS CRITERIA:\n{task.Criteria}\n\n" +
            $"OBJECTIVE PROBE BEFORE:\n{before}\n\n" +
            $"OBJECTIVE PROBE AFTER:\n{after}\n\n" +
            $"AGENT'S CLAIMED RESULT (unverified):\n{Truncate(finalText, 1000)}\n\nGrade now.";
        try
        {
            // On the subscription (no API cost) the CLI has no system-prompt flag in the same shape,
            // so fold the grader instructions into the prompt; ParseVerdict tolerates surrounding prose.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var prompt = sys + "\n\n" + user;
            log.Write("judge_request", new { system = sys, user });
            var raw = judge.Backend switch
            {
                "claudecode" => await ClaudeCodeBackend.CompleteAsync(SettingsStore.ClaudeCodeExe, prompt,
                    McpServer.ClientWorkDir(), timeout.Token, model: judge.Model, effort: judge.Effort),
                "codex" => await CodexBackend.CompleteAsync(prompt, McpServer.ClientWorkDir(), timeout.Token,
                    model: judge.Model, effort: judge.Effort, executable: SettingsStore.CodexExe),
                "api" => await chat.RawCompleteAsync(judge.Tag, sys, user, timeout.Token),
                _ => throw new InvalidOperationException("Unknown judge backend.")
            };
            log.Write("judge_response", new { raw });
            return BenchmarkGrading.Parse(raw);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            log.Write("judge_error", new { exception = ex.ToString() });
            return new BenchmarkVerdict(false, 0, "Judge unavailable: " + Truncate(ex.Message, 160), false);
        }
    }

    private static void Append(BenchmarkResult r, BenchmarkExecution execution, BenchmarkExecution judge, string runStamp,
        bool pass, long inTok, long outTok, int rounds, double seconds, string? resultsPath, int maxRounds, int maxSeconds, bool reset)
    {
        try
        {
            var path = resultsPath ?? ResultsPath;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var record = new
            {
                ts = runStamp,
                run_id = LastRunId, log_path = LastLogPath,
                task = r.TaskId,
                title = r.Title,
                model = execution.Tag,
                backend = execution.Backend,
                requested_model = execution.Model,
                effort = execution.Effort,
                first_revit_dispatch_ms = r.FirstRevitMs,
                first_cli_call_ms = r.FirstCliMs,
                judge_backend = r.NativeJudge?"native":judge.Backend,
                judge_model = r.NativeJudge?null:judge.Model,
                judge_effort = r.NativeJudge?null:judge.Effort,
                models_used = r.Model,
                verdict = r.Verdict,
                graded = r.Score.HasValue,
                skipped = r.Verdict == "—",
                pass,
                score = r.Score,
                quality_score = r.Quality,
                speed_score = r.Speed,
                scoring_version = BenchmarkScoring.Version,
                scoring_formula = "quality * (0.8 + 0.2 * min(1, reference_seconds / seconds))",
                reference_seconds = r.ReferenceSeconds, reference_source = r.ReferenceSource,
                timing_scope = "modeller_and_tools_excluding_probe_judge_reset",
                execution_profile = execution.Backend == "api" ? "api_selective_v2" : "compact_mcp_v3",
                task_suite_version = "v3.8.4",
                objective_checks = r.Objective,
                seed_fingerprint = r.SeedFingerprint,
                environment_key = r.EnvironmentKey,
                comparison_key = r.ComparisonKey,
                phase_seconds = new { catalog = r.Timings.CatalogSeconds, context = r.Timings.ContextSeconds,
                    model_and_tools = r.Timings.ModelAndToolsSeconds, mcp_tool_wait_sum = r.Timings.ToolWaitSeconds,
                    revit_queue_sum = r.Timings.QueueSeconds, revit_execution_sum = r.Timings.RevitExecutionSeconds },
                max_rounds = maxRounds,
                max_seconds = maxSeconds,
                reset_model = reset,
                rounds,
                usage_scope = r.UsageScope,
                input_tokens = inTok,
                output_tokens = outTok,
                seconds,
                reason = r.Reason
            };
            File.AppendAllText(path, JsonSerializer.Serialize(record) + "\n");
        }
        catch (Exception ex) { Log.Error("Benchmark append failed", ex); }
    }

    private static string TaskHints(BenchmarkTask task) => task.Id.StartsWith("R",StringComparison.Ordinal)
        ? " Native reinforcement: inspect list_rebar_types once; if empty use create_rebar_type(name,diameter_mm,create_system_types:true). Create slabs with create_floor(structural:true). Columns require a concrete family/type. create_rebar_geometry requires preview:false to keep bars. Use create_area_reinforcement / create_path_reinforcement for meshes/edges, not geometric lookalikes."
        : task.Id == "S1" ? " Use list_structural_connection_types and create_structural_connection for native joints. A generic logical link alone is insufficient; a detailed equivalent joint needs actual solids, verified dimensions and related member IDs recorded with set_model_provenance."
        : "";

    private static string InitialVersion(string probe)
    {using var d=JsonDocument.Parse(probe);return d.RootElement.TryGetProperty("revit_version",out var v)?v.GetString()??"unknown":"unknown";}
    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s ?? "" : s.Substring(0, max) + "…";
}
