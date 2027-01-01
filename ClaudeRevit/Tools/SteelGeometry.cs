using Autodesk.Revit.DB.Steel;
using System.IO;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;
namespace ClaudeRevit.Tools;

internal static class SteelGeometry
{
    internal sealed record Body(string Category,string Key,double VolumeMm3,double[] CenterMm,double[] ExtentMm,int Faces);
    internal sealed record EdgeCheck(string Plate,string Fastener,double[] PositionMm,double DiameterMm,double AxisToEdgeMm,double ClearMm,string Status);
    internal sealed record Audit(long Id,long TypeId,bool Failed,Body[] Bodies,EdgeCheck[] Edges,string[] Missing,int Fasteners,int Unchecked)
    {
        public bool Blocked=>Failed||Bodies.Length==0||Missing.Length!=0||Unchecked!=0||Edges.Any(e=>e.Status!="within_supplied_limit");
        public string Signature()=>JsonSerializer.Serialize(Bodies.Select(b=>new{b.Category,b.VolumeMm3,b.Faces,b.CenterMm,b.ExtentMm}).OrderBy(b=>JsonSerializer.Serialize(b)));
    }
    private static IEnumerable<Solid> Walk(GeometryObject? geometry,int depth=0)
    {
        if(depth>10)throw new ToolInputException("Excessive steel geometry nesting.");
        if(geometry is Solid solid&&solid.Faces.Size>0&&Math.Abs(solid.Volume)>1e-10)yield return solid;
        if(geometry is GeometryInstance instance)geometry=instance.GetInstanceGeometry();
        if(geometry is GeometryElement group)
            foreach(var child in group)
                foreach(var part in Walk(child,depth+1))yield return part;
    }
    private static bool MaterialPart(Subelement part)=>part.Category?.BuiltInCategory is
        BuiltInCategory.OST_StructConnectionPlates or BuiltInCategory.OST_StructConnectionAnchors or
        BuiltInCategory.OST_StructConnectionBolts or BuiltInCategory.OST_StructConnectionProfiles or
        BuiltInCategory.OST_StructConnectionShearStuds or BuiltInCategory.OST_StructConnectionOthers;
    public static List<Solid> Fabricated(Element element)
    {
        if(element is StructuralConnectionHandler joint)
        {
            if(!joint.IsDetailed()||joint.GetFailed())throw new ToolInputException($"Failed or generic joint {element.Id}.");
            var parts=new List<Solid>();
            foreach(var part in joint.GetSubelements().Where(MaterialPart))
            {
                var bodies=Walk(part.GetGeometryObject(null)).ToList();
                if(bodies.Count==0)throw new ToolInputException($"No processed solids for {part.UniqueId}.");
                parts.AddRange(bodies);
            }
            if(parts.Count==0)throw new ToolInputException($"Missing fabrication bodies for {element.Id}.");
            return parts;
        }
        if(element.Category?.BuiltInCategory is BuiltInCategory.OST_StructuralColumns or BuiltInCategory.OST_StructuralFraming
            &&SteelElementProperties.GetSteelElementProperties(element)==null)
            throw new ToolInputException($"No Steel fabrication information on member {element.Id}. Inspect the member before adding fabrication information.");
        // Final instance BRep, never symbol geometry or FamilyInstance.GetOriginalGeometry.
        var result=Walk(element.get_Geometry(new Options{DetailLevel=ViewDetailLevel.Fine,IncludeNonVisibleObjects=false})).ToList();
        if(result.Count==0)throw new ToolInputException($"No final solid for {element.Id}.");
        return result;
    }
    public static double Minimum(IReadOnlyDictionary<string,JsonElement> input)
    {
        double limit=ToolInput.OptionalDouble(input,"min_edge_mm")??0;
        return double.IsFinite(limit)&&limit>=0?limit:throw new ToolInputException("Invalid edge distance.");
    }
    public static StructuralConnectionHandler Joint(Document doc,long id)=>
        NativeToolUtil.Element(doc,id) is StructuralConnectionHandler h&&h.IsDetailed()&&!h.IsCustom()?h:
            throw new ToolInputException("Expected a native detailed steel connection.");
    public static Audit Inspect(StructuralConnectionHandler h,double minimum)
    {
        var bodies=new List<Body>();
        var missing=new HashSet<string>();
        var plates=new List<(string Id,PlanarFace Face,CurveLoop Rim)>();
        var cylinders=new List<(string Id,CylindricalFace Face,double Min,double Max)>();
        var fasteners=new HashSet<string>();
        double[] Rounded(XYZ p)=>Mm(p).Select(n=>Math.Round(n,3)).ToArray();
        foreach(var part in h.GetSubelements().Where(MaterialPart))
        {
            ToolContext.ThrowIfCancelled();
            var key=part.UniqueId;
            var category=part.Category.BuiltInCategory;
            bool fastener=category is BuiltInCategory.OST_StructConnectionAnchors or BuiltInCategory.OST_StructConnectionBolts;
            if(fastener)fasteners.Add(key);
            var solids=Walk(part.GetGeometryObject(null)).ToList();
            if(solids.Count==0)missing.Add(key);
            foreach(var s in solids)
            {
                var box=s.GetBoundingBox();
                bodies.Add(new(category.ToString(),key,Math.Round(Math.Abs(s.Volume)*Math.Pow(Units.MmPerFoot,3),2),
                    Rounded(s.ComputeCentroid()),Rounded(box.Max-box.Min),s.Faces.Size));
                if(category==BuiltInCategory.OST_StructConnectionPlates)
                {
                    var face=s.Faces.OfType<PlanarFace>().MaxBy(f=>f.Area);
                    var rim=face?.GetEdgesAsCurveLoops().Where(l=>l.IsCounterclockwise(face.FaceNormal)).MaxBy(l=>l.GetExactLength());
                    if(face!=null&&rim!=null)plates.Add((key,face,rim));else missing.Add(key);
                }
                if(!fastener)continue;
                foreach(var c in s.Faces.OfType<CylindricalFace>())
                {
                    var axis=c.Axis.Normalize();
                    var heights=c.Triangulate().Vertices.Select(v=>v.DotProduct(axis)).ToArray();
                    if(heights.Length==0)continue;
                    cylinders.Add((key,c,heights.Min(),heights.Max()));
                }
            }
        }
        var edges=new Dictionary<(string,string,long,long,long),EdgeCheck>();
        foreach(var (key,shaft,min,max) in cylinders)
        foreach(var (plate,face,rim) in plates)
        {
            ToolContext.ThrowIfCancelled();
            var axis=shaft.Axis.Normalize();
            if(Math.Abs(axis.DotProduct(face.FaceNormal))<.9999)continue;
            double height=face.Origin.DotProduct(axis);
            if(height<min-1e-5||height>max+1e-5)continue;
            var center=shaft.Origin+axis*(height-shaft.Origin.DotProduct(axis));
            var pos=Rounded(center);
            var index=(plate,key,(long)Math.Round(pos[0]*100),(long)Math.Round(pos[1]*100),(long)Math.Round(pos[2]*100));
            double diameter=2*shaft.Radius*Units.MmPerFoot;
            if(edges.TryGetValue(index,out var existing)&&existing.DiameterMm>=diameter)continue;
            double distance=rim.Min(c=>c.Distance(center))*Units.MmPerFoot;
            // A planar face projection alone fails for an axis through a drilled hole.
            using var envelope=GeometryCreationUtilities.CreateExtrusionGeometry([rim],face.FaceNormal,1);
            using var probe=Line.CreateBound(center-face.FaceNormal,center+face.FaceNormal*2);
            using var cut=envelope.IntersectWithCurve(probe,new SolidCurveIntersectionOptions());
            if(cut.SegmentCount==0)continue;
            edges[index]=new(plate,key,pos,diameter,distance,distance-diameter/2,SteelRules.Edge(distance,diameter,minimum));
        }
        var tested=edges.Values.Select(e=>e.Fastener).ToHashSet();
        return new(h.Id.Value,h.GetTypeId().Value,h.GetFailed(),bodies.ToArray(),edges.Values.ToArray(),missing.ToArray(),
            fasteners.Count,fasteners.Count(f=>!tested.Contains(f)));
    }
}
