using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClaudeRevit.Services;

namespace ClaudeRevit.UI;

public partial class BenchmarkWindow : Window
{
    private readonly ObservableCollection<BenchmarkResult> _results = new();
    private CancellationTokenSource? _cts;

    // Live "now running" status. The stopwatch is reset on every status change; the DispatcherTimer
    // re-renders the elapsed seconds twice a second. That ticking clock is the liveness signal — if
    // it keeps advancing the UI thread is alive; if it freezes, Revit is stuck on a heavy op.
    private readonly DispatcherTimer _tick;
    private readonly Stopwatch _total = new();
    private readonly Stopwatch _phase = new();
    private string _status = "idle";

    public BenchmarkWindow()
    {
        InitializeComponent();
        ResultsGrid.ItemsSource = _results;
        _tick = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(500) };
        _tick.Tick += (_, _) => RenderStatus();
        _ready = true;
        Loaded += async (_, _) => await RefreshModelsAsync();
        Closed += (_, _) => { _cts?.Cancel(); _lifetime.Cancel(); };

    }

    private bool _ready;
    private int _loading;
    private readonly CancellationTokenSource _lifetime = new();
    private sealed record ModelOption(string Id, string Label, System.Collections.Generic.IReadOnlyList<string> Efforts, string DefaultEffort);
    private static string Backend(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "codex";
    private static BenchmarkExecution Selection(ComboBox backend, ComboBox model, ComboBox effort)
    {
        var option = model.SelectedItem as ModelOption;
        var id = option != null && model.Text == option.Label ? option.Id : model.Text.Trim();
        return new(Backend(backend), id.Length == 0 ? null : id,
            effort.SelectedItem as string is { Length: > 0 } level ? level : null);
    }
    private async void Backend_Changed(object sender, SelectionChangedEventArgs e)
    { if (_ready && _cts == null) await RefreshModelsAsync(); }
    private async void Refresh_Click(object sender, RoutedEventArgs e)
    { if (_cts == null) await RefreshModelsAsync(true); }
    private void Model_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        var box = (ComboBox)sender;
        var effort = box == ModelBox ? EffortBox : JudgeEffortBox;
        var option = box.SelectedItem as ModelOption;
        effort.ItemsSource = option?.Efforts ?? System.Array.Empty<string>();
        effort.SelectedItem = option?.DefaultEffort;
        effort.IsEnabled = _cts == null && (option?.Efforts.Count ?? 0) > 0;
    }
    private async Task RefreshModelsAsync(bool force = false)
    {
        if (_cts != null) return;
        var version = ++_loading;
        RunButton.IsEnabled = false;
        ModelStatusText.Text = "Loading available models…";
        try
        {
            System.Collections.Generic.IReadOnlyList<CodexModel> codex = System.Array.Empty<CodexModel>();
            if (Backend(BackendBox) == "codex" || Backend(JudgeBackendBox) == "codex")
                codex = await CodexModelCatalog.ReadAsync(SettingsStore.CodexExe, McpServer.ClientWorkDir(), _lifetime.Token, forceRefresh: force);
            // Claude models from the Models API (or the built-in current list without a key).
            System.Collections.Generic.IReadOnlyList<ClaudeModelInfo> claude = ClaudeModels.Current;
            string? claudeError = null;
            if (Backend(BackendBox) == "api" || Backend(JudgeBackendBox) == "api")
            {
                try { claude = await ClaudeModelCatalog.ReadAsync(_lifetime.Token); }
                catch (Exception ex) when (ex is not OperationCanceledException) { claudeError = "Claude models (showing current ones): " + ex.Message; }
            }
            if (version != _loading || _lifetime.IsCancellationRequested) return;
            void Fill(ComboBox backend, ComboBox box)
            {
                var oldOption = box.SelectedItem as ModelOption;
                var old = oldOption?.Id;
                var typed = box.Text.Trim();
                var sameProvider = box.Tag as string == Backend(backend);
                var effort = box == ModelBox ? EffortBox : JudgeEffortBox;
                var oldEffort = effort.SelectedItem as string;
                box.Tag = Backend(backend);
                var options = Backend(backend) switch
                {
                    "codex" => codex.Select(m => new ModelOption(m.Id, m.Name, m.Efforts, m.DefaultEffort)).ToList(),
                    "claudecode" => new[] { new ModelOption("", "CLI default", new[] { "low", "medium", "high" }, "high") }
                        .Concat(claude.Select(m => new ModelOption(ClaudeModels.ApiId(m.Tag), m.Name, new[] { "low", "medium", "high" }, "high"))).ToList(),
                    _ => new[] { new ModelOption("auto", "auto", System.Array.Empty<string>(), "") }
                        .Concat(claude.Select(m => new ModelOption(m.Tag, m.Name, System.Array.Empty<string>(), "")))
                        .Append(new ModelOption("alt", "alt", System.Array.Empty<string>(), "")).ToList()
                };
                box.ItemsSource = options;
                box.SelectedItem = options.FirstOrDefault(m => sameProvider && m.Id == old) ??
                    options.FirstOrDefault(m => codex.Any(c => c.IsDefault && c.Id == m.Id)) ?? options.FirstOrDefault();
                if (sameProvider && typed.Length != 0 && typed != oldOption?.Label)
                {
                    box.SelectedItem = null;
                    box.Text = typed;
                }
                else if (sameProvider && old != null && (box.SelectedItem as ModelOption)?.Id == old &&
                    oldEffort != null && effort.Items.Contains(oldEffort))
                    effort.SelectedItem = oldEffort;
                else if (sameProvider && old != null && old.Length > 0 && !options.Any(m => m.Id == old))
                {
                    // Never silently substitute a different model in a comparison.
                    box.SelectedItem = null;
                    box.Text = old;
                }
            }
            Fill(BackendBox, ModelBox); Fill(JudgeBackendBox, JudgeBox);
            // ModelStatusText gates Codex runs, so a Claude catalog problem goes to the summary.
            ModelStatusText.Text = "";
            if (claudeError != null) SummaryText.Text = claudeError;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { if (version == _loading) ModelStatusText.Text = ex.Message; }
        finally { if (version == _loading && !_lifetime.IsCancellationRequested) RunButton.IsEnabled = true; }
    }

    private void SetStatus(string s)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => SetStatus(s))); return; }
        if (s == _status) return;
        _status = s;
        _phase.Restart();
        RenderStatus();
    }

    private void RenderStatus()
    {
        var quiet = _phase.Elapsed.TotalSeconds;
        NowText.Text = $"{_status}  ·  {quiet:0}s  ·  total {_total.Elapsed.TotalSeconds:0}s" +
            (quiet >= 30 ? "  ·  waiting for next event" : "");
    }

    // Select the same task suite and seed document for comparable runs.
    private System.Collections.Generic.IReadOnlyList<BenchmarkTask> SelectedTasks()
    {
        var tag = (TaskSetBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        return tag switch
        {
            "basic" => BenchmarkTasks.All.Where(t => t.Id.StartsWith("B")).ToList(),
            "composite" => BenchmarkTasks.All.Where(t => t.Id.StartsWith("L")).ToList(),
            "domain" => BenchmarkTasks.All.Where(t => t.Id.StartsWith("R") || t.Id.StartsWith("S")).ToList(),
            "docs" => BenchmarkTasks.All.Where(t => t.Id.StartsWith("D")).ToList(),
            "family" => BenchmarkTasks.All.Where(t => t.FamilyDocument).ToList(),
            // The discriminators: multi-step chains where a wrong intermediate result only shows at
            // the end, plus the domain tasks.
            "hard" => BenchmarkTasks.All.Where(t => t.Id is "L3" or "L4"
                        || t.Id.StartsWith("R") || t.Id.StartsWith("S")
                        || t.Id.StartsWith("D") || t.FamilyDocument || t.Id == "L5").ToList(),
            _ => BenchmarkTasks.All
        };
    }

    private async void RunButton_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) return;
        var execution = Selection(BackendBox, ModelBox, EffortBox);
        var judge = Selection(JudgeBackendBox, JudgeBox, JudgeEffortBox);
        if (ModelStatusText.Text.Length > 0 && (execution.Backend == "codex" || judge.Backend == "codex"))
        { SummaryText.Text = "Refresh the Codex model catalog before running."; return; }
        if (!int.TryParse(RepeatBox.Text, out var repeats) || repeats is <1 or >10) { SummaryText.Text="Use 1..10 repetitions."; return; }
        if (repeats>1 && ResetBox.IsChecked!=true) { SummaryText.Text="Repeated comparisons require fresh document copies."; return; }
        var tasks = Enumerable.Range(0,repeats).SelectMany(_=>SelectedTasks()).ToList();
        if (tasks.Count == 0) return;
        if (!int.TryParse(MaxRoundsBox.Text, out var maxRounds) || maxRounds is < 0 or > 1000 ||
            !int.TryParse(MaxMinutesBox.Text, out var maxMinutes) || maxMinutes is < 0 or > 600)
        { SummaryText.Text = "Use 0..1000 rounds/tool calls and 0..600 minutes (0 = unlimited)."; return; }

        _results.Clear();
        SummaryText.Text = "Running…";
        RunButton.IsEnabled = false;
        BackendBox.IsEnabled = JudgeBackendBox.IsEnabled = ModelBox.IsEnabled = JudgeBox.IsEnabled = EffortBox.IsEnabled = JudgeEffortBox.IsEnabled = false;
        CancelButton.IsEnabled = true;
        NowPanel.Visibility = Visibility.Visible;
        _total.Restart();
        SetStatus("starting…");
        _tick.Start();
        _cts = new CancellationTokenSource();

        // Stamp passed in (Date.Now is fine in app code) so every row of one run shares a run id.
        var stamp = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
        var passes = 0; long tokens = 0; double seconds = 0; var graded = 0; var skipped = 0;
        double qualitySum = 0, speedSum = 0, scoreSum = 0;

        var maxSeconds = maxMinutes > 0 ? maxMinutes * 60 : 0;

        try
        {
            await BenchmarkRunner.RunAsync(
                execution, tasks, judge,
                runStamp: stamp,
                resetBetweenTasks: ResetBox.IsChecked == true,
                maxRoundsPerTask: maxRounds, maxSecondsPerTask: maxSeconds,
                onStatus: SetStatus,
                onResult: r =>
                {
                    _results.Add(r);
                    tokens += r.Tokens;
                    seconds += r.Seconds;
                    if (r.Score != null) { graded++; qualitySum += r.Quality ?? 0; speedSum += r.Speed ?? 0; scoreSum += r.Score.Value; }
                    if (r.Verdict == "—") skipped++;
                    if (r.Verdict == "✓") passes++;
                    SummaryText.Text =
                        $"{_results.Count}/{tasks.Count} tasks · " +
                        $"{passes}/{graded} passed · {skipped} skipped · {_results.Count - graded - skipped} ungraded · " +
                        (graded > 0 ? $"Quality {qualitySum / graded:0.0} · Speed {speedSum / graded:0.0} · Total {scoreSum / graded:0.0}/100 · " : "") +
                        $"{tokens:N0} tokens · {seconds:0.0}s";
                },
                ct: _cts.Token, objectiveBasics: NativeGradeBox.IsChecked == true);

            var distributions=BenchmarkStatistics.Group(_results);
            SummaryText.Text = "Done — " + SummaryText.Text;
            SummaryText.ToolTip=string.Join("\n",distributions.Select(g=>$"{g.Key.Split('|')[0]}: n={g.Distribution.Count}, median {g.Distribution.Median:0.0}s, p95 {g.Distribution.P95:0.0}s, pass {g.Distribution.PassRate:0.0}%"));
            BenchmarkRunner.WriteSummary(_results);
        }
        catch (OperationCanceledException) { SummaryText.Text = "Stopped. " + SummaryText.Text; }
        catch (Exception ex) { SummaryText.Text = "Error: " + ex.Message; }
        finally
        {
            if (BenchmarkRunner.LastLogPath is { } logPath)
            {
                SummaryText.Text += " · Log: " + logPath;
                SummaryText.ToolTip = (SummaryText.ToolTip?.ToString() ?? "") + "\nDetailed JSONL log: " + logPath;
            }
            _tick.Stop(); _total.Stop();
            NowPanel.Visibility = Visibility.Collapsed;
            _cts?.Dispose();
            _cts = null;
            RunButton.IsEnabled = true;
            BackendBox.IsEnabled = JudgeBackendBox.IsEnabled = ModelBox.IsEnabled = JudgeBox.IsEnabled = true;
            EffortBox.IsEnabled = EffortBox.Items.Count > 0;
            JudgeEffortBox.IsEnabled = JudgeEffortBox.Items.Count > 0;
            CancelButton.IsEnabled = false;
        }
    }

    private void Calibrate_Click(object sender, RoutedEventArgs e)
    {
        if (_cts!=null) return;
        try { BenchmarkCalibration.Save(_results); SummaryText.Text="Calibration saved: "+BenchmarkCalibration.PathName; }
        catch(Exception ex) { SummaryText.Text=ex.Message; }
    }
    private void CancelButton_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    // Per-run JSONL logs live in %AppData%\ClaudeRevit\benchmarks; the cumulative results file
    // sits one level up. Same folder BenchmarkLog writes to by default.
    private static string LogsFolder => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudeRevit", "benchmarks");

    // The run in progress or the last one of this session; otherwise the newest log on disk,
    // so a log from an earlier Revit session can still be opened.
    private static string? LatestLogPath()
    {
        if (BenchmarkRunner.LastLogPath is { } current && System.IO.File.Exists(current)) return current;
        try
        {
            var dir = new System.IO.DirectoryInfo(LogsFolder);
            return dir.Exists ? dir.GetFiles("*.jsonl").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName : null;
        }
        catch { return null; }
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var path = LatestLogPath();
        if (path == null) { SummaryText.Text = "No benchmark log yet — run a benchmark first. Logs folder: " + LogsFolder; return; }
        // .jsonl usually has no file association; fall back to Notepad, which reads a log that
        // is still being written (the runner opens it with FileShare.ReadWrite).
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch
        {
            try { Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { path }, UseShellExecute = false }); }
            catch (Exception ex) { SummaryText.Text = "Cannot open the log (" + ex.Message + "): " + path; return; }
        }
        SummaryText.ToolTip = "Log: " + path;
    }

    private void LogFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(LogsFolder);
            var latest = LatestLogPath();
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            if (latest != null) start.ArgumentList.Add("/select," + latest); else start.ArgumentList.Add(LogsFolder);
            Process.Start(start);
        }
        catch (Exception ex) { SummaryText.Text = "Cannot open " + LogsFolder + ": " + ex.Message; }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        Close();
    }
}
