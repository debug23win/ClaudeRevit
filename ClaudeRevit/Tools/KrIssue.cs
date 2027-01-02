using System.IO;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

public sealed class KrIssue : IRevitTool
{
    public string Name=>"kr_issue";
    public bool RequiresTransaction=>false;
    public bool RequiresNoTurnGroup=>true;
    public bool RequiresConfirmation=>true;
    public string Description=>"Prepare a structural drawing package from explicit sheets. Check sheet layout, managed schedule refresh records and selected model categories. Preview returns findings. After approval, repeat with preview=false and plan_token to recheck and export combined PDF plus JSON manifest to a unique subfolder. Resolve findings first. Inspect pages via review_pdf.";
    public InputSchema InputSchema=>NativeToolUtil.Schema(new()
    {
        ["sheet_ids"]=NativeToolUtil.Array("integer","1..50 unique sheet IDs in issue order"),
        ["review_job_id"]=NativeToolUtil.Field("string","Latest successful start_design_review ID when reviewed."),
        ["output_folder"]=NativeToolUtil.Field("string","Absolute local parent folder"),
        ["expected_scale"]=NativeToolUtil.Field("integer","Optional plan and section scale"),
        ["required_fields"]=NativeToolUtil.Array("string","Required sheet or title block fields"),
        ["preview"]=NativeToolUtil.Field("boolean","Default true. No files during preview.")
    },"sheet_ids","output_folder");

    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=NativeToolUtil.Doc(app);
        var key=DocumentSessions.Key(doc);
        var preview=NativeToolUtil.Preview(input);
        if(doc.IsModifiable || ToolDispatcher.ForceSuppress || BenchmarkRunner.IsRunning || !DocumentSessions.Same(doc,app.ActiveUIDocument?.Document))
            throw new ToolInputException("Activate the intended project outside transactions and benchmarks.");
        if(!preview && WritePlans.Check(key,Name,input)==null)throw new ToolInputException("Run preview first.");
        var folder=ToolInput.RequiredString(input,"output_folder");
        if(!Path.IsPathFullyQualified(folder)||folder.StartsWith(@"\\")||folder.StartsWith("//"))
            throw new ToolInputException("Use an absolute local path.");
        var raw=ToolInput.RequiredArray(input,"sheet_ids");
        var ids=NativeToolUtil.Ids(raw,50);
        if(ids.Count!=raw.GetArrayLength())throw new ToolInputException("Duplicate sheet IDs.");
        var audit=new AuditDrawings();
        if(!ToolPolicy.IsEnabled(audit))throw new ToolInputException("Enable documentation tools.");
        var args=input.Where(p=>p.Key is "sheet_ids" or "expected_scale" or "required_fields").ToDictionary(p=>p.Key,p=>p.Value);
        args["limit"]=JsonSerializer.SerializeToElement(ids.Count);
        var report=JsonSerializer.Deserialize<JsonElement>(audit.Execute(args,app));
        var sheets=ids.Select(id=>(ViewSheet)doc.GetElement(id)).Select((s,i)=>new {page=i+1,id=s.Id.Value,number=s.SheetNumber,name=s.Name,uid=s.UniqueId}).ToArray();
        var scheduleUids=new HashSet<string>();
        var blockers=new List<string>();
        var review=DesignReview.Gate(key,ids,NativeToolUtil.Text(input,"review_job_id"),blockers);
        foreach(var id in ids)
        {
            ToolContext.ThrowIfCancelled();
            using var placements=new FilteredElementCollector(doc).OwnedByView(id).OfClass(typeof(ScheduleSheetInstance));
            foreach(ScheduleSheetInstance item in placements)
            {
                if(item.IsTitleblockRevisionSchedule)continue;
                if(doc.GetElement(item.ScheduleId) is not ViewSchedule s || s.Definition.GetFieldCount()==0)
                    blockers.Add($"Missing schedule or fields at {item.Id.Value}");
                else if(scheduleUids.Add(s.UniqueId)&&SteelRollup.CheckCurrent(doc,s) is {} problem)blockers.Add(problem);
            }
        }
        foreach(var (_,rec) in LiveSpds.All(doc))
            if(rec.ScheduleUniqueIds.Any(scheduleUids.Contains) && (rec.LastRefreshError!=null||rec.LastRefreshUtc==null))
                blockers.Add("Check managed schedule refresh: "+string.Join(",",rec.ScheduleUniqueIds.Where(scheduleUids.Contains)));
        if(report.GetProperty("count").GetInt32()!=0 || report.GetProperty("incomplete_checks").GetInt32()!=0)
            blockers.Add("Resolve drawing audit findings and repeat.");
        var counts=new Dictionary<string,int>();
        foreach(var category in new[]{BuiltInCategory.OST_StructuralColumns,BuiltInCategory.OST_StructuralFraming,
            BuiltInCategory.OST_StructuralFoundation,BuiltInCategory.OST_Rebar,BuiltInCategory.OST_Floors})
        {
            using var collector=new FilteredElementCollector(doc);
            counts[category.ToString()]=collector.OfCategory(category).WhereElementIsNotElementType().GetElementCount();
        }
        var manifest=new {project=doc.Title,utc=DateTime.UtcNow,sheets,host_instance_counts=counts,
            schedules=scheduleUids.Count,review,blockers,audit=report,visual_review_required=true,
            scope="Host document. Review schedule quantities, clashes, reinforcement, load calculations and printed pages separately."};
        if(blockers.Count!=0)return Json.Serialize(new {ok=false,error="Preflight blocked",manifest});
        if(preview)return Json.Serialize(new {preview,manifest});
        ToolContext.ThrowIfCancelled();
        var dest=Path.Combine(folder,"KR-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dest);
        using var options=new PDFExportOptions { Combine=true,FileName="KR",HideScopeBoxes=true,HideCropBoundaries=true };
        if(!doc.Export(dest,ids,options))throw new IOException("PDF export failed in "+dest);
        var receipt=ReviewPdf.Register(key,dest,"KR",ids.Count)??throw new IOException("Missing PDF after export in "+dest);
        File.WriteAllText(Path.Combine(dest,"manifest.json"),Json.Serialize(manifest));
        return Json.Serialize(new {preview,folder=dest,pdf_id=receipt,manifest,next="Inspect all pages with review_pdf before distributing."});
    }
}
