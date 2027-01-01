using Autodesk.Revit.DB.Steel;
using System.IO;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;
namespace ClaudeRevit.Tools;

internal static class SteelGeometry
{
    private readonly record struct Shaft(string Part, double X,double Y,double Z,double Dx,double Dy,double Dz)
    {
        public static Shaft From(string key, CylindricalFace face)
        {
            var n=face.Axis.Normalize();
            var point=face.Origin-n*face.Origin.DotProduct(n);
            if((Math.Abs(n.X)>1e-8?n.X:Math.Abs(n.Y)>1e-8?n.Y:n.Z)<0)n=-n;
            return new(key,Math.Round(point.X,6),Math.Round(point.Y,6),Math.Round(point.Z,6),
                Math.Round(n.X,8),Math.Round(n.Y,8),Math.Round(n.Z,8));
        }
    }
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
    // Sample only opposing finite planar faces. Null means no witnessed gap, not zero clearance.
    public static double? PlanarGap(List<Solid> left,List<Solid> right,double max)
    {
        double? best=null;
        var a=left.SelectMany(s=>s.Faces.OfType<PlanarFace>()).ToList();
        var b=right.SelectMany(s=>s.Faces.OfType<PlanarFace>()).ToList();
        if((long)a.Count*b.Count>100000)throw new ToolInputException("Too many planar faces for clearance analysis.");
        static bool Witness(PlanarFace from,PlanarFace to)
        {
            using var mesh=from.Triangulate();
            for(int i=0;i<mesh.NumTriangles;i++)
            {
                if((i&127)==0)ToolContext.ThrowIfCancelled();
                var t=mesh.get_Triangle(i);
                var point=(t.get_Vertex(0)+t.get_Vertex(1)+t.get_Vertex(2))/3;
                if(to.Project(point) is {} projection&&to.IsInside(projection.UVPoint))return true;
            }
            return false;
        }
        foreach(var x in a)
        foreach(var y in b)
        {
            if(x.FaceNormal.DotProduct(y.FaceNormal)>-.99999999)continue;
            double distance=(y.Origin-x.Origin).DotProduct(x.FaceNormal);
            if(distance<0||distance>max+1e-8||distance>=best)continue;
            if(Witness(x,y)||Witness(y,x))best=distance;
        }
        return best;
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
        var plates=new List<(string Id,PlanarFace Face,CurveLoop Rim,XYZ Middle)>();
        var cylinders=new List<(string Id,CylindricalFace Face,double Min,double Max)>();
        var fasteners=new HashSet<string>();
        var axes=new HashSet<Shaft>();
        var measured=new HashSet<Shaft>();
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
                    if(face==null||rim==null){missing.Add(key);continue;}
                    var back=s.Faces.OfType<PlanarFace>().Where(f=>f.FaceNormal.DotProduct(face.FaceNormal)<-.999999).MaxBy(f=>f.Area);
                    if(back==null){missing.Add(key);continue;}
                    plates.Add((key,face,rim,(face.Origin+back.Origin)*.5));
                }
                if(!fastener)continue;
                foreach(var c in s.Faces.OfType<CylindricalFace>())
                {
                    var axis=c.Axis.Normalize();
                    using var mesh=c.Triangulate();
                    var heights=mesh.Vertices.Select(v=>v.DotProduct(axis)).ToArray();
                    if(heights.Length==0)continue;
                    axes.Add(Shaft.From(key,c));
                    cylinders.Add((key,c,heights.Min(),heights.Max()));
                }
            }
        }
        foreach(var key in fasteners.Except(axes.Select(a=>a.Part)))missing.Add(key);
        var edges=new Dictionary<(string,string,long,long,long),EdgeCheck>();
        foreach(var (plate,face,rim,middle) in plates)
        {
            // Fill internal hole loops for containment only, once per plate.
            using var envelope=GeometryCreationUtilities.CreateExtrusionGeometry([rim],face.FaceNormal,1);
            foreach(var (key,shaft,min,max) in cylinders)
            {
                ToolContext.ThrowIfCancelled();
                var axis=shaft.Axis.Normalize();
                if(Math.Abs(axis.DotProduct(face.FaceNormal))<.9999)continue;
                var normal=face.FaceNormal;
                var direction=axis.DotProduct(normal);
                var offset=(middle-shaft.Origin).DotProduct(normal)/direction;
                double height=shaft.Origin.DotProduct(axis)+offset;
                if(height<min-1e-5||height>max+1e-5)continue;
                var center=shaft.Origin+axis*((face.Origin-shaft.Origin).DotProduct(normal)/direction);
                var pos=Rounded(center);
                var index=(plate,key,(long)Math.Round(pos[0]*100),(long)Math.Round(pos[1]*100),(long)Math.Round(pos[2]*100));
                double diameter=2*shaft.get_Radius(0).GetLength()*Units.MmPerFoot;
                if(edges.TryGetValue(index,out var existing)&&existing.DiameterMm>=diameter)continue;
                double distance=rim.Min(c=>c.Distance(center))*Units.MmPerFoot;

                using var probe=Line.CreateBound(center-face.FaceNormal,center+face.FaceNormal*2);
                using var options=new SolidCurveIntersectionOptions();
                using var cut=envelope.IntersectWithCurve(probe,options);
                if(cut.SegmentCount==0)
                {
                    if(distance<diameter*.5+minimum)missing.Add(key);
                    continue;
                }
                measured.Add(Shaft.From(key,shaft));
                edges[index]=new(plate,key,pos,diameter,distance,distance-diameter/2,SteelRules.Edge(distance,diameter,minimum));
            }
        }
        return new(h.Id.Value,h.GetTypeId().Value,h.GetFailed(),bodies.ToArray(),edges.Values.ToArray(),missing.ToArray(),
            axes.Count,SteelRules.UncheckedAxes(axes,measured));
    }
}
