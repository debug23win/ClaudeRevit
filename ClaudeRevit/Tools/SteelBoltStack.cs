using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;
using static ClaudeRevit.Services.SteelFabrication;

namespace ClaudeRevit.Tools;

internal sealed class SteelBoltStack:IRevitTool
{
    public string Name=>"steel_bolt_stack";
    public bool RequiresTransaction=>false;
    public string Description=>"Select a gusset plate or provide its ID. Locate mating parts, trace circular holes, report material, grip, gaps and overlaps per axis. Compare supplied detailing and schedule separately. Read-only, engineering review required.";
    public InputSchema InputSchema=>Schema(new(){
        ["plate_id"]=Field("integer","Plate or connection ID. Omit for a single selected element."),
        ["plate_key"]=Field("string","Part key returned for multiple plates."),
        ["axes_mm"]=NativeToolUtil.Array("array","Optional XYZ through points in model mm, perpendicular to plate."),
        ["member_ids"]=NativeToolUtil.Array("integer","Optional explicit counterpart IDs instead of spatial search."),
        ["reach_mm"]=Field("number","Search each side of plate center, default 120 mm."),
        ["diameter_mm"]=Field("number","Nominal bolt diameter for checking hole clearance."),
        ["allowance_mm"]=Field("number","Explicit additional length for washers, nut, projection etc."),
        ["available_lengths_mm"]=NativeToolUtil.Array("number","Verified lengths of requested standard, grade and diameter."),
        ["detail"]=NativeToolUtil.Array("object","Drawing rows {mark,designation,count}."),
        ["schedule"]=NativeToolUtil.Array("object","Schedule rows {mark,designation,count}. Can compare without selecting geometry.")});

    internal static Item[] Rows(JsonElement data)=>data.EnumerateArray().Select(r=>
        new Item(r.GetProperty("mark").GetString()??"",r.GetProperty("designation").GetString()??"",r.GetProperty("count").GetInt32())).ToArray();

