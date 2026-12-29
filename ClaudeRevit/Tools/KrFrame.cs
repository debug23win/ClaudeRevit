using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

public sealed class KrFrame : IRevitTool
{
    public string Name=>"kr_frame";
    public string Description=>"Build one storey of orthogonal structural columns and beams between adjacent nodes at the upper level. Internal project XY in mm. Requires explicit family types and levels, no design sizing. Preview, review warnings and coordinates with engineer, then apply matching plan_token.";
    public bool RequiresTransaction=>false;
    public bool RequiresConfirmation=>true;
    public bool RequiresNoTurnGroup=>true;
    public bool MutatesWithoutTransaction=>true;
    public InputSchema InputSchema=>NativeToolUtil.Schema(new()
    {
        ["x_mm"]=NativeToolUtil.Array("number","Increasing X coordinates, 2..20, max 100 nodes"),
        ["y_mm"]=NativeToolUtil.Array("number","Increasing Y coordinates, 2..20"),
        ["base_level_id"]=NativeToolUtil.Field("integer","Lower level"),
        ["top_level_id"]=NativeToolUtil.Field("integer","Upper level"),
        ["column_type_id"]=NativeToolUtil.Field("integer","Loaded structural column symbol"),
        ["beam_type_id"]=NativeToolUtil.Field("integer","Loaded framing symbol"),
        ["preview"]=NativeToolUtil.Field("boolean","Default true")
    },"x_mm","y_mm","base_level_id","top_level_id","column_type_id","beam_type_id");

    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=NativeToolUtil.Doc(app);
        bool preview=NativeToolUtil.Preview(input);
        if(!preview && WritePlans.Check(DocumentSessions.Key(doc),Name,input)==null)throw new ToolInputException("Preview required.");
        double[] Axis(string key)=>ToolInput.RequiredArray(input,key).EnumerateArray().Select(v=>v.GetDouble()).ToArray();
        var plan=FramePlan.Create(Axis("x_mm"),Axis("y_mm"));
        T Get<T>(string key) where T:Element=>NativeToolUtil.Element(doc,ToolInput.RequiredLong(input,key)) as T??throw new ToolInputException("Invalid "+key);
        var bottom=Get<Level>("base_level_id");
        var top=Get<Level>("top_level_id");
        var column=Get<FamilySymbol>("column_type_id");
        var beam=Get<FamilySymbol>("beam_type_id");
        if(top.ProjectElevation<=bottom.ProjectElevation || column.Category.Id.Value!=(long)BuiltInCategory.OST_StructuralColumns ||
            beam.Category.Id.Value!=(long)BuiltInCategory.OST_StructuralFraming)throw new ToolInputException("Invalid level order or symbol category.");
        var nodes=(from y in plan.Y from x in plan.X select new XYZ(x/304.8,y/304.8,top.ProjectElevation)).ToArray();
        // Reject existing members in the requested volume, including partial overlaps.
        const double eps=1/304.8;
        using var extent=new Outline(new XYZ(nodes[0].X-eps,nodes[0].Y-eps,bottom.ProjectElevation+eps),nodes[^1]+XYZ.BasisZ*eps+new XYZ(eps,eps,0));
        using var filter=new ElementMulticategoryFilter(new[]{BuiltInCategory.OST_StructuralColumns,BuiltInCategory.OST_StructuralFraming});
        using var collector=new FilteredElementCollector(doc);
        if(collector.WherePasses(filter).WhereElementIsNotElementType().WherePasses(new BoundingBoxIntersectsFilter(extent)).FirstElementId()!=ElementId.InvalidElementId)
            throw new ToolInputException("Existing structural members in frame volume. Review intersections and model separately.");
        var columns=new List<long>();var beams=new List<long>();
        var (_,warnings)=NativeToolUtil.Commit(doc,"КР · Каркас",preview,()=>
        {
            bool activate=!column.IsActive||!beam.IsActive;
            if(!column.IsActive)column.Activate();
            if(!beam.IsActive)beam.Activate();
            if(activate)doc.Regenerate();
            foreach(var n in nodes)
            {
                ToolContext.ThrowIfCancelled();
                var c=doc.Create.NewFamilyInstance(new XYZ(n.X,n.Y,bottom.ProjectElevation),column,bottom,StructuralType.Column);
                c.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_PARAM).Set(top.Id);
                c.get_Parameter(BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM).Set(0d);
                c.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM).Set(0d);
                columns.Add(c.Id.Value);
            }
            foreach(var (a,b) in plan.Spans)
            {
                ToolContext.ThrowIfCancelled();
                using var line=Line.CreateBound(nodes[a],nodes[b]);
                beams.Add(doc.Create.NewFamilyInstance(line,beam,top,StructuralType.Beam).Id.Value);
            }
            return true;
        },()=>
        {
            for(int i=0;i<columns.Count;i++)
            {
                var c=NativeToolUtil.Element(doc,columns[i]);
                if(c.GetTypeId()!=column.Id || c.Location is not LocationPoint p ||
                    Math.Abs(p.Point.X-nodes[i].X)>eps || Math.Abs(p.Point.Y-nodes[i].Y)>eps ||
                    c.get_Parameter(BuiltInParameter.FAMILY_BASE_LEVEL_PARAM).AsElementId()!=bottom.Id ||
                    c.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_PARAM).AsElementId()!=top.Id ||
                    Math.Abs(c.get_Parameter(BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM).AsDouble())>eps ||
                    Math.Abs(c.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM).AsDouble())>eps)
                    throw new ToolInputException("Column verification failed.");
            }
            for(int i=0;i<beams.Count;i++)
            {
                var e=NativeToolUtil.Element(doc,beams[i]);
                var (a,b)=plan.Spans[i];
                if(e.GetTypeId()!=beam.Id || e.Location is not LocationCurve line ||
                    line.Curve.GetEndPoint(0).DistanceTo(nodes[a])>eps || line.Curve.GetEndPoint(1).DistanceTo(nodes[b])>eps)
                    throw new ToolInputException("Beam axis verification failed.");
            }
        });
        return Json.Serialize(new {preview,columns=columns.Count,beams=beams.Count,column_ids=preview?null:columns,
            beam_ids=preview?null:beams,height_mm=(top.ProjectElevation-bottom.ProjectElevation)*304.8,warnings,
            next="Check joints, offsets, collisions and loading separately. No structural analysis performed."});
    }
}
