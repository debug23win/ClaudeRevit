using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;

namespace ClaudeRevit.Tools;

internal sealed class DrawingCheckpoint : IRevitTool
{
    public string Name=>"project_checkpoint";
    public string Description=>"Create or compare a named session checkpoint. Inspect changed placements, category counts, dimensions, tags, schedule membership and sheet audit. Use verify to re-read explicit IDs. No automatic undo.";
    public bool RequiresTransaction=>false;
    public InputSchema InputSchema=>Schema(new(){
        ["action"]=Field("string","create, compare, verify or list"),
        ["name"]=Field("string","New/previous checkpoint name."),
        ["sheet_ids"]=NativeToolUtil.Array("integer","1..30 sheets for create."),
        ["element_ids"]=NativeToolUtil.Array("integer","Explicit model IDs to track or verify, up to 2000."),
        ["offset"]=Field("integer","Result offset, page size 100.")},"action");
    private sealed record Entry(string Doc,string Name,string File,long Version,DateTime Utc,long[] Sheets,long[] Watch);
    private static readonly List<Entry> Entries=new();
    internal static object ListFor(string key)=>Entries.Where(e=>e.Doc==key).Select(e=>new{e.Name,e.Utc,e.Version}).ToArray();
    internal static void Close(string key)
    {
        foreach(var e in Entries.Where(e=>e.Doc==key).ToArray())Remove(e);
    }
    private static void Remove(Entry e)
    {
        Entries.Remove(e);
        try{File.Delete(e.File);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    internal static object Read(Element? e)
    {
        if(e==null)return new{missing=true};
        var b=e.get_BoundingBox(null);
        var f=e as FamilyInstance;
        var t=f?.GetTransform();
        var c=(e.Location as LocationCurve)?.Curve;
        return new{e.UniqueId,e.VersionGuid,type=e.GetTypeId().Value,host=f?.Host?.Id.Value,f?.Mirrored,
            origin=t==null?null:Mm(t.Origin),x=t==null?null:Vector(t.BasisX),y=t==null?null:Vector(t.BasisY),
            axis=c?.IsBound==true?new[]{Mm(c.GetEndPoint(0)),Mm(c.GetEndPoint(1))}:null,
            materials=e.GetMaterialIds(false).Select(m=>m.Value).Order().ToArray(),
            min=b==null?null:Mm(b.Min),max=b==null?null:Mm(b.Max)};
    }
    private static Dictionary<string,string> Capture(Document doc,long[] sheets,long[] watch)
    {
        var facts=new Dictionary<string,string>();
        int size=0;
        void Add(string key,object value)
        {
            var json=JsonSerializer.Serialize(value);
            size+=key.Length+json.Length;
            if(size>4000000||facts.Count>=50000)throw new ToolInputException("Checkpoint too large. Split the sheet set.");
            facts[key]=json;
        }
        foreach(var id in watch){ToolContext.ThrowIfCancelled();Add($"element/{id}",Read(doc.GetElement(new ElementId(id))));}
        var views=new HashSet<ElementId>();
        foreach(long sid in sheets)
        {
            if(doc.GetElement(new ElementId(sid)) is not ViewSheet s){Add($"sheet/{sid}","missing");continue;}
            Add($"sheet/{sid}",new{s.SheetNumber,s.Name,s.VersionGuid});
            foreach(var pid in s.GetAllViewports())
            {
                var p=(Viewport)doc.GetElement(pid);
                var box=p.GetBoxOutline();
                views.Add(p.ViewId);
                Add($"viewport/{sid}/{pid.Value}",new{view=p.ViewId.Value,min=Mm(box.MinimumPoint),max=Mm(box.MaximumPoint)});
            }
            foreach(ScheduleSheetInstance instance in new FilteredElementCollector(doc,s.Id).OfClass(typeof(ScheduleSheetInstance)))
            {
                if(instance.IsTitleblockRevisionSchedule)continue;
                views.Add(instance.ScheduleId);
                Add($"schedule/{sid}/{instance.Id.Value}",new{id=instance.ScheduleId.Value,at=Mm(instance.Point)});
            }
        }
        var watched=watch.ToHashSet();
        int count=0;
        foreach(var vid in views)
        {
            ToolContext.ReportProgress(++count,views.Count,"Проверка видов");
            var cats=new Dictionary<long,int>();
            var view=(View)doc.GetElement(vid);
            Add($"view/{vid.Value}",new{view.Name,view.Scale,view.VersionGuid});
            foreach(var e in new FilteredElementCollector(doc,vid).WhereElementIsNotElementType())
            {
                ToolContext.ThrowIfCancelled();
                var id=e.Id.Value;
                long cat=e.Category?.Id.Value??0;
                cats[cat]=cats.GetValueOrDefault(cat)+1;
                var key=$"visible/{vid.Value}/{id}";
                if(e is IndependentTag tag)Add(key,new{tag.IsOrphaned,refs=tag.GetTaggedLocalElementIds().Select(i=>i.Value).Order().ToArray()});
                else if(e is Dimension d)Add(key,d.References.Cast<Reference>().Select(r=>r.ConvertToStableRepresentation(doc)).ToArray());
                else if(view is ViewSchedule||watched.Contains(id))Add(key,cat);
            }
            foreach(var pair in cats)Add($"category/{vid.Value}/{pair.Key}",pair.Value);
        }
        return facts;
    }
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        var key=DocKey.For(doc);
        var action=ToolInput.RequiredString(input,"action");
        int offset=Math.Max(0,ToolInput.OptionalInt(input,"offset")??0);
        if(action=="list")return JsonSerializer.Serialize(ListFor(key));
        var watch=input.TryGetValue("element_ids",out var a)?Ids(a,2000).Select(i=>i.Value).ToArray():System.Array.Empty<long>();
        if(action=="verify")
        {
            if(watch.Length==0)throw new ToolInputException("Supply element_ids.");
            return JsonSerializer.Serialize(new{total=watch.Length,rows=watch.Skip(offset).Take(100).Select(id=>new{id,actual=Read(doc.GetElement(new ElementId(id)))})});
        }
        var name=ToolInput.RequiredString(input,"name");
        var old=Entries.FirstOrDefault(e=>e.Doc==key&&e.Name==name);
        if(action=="compare"&&old==null)throw new ToolInputException("No such checkpoint in this session.");
        if(action is not ("create" or "compare")||action=="create"&&old!=null||name.Length>100)throw new ToolInputException("Use create with a new short name, or compare.");
        var sheets=old?.Sheets??Ids(ToolInput.RequiredArray(input,"sheet_ids"),30).Select(i=>i.Value).ToArray();
        var facts=Capture(doc,sheets,old?.Watch??watch);
        var live=sheets.Where(id=>doc.GetElement(new ElementId(id)) is ViewSheet).ToArray();
        if(live.Length!=sheets.Length&&old==null)throw new ToolInputException("Invalid sheet IDs.");
        if(live.Length>0)
        {
            var audit=new AuditDrawings().Execute(new Dictionary<string,JsonElement>{{"sheet_ids",JsonSerializer.SerializeToElement(live)},{"limit",JsonSerializer.SerializeToElement(30)}},app);
            facts["audit"]=audit;
        }
        var version=WritePlans.Version(key);
        if(old==null)
        {
            var file=Path.GetTempFileName();
            try
            {
                using var stream=new GZipStream(File.Create(file),CompressionLevel.Fastest);
                JsonSerializer.Serialize(stream,facts);
            }
            catch{File.Delete(file);throw;}
            if(Entries.Count>=24)Remove(Entries[0]);
            Entries.Add(new(key,name,file,version,DateTime.UtcNow,sheets,watch));
            return JsonSerializer.Serialize(new{name,version,facts=facts.Count,audit=facts["audit"]});
        }
        using var reader=new GZipStream(File.OpenRead(old.File),CompressionMode.Decompress);
        var before=JsonSerializer.Deserialize<Dictionary<string,string>>(reader)!;
        var changed=facts.Keys.Union(before.Keys).Where(k=>facts.GetValueOrDefault(k)!=before.GetValueOrDefault(k)).Order().ToArray();
        return JsonSerializer.Serialize(new{name,baseline=old.Version,version,total=changed.Length,
            changes=changed.Skip(offset).Take(100).Select(k=>new{key=k,before=before.GetValueOrDefault(k),after=facts.GetValueOrDefault(k)}),
            suggestion=changed.Any(k=>k.StartsWith("category/"))?"Inspect changed categories in affected views. Preview isolate_fabrication_details for confirmed fabrication IDs and re-audit.":null});
    }
}
