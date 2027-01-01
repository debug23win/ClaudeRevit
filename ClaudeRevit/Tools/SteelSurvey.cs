using System.IO;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;
namespace ClaudeRevit.Tools;

internal sealed class DetectSteelJoints:IRevitTool
{
    public string Name=>"detect_steel_joints";
    public string Description=>"Read-only canopy survey. Count column bases, caps and purlin supports, existing detailed joints and outstanding positions. Suggestions require review.";
    public bool RequiresTransaction=>false;
    public InputSchema InputSchema=>Schema(new(){
        ["member_ids"]=NativeToolUtil.Array("integer","Selected columns and framing including supports. Default all, max 5000."),
        ["purlin_ids"]=NativeToolUtil.Array("integer","Additional framing acting as purlins."),
        ["tolerance_mm"]=Field("number","Axis proximity for support candidates, default 250."),
        ["offset"]=Field("integer","Page offset, 200 candidates per call.")});
    private sealed record Candidate(string Kind,long[] MemberIds,string? End,double[] PointMm,long[] Existing);
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        double tol=(ToolInput.OptionalDouble(input,"tolerance_mm")??250)/Units.MmPerFoot;
        if(!double.IsFinite(tol)||tol<=0||tol>10)throw new ToolInputException("Choose positive tolerance up to 3048 mm.");
        var ids=input.TryGetValue("member_ids",out var raw)?Ids(raw,5000):new FilteredElementCollector(doc)
            .OfClass(typeof(FamilyInstance)).WherePasses(new ElementMulticategoryFilter(AnalyticalUtil.MemberCategories)).Take(5001).Select(e=>e.Id).ToList();
        if(ids.Count>5000)throw new ToolInputException("Select up to 5000 members.");
        var purlins=input.TryGetValue("purlin_ids",out var p)?p.EnumerateArray().Select(v=>v.GetInt64()).ToHashSet():new HashSet<long>();
        var members=ids.Select(id=>NativeToolUtil.Element(doc,id.Value) as FamilyInstance??throw new ToolInputException("Expected framing/column instance.")).ToArray();
        var axes=members.Select(e=>SteelPlacement.Axis(doc,e)).ToArray();
        var index=new SpatialIndex(axes.Select((curve,i)=>{
            var points=curve.Tessellate();
            return (new Bounds3(points.Min(v=>v.X),points.Min(v=>v.Y),points.Min(v=>v.Z),points.Max(v=>v.X),points.Max(v=>v.Y),points.Max(v=>v.Z)),i);
        }));
        var existing=new FilteredElementCollector(doc).OfClass(typeof(StructuralConnectionHandler)).Cast<StructuralConnectionHandler>()
            .Where(h=>h.IsDetailed()&&!h.GetFailed()).Select(h=>(joint:h,ids:h.GetConnectedElementIds().Select(id=>id.Value).ToHashSet()))
            .SelectMany(pair=>pair.ids.Select(id=>(id,pair.joint,pair.ids))).ToLookup(x=>x.id);
        var result=new List<Candidate>();
        for(int i=0;i<ids.Count;i++)
        {
            ToolContext.ReportProgress(i,ids.Count,"Узлы каркаса");
            long id=ids[i].Value;
            if(members[i].Category.BuiltInCategory==BuiltInCategory.OST_StructuralColumns)
            {
                foreach(string end in new[]{"bottom","top"})
                {
                    int at=SteelPlacement.End(doc,ids[i],end);
                    var point=axes[i].GetEndPoint(at);
                    var joints=existing[id].Where(j=>j.ids.Count==1&&j.joint.SingleElementEndIndex==at).Select(j=>j.joint.Id.Value).ToArray();
                    result.Add(new(end=="bottom"?"column_base":"column_cap",[id],end,Mm(point),joints));
                }
                continue;
            }
            if(!purlins.Contains(id)&&members[i].StructuralUsage!=StructuralInstanceUsage.Purlin)continue;
            var axis=axes[i];
            var extent=axis.Tessellate();
            var box=new Bounds3(extent.Min(v=>v.X)-tol,extent.Min(v=>v.Y)-tol,extent.Min(v=>v.Z)-tol,
                extent.Max(v=>v.X)+tol,extent.Max(v=>v.Y)+tol,extent.Max(v=>v.Z)+tol);
            foreach(int j in index.Find(box))
            {
                ToolContext.ThrowIfCancelled();
                if(i==j||members[j].Category.BuiltInCategory!=BuiltInCategory.OST_StructuralFraming||
                   purlins.Contains(ids[j].Value)||members[j].StructuralUsage==StructuralInstanceUsage.Purlin)continue;
                if(axis is not Line a||axes[j] is not Line b)continue;
                var u=a.Direction;var v=b.Direction;
                var d=b.GetEndPoint(0)-a.GetEndPoint(0);
                double uv=u.DotProduct(v);
                if(Math.Abs(uv)>.995)continue;
                var t=Math.Clamp((d.DotProduct(u)-uv*d.DotProduct(v))/(1-uv*uv),0,a.Length);
                var point=a.Evaluate(t/a.Length,true);
                if(b.Distance(point)>tol)continue;
                long support=ids[j].Value;
                var joints=existing[id].Where(joint=>joint.ids.Contains(support)).Select(joint=>joint.joint.Id.Value).ToArray();
                result.Add(new("purlin_support",[support,id],null,Mm(point),joints));
                if(result.Count>20000)throw new ToolInputException("Reduce frame scope.");
            }
        }
        var offset=Math.Max(0,ToolInput.OptionalInt(input,"offset")??0);
        return JsonSerializer.Serialize(new{total=result.Count,created=result.Count(r=>r.Existing.Length>0),remaining=result.Count(r=>r.Existing.Length==0),
            summary=result.GroupBy(r=>r.Kind).Select(g=>new{kind=g.Key,total=g.Count(),created=g.Count(r=>r.Existing.Length>0),remaining=g.Count(r=>r.Existing.Length==0)}),
            candidates=result.Skip(offset).Take(200),scope="Column single-member joints and straight purlin to framing axes. Existing does not imply approved. Verify member material and orientation."});
    }
}

