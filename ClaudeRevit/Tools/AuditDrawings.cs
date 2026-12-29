using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

public sealed class AuditDrawings : IRevitTool
{
    public string Name => "audit_drawings";
    public bool RequiresTransaction => false;
    public string Description => "Audit native sheet layout, viewport and schedule extents, viewport labels, title block, empty sheets and overlapping tags. Findings include IDs. Also checks missing sheet fields, text collisions, orphan tags and dimension overrides. Use fix_drawing for reviewed layout/tag conflicts. Repeat after correction. Pages of sheets and findings, 0.5 mm paper tolerance.";
    public InputSchema InputSchema => NativeToolUtil.Schema(new()
    {
        ["sheet_ids"] = NativeToolUtil.Array("integer", "Optional explicit sheet IDs"),
        ["offset"] = NativeToolUtil.Field("integer", "Sheet offset"),
        ["limit"] = NativeToolUtil.Field("integer", "Sheets per call 1..50, default 10"),
        ["finding_offset"] = NativeToolUtil.Field("integer", "Finding offset within this sheet batch"),
        ["required_fields"]=NativeToolUtil.Array("string","Required text fields on sheet or title block. Localized names."),
        ["expected_scale"]=NativeToolUtil.Field("integer","Optional required scale for plans and sections"),
        ["tags"] = NativeToolUtil.Field("boolean", "Check tag extents in placed views (default true)")
    });
    public string Execute(IReadOnlyDictionary<string, JsonElement> input, UIApplication app)
    {
        var doc = NativeToolUtil.Doc(app);
        int offset = Math.Max(0, ToolInput.OptionalInt(input, "offset") ?? 0), limit = Math.Clamp(ToolInput.OptionalInt(input, "limit") ?? 10, 1, 50);
        int skip = Math.Clamp(ToolInput.OptionalInt(input, "finding_offset") ?? 0, 0, int.MaxValue - 101);
        var ids = input.ContainsKey("sheet_ids") ? NativeToolUtil.Ids(ToolInput.RequiredArray(input, "sheet_ids"), 5000).ToHashSet() : null;
        bool tags = !input.ContainsKey("tags") || ToolInput.Flag(input, "tags");
        var all = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
            .Where(s => !s.IsPlaceholder && (ids == null || ids.Contains(s.Id))).OrderBy(s => s.Id.Value).ToList();
        if (ids != null && ids.Count != all.Count) throw new ToolInputException("Missing, invalid or placeholder sheet ID.");
        var page = all.Skip(offset).Take(limit).ToList();
        var findings = new List<object>(); int count = 0, missed = 0, processed = 0;
        const double tol = .5 / 304.8;
        foreach (var sh in page)
        {
            ToolContext.ReportProgress(++processed, page.Count, "Листы");
            void Flag(string code, long id, long? other = null, bool incomplete = false)
            {
                if ((count & 1023) == 0) ToolContext.ThrowIfCancelled();
                if (incomplete) missed++;
                if (count++ >= skip && findings.Count < 100)
                    findings.Add(new { rule = code, sheet_id = sh.Id.Value, sheet = sh.SheetNumber, id, other, incomplete });
            }
            try
            {
                var blocks = new FilteredElementCollector(doc).OwnedByView(sh.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType().ToList();
                if(input.TryGetValue("required_fields",out var fields))
                foreach(var field in fields.EnumerateArray())
                {
                    var name=field.GetString()!;
                    var values=blocks.Prepend(sh).SelectMany(x=>x.GetParameters(name));
                    if(!values.Any(p=>p.HasValue&&!string.IsNullOrWhiteSpace(p.AsString()??p.AsValueString())))
                        Flag("missing_field:"+name,sh.Id.Value);
                }
                var box = blocks.Count == 1 ? blocks[0].get_BoundingBox(sh) : null;
                var paper = box == null ? default : new PaperBox(box.Min.X, box.Min.Y, box.Max.X, box.Max.Y);
                if (!paper.Valid) Flag("check_titleblock_or_bounds", sh.Id.Value, null, true);
                var placed = new List<(long Id, PaperBox Box)>();
                void Check(long id, PaperBox rect)
                {
                    if (!rect.Valid) { Flag("unknown_extents", id, null, true); return; }
                    if (paper.Valid && rect.Outside(paper, tol)) Flag("outside_titleblock", id);
                    foreach (var other in placed)
                        if (other.Id != id && rect.Overlaps(other.Box, tol)) Flag("possible_overlap", id, other.Id);
                    placed.Add((id, rect));
                }
                foreach (var id in sh.GetAllViewports())
                {
                    ToolContext.ThrowIfCancelled();
                    var vp = (Viewport)doc.GetElement(id);
                    using var outline = vp.GetBoxOutline();
                    Check(id.Value, new(outline.MinimumPoint.X, outline.MinimumPoint.Y, outline.MaximumPoint.X, outline.MaximumPoint.Y));
                    using var label = vp.GetLabelOutline();
                    if (label != null && !label.IsEmpty) Check(id.Value, new(label.MinimumPoint.X, label.MinimumPoint.Y, label.MaximumPoint.X, label.MaximumPoint.Y));
                    if(doc.GetElement(vp.ViewId) is not View view){Flag("missing_view",id.Value,null,true);continue;}
                    if(view is ViewPlan or ViewSection && ToolInput.OptionalInt(input,"expected_scale") is int scale && view.Scale!=scale)
                        Flag("scale_mismatch",view.Id.Value);
                    if(tags && view is ViewPlan or ViewSection or ViewDrafting)
                    {
                        try
                        {
                            var text=new List<TagLayout.Box>();
                            using var annotations = new FilteredElementCollector(doc,view.Id).WhereElementIsNotElementType()
                                .WherePasses(new ElementMulticlassFilter(new[]{typeof(IndependentTag),typeof(Dimension),typeof(TextNote)}));
                            foreach(var e in annotations)
                            {
                                if(e is IndependentTag tag && tag.IsOrphaned)Flag("orphan_tag",e.Id.Value);
                                if(e is Dimension dim && (dim.NumberOfSegments==0?!string.IsNullOrWhiteSpace(dim.ValueOverride):
                                    dim.Segments.Cast<DimensionSegment>().Any(d=>!string.IsNullOrWhiteSpace(d.ValueOverride))))
                                    Flag("review_dimension_override",e.Id.Value);
                                if(e is TextNote note && view is ViewPlan && note.get_BoundingBox(view) is {} rect)
                                    text.Add(new(e.Id,rect.Min.X,rect.Min.Y,rect.Max.X,rect.Max.Y));
                            }
                            if(text.Count>1500)Flag("text_check_limit",view.Id.Value,null,true);
                            else foreach(var pair in TagLayout.Pairs(text,0))Flag("possible_text_overlap",pair.A.Id.Value,pair.B.Id.Value);
                        }
                        catch(Exception ex) when(ex is not OperationCanceledException){Flag("annotation_check_unavailable",view.Id.Value,null,true);}
                    }
                    if (tags)
                    {
                        try
                        {
                            var boxes = TagLayout.Boxes(doc, view);
                            if (boxes.Count > 1500) Flag("tag_check_limit", view.Id.Value, null, true);
                            else foreach (var pair in TagLayout.Pairs(boxes, 0)) Flag("tag_overlap", pair.A.Id.Value, pair.B.Id.Value);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException) { Flag("tag_check_unavailable", view.Id.Value, null, true); }
                    }
                }
                foreach (var s in new FilteredElementCollector(doc).OwnedByView(sh.Id).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>())
                {
                    if (s.IsTitleblockRevisionSchedule) continue;
                    var b = s.get_BoundingBox(sh);
                    if (b == null) Flag("unknown_extents", s.Id.Value, null, true);
                    else Check(s.Id.Value, new(b.Min.X, b.Min.Y, b.Max.X, b.Max.Y));
                }
                if (placed.Count == 0) Flag("no_views_or_schedules", sh.Id.Value);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Flag("sheet_check_unavailable", sh.Id.Value, null, true); }
        }
        return Json.Serialize(new
        {
            sheets = page.Count,
            total_sheets = all.Count,
            tags_checked = tags,
            findings,
            count,
            incomplete_checks = missed,
            next_offset = offset + page.Count < all.Count ? (int?)(offset + page.Count) : null,
            next_finding_offset = skip + findings.Count < count ? (int?)(skip + findings.Count) : null
        });
    }
}
