using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

// Inspection only. Print the Revit client area, never copy the desktop or other windows.
public sealed class InspectRevitWindow : IRevitTool
{
    public string Name => "inspect_revit_window";
    public string Description => "With explicit approval, inspect one image of the active Revit window including UI. " +
        "For drawing geometry prefer export_image. Hardware-rendered areas may appear blank. No clicks or typing.";
    public InputSchema InputSchema => new() { Properties = new Dictionary<string, JsonElement>(), Required = [] };
    public bool RequiresTransaction => false;

    public string Execute(IReadOnlyDictionary<string, JsonElement> input, UIApplication app)
    {
        if (!SettingsStore.AllowWindowInspection || BenchmarkRunner.IsRunning || !ToolPolicy.IsEnabled(this))
            throw new InvalidOperationException("Window inspection is disabled or unavailable in a benchmark.");
        var document = ToolContext.UiDocument(app)?.Document;
        if (document == null || !DocumentSessions.Same(document, app.ActiveUIDocument?.Document))
            throw new InvalidOperationException("Activate the requested document first.");
        var window = app.MainWindowHandle;
        if (window == IntPtr.Zero || IsIconic(window)) throw new InvalidOperationException("Restore the Revit window first.");
        ToolContext.ThrowIfCancelled();
        var source = Capture(window);
        var preview = new Window
        {
            Title = "Revit · Computer Use", Width = 760, Height = 550,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        new WindowInteropHelper(preview).Owner = window;
        var panel = new System.Windows.Controls.DockPanel();
        var actions = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var allow = new System.Windows.Controls.Button { Content = "Отправить модели / Send to model", Padding = new Thickness(10) };
        var deny = new System.Windows.Controls.Button { Content = "Отмена / Cancel", IsCancel = true, Padding = new Thickness(10) };
        allow.Click += (_,_) => preview.DialogResult = true;
        actions.Children.Add(deny);
        actions.Children.Add(allow);
        System.Windows.Controls.DockPanel.SetDock(actions, System.Windows.Controls.Dock.Bottom);
        panel.Children.Add(actions);
        panel.Children.Add(new System.Windows.Controls.Image { Source = source, Stretch = Stretch.Uniform });
        preview.Content = panel;
        using var cancel = ToolContext.Current.Register(() => preview.Dispatcher.BeginInvoke(
            new Action(() => { if (preview.IsVisible) preview.Close(); })));
        if (preview.ShowDialog() != true) throw new InvalidOperationException("User declined the screenshot. Do not request it again.");
        ToolContext.ThrowIfCancelled();
        var id = ViewImageStore.Register(AttachmentImage.EncodePng(source), DocumentSessions.Key(document), McpSession.Executing?.ChannelId);
        return JsonSerializer.Serialize(new { image_id = id, mime_type = "image/png", scope = "revit_client" });
    }

    internal static BitmapSource Capture(IntPtr hwnd)
    {
        if (!GetClientRect(hwnd, out var rect) || rect.Right <= 0 || rect.Bottom <= 0 ||
            (long)rect.Right * rect.Bottom > 32000000) throw new InvalidOperationException("Unsupported Revit window size.");
        var dc = GetDC(hwnd);
        if (dc == IntPtr.Zero) throw new InvalidOperationException("Revit display unavailable.");
        var mem = CreateCompatibleDC(dc);
        var bitmap = CreateCompatibleBitmap(dc, rect.Right, rect.Bottom);
        var prior = SelectObject(mem, bitmap);
        try
        {
            if (mem == IntPtr.Zero || bitmap == IntPtr.Zero || prior == IntPtr.Zero || !PrintWindow(hwnd, mem, 3))
                throw new InvalidOperationException("Revit window capture failed. Use export_image.");
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            if (prior != IntPtr.Zero) SelectObject(mem, prior);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (mem != IntPtr.Zero) DeleteDC(mem);
            ReleaseDC(hwnd, dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
}
