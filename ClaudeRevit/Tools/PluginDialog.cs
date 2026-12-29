using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

// Run outside ExternalEvent: a modal command owns Revit's UI thread until it closes.
// No global mouse/keyboard injection. Only controls in one approved, owned dialog.
public sealed class PluginDialog : IRevitTool
{
    public string Name => "plugin_dialog";
    public string Description => "Computer Use for a posted plugin. Inspect first with ticket to see image and controls. Then supply control index to invoke, select or toggle, or value for an edit field. Inspect again after each action. Every step needs approval. Never operate login or license dialogs.";
    public InputSchema InputSchema => NativeToolUtil.Schema(new()
    {
        ["ticket"] = NativeToolUtil.Field("string", "dialog_ticket from the posted command"),
        ["control"] = NativeToolUtil.Field("integer", "Index from last inspection. Omit to inspect."),
        ["value"] = NativeToolUtil.Field("string", "New text for edit fields only.")
    }, "ticket");
    public bool RequiresTransaction => false;
    public string Execute(IReadOnlyDictionary<string, JsonElement> input, UIApplication app) =>
        throw new InvalidOperationException("Use plugin_dialog separately from batches.");

    private sealed record Grant(IntPtr Host, string Document, string? Session, string Command)
    {
        public readonly string Ticket = Guid.NewGuid().ToString("N");
        public readonly DateTime Until = DateTime.UtcNow.AddMinutes(3);
        public IntPtr Window;
        public ControlRef[] Controls = [];
        public string? Title;
    }

    private sealed record ControlRef(string Label, string Action, int[] Id);
    private static volatile Grant? _grant;
    private static readonly SemaphoreSlim Gate = new(1);

    internal static string AfterPost(string raw, IntPtr host, string document, McpClientState? session)
    {
        var result = JsonNode.Parse(raw)!.AsObject();
        if (result["posted"]?.GetValue<bool>() != true) return raw;
        _grant = null;
        if (!SettingsStore.AllowWindowInspection || BenchmarkRunner.IsRunning) return raw;
        var grant = new Grant(host, document, session?.Id, result["command"]!.GetValue<string>());
        _grant = grant;
        result["dialog_ticket"] = grant.Ticket;
        result["next"] = "If a modal plugin window opens, inspect with plugin_dialog(ticket). Wait for any user picks. Verify model changes afterward.";
        return result.ToJsonString(ToolResult.Options);
    }

