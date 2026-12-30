using System.Text.Json;
using Autodesk.Revit.DB;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

public sealed partial class ProjectData
{
    private static string ReadFacts(Document host, ProjectIndex db,long revision,string kind,IndexQuery q,long? linkId,long? element)
    {
        if(kind is not ("parameters" or "types" or "geometry" or "relations" or "drawings" or "warnings" or "links"))
            throw new ToolInputException("Unknown dataset.");
        if(q.Source!="live" || q.LevelId.HasValue || q.TypeId.HasValue || q.Other.Length>0)
            throw new ToolInputException("Facts support live, category, element_id, link_id and search only.");
        if(kind is "links" or "warnings" && q.Category.Length!=0) throw new ToolInputException("Category filter unavailable for this dataset.");
        var doc=host;
        var transform=Transform.Identity;
        string scope="host";
        if(linkId is long id)
        {
            if(host.GetElement(new ElementId(id)) is not RevitLinkInstance link || link.GetLinkDocument() is not Document linked)
                throw new ToolInputException("Link missing or unloaded. No cached results returned.");
            doc=linked;transform=link.GetTotalTransform();
            using var version=Document.GetDocumentVersion(doc);
            scope=$"{link.UniqueId}:{link.VersionGuid}:{version.VersionGUID}:{version.NumberOfSaves}";
        }
        return db.Facts(kind,$"{DocumentSessions.Key(host)}:{revision}:{scope}:{element}:{q.Category}",Collect(doc,kind,q.Category,transform,element),element,q.Search,q.Offset,q.Limit,ToolContext.Current,q.Cursor);
    }
    private static IEnumerable<(long,string,string)> Collect(Document doc,string kind,string category,Transform tr,long? element)
    {
        static double[] Point(XYZ p)=>[p.X*304.8,p.Y*304.8,p.Z*304.8];
        static string Pack(object data)=>Json.Serialize(data);
        if(kind=="warnings")
        {
            foreach(var w in doc.GetWarnings())
            {
                ToolContext.ThrowIfCancelled();
                foreach(var id in w.GetFailingElements().Select(i=>i.Value).DefaultIfEmpty(-1))
                    yield return (id,w.GetDescriptionText(),Pack(new{code=w.GetFailureDefinitionId().Guid,severity=w.GetSeverity().ToString()}));
            }
            yield break;
        }
        using var collector=element.HasValue
            ? new FilteredElementCollector(doc,new[]{new ElementId(element.Value)})
            : new FilteredElementCollector(doc);
        if(kind=="types")collector.WhereElementIsElementType();
        else collector.WhereElementIsNotElementType();
        if(kind=="links")collector.OfClass(typeof(RevitLinkInstance));
        int count=0,total=collector.GetElementCount();
        foreach(Element e in collector)
        {
            ToolContext.ThrowIfCancelled();
            if((count++ & 127)==0)ToolContext.ReportProgress(count,total,"SQLite "+kind);
            if(category.Length>0 && category!=e.Category?.Name)continue;
            long id=e.Id.Value;
            if(kind=="parameters" || kind=="types")
            {
                if(kind=="types")yield return(id,e.Name??"",Pack(new{family=((ElementType)e).FamilyName,category=e.Category?.Name,uid=e.UniqueId}));
                foreach(Parameter p in e.Parameters)
                {
                    if(p.Definition==null)continue;
                    object? value=!p.HasValue?null:p.StorageType switch
                    {
                        StorageType.Double=>p.AsDouble(),StorageType.Integer=>p.AsInteger(),
                        StorageType.ElementId=>p.AsElementId().Value,StorageType.String=>p.AsString(),_=>null
                    };
                    yield return(id,p.Definition.Name,Pack(new {parameter_id=p.Id.Value,shared_guid=p.IsShared?(Guid?)p.GUID:null,
                        storage=p.StorageType.ToString(),internal_value=value,read_only=p.IsReadOnly}));
                }
            }
            if(kind=="geometry" && e.Category!=null && e.get_BoundingBox(null) is { } b)
            {
                var lo=b.Min;var hi=b.Max;
                var points=Enumerable.Range(0,8).Select(i=>Point(tr.OfPoint(b.Transform.OfPoint(new XYZ((i&1)==0?lo.X:hi.X,(i&2)==0?lo.Y:hi.Y,(i&4)==0?lo.Z:hi.Z))))).ToArray();
                yield return(id,e.Category.Name,Pack(new{uid=e.UniqueId,name=e.Name,level=e.LevelId.Value,type=e.GetTypeId().Value,
                    min_mm=Enumerable.Range(0,3).Select(i=>points.Min(p=>p[i])),max_mm=Enumerable.Range(0,3).Select(i=>points.Max(p=>p[i]))}));
            }
            if(kind=="relations")
            {
                foreach(var (key,target) in new[]{("type",e.GetTypeId()),("level",e.LevelId),("owner_view",e.OwnerViewId),
                    ("host",(e as FamilyInstance)?.Host?.Id),("parent",(e as FamilyInstance)?.SuperComponent?.Id),
                    ("placed_view",(e as Viewport)?.ViewId),("schedule",(e as ScheduleSheetInstance)?.ScheduleId)})
                    if(target!=null && target.Value>0)yield return(id,key,Pack(new{related_id=target.Value}));
            }
            if(kind=="drawings" && (e is View or Viewport or ScheduleSheetInstance or Dimension or TextNote or IndependentTag || e.Category?.CategoryType==CategoryType.Annotation))
            {
                yield return(id,e.Name??"",Pack(new{kind=e.GetType().Name,category=e.Category?.Name,owner=e.OwnerViewId.Value,
                    number=(e as ViewSheet)?.SheetNumber,template=(e as View)?.ViewTemplateId.Value,view=(e as Viewport)?.ViewId.Value}));
                if(e is ViewSchedule schedule)
                {
                    var def=schedule.Definition;
                    foreach(var field in def.GetFieldOrder())
                    {
                        var f=def.GetField(field);
                        yield return(id,f.ColumnHeading??"",Pack(new{kind="schedule_field",parameter=f.ParameterId.Value,hidden=f.IsHidden}));
                    }
                }
            }
            if(kind=="links" && e is RevitLinkInstance link)
            {
                var t=link.GetTotalTransform();
                yield return(id,link.Name,Pack(new{loaded=link.GetLinkDocument()!=null,uid=link.UniqueId,origin_mm=Point(t.Origin),
                    basis=new[]{t.BasisX,t.BasisY,t.BasisZ}.Select(v=>new[]{v.X,v.Y,v.Z})}));
            }
        }
    }
}
