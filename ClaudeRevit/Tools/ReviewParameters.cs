using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

public sealed class ReviewParameters : IRevitTool
{
    public string Name => "review_parameters";
    public string Description => "Bulk parameter edits with rollback rehearsal, before/after table and interactive exclusions. Each edit has element_id, parameter_name or parameter_guid and value as in set_parameter (internal units). Preview first, then send identical edits, preview=false, plan_token. A human must select and confirm the final rows.";
    public bool RequiresTransaction => false;
    public bool MutatesWithoutTransaction => true;
    public bool RequiresNoTurnGroup => true;
    public bool RequiresConfirmation => true;
    public InputSchema InputSchema => NativeToolUtil.Schema(new()
    {
        ["edits"] = NativeToolUtil.Array("object", "1..500 set_parameter arguments, one per distinct parameter."),
        ["preview"] = NativeToolUtil.Field("boolean", "Default true."),
        ["plan_token"] = NativeToolUtil.Field("string", "Required for apply.")
    }, "edits");
    private sealed record Edit(long Id, string Name, string Guid, string Parameter, string Before, string After,
        Dictionary<string, JsonElement> Input)
    {
        public bool Include { get; set; } = true;
    }
    private static string Value(Parameter p) => p.HasValue ? p.StorageType switch
    {
        StorageType.String => p.AsString() ?? "",
        StorageType.ElementId => p.AsElementId().Value.ToString(),
        StorageType.Integer => p.AsInteger().ToString(),
        StorageType.Double => p.AsDouble().ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new ToolInputException("Unsupported parameter.")
    } : "(unset)";
    public string Execute(IReadOnlyDictionary<string, JsonElement> input, UIApplication app)
    {
        var doc = NativeToolUtil.Doc(app);
        bool preview = NativeToolUtil.Preview(input);
        if (!preview && (BenchmarkRunner.IsRunning || ToolDispatcher.ForceSuppress ||
            !DocumentSessions.Same(doc, app.ActiveUIDocument?.Document) || WritePlans.Check(DocumentSessions.Key(doc), Name, input) == null))
            throw new ToolInputException("Activate the document and supply the preview token outside benchmarks.");
        var array = ToolInput.RequiredArray(input, "edits");
        if (array.GetArrayLength() is < 1 or > 500) throw new ToolInputException("Expected 1..500 edits.");
        var edits = new List<Edit>();
        var seen = new HashSet<(long, long)>();
        foreach (var item in array.EnumerateArray())
        {
            var args = item.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
            var id = ToolInput.RequiredLong(args, "element_id");
            var name = NativeToolUtil.Text(args, "parameter_name");
            var guid = NativeToolUtil.Text(args, "parameter_guid");
            var p = NativeToolUtil.Parameter(NativeToolUtil.Element(doc, id), name, guid) ?? throw new ToolInputException("Parameter not found.");
            if (p.IsReadOnly || !seen.Add((id, p.Id.Value))) throw new ToolInputException("Read-only or duplicate parameter.");
            edits.Add(new(id, name, guid, p.Definition.Name, Value(p), ToolInput.Required(args, "value").ToString(), args));
        }
        if (!preview && !Confirm(app, edits)) throw new ToolInputException("User declined. Do not retry.");
        var selected = edits.Where(e => e.Include).ToList();
        if (selected.Count == 0) throw new ToolInputException("No edits selected.");
        var observed = new Dictionary<Edit, string>();
        string Read(Edit e) => Value(NativeToolUtil.Parameter(NativeToolUtil.Element(doc, e.Id), e.Name, e.Guid)!);
        var setter = new SetParameter();
        var (_, warnings) = NativeToolUtil.Commit(doc, "Claude: reviewed parameters", preview, () =>
        {
            foreach (var e in selected)
            {
                ToolContext.ThrowIfCancelled();
                if (Read(e) != e.Before) throw new ToolInputException("Parameter changed. Preview again.");
                setter.Execute(e.Input, app);
                observed[e] = Read(e);
            }
            return true;
        }, () =>
        {
            foreach (var e in selected)
            {
                ToolContext.ThrowIfCancelled();
                if (Read(e) != observed[e]) throw new ToolInputException("Postcondition failed. Rolled back.");
            }
        });
        return Json.Serialize(new
        {
            preview,
            selected = selected.Count,
            excluded = edits.Count - selected.Count,
            warnings,
            rows = selected.Select(e => new { id = e.Id, parameter = e.Parameter, before = e.Before, after = observed[e] })
        });
    }
    private static bool Confirm(UIApplication app, List<Edit> rows)
    {
        var w = new Window { Title = "Claude Revit · Проверка параметров (внутренние единицы)", Width = 820, Height = 540, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        new WindowInteropHelper(w).Owner = app.MainWindowHandle;
        var grid = new DataGrid { ItemsSource = rows, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false };
        grid.Columns.Add(new DataGridCheckBoxColumn { Header = "Применить", Binding = new System.Windows.Data.Binding("Include") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged } });
        foreach (var (field, title) in new[] { ("Id", "ID"), ("Parameter", "Параметр"), ("Before", "Было"), ("After", "Новое значение") })
            grid.Columns.Add(new DataGridTextColumn { Header = title, Binding = new System.Windows.Data.Binding(field), IsReadOnly = true });
        var buttons = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true, Padding = new Thickness(10) });
        var apply = new Button { Content = "Применить отмеченные", Padding = new Thickness(10) };
        apply.Click += (_, _) => { grid.CommitEdit(); w.DialogResult = true; };
        buttons.Children.Add(apply);
        var panel = new DockPanel(); DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons); panel.Children.Add(grid); w.Content = panel;
        using var stop = ToolContext.Current.Register(() => w.Dispatcher.BeginInvoke(new Action(() => { if (w.IsVisible) w.Close(); })));
        return w.ShowDialog() == true;
    }
}
