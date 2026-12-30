using System.Text.Json;
using System.IO;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

public sealed class FixDrawing:IRevitTool
{
    public string Name=>"fix_drawing";
    public string Description=>"Repair one finding or use rule=auto to repair up to 6 sheet conflicts, with before/after PDF checks and rollback. Move its viewport/schedule into free paper space or separate overlapping plan tags. Re-audits before and after, rolls back if the target remains or new issues arise. Preview first, then confirm intended layout with user and apply same input plus plan_token and preview=false.";
    public bool RequiresTransaction=>false;
    public bool MutatesWithoutTransaction=>true;
    public bool RequiresConfirmation=>true;
    public bool RequiresNoTurnGroup=>true;
    public InputSchema InputSchema=>NativeToolUtil.Schema(new()
    {
        ["sheet_id"]=NativeToolUtil.Field("integer","Sheet from finding"),
        ["id"]=NativeToolUtil.Field("integer","Element to move"),
        ["other"]=NativeToolUtil.Field("integer","Other ID in an overlapping pair"),
        ["rule"]=NativeToolUtil.Field("string","auto, possible_overlap, outside_titleblock or tag_overlap"),
        ["preview"]=NativeToolUtil.Field("boolean","Default true. Apply requires plan_token.")
    },"sheet_id","rule");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=NativeToolUtil.Doc(app);
        bool preview=NativeToolUtil.Preview(input);
        if(!preview && WritePlans.Check(DocumentSessions.Key(doc),Name,input)==null) throw new ToolInputException("Preview and supply a valid plan_token.");
        if(ToolInput.RequiredString(input,"rule")=="auto")return Auto(doc,input,app,preview);
        return Move(doc,input,app,preview);
    }

    private static string Move(Document doc,IReadOnlyDictionary<string,JsonElement> input,UIApplication app,bool preview)
    {
        long sheetId=ToolInput.RequiredLong(input,"sheet_id"),id=ToolInput.RequiredLong(input,"id");
        var sheet=NativeToolUtil.Element(doc,sheetId) as ViewSheet??throw new ToolInputException("Expected sheet.");
        var rule=ToolInput.RequiredString(input,"rule");
        if(rule is not ("possible_overlap" or "outside_titleblock" or "tag_overlap"))throw new ToolInputException("Not a supported repair.");
        long other=rule=="outside_titleblock"?-1:ToolInput.RequiredLong(input,"other");
        static string Key(string kind,long a,long b)=>$"{kind}:{Math.Min(a,b)}:{Math.Max(a,b)}";
        HashSet<string> Audit()
        {
            var args=new Dictionary<string,JsonElement>{{"sheet_ids",JsonSerializer.SerializeToElement(new[]{sheetId})}};
            using var report=JsonDocument.Parse(new AuditDrawings().Execute(args,app));
            var root=report.RootElement;
            if(root.GetProperty("incomplete_checks").GetInt32()!=0 || root.GetProperty("count").GetInt32()>100)
                throw new ToolInputException("Sheet coverage incomplete or more than 100 findings. Review manually.");
            return root.GetProperty("findings").EnumerateArray().Select(f=>Key(f.GetProperty("rule").GetString()!,f.GetProperty("id").GetInt64(),
                f.GetProperty("other").ValueKind==JsonValueKind.Number?f.GetProperty("other").GetInt64():-1)).ToHashSet();
        }
        string target=Key(rule,id,other);
        var before=Audit();
        if(!before.Contains(target))throw new ToolInputException("Finding is no longer present.");
        var element=NativeToolUtil.Element(doc,id);
        if(element.Pinned || element.GroupId!=ElementId.InvalidElementId)throw new ToolInputException("Pinned or grouped element. Manual review required.");
        XYZ delta;
        if(rule=="tag_overlap")
        {
            if(doc.GetElement(element.OwnerViewId) is not ViewPlan view || !sheet.GetAllPlacedViews().Contains(view.Id))
                throw new ToolInputException("Only plan tags on the chosen sheet can be repositioned automatically.");
            var boxes=TagLayout.Boxes(doc,view);
            double unit=view.Scale/304.8;
            var d=TagLayout.FreeSpot(boxes.Single(b=>b.Id.Value==id),boxes,unit,unit*2,15)??throw new ToolInputException("No free tag location.");
            delta=new XYZ(d.Dx,d.Dy,0);
        }
        else
        {
            if(element is not (Viewport or ScheduleSheetInstance))throw new ToolInputException("Only viewport or schedule placement allowed.");
            var title=new FilteredElementCollector(doc).OwnedByView(sheet.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType().Single();
            static PaperBox Rect(XYZ a,XYZ b)=>new(a.X,a.Y,b.X,b.Y);
            var bounds=title.get_BoundingBox(sheet);
            var own=new List<PaperBox>();var occupied=new List<PaperBox>();
            void Add(Element e,PaperBox rect)=>(e.Id.Value==id?own:occupied).Add(rect);
            foreach(var vid in sheet.GetAllViewports())
            {
                var vp=(Viewport)doc.GetElement(vid);
                using var box=vp.GetBoxOutline();using var label=vp.GetLabelOutline();
                Add(vp,Rect(box.MinimumPoint,box.MaximumPoint));
                if(label!=null&&!label.IsEmpty)Add(vp,Rect(label.MinimumPoint,label.MaximumPoint));
            }
            foreach(var e in new FilteredElementCollector(doc).OwnedByView(sheet.Id).WhereElementIsNotElementType())
                if(e is ScheduleSheetInstance or TextNote or Dimension && e.get_BoundingBox(sheet) is {} b)Add(e,Rect(b.Min,b.Max));
            var shift=SheetPacking.Nearest(Rect(bounds.Min,bounds.Max),own,occupied,3/304.8,5/304.8,50)
                ??throw new ToolInputException("No nearby free location. Review manually.");
            delta=new XYZ(shift.X,shift.Y,0);
        }
        HashSet<string>? after=null;
        var (_,warnings)=NativeToolUtil.Commit(doc,"Claude: "+rule,preview,()=>
        {
            if(element is IndependentTag t)t.TagHeadPosition+=delta;
            else if(element is SpatialElementTag s)s.TagHeadPosition+=delta;
            else if(element is Viewport vp)vp.SetBoxCenter(vp.GetBoxCenter()+delta);
            else if(element is ScheduleSheetInstance schedule)schedule.Point+=delta;
            else throw new ToolInputException("Unsupported target.");
            return true;
        },()=>
        {
            if(rule=="tag_overlap" && !TagLayout.Boxes(doc,(ViewPlan)doc.GetElement(element.OwnerViewId)).Any(b=>b.Id.Value==id))
                throw new ToolInputException("Tag missing after move. Rolled back.");
            after=Audit();
            if(after.Contains(target)||after.Except(before).Any())throw new ToolInputException("Repair failed verification or introduced another finding. Rolled back.");
        });
        return Json.Serialize(new{preview,rule,sheet_id=sheetId,id,delta_mm=NativeToolUtil.Mm(delta),resolved=before.Except(after!).ToArray(),remaining=after!.Count,warnings});
    }

    private static string Auto(Document doc,IReadOnlyDictionary<string,JsonElement> input,UIApplication app,bool preview)
    {
        if(!ToolPolicy.IsEnabled(new ReviewPdf()) || ToolDispatcher.ForceSuppress || BenchmarkRunner.IsRunning ||
            !DocumentSessions.Same(doc,app.ActiveUIDocument?.Document))
            throw new ToolInputException("Activate the intended document with Export enabled outside benchmarks.");
        long id=ToolInput.RequiredLong(input,"sheet_id");
        var sheet=NativeToolUtil.Element(doc,id) as ViewSheet??throw new ToolInputException("Expected sheet.");
        var args=new Dictionary<string,JsonElement>{{"sheet_ids",JsonSerializer.SerializeToElement(new[]{id})}};
        JsonElement Read()
        {
            var report=JsonSerializer.Deserialize<JsonElement>(new AuditDrawings().Execute(args,app));
            if(report.GetProperty("incomplete_checks").GetInt32()!=0 || report.GetProperty("count").GetInt32()>100)
                throw new ToolInputException("Incomplete sheet audit.");
            return report;
        }
        var temp=Directory.CreateTempSubdirectory("ClaudeRevit-sheet-");
        JsonElement Print(string name)
        {
            ToolContext.ThrowIfCancelled();
            using var opts=new PDFExportOptions {Combine=true,FileName=name,HideScopeBoxes=true,HideCropBoundaries=true};
            if(!doc.Export(temp.FullName,new List<ElementId>{sheet.Id},opts))throw new IOException("Sheet export failed.");
            return ReviewPdf.RenderAsync(Path.Combine(temp.FullName,name+".pdf"),1,Path.Combine(temp.FullName,name+".png"),
                ToolContext.Current).GetAwaiter().GetResult();
        }
        try
        {
            var current=Read();
            ToolContext.ReportProgress(0,8,"PDF");
            var before=Print("before");
            var moves=new List<JsonElement>();
            using var group=new TransactionGroup(doc,"Claude: sheet review");
            if(group.Start()!=TransactionStatus.Started)throw new InvalidOperationException("Cannot start review.");
            while(moves.Count<6)
            {
                ToolContext.ReportProgress(moves.Count+1,8,"Layout");
                var target=current.GetProperty("findings").EnumerateArray().FirstOrDefault(f=>
                    f.GetProperty("rule").GetString() is "outside_titleblock" or "possible_overlap" or "tag_overlap");
                if(target.ValueKind==JsonValueKind.Undefined)break;
                var fields=target.EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value);
                moves.Add(JsonSerializer.Deserialize<JsonElement>(Move(doc,fields,app,false)));
                current=Read();
            }
            if(moves.Count==0)throw new ToolInputException("No supported conflicts. Inspect markings, text and print manually.");
            ToolContext.ReportProgress(7,8,"PDF");
            var after=Print("after");
            if(!SheetPrint.Accept(before,after))throw new ToolInputException("Blank, new clipping or suspicious change in ink coverage. Rolled back.");
            ToolContext.ThrowIfCancelled();
            var png=Path.Combine(temp.FullName,"after.png");
            string? image=new FileInfo(png).Length<=ViewImageStore.MaxBytes
                ? ViewImageStore.Register(File.ReadAllBytes(png),DocumentSessions.Key(doc),McpSession.Executing?.ChannelId) : null;
            var result=Json.Serialize(new{preview,before,after,moves,remaining=current.GetProperty("count"),
                image_id=image,mime_type="image/png",untrusted=true,visual_review_required=true});
            if(preview){ if(group.RollBack()!=TransactionStatus.RolledBack)throw new InvalidOperationException("Preview rollback failed."); }
            else if(group.Assimilate()!=TransactionStatus.Committed)throw new InvalidOperationException("Layout was not committed.");
            return result;
        }
        finally
        {
            try {temp.Delete(true);}catch(Exception ex){Log.Error("Sheet review cleanup",ex);}
        }
    }
}
