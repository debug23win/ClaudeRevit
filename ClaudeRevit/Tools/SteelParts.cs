using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.DB.Steel;

namespace ClaudeRevit.Tools;

internal sealed record SteelPart(long Owner,string Key,BuiltInCategory Category,Solid Body)
{
    public Bounds3 Bounds(Transform transform)
    {
        using var box=Body.GetBoundingBox();
        var t=transform.Multiply(box.Transform);
        var points=(from x in new[]{box.Min.X,box.Max.X} from y in new[]{box.Min.Y,box.Max.Y}
            from z in new[]{box.Min.Z,box.Max.Z} select t.OfPoint(new XYZ(x,y,z))).ToArray();
        return new(points.Min(p=>p.X),points.Min(p=>p.Y),points.Min(p=>p.Z),
            points.Max(p=>p.X),points.Max(p=>p.Y),points.Max(p=>p.Z));
    }
}

internal sealed class SteelParts
{
    public readonly List<SteelPart> Parts=[];
    public readonly List<string> Problems=[];
    public string Source="fine";
    public bool Complete=>Parts.Count>0&&Problems.Count==0;
    public static SteelParts Read(Element e, View? view=null)
    {
        var result=new SteelParts();
        void Add(string key,BuiltInCategory category,Func<GeometryObject?> geometry)
        {
            try
            {
                int n=0;
                foreach(var body in SteelGeometry.Walk(geometry()))
                    result.Parts.Add(new(e.Id.Value,key+"#"+(++n),category,body));
                if(n==0)result.Problems.Add(key+": no solids");
            }
            catch(Exception ex) when(ex is not OperationCanceledException){result.Problems.Add(key+": "+ex.Message);}
        }
        if(e is StructuralConnectionHandler h)
        {
            result.Source="subelements";
            try
            {
                if(!h.IsDetailed()||h.GetFailed())result.Problems.Add("failed or generic connection");
                foreach(var sub in h.GetSubelements().Where(SteelGeometry.MaterialPart))
                {
                    ToolContext.ThrowIfCancelled();
                    Add(sub.UniqueId,sub.Category.BuiltInCategory,()=>sub.GetGeometryObject(view));
                }
            }
            catch(Exception ex) when(ex is not OperationCanceledException){result.Problems.Add(ex.Message);}
            if(result.Parts.Count>0)return result;
            result.Problems.Add("missing subelements, using parent geometry");
        }
        var cat=e.Category?.BuiltInCategory??BuiltInCategory.INVALID;
        if(cat is BuiltInCategory.OST_StructuralColumns or BuiltInCategory.OST_StructuralFraming)
        {
            try
            {
                if(SteelElementProperties.GetSteelElementProperties(e)==null)
                    result.Problems.Add("no fabrication metadata, verify cuts");
            }
            catch(Exception ex) when(ex is not OperationCanceledException){result.Problems.Add(ex.Message);}
        }
        result.Source=view==null?"fine":"view";
        Add(e.Id.Value.ToString(),cat,()=>e.get_Geometry(view==null?
            new Options{DetailLevel=ViewDetailLevel.Fine}:new Options{View=view}));
        return result;
    }
}
