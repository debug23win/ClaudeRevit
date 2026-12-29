using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

public sealed class ReviewPdf : IRevitTool
{
    public string Name => "review_pdf";
    public string Description => "Render an actual exported PDF page for visual inspection. Use pdf_id from batch_export_sheets or combined export_pdf. Check text, clipping, overlaps and page count; edge and blank flags are heuristics. One page per call.";
    public bool RequiresTransaction => false;
    public InputSchema InputSchema => NativeToolUtil.Schema(new()
    {
        ["pdf_id"] = NativeToolUtil.Field("string", "Export receipt for this document"),
        ["page"] = NativeToolUtil.Field("integer", "1-based, default 1")
    }, "pdf_id");
    public string Execute(IReadOnlyDictionary<string, JsonElement> input, UIApplication app) => throw new ToolInputException("Run review_pdf outside batches.");
    private sealed record Receipt(string Document, string? Channel, string File, long Size, DateTime Stamp, int Pages);
    private static readonly Dictionary<string, Receipt> Tickets = new();
    private static readonly SemaphoreSlim Slot = new(1);
    internal static string? Register(string doc, string folder, string name, int pages)
    {
        if (Path.GetFileName(name) != name || name.Contains(':')) return null;
        var file = new FileInfo(Path.Combine(folder, name + ".pdf"));
        if (!file.Exists || file.Length == 0) return null;
        lock (Tickets)
        {
            if (Tickets.Count >= 1024) Tickets.Remove(Tickets.Keys.First());
            var id = Guid.NewGuid().ToString("N");
            Tickets[id] = new(doc, McpSession.Executing?.ChannelId, file.FullName, file.Length, file.LastWriteTimeUtc, pages);
            return id;
        }
    }
    internal static async Task<string> ReadAsync(IReadOnlyDictionary<string, JsonElement> input, string doc, string? channel, CancellationToken ct)
    {
        Receipt? receipt;
        lock (Tickets) Tickets.TryGetValue(ToolInput.RequiredString(input, "pdf_id"), out receipt);
        if (receipt == null || receipt.Document != doc || receipt.Channel != channel)
            return ToolResult.Failure("pdf", "Unknown PDF export for this document or session.");
        int page = ToolInput.OptionalInt(input, "page") ?? 1;
        if (page < 1) throw new ToolInputException("Page must be positive.");
        string target = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".png");
        await Slot.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var source = File.Open(receipt.File, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (source.Length != receipt.Size || File.GetLastWriteTimeUtc(receipt.File) != receipt.Stamp)
                return ToolResult.Failure("pdf_changed", "PDF changed since export. Re-export before review.");
            var exe = Path.Combine(Path.GetDirectoryName(typeof(ReviewPdf).Assembly.Location)!, "PdfReview", "ClaudeRevit.PdfReview.exe");
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            psi.ArgumentList.Add(receipt.File); psi.ArgumentList.Add(page.ToString()); psi.ArgumentList.Add(target);
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("PDF helper unavailable.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); await process.WaitForExitAsync().ConfigureAwait(false); } catch (InvalidOperationException) { }
                ct.ThrowIfCancellationRequested();
                return ToolResult.Failure("pdf_timeout", "Page rendering timed out.");
            }
            if (process.ExitCode != 0) return ToolResult.Failure("pdf_render", await stderr);
            using var report = JsonDocument.Parse(await stdout);
            var metrics = report.RootElement;
            var image = ViewImageStore.Register(await File.ReadAllBytesAsync(target, ct).ConfigureAwait(false), doc, channel);
            if (image == null) return ToolResult.Failure("image_size", "Rendered image exceeds 5 MB.");
            return Json.Serialize(new
            {
                page,
                metrics,
                expected_pages = receipt.Pages,
                page_count_matches = metrics.GetProperty("pages").GetInt32() == receipt.Pages,
                image_id = image,
                mime_type = "image/png",
                untrusted = true
            });
        }
        finally
        {
            Slot.Release();
            try { File.Delete(target); } catch (IOException) { }
        }
    }
}