internal sealed class SteelJointImages:IRevitTool
{
    public string Name=>"steel_joint_images";
    public string Description=>"Export four PNG views of a native connection to a new Pictures subfolder. Temporary fine-detail views are rolled back. Returns image IDs and paths.";
    public bool RequiresTransaction=>false;
    public bool RequiresNoTurnGroup=>true;
    public bool MutatesWithoutTransaction=>true;
    public bool RequiresConfirmation=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["connection_id"]=Field("integer","Detailed joint."),
        ["radius_mm"]=Field("number","Section box half size 100..10000 mm, default 800.")},"connection_id");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        var tool=new ExportImage();
        if(!ToolPolicy.IsEnabled(tool)||!ToolPolicy.IsEnabled(new Create3DView())||BenchmarkRunner.IsRunning||ToolDispatcher.ForceSuppress)
            throw new ToolInputException("Enable Views and Export outside benchmarks.");
        var h=SteelGeometry.Joint(doc,ToolInput.RequiredLong(input,"connection_id"));
        var center=h.GetOrigin();
        var radius=ToolInput.OptionalDouble(input,"radius_mm")??800;
        if(!double.IsFinite(radius)||radius is <100 or >10000)throw new ToolInputException("Invalid radius.");
        var d=new XYZ(1,1,1)*(radius/Units.MmPerFoot);
        var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),"ClaudeRevit",$"Steel-{h.Id}-{Guid.NewGuid():N}");
        var type=new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().First(t=>t.ViewFamily==ViewFamily.ThreeDimensional);
        var images=new List<JsonElement>();
        var views=new List<(long Id,string Name)>();
        Commit(doc,"Steel images",true,()=>{
            foreach(var (name,forward) in new[]{("front",XYZ.BasisY),("side",XYZ.BasisX),("top",-XYZ.BasisZ),("iso",new XYZ(1,1,-1).Normalize())})
            {
                var up=name=="top"?XYZ.BasisY:forward.CrossProduct(XYZ.BasisZ.CrossProduct(forward)).Normalize();
                var view=View3D.CreateIsometric(doc,type.Id);
                view.ViewTemplateId=ElementId.InvalidElementId;
                view.DetailLevel=ViewDetailLevel.Fine;
                view.SetSectionBox(new BoundingBoxXYZ{Min=center-d,Max=center+d});
                view.SetOrientation(new ViewOrientation3D(center-forward*(radius*5/Units.MmPerFoot),up,forward));
                views.Add((view.Id.Value,name));
            }
            return true;
        },()=>{
            foreach(var view in views)
            {
                ToolContext.ReportProgress(images.Count,4,"Изображения узла");
                var result=tool.Execute(new Dictionary<string,JsonElement>{
                    ["view_id"]=JsonSerializer.SerializeToElement(view.Id),
                    ["output_path"]=JsonSerializer.SerializeToElement(Path.Combine(folder,view.Name+".png"))},app);
                images.Add(JsonSerializer.Deserialize<JsonElement>(result));
            }
        });
        return JsonSerializer.Serialize(new{images,folder,temporary_views_removed=true});
    }
}