    internal static async Task<string> RunAsync(IReadOnlyDictionary<string, JsonElement> input, string doc, McpClientState? session, CancellationToken ct)
    {
        var g = _grant;
        if (g == null || g.Session != session?.Id || doc != g.Document || ToolInput.RequiredString(input,"ticket") != g.Ticket)
            return ToolResult.Failure("ticket", "No matching interactive plugin session.");
        if (!Gate.Wait(0)) return ToolResult.Failure("busy", "A dialog action is already pending.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        try
        {
            return await Task.Run(() =>
            {
                try { return Operate(g, input, session?.ChannelId, token); }
                finally { Gate.Release(); }
            }).WaitAsync(token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        { return ToolResult.Failure("dialog", ex.Message + " Check state manually before continuing."); }
    }

    private static string Operate(Grant g, IReadOnlyDictionary<string, JsonElement> input, string? channel, CancellationToken ct)
    {
        var hwnd = GetForegroundWindow();
        void Verify()
        {
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_grant, g) || g.Until < DateTime.UtcNow || !SettingsStore.AllowWindowInspection ||
                ToolDispatcher.ForceSuppress || BenchmarkRunner.IsRunning || g.Document != DocumentSessions.CurrentDocumentKey ||
                hwnd == IntPtr.Zero || hwnd == g.Host || IsWindowEnabled(g.Host) || !IsWindowVisible(hwnd) ||
                GetAncestor(hwnd, 3) != g.Host || GetWindowThreadProcessId(hwnd, out var pid) == 0 ||
                pid != Environment.ProcessId || (g.Window != IntPtr.Zero && g.Window != hwnd))
                throw new InvalidOperationException("No eligible Revit modal dialog or expired ticket.");
        }
        Verify();
        var root = AutomationElement.FromHandle(hwnd);
        if (root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsPasswordProperty, true)) != null)
            throw new InvalidOperationException("Password window blocked.");
        var title = root.Current.Name;
        var controls = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsEnabledProperty,true))
            .Cast<AutomationElement>().Take(500).Where(e => !e.Current.IsOffscreen && !e.Current.IsPassword)
            .Select(e => (Element: e, Info: new ControlRef(e.Current.Name, ActionFor(e), e.GetRuntimeId())))
            .Where(c => c.Info.Action.Length > 0 && !string.IsNullOrWhiteSpace(c.Info.Label)).Take(100).ToArray();
        ControlRef? selected = null;
        AutomationElement? target = null;
        string? value = input.TryGetValue("value", out var text) ? text.GetString() : null;
        string request = "Передать ИИ снимок окна и названия элементов управления";
        if (input.TryGetValue("control", out var index))
        {
            var i = index.GetInt32();
            selected = g.Controls.ElementAtOrDefault(i);
            if (selected == null || title != g.Title)
                throw new InvalidOperationException("Inspect the current dialog first.");
            target = controls.SingleOrDefault(c => c.Info.Id.SequenceEqual(selected.Id) &&
                c.Info.Label == selected.Label && c.Info.Action == selected.Action).Element;
            if (target == null) throw new InvalidOperationException("Inspect the current controls first.");
            if ((selected.Action == "set") != (value != null) || value?.Length > 256)
                throw new InvalidOperationException("Invalid value for control.");
            request = $"{selected.Action} · {selected.Label}" + (value == null ? "" : $" → «{value}»");
        }
        Verify();
        var image = InspectRevitWindow.Capture(hwnd);
        if (!Approve(image, $"{g.Command} · {title}\n{request}", ct))
        {
            Interlocked.CompareExchange(ref _grant, null, g);
            return ToolResult.Failure("declined", "User declined. Do not retry.");
        }
        Verify();
        if (root.Current.Name != title || root.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.IsPasswordProperty, true)) != null)
            throw new InvalidOperationException("Dialog changed. Inspect it again.");
        g.Window = hwnd;
        if (selected == null)
        {
            g.Title = title;
            g.Controls = controls.Select(c => c.Info).ToArray();
            var id = ViewImageStore.Register(AttachmentImage.EncodePng(image), g.Document, channel);
            if (id == null)
            {
                g.Controls = [];
                return ToolResult.Failure("image_size", "Dialog image exceeds 5 MB. Ask the user to finish manually.");
            }
            return JsonSerializer.Serialize(new { image_id = id, mime_type = "image/png", title,
                controls = g.Controls.Select((c,i) => new { control = i, label = c.Label, action = c.Action }) });
        }
        g.Controls = [];
        var e = target!;
        if (e.Current.IsPassword || !e.Current.IsEnabled || e.Current.IsOffscreen || e.Current.Name != selected.Label ||
            !e.GetRuntimeId().SequenceEqual(selected.Id) || ActionFor(e) != selected.Action)
            throw new InvalidOperationException("Control changed.");
        Verify();
        switch (selected.Action)
        {
            case "invoke": ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); break;
            case "toggle": ((TogglePattern)e.GetCurrentPattern(TogglePattern.Pattern)).Toggle(); break;
            case "select": ((SelectionItemPattern)e.GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); break;
            case "set": ((ValuePattern)e.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value!); break;
            default: throw new InvalidOperationException();
        }
        return JsonSerializer.Serialize(new { action_sent = true, completed = false, next = "Inspect dialog or verify model." });
    }

    private static string ActionFor(AutomationElement e) =>
        e.Current.ControlType == ControlType.Edit && e.TryGetCurrentPattern(ValuePattern.Pattern, out _) ? "set" :
        e.TryGetCurrentPattern(TogglePattern.Pattern, out _) ? "toggle" :
        e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _) ? "select" :
        e.TryGetCurrentPattern(InvokePattern.Pattern, out _) ? "invoke" : "";

    private static bool Approve(BitmapSource image, string request, CancellationToken ct)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var window = new Window { Title = "Revit · Computer Use", Width = 800, Height = 620, Topmost = true };
                var panel = new DockPanel();
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var allow = new Button { Content = "Разрешить один раз", Padding = new Thickness(10) };
                allow.Click += (_, _) => window.DialogResult = true;
                actions.Children.Add(new Button { Content = "Отмена", IsCancel = true, Padding = new Thickness(10) });
                actions.Children.Add(allow);
                DockPanel.SetDock(actions, Dock.Bottom);
                panel.Children.Add(actions);
                var label = new TextBlock { Text = request, Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
                DockPanel.SetDock(label, Dock.Top);
                panel.Children.Add(label);
                panel.Children.Add(new Image { Source = image, Stretch = Stretch.Uniform });
                window.Content = panel;
                using var cancel = ct.Register(() => window.Dispatcher.BeginInvoke(new Action(window.Close)));
                ct.ThrowIfCancellationRequested();
                done.TrySetResult(window.ShowDialog() == true);
            }
            catch (Exception ex) { done.TrySetException(ex); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(ct).GetAwaiter().GetResult();
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
}
