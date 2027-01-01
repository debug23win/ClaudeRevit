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
    public string Description => "Render an actual exported PDF page for visual inspection. Use pdf_id from batch_export_sheets or combined export_pdf. Check text, clipping, overlaps and page count; edge and blank flags are heuristics. One page per call. Optional reference_attachment_id compares a PDF from this chat with the export by straight edges and words.";
    public bool RequiresTransaction => false;
    public InputSchema InputSchema => NativeToolUtil.Schema(new()
    {
        ["reference_attachment_id"] = NativeToolUtil.Field("string","Optional PDF attachment to compare"),
        ["reference_page"] = NativeToolUtil.Field("integer","Defaults to export page"),
        ["tolerance_mm"] = NativeToolUtil.Field("number","Paper tolerance 0.01..10, default 0.3 mm"),
        ["alignment"] = NativeToolUtil.Any("Optional two [reference_x,reference_y,export_x,export_y] pairs in PDF points for rotation, scale and shift."),
        ["pdf_id"] = NativeToolUtil.Field("string", "Export receipt for this document"),
        ["page"] = NativeToolUtil.Field("integer", "1-based, default 1")
    }, "pdf_id");
    public string Execute(IReadOnlyDictionary<string, JsonElement> input, UIApplication app) => throw new ToolInputException("Run review_pdf outside batches.");
    private sealed record Receipt(string Document, string? Channel, string File, long Size, DateTime Stamp, int Pages,long Revision);
    private static readonly Dictionary<string, Receipt> Tickets = new();
    internal static object Recent(string key,string? channel)
    {
        lock(Tickets)return Tickets.Where(p=>p.Value.Document==key&&p.Value.Channel==channel).TakeLast(10)
            .Select(p=>new{pdf_id=p.Key,file=Path.GetFileName(p.Value.File),p.Value.Pages,p.Value.Stamp,stale=p.Value.Revision!=WritePlans.Version(key)}).ToArray();
    }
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
            Tickets[id] = new(doc, McpSession.Executing?.ChannelId, file.FullName, file.Length, file.LastWriteTimeUtc, pages, WritePlans.Version(doc));
            return id;
        }
    }
    internal static async Task<JsonElement> RenderAsync(string file,int page,string target,CancellationToken ct)
    {
            var exe = Path.Combine(Path.GetDirectoryName(typeof(ReviewPdf).Assembly.Location)!, "PdfReview", "ClaudeRevit.PdfReview.exe");
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            psi.ArgumentList.Add(file); psi.ArgumentList.Add(page.ToString()); psi.ArgumentList.Add(target);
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
                throw new TimeoutException("Page rendering timed out.");
            }
            if (process.ExitCode != 0) throw new IOException(await stderr.ConfigureAwait(false));
            using var report = JsonDocument.Parse(await stdout.ConfigureAwait(false));
            return report.RootElement.Clone();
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
            var metrics=await RenderAsync(receipt.File,page,target,ct).ConfigureAwait(false);
            object? comparison=null;
            if (input.ContainsKey("reference_attachment_id"))
            {
                if (ToolRegistry.Instance.Get("read_attachment") is not ReadAttachment reader || !ToolPolicy.IsEnabled(reader))
                    throw new ToolInputException("Attachment reading disabled.");
                var scope=channel==null ? AttachmentStore.CurrentScope : McpTurnChannel.Find(channel)?.AttachmentScope;
                var path=AttachmentStore.LocalPath(scope,ToolInput.RequiredString(input,"reference_attachment_id"));
                if (!path.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase)) throw new ToolInputException("Expected a PDF attachment.");
                var transform=Similarity.FromScale(1,default,default);
                if(input.TryGetValue("alignment",out var pairs))
                {
                    var points=pairs.EnumerateArray().Select(p=>p.EnumerateArray().Select(n=>n.GetDouble()).ToArray()).ToArray();
                    if(points.Length!=2 || points.Any(a=>a.Length!=4 || a.Any(n=>!double.IsFinite(n))))throw new ToolInputException("Expected two pairs.");
                    Pt P(int row,int col)=>new(points[row][col],points[row][col+1]);
                    transform=Similarity.FromPairs(P(0,0),P(0,2)*Similarity.MmPerPoint,P(1,0),P(1,2)*Similarity.MmPerPoint);
                }
                var reference=PdfDrawing.Read(path,ToolInput.OptionalInt(input,"reference_page")??page,40000,ct);
                var actual=PdfDrawing.Read(receipt.File,page,40000,ct);
                comparison=DrawingDiff.Compare(reference,actual,transform,input.TryGetValue("tolerance_mm",out var t)?t.GetDouble():.3,ct);
            }
            var image = ViewImageStore.Register(await File.ReadAllBytesAsync(target, ct).ConfigureAwait(false), doc, channel);
            if (image == null) return ToolResult.Failure("image_size", "Rendered image exceeds 5 MB.");
            return Json.Serialize(new
            {
                page,
                metrics, comparison,
                stale_since_export=WritePlans.Version(doc)!=receipt.Revision,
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