    private sealed record Skin(PlanarFace Face,Solid Filled);
    private static IEnumerable<XYZ> Holes(PlanarFace face)
    {
        foreach(var loop in face.GetEdgesAsCurveLoops())
        {
            if(loop.IsCounterclockwise(face.FaceNormal))continue;
            var arcs=loop.OfType<Arc>().ToList();
            if(arcs.Count!=0&&arcs.Count==loop.Count()&&arcs.All(a=>a.Center.IsAlmostEqualTo(arcs[0].Center)))
                yield return arcs[0].Center;
        }
    }

    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        var diff=input.ContainsKey("detail")||input.ContainsKey("schedule")?
            Compare(Rows(ToolInput.RequiredArray(input,"detail")),Rows(ToolInput.RequiredArray(input,"schedule"))):null;
        if(diff!=null&&!input.ContainsKey("plate_id")&&!input.ContainsKey("axes_mm"))
            return JsonSerializer.Serialize(new{differences=diff});
        var selected=ToolContext.UiDocument(app)!.Selection.GetElementIds();
        var id=input.ContainsKey("plate_id")?ToolInput.RequiredLong(input,"plate_id"):
            selected.Count==1?selected.Single().Value:throw new ToolInputException("Select one gusset or supply plate_id.");
        var owner=NativeToolUtil.Element(doc,id);
        var source=SteelParts.Read(owner);
        var plates=source.Parts.Where(p=>p.Category==BuiltInCategory.OST_StructConnectionPlates||owner is not StructuralConnectionHandler).ToList();
        var key=Text(input,"plate_key");
        var choices=plates.Where(p=>key==""||p.Key==key).ToList();
        if(choices.Count!=1)return JsonSerializer.Serialize(new{status="select_plate",source.Problems,plates=plates.Select(p=>new{p.Key,center_mm=Mm(p.Body.ComputeCentroid())})});
        var plate=choices.Single();
        var face=plate.Body.Faces.OfType<PlanarFace>().MaxBy(f=>f.Area)??throw new ToolInputException("No flat face on plate.");
        var normal=face.FaceNormal;
        var center=plate.Body.ComputeCentroid();
        var points=input.TryGetValue("axes_mm",out var axes)?axes.EnumerateArray().Select(p=>Point(p)).ToList():Holes(face).ToList();
        if(points.Count==0)return JsonSerializer.Serialize(new{status="no_round_holes",plate.Key,next="Provide axes_mm from drawing. Slots require separate review.",differences=diff});
        if(points.Count>100)throw new ToolInputException("Limit to 100 axes.");
        var reach=(ToolInput.OptionalDouble(input,"reach_mm")??120)/Units.MmPerFoot;
        var diameter=ToolInput.OptionalDouble(input,"diameter_mm");
        if(!double.IsFinite(reach)||reach<=0||reach>4||diameter is <=0)throw new ToolInputException("Invalid search reach or bolt diameter.");
        var allowance=ToolInput.OptionalDouble(input,"allowance_mm");
        var lengths=input.TryGetValue("available_lengths_mm",out var stock)?stock.EnumerateArray().Select(v=>v.GetDouble()).ToArray():System.Array.Empty<double>();
        var bounds=plate.Bounds(Transform.Identity);
        using var region=new Outline(new XYZ(bounds.X-reach,bounds.Y-reach,bounds.Z-reach),new XYZ(bounds.U+reach,bounds.V+reach,bounds.W+reach));
        var ids=input.TryGetValue("member_ids",out var raw)?Ids(raw,250):new FilteredElementCollector(doc)
            .WhereElementIsNotElementType().WherePasses(new BoundingBoxIntersectsFilter(region))
            .Where(e=>e is StructuralConnectionHandler||e.Category?.BuiltInCategory is BuiltInCategory.OST_StructConnectionPlates
                or BuiltInCategory.OST_StructConnectionProfiles or BuiltInCategory.OST_StructuralFraming or BuiltInCategory.OST_StructuralColumns
                or BuiltInCategory.OST_GenericModel).Take(251).Select(e=>e.Id).ToList();
        if(ids.Count>250)throw new ToolInputException("Use explicit member_ids in dense regions.");
        var modelBolts=new HashSet<(double Diameter,double Length,string Grade,string Standard)>();
        var issues=new List<string>();
        var stacks=points.Select(_=>new List<Layer>()).ToArray();
        var tooSmall=new bool[points.Count];
        var holes=points.Select(_=>new List<object>()).ToArray();
        var origins=points.Select(p=>p+normal*(center-p).DotProduct(normal)).ToArray();
        foreach(var candidate in ids.Append(owner.Id).Distinct())
        {
            ToolContext.ThrowIfCancelled();
            var element=NativeToolUtil.Element(doc,candidate.Value);
            if(element is StructuralConnectionHandler joint)
            foreach(var bolt in joint.GetSubelements().Where(b=>b.Category?.BuiltInCategory==BuiltInCategory.OST_StructConnectionBolts))
            {
                var parameters=bolt.GetAllParameters().ToHashSet();
                ParameterValue? Get(BuiltInParameter k)=>parameters.Contains(new ElementId(k))?bolt.GetParameterValue(new ElementId(k)):null;
                if(Get(BuiltInParameter.STEEL_ELEM_BOLT_DIAMETER) is DoubleParameterValue d&&
                    Get(BuiltInParameter.STEEL_ELEM_BOLT_LENGTH) is DoubleParameterValue l)
                {
                    var dia=Math.Round(d.Value*Units.MmPerFoot,3);
                    if(diameter==null||Math.Abs(dia-diameter.Value)<.01)
                        modelBolts.Add((dia,Math.Round(l.Value*Units.MmPerFoot,3),
                            (Get(BuiltInParameter.STEEL_ELEM_BOLT_GRADE) as StringParameterValue)?.Value??"?",
                            (Get(BuiltInParameter.STEEL_ELEM_BOLT_STANDARD) as StringParameterValue)?.Value??"?"));
                }
            }
            var data=candidate==owner.Id?source:SteelParts.Read(element);
            issues.AddRange(data.Problems.Select(m=>$"{candidate}: {m}"));
            foreach(var part in data.Parts)
            {
                if(part.Category is BuiltInCategory.OST_StructConnectionBolts or BuiltInCategory.OST_StructConnectionAnchors
                    or BuiltInCategory.OST_StructConnectionShearStuds)continue;
                var skins=new List<Skin>();
                try
                {
                    foreach(var f in part.Body.Faces.OfType<PlanarFace>().Where(f=>Math.Abs(f.FaceNormal.DotProduct(normal))>.999999))
                    {
                        var loop=f.GetEdgesAsCurveLoops().FirstOrDefault(l=>l.IsCounterclockwise(f.FaceNormal));
                        if(loop!=null)skins.Add(new(f,GeometryCreationUtilities.CreateExtrusionGeometry([loop],normal,.01)));
                    }
                    if(skins.Count<2){issues.Add(part.Key+": no parallel faces");continue;}
                    for(int i=0;i<points.Count;i++)
                    {
                        ToolContext.ThrowIfCancelled();
                        var p=origins[i];
                        using var line=Line.CreateBound(p-normal*reach,p+normal*reach);
                        using var options=new SolidCurveIntersectionOptions();
                        var cuts=new List<(double Position,bool Entry)>();
                        foreach(var skin in skins)
                        {
                            using var hit=skin.Filled.IntersectWithCurve(line,options);
                            if(hit.SegmentCount==0)continue;
                            var n=skin.Face.FaceNormal;
                            var depth=(skin.Face.Origin-p).DotProduct(n)/normal.DotProduct(n);
                            cuts.Add((depth,n.DotProduct(normal)<0));
                        }
                        if(cuts.Count==0)continue;
                        using var actual=part.Body.IntersectWithCurve(line,options);
                        double? start=null;
                        foreach(var cut in cuts.OrderBy(c=>c.Position))
                        {
                            if(cut.Entry)
                            {
                                if(start!=null)issues.Add(part.Key+": ambiguous entry");
                                start=cut.Position;continue;
                            }
                            if(start==null||cut.Position<=start||Math.Abs(cut.Position)>reach)
                            {issues.Add(part.Key+": clipped or ambiguous stack");continue;}
                            var mid=p+normal*((start.Value+cut.Position)/2);
                            var obstructed=false;
                            for(int j=0;j<actual.SegmentCount;j++)
                            {
                                using var seg=actual.GetCurveSegment(j);
                                var z0=(seg.GetEndPoint(0)-p).DotProduct(normal);
                                var z1=(seg.GetEndPoint(1)-p).DotProduct(normal);
                                if(Math.Min(z0,z1)<cut.Position-1e-7&&Math.Max(z0,z1)>start+1e-7)obstructed=true;
                            }
                            double? bore=null;
                            if(!obstructed)
                            foreach(var cyl in part.Body.Faces.OfType<CylindricalFace>().Where(c=>Math.Abs(c.Axis.Normalize().DotProduct(normal))>.999999))
                            {
                                var radial=(mid-cyl.Origin).CrossProduct(normal).GetLength();
                                var radius=cyl.get_Radius(0).GetLength();
                                if(radial>=radius)continue;
                                using var mesh=cyl.Triangulate();
                                var levels=mesh.Vertices.Select(x=>(x-mid).DotProduct(normal)).ToArray();
                                if(levels.Length==0||levels.Min()>0||levels.Max()<0)continue;
                                bore=Math.Min(bore??double.MaxValue,2*(radius-radial)*Units.MmPerFoot);
                            }
                            stacks[i].Add(new(part.Key,start.Value*Units.MmPerFoot,cut.Position*Units.MmPerFoot,bore.HasValue));
                            if(bore<diameter)tooSmall[i]=true;
                            holes[i].Add(new{part.Owner,part.Key,obstructed,effective_diameter_mm=bore,radial_clearance_mm=(bore-diameter)/2});
                            start=null;
                        }
                        if(start!=null)issues.Add(part.Key+": open interval, increase reach_mm");
                    }
                }
                finally{foreach(var skin in skins)skin.Filled.Dispose();}
            }
        }
        var rows=stacks.Select((layers,i)=>{
            bool complete=layers.Any(l=>l.Part==plate.Key)&&layers.Any(l=>l.Part!=plate.Key)&&layers.All(l=>l.Bore);
            var measurement=layers.Count==0?null:Measure(layers,allowance,lengths);
            var blocked=!complete||tooSmall[i]||measurement==null||measurement.Interfaces.Any(x=>x.OverlapMm>.001||x.GapMm>.001);
            if(blocked&&measurement!=null)measurement=measurement with{CandidatesMm=[]};
            return new{axis=i+1,point_mm=Mm(origins[i]),layers,bores=holes[i],measurement,matched=complete,blocked,undersized_hole=tooSmall[i]};
        }).ToArray();
        return JsonSerializer.Serialize(new{status="review_required",plate.Key,normal=Vector(normal),rows,
            observed_nearby_bolts=modelBolts.Select(b=>new{diameter_mm=b.Diameter,length_mm=b.Length,b.Grade,b.Standard}),
            issues=issues.Distinct(),differences=diff,lengths="Length-only candidates from supplied list. Verify bores, threads, grade, washers, gaps and overlaps before use."});
    }
}
