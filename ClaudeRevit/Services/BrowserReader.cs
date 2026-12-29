using System.IO;
using System.Net;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace ClaudeRevit.Services;

internal static class BrowserReader
{
    private static readonly SemaphoreSlim Slot = new(1);
    private static readonly string Profile = Path.Combine(Path.GetTempPath(), "ClaudeRevit-Web-" + Environment.ProcessId);

    internal static async Task<string> ReadAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken ct)
    {
        var address = input.TryGetValue("url", out var url) ? url.GetString() :
            input.TryGetValue("query", out var query) && !string.IsNullOrWhiteSpace(query.GetString())
                ? "https://www.bing.com/search?q=" + Uri.EscapeDataString(query.GetString()!) : null;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !PublicWeb.Allowed(uri))
            return ToolResult.Failure("url", "Supply a public HTTP(S) URL or search query.");
        int offset = input.TryGetValue("offset", out var value) ? Math.Clamp(value.GetInt32(), 0, 2000000) : 0;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        try
        {
            await Slot.WaitAsync(token).ConfigureAwait(false);
            var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                dispatcher.InvokeAsync(async () =>
                {
                    try { done.TrySetResult(await Render(uri, offset, token)); }
                    catch (Exception ex) { done.TrySetException(ex); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                });
                try { Dispatcher.Run(); }
                finally { Slot.Release(); }
            }) { IsBackground = true, Name = "ClaudeRevit Edge" };
            try
            {
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
            catch { Slot.Release(); throw; }
            return await done.Task.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return ToolResult.Failure("timeout", "Edge timed out."); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { return ToolResult.Failure("browser", ex.Message); }
    }

    private static async Task<string> Render(Uri uri, int offset, CancellationToken ct)
    {
        var hosts = new Dictionary<string, Task<bool>>(StringComparer.OrdinalIgnoreCase);
        async Task<bool> Resolve(string host)
        {
            try
            {
                var ips = await Dns.GetHostAddressesAsync(host, ct);
                return ips.Length > 0 && ips.All(PublicWeb.Public);
            }
            catch { return false; }
        }
        Task<bool> Check(Uri target)
        {
            if (!PublicWeb.Allowed(target)) return Task.FromResult(false);
            if (hosts.TryGetValue(target.IdnHost, out var known)) return known;
            if (hosts.Count >= 100) return Task.FromResult(false);
            return hosts[target.IdnHost] = Resolve(target.IdnHost);
        }
        if (!await Check(uri)) return ToolResult.Failure("address", "Unresolved or private address.");
        using var window = new HwndSource(new HwndSourceParameters("ClaudeRevit Web", 1280, 900) { WindowStyle = 0 });
        var env = await CoreWebView2Environment.CreateAsync(null, Profile).WaitAsync(ct);
        var options = env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = true;
        var controller = await env.CreateCoreWebView2ControllerAsync(window.Handle, options).WaitAsync(ct);
        try
        {
            controller.Bounds = new System.Drawing.Rectangle(0, 0, 1280, 900);
            var web = controller.CoreWebView2;
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.IsWebMessageEnabled = false;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreDefaultScriptDialogsEnabled = false;
            web.ScriptDialogOpening += (_, _) => { };
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            web.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
            web.ClientCertificateRequested += (_, e) => { e.Cancel = true; e.Handled = true; };
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            web.NavigationStarting += (_, e) => e.Cancel = !Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) || !PublicWeb.Allowed(u);
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            var loaded = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            web.WebResourceRequested += async (_, e) =>
            {
                try
                {
                    using var deferred = e.GetDeferral();
                    if (e.Request.Method is "GET" or "HEAD" &&
                        Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var target) && await Check(target)) return;
                    e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
                }
                // A redirect or cancellation can dispose the native request during DNS.
                catch (Exception ex) { loaded.TrySetException(ex); }
            };
            web.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess ? e.HttpStatusCode : -e.HttpStatusCode);
            web.Navigate(uri.AbsoluteUri);
            var status = await loaded.Task.WaitAsync(ct);
            if (status < 200 || status >= 400)
                return ToolResult.Failure("navigation", $"Edge navigation failed (HTTP {Math.Abs(status)}). Respect access restrictions.");
            await Task.Delay(650, ct);
            var page = await web.ExecuteScriptAsync($$"""
                (() => {
                  const text = document.body?.innerText || '', n = {{offset}};
                  return {title:document.title.slice(0,300),
                    text:text.slice(n,n+8000).toWellFormed(), next_offset:text.length>n+8000?n+8000:null,
                    links:Array.from(document.links).filter(a=>/^https?:/.test(a.href) && a.innerText.trim())
                      .slice(0,25).map(a=>[a.innerText.slice(0,100),a.href.slice(0,500)])};
                })()
                """).WaitAsync(ct);
            return PublicWeb.Page(page, new Uri(web.Source));
        }
        finally { controller.Close(); }
    }
}
