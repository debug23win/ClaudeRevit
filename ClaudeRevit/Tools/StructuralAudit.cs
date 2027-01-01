using Autodesk.Revit.DB.Structure;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;

namespace ClaudeRevit.Tools;

internal sealed class StructuralAudit : IRevitTool
{
    public string Name=>"audit_structural_connectivity";
    public string Description=>"Check bearing, structural interfaces and analytical associations. Trace potential gravity paths via next_support to foundations in supplied scope. Optional colored issue view. Never certifies capacity.";
    public bool RequiresTransaction=>false;
    public bool MutatesWithoutTransaction=>true;
    public bool RequiresNoTurnGroup=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["element_ids"]=NativeToolUtil.Array("integer","Include supports and finishes, up to 5000."),
        ["finish_ids"]=NativeToolUtil.Array("integer","Additional non-bearing elements."),
        ["probe_mm"]=Field("number","Vertical probe depth 0.1..5 mm, default 1."),
        ["create_view"]=Field("boolean","Highlight missing paths red, missing analytical links orange."),
        ["preview"]=Field("boolean","Default true.")},"element_ids");

    internal static Bounds3 Box(Element e)
    {
        var b=e.get_BoundingBox(null)??throw new ToolInputException($"No bounds for {e.Id}");
        return new(b.Min.X,b.Min.Y,b.Min.Z,b.Max.X,b.Max.Y,b.Max.Z);
    }
    private static bool Bearing(Element e)
    {
        if(e is Floor or Wall)
        {
            var structure=(e.Document.GetElement(e.GetTypeId()) as HostObjAttributes)?.GetCompoundStructure();
            if(structure==null || structure.LayerCount!=1 || structure.GetLayerFunction(0)!=MaterialFunctionAssignment.Structure)return false;
            return e.get_Parameter(e is Floor?BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL:BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT)?.AsInteger()==1;
        }
        return e.Category?.Id.Value is (long)BuiltInCategory.OST_StructuralFoundation or (long)BuiltInCategory.OST_StructuralColumns or (long)BuiltInCategory.OST_StructuralFraming;
    }
    private static double Volume(Solid a,Solid b)
    {
        using var cut=BooleanOperationsUtils.ExecuteBooleanOperation(a,b,BooleanOperationsType.Intersect);
        return Math.Abs(cut.Volume);
    }
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        var ids=Ids(ToolInput.RequiredArray(input,"element_ids"),5000);
        var ignore=input.TryGetValue("finish_ids",out var f)?f.EnumerateArray().Select(x=>x.GetInt64()).ToHashSet():new HashSet<long>();
        var mm=ToolInput.OptionalDouble(input,"probe_mm")??1;
        if(!double.IsFinite(mm)||mm is <0.1 or >5)throw new ToolInputException("Invalid probe depth.");
        var dz=mm/Units.MmPerFoot;
        var boxes=ids.Select(id=>Box(NativeToolUtil.Element(doc,id.Value))).ToArray();
        var index=new SpatialIndex(boxes.Select((b,i)=>(b,i)));
        var eligible=ids.Where(id=>!ignore.Contains(id.Value)&&Bearing(doc.GetElement(id))).Select(id=>id.Value).ToHashSet();
        var roots=ids.Where(id=>eligible.Contains(id.Value)&&doc.GetElement(id).Category.Id.Value==(long)BuiltInCategory.OST_StructuralFoundation).Select(id=>id.Value).ToArray();
        var edges=new List<(long,long)>();
        var evidence=new List<object>();
        var shift=Transform.CreateTranslation(-XYZ.BasisZ*dz);
        var halfShift=Transform.CreateTranslation(-XYZ.BasisZ*(dz*.5));
        var cache=new Dictionary<int,List<Solid>>();
        int pairs=0;
        for(int i=0;i<ids.Count;i++)
        {
            ToolContext.ThrowIfCancelled();
            ToolContext.ReportProgress(i,ids.Count,"Опирание");
            var b=boxes[i];
            var upper=ids[i].Value;
            List<Solid> Solids(int k)
            {
                if(!cache.TryGetValue(k,out var parts))
                {
                    parts=CheckClashes.Solids(doc.GetElement(ids[k]));
                    if(cache.Count>=32)cache.Clear();
                    if(parts.Count<=12)cache[k]=parts;
                }
                return parts;
            }
            List<Solid>? solids=null;
            foreach(int j in index.Find(b with {Z=b.Z-dz}))
            {
                if(i==j||boxes[j].Z>=b.Z||boxes[j].W>b.W)continue;
                ToolContext.ThrowIfCancelled();
                if(++pairs>12000) throw new ToolInputException("Too many candidate pairs. Reduce scope.");
                var lower=ids[j].Value;
                double overlap=0,probe=0,half=0;
                solids??=Solids(i);
                var others=Solids(j);
                bool unknown=solids.Count==0||others.Count==0;
                try
                {
                    foreach(var s in solids)
                    {
                        using var moved=SolidUtils.CreateTransformed(s,shift);
                        using var midway=SolidUtils.CreateTransformed(s,halfShift);
                        foreach(var t in others)
                        {
                            ToolContext.ThrowIfCancelled();
                            overlap+=Volume(s,t);
                            double full=Volume(moved,t);
                            probe+=full;
                            if(full>0)half+=Volume(midway,t);
                        }
                    }
                }
                catch(Autodesk.Revit.Exceptions.InvalidOperationException){unknown=true;}
                double factor=Math.Pow(Units.MmPerFoot,3);
                var (state,area,gap)=Engineering.Interface(unknown,eligible.Contains(lower)&&eligible.Contains(upper),
                    overlap*factor,half*factor,probe*factor,mm);
                if(state=="potential_bearing")edges.Add((upper,lower));
                evidence.Add(new{upper,lower,state,probe_area_mm2=area,estimated_gap_mm=gap});
            }
        }
        var paths=Engineering.Paths(roots,edges);
        cache.Clear();
        var manager=AnalyticalUtil.Manager(doc);
        double? Offset(ElementId id)
        {
            if(doc.GetElement(id)?.Location is not LocationCurve physical||!manager.HasAssociation(id)||
               doc.GetElement(manager.GetAssociatedElementId(id)) is not AnalyticalMember m)return null;
            var curve=m.GetCurve();
            if(!curve.IsBound||!physical.Curve.IsBound)return null;
            double Diff(int reverse)=>new[]{0,.5,1}.Max(t=>physical.Curve.Evaluate(t,true).DistanceTo(curve.Evaluate(Math.Abs(reverse-t),true)));
            return Math.Min(Diff(0),Diff(1))*Units.MmPerFoot;
        }
        var rows=ids.Select(id=>new{id=id.Value,next_support=paths.TryGetValue(id.Value,out long n)?(long?)n:null,
            eligible=eligible.Contains(id.Value),analytical=manager.HasAssociation(id),axis_deviation_mm=Offset(id)}).ToList();
        bool preview=Preview(input);
        long? view=null;
        if(ToolInput.Flag(input,"create_view"))
        {
            var result=Commit(doc,"Structural issues",preview,()=>{
                var type=new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().First(x=>x.ViewFamily==ViewFamily.ThreeDimensional);
                var v=View3D.CreateIsometric(doc,type.Id);
                foreach(var row in rows.Where(r=>r.next_support==null||!r.analytical))
                    v.SetElementOverrides(new ElementId(row.id),new OverrideGraphicSettings().SetProjectionLineColor(new Color(255,(byte)(row.next_support==null?0:160),0)).SetProjectionLineWeight(6));
                return v.Id.Value;
            });
            if(!preview)view=result.Value;
        }
        return JsonSerializer.Serialize(new{rows,evidence,roots,view,preview=preview&&ToolInput.Flag(input,"create_view"),mm,limitations="Vertical probe may bridge gaps. Area is approximate. Review arches, hangers, cantilevers, composite layers, analytical offsets and capacity separately."});
    }
}
