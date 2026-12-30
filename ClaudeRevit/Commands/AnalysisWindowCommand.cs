using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Tools;
using ClaudeRevit.Services;

namespace ClaudeRevit.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class AnalysisWindowCommand : IExternalCommand
{
    private static Window? current;
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        if (current != null) { current.Activate(); return Result.Succeeded; }
        var window = new Window { Title = "Claude Revit · Фоновые проверки", Width = 790, Height = 390, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        new WindowInteropHelper(window).Owner = commandData.Application.MainWindowHandle;
        var panel = new DockPanel { Margin = new Thickness(10) };
        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var list = new ListBox { FontFamily = new System.Windows.Media.FontFamily("Consolas") };
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5) };
        var jobs = Array.Empty<AnalysisJobs.Job>();
        AnalysisJobs.Job? Selected() => jobs.ElementAtOrDefault(list.SelectedIndex);
        void ButtonFor(string text, Action<AnalysisJobs.Job> action)
        {
            var b = new Button { Content = text, Padding = new Thickness(9), Margin = new Thickness(3) };
            b.Click += (_, _) => { if (Selected() is { Finished: false } job) action(job); };
            actions.Children.Add(b);
        }
        ButtonFor("Пауза после шага", j => j.Pause());
        ButtonFor("Продолжить", j => j.Paused = false);
        ButtonFor("Отменить", j => j.Cancel());
        DockPanel.SetDock(actions, Dock.Bottom); DockPanel.SetDock(detail, Dock.Bottom);
        panel.Children.Add(actions); panel.Children.Add(detail); panel.Children.Add(list);
        window.Content = panel;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void Refresh()
        {
            var selected = Selected();
            jobs = AnalysisJobs.List(DocumentSessions.CurrentDocumentKey);
            list.ItemsSource = jobs.Select(j => $"{j.Id[..8]}  {j.Done,2}/{j.Total,-2}  {j.Clock.Elapsed:hh\\:mm\\:ss}   {j.Stage} {(j.Stale ? "устарело" : "")} {(j.Paused ? "пауза запрошена" : "")}").ToArray();
            list.SelectedIndex = jobs.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(jobs, selected));
            detail.Text = Selected() is { } job ? $"{job.Id} · Повторов {job.Retries}, разбиений {job.Replans} · {job.Error ?? (job.Finished ? job.Stage : $"Последний шаг {(Environment.TickCount64 - Interlocked.Read(ref job.Last)) / 1000} с назад")}" :
                "Пока нет задач. Попросите агента запустить фоновый анализ через analysis_jobs.";
        }
        timer.Tick += (_, _) => Refresh();
        window.Closed += (_, _) => { timer.Stop(); current = null; };
        current = window; Refresh(); timer.Start(); window.Show();
        return Result.Succeeded;
    }
}
