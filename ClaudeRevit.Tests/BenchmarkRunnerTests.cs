using System.Text.Json;
using ClaudeRevit.Services;
using ClaudeRevit.Tools;
using Xunit;

namespace ClaudeRevit.Tests;

[Collection("BenchmarkRunner")]
public class BenchmarkRunnerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ClaudeRevit-benchmark-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ToolDispatcher _dispatcher = ToolDispatcher.Instance;
    public BenchmarkRunnerTests()
    {
        _dispatcher.Starts = _dispatcher.Ends = 0; _dispatcher.ScopeActive = _dispatcher.Family = false;
        _dispatcher.LevelCreated = false;
        _dispatcher.Tools.Clear(); ToolDispatcher.ForceSuppress = false; DocumentSessions.CurrentDocumentKey = "test-document";
        ChatService.Send = _ => Task.CompletedTask; ChatService.StopAtRoundLimit = false; ChatService.Grade = "{\"pass\":true,\"score\":90,\"reason\":\"objective test\"}";
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    private Task Run(IReadOnlyList<BenchmarkTask> tasks, List<BenchmarkResult> rows, CancellationToken ct = default) =>
        BenchmarkRunner.RunAsync(new("api", "test"), tasks, new("api", "judge"), "run", true, 60, 0, _ => { }, rows.Add, ct, Path.Combine(_root, "results.jsonl"));
    [Fact]
    public async Task NativeBasicGradeIgnoresUnavailableJudge()
    {
        ChatService.Grade = "unavailable";
        ChatService.Send = _ => { _dispatcher.LevelCreated=true;return Task.CompletedTask; };
        var rows=new List<BenchmarkResult>();
        await BenchmarkRunner.RunAsync(new("api","test"),[BenchmarkTasks.All[0]],new("api","judge"),
            "run",true,60,0,_=>{},rows.Add,default,Path.Combine(_root,"results.jsonl"),objectiveBasics:true);
        Assert.True(rows.Single().NativeJudge);
        Assert.Equal(100,rows.Single().Quality);
        Assert.False(BenchmarkObjective.Grade(new("test",[new("missing","incomplete","")])).Graded);
    }
    [Fact]
    public async Task SkipsWrongDocumentAndWritesQualitySpeedAndFormulaWithoutInventedPoints()
    {
        ChatService.Send = _ => { Assert.Equal("test-document-scratch", DocumentSessions.CurrentDocumentKey); _dispatcher.LevelCreated = true; return Task.CompletedTask; };
        var rows = new List<BenchmarkResult>();
        await Run(new[] { BenchmarkTasks.All[0], BenchmarkTasks.All.Single(t => t.Id == "F1") }, rows);
        Assert.Equal(1, _dispatcher.Starts); Assert.Equal(1, _dispatcher.Ends); Assert.False(_dispatcher.ScopeActive);
        Assert.Equal("test-document", DocumentSessions.CurrentDocumentKey);
        Assert.Equal(90, rows[0].Quality); Assert.Equal(90, rows[0].Score);
        Assert.Equal("—", rows[1].Verdict); Assert.Null(rows[1].Score);
        var lines = File.ReadAllLines(Path.Combine(_root, "results.jsonl"));
        using var first = JsonDocument.Parse(lines[0]); using var second = JsonDocument.Parse(lines[1]);
        Assert.Equal(BenchmarkScoring.Version, first.RootElement.GetProperty("scoring_version").GetString());
        Assert.Equal(30, first.RootElement.GetProperty("reference_seconds").GetInt32());
        Assert.Equal("api_selective_v2", first.RootElement.GetProperty("execution_profile").GetString());
        Assert.Equal(0.001, first.RootElement.GetProperty("phase_seconds").GetProperty("revit_execution_sum").GetDouble());
        Assert.True(second.RootElement.GetProperty("skipped").GetBoolean());
        Assert.False(second.RootElement.GetProperty("graded").GetBoolean());
    }
    [Fact]
    public async Task ApiRunStoppedAtItsRoundBudgetIsMarkedBudgetStopped()
    {
        // The API path ends at the round limit by itself; nothing is cancelled.
        ChatService.StopAtRoundLimit = true;
        var rows = new List<BenchmarkResult>();
        await Run(new[] { BenchmarkTasks.All[0] }, rows);
        Assert.StartsWith("[task budget reached]", rows[0].Reason);
    }
    [Fact]
    public async Task CancellationRollsBackScopeAndRestoresSuppression()
    {
        using var cancellation = new CancellationTokenSource();
        ChatService.Send = _ => { cancellation.Cancel(); throw new OperationCanceledException(cancellation.Token); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(new[] { BenchmarkTasks.All[0] }, new(), cancellation.Token));
        Assert.Equal(1, _dispatcher.Ends); Assert.False(_dispatcher.ScopeActive); Assert.False(ToolDispatcher.ForceSuppress);
    }
    [Fact]
    public async Task DocumentSwitchStopsGradingAndRollsBackOriginalScope()
    {
        ChatService.Send = _ => { DocumentSessions.CurrentDocumentKey = "other-document"; return Task.CompletedTask; };
        var rows = new List<BenchmarkResult>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(new[] { BenchmarkTasks.All[0] }, rows));
        Assert.Empty(rows); Assert.Equal(1, _dispatcher.Ends); Assert.False(ToolDispatcher.ForceSuppress);
        Assert.Equal("other-document", DocumentSessions.CurrentDocumentKey);
    }
    [Fact]
    public async Task FamilyTaskGetsIndependentAnalysisAndFlexAndUnavailableJudgeHasNoPoints()
    {
        _dispatcher.Family = true; ChatService.Grade = "unavailable";
        var rows = new List<BenchmarkResult>();
        await Run(new[] { BenchmarkTasks.All.Single(t => t.Id == "F1") }, rows);
        Assert.Equal(3, _dispatcher.Tools.Count(t => t == "analyze_family_structure"));
        Assert.Single(_dispatcher.Tools, t => t == "flex_family");
        Assert.Equal("?", rows[0].Verdict); Assert.Null(rows[0].Score); Assert.Equal(1, _dispatcher.Ends);
    }
    [Fact]
    public async Task DetailedLogCorrelatesResultsAndContainsJudgeAndProbeEvidence()
    {
        var rows = new List<BenchmarkResult>();
        await Run(new[] { BenchmarkTasks.All[0] }, rows);
        var events = File.ReadAllLines(BenchmarkRunner.LastLogPath!).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToList();
        var kinds = events.Select(e => e.GetProperty("kind").GetString()).ToList();
        Assert.Contains("run_started", kinds); Assert.Contains("before_probe", kinds);
        Assert.Contains("after_probe", kinds); Assert.Contains("judge_request", kinds); Assert.Contains("judge_response", kinds);
        Assert.Contains("objective_checks", kinds); Assert.Contains("task_result", kinds);
        Assert.Equal("run_completed", kinds.Last());
        Assert.All(events, e => Assert.Equal(BenchmarkRunner.LastRunId, e.GetProperty("run_id").GetString()));
        using var result = JsonDocument.Parse(File.ReadAllLines(Path.Combine(_root, "results.jsonl"))[0]);
        Assert.Equal(BenchmarkRunner.LastRunId, result.RootElement.GetProperty("run_id").GetString());
    }
    [Fact]
    public async Task AgentStopCancelsRunningTaskAndRecordsCancellationAfterCleanup()
    {
        ChatService.Send = async ct => { BenchmarkRunner.RequestStop(); await Task.Delay(1000, ct); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(new[] { BenchmarkTasks.All[0] }, new()));
        Assert.False(BenchmarkRunner.IsRunning); Assert.Equal("cancelled", BenchmarkRunner.Status);
        Assert.Equal(1, _dispatcher.Ends); Assert.False(_dispatcher.ScopeActive);
        Assert.Contains("run_cancelled", File.ReadAllText(BenchmarkRunner.LastLogPath!));
    }

}
