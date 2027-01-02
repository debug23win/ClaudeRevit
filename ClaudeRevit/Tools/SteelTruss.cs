using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;

namespace ClaudeRevit.Tools;

internal sealed class SteelTruss:IRevitTool
{
    public string Name=>"steel_truss_diagram";
    public string Description=>"Generate a separate drafting view of a truss projected onto horizontal XY, preserving marks and projected dimensions. Optional separate camber view plots actual elevations relative to a support chord, not prescribed camber. Snapshots.";
    public bool RequiresTransaction=>false;
    public bool RequiresNoTurnGroup=>true;
    public bool MutatesWithoutTransaction=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["member_ids"]=NativeToolUtil.Array("integer","Straight truss members or native truss IDs. Default current selection."),
        ["name"]=Field("string","New horizontal view name."),
        ["scale"]=Field("integer","Default 50."),
        ["camber_baseline_mm"]=NativeToolUtil.Array("array","Optional two support XYZ points in internal model mm. Creates an additional separate measured elevation view."),
        ["text_type"]=Field("string","Optional text type."),
        ["preview"]=Field("boolean","Default true. Apply using plan_token.")});
    private record Member(long Id,string Mark,XYZ A,XYZ B);
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        bool preview=Preview(input);
        if(!preview)SteelPlacement.Plan(doc,Name,input);
        var scale=ToolInput.OptionalInt(input,"scale")??50;
        if(scale is <1 or >500)throw new ToolInputException("Scale must be 1..500.");
        var ids=input.TryGetValue("member_ids",out var raw)?Ids(raw,300):ToolContext.UiDocument(app)!.Selection.GetElementIds().ToList();
        var members=new List<Member>();
        if(!preview&&!input.ContainsKey("member_ids"))throw new ToolInputException("Preview again with explicit member_ids to lock the selection.");
        var expanded=new HashSet<ElementId>();
        foreach(var id in ids)
        {
            if(doc.GetElement(id) is Autodesk.Revit.DB.Structure.Truss truss)
                expanded.UnionWith(truss.Members);
            else expanded.Add(id);
        }
        if(expanded.Count is 0 or >300)throw new ToolInputException("Select 1..300 members of a truss.");
        foreach(var id in expanded)
        {
            var e=NativeToolUtil.Element(doc,id.Value);
            if(SteelPlacement.Axis(doc,e) is not Line axis)throw new ToolInputException($"Curved member {id} needs separate review.");
            var mark=e.get_Parameter(BuiltInParameter.STEEL_ELEM_SINGLE_PART_MARK)?.AsString();
            if(string.IsNullOrWhiteSpace(mark))mark=e.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString();
            members.Add(new(id.Value,string.IsNullOrWhiteSpace(mark)?$"ID {id.Value}":mark,axis.GetEndPoint(0),axis.GetEndPoint(1)));
        }
        var name=Text(input,"name","КМ — Горизонтальная проекция фермы");
        XYZ[]? baseline=input.TryGetValue("camber_baseline_mm",out var bp)?bp.EnumerateArray().Select(p=>Point(p)).ToArray():null;
        static XYZ Horizontal(XYZ p)=>new(p.X,p.Y,0);
        if(baseline!=null&&(baseline.Length!=2||Horizontal(baseline[1]-baseline[0]).GetLength()<.01))
            throw new ToolInputException("Provide two distinct support points.");
        var first=members[0].A;
        XYZ Project(XYZ point,bool elevation)
        {
            if(!elevation)return Horizontal(point-first);
            var vector=baseline![1]-baseline[0];
            var span=Horizontal(vector);
            double x=(point-baseline[0]).DotProduct(span.Normalize());
            return new(x,point.Z-baseline[0].Z-vector.Z*x/span.GetLength(),0);
        }
        var type=ReportTable.TextType(doc,input);
        var family=new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().First(t=>t.ViewFamily==ViewFamily.Drafting);
        var paper=scale/Units.MmPerFoot;
        long Draw(bool elevation)
        {
            var view=ViewDrafting.Create(doc,family.Id);
            view.Scale=scale;
            view.Name=elevation?name+" — Подъём":name;
            var points=members.SelectMany(m=>new[]{Project(m.A,elevation),Project(m.B,elevation)}).ToArray();
            var min=points.Min(v=>v.X);var max=points.Max(v=>v.X);var top=points.Max(v=>v.Y);
            var bottom=points.Min(v=>v.Y);
            void Segment(XYZ a,XYZ b)
            {
                if(a.DistanceTo(b)>doc.Application.ShortCurveTolerance)
                    doc.Create.NewDetailCurve(view,Line.CreateBound(a,b));
            }
            void Note(XYZ at,string label)=>TextNote.Create(doc,view.Id,at,label,type);
            Note(new XYZ(min,top+20*paper,0),(elevation?"Высоты относительно хорды опор, мм":"Горизонтальная проекция · длины в плане, мм")+$" · {DateTime.Now:dd.MM.yyyy HH:mm}");
            var used=new List<XYZ>();
            var lines=new HashSet<(double,double,double,double)>();
            foreach(var m in members)
            {
                ToolContext.ThrowIfCancelled();
                var a=Project(m.A,elevation);var b=Project(m.B,elevation);
                var mid=(a+b)*.5;
                if(a.DistanceTo(b)<=doc.Application.ShortCurveTolerance)
                {
                    Segment(mid-XYZ.BasisX*paper,mid+XYZ.BasisX*paper);
                    Segment(mid-XYZ.BasisY*paper,mid+XYZ.BasisY*paper);
                }
                else
                {
                    var key=(a.X,a.Y,b.X,b.Y);
                    if(!lines.Contains((b.X,b.Y,a.X,a.Y))&&lines.Add(key))Segment(a,b);
                }
                var pos=mid+XYZ.BasisY*(4*paper);
                while(used.Any(q=>Math.Abs(q.X-pos.X)<36*paper&&Math.Abs(q.Y-pos.Y)<5*paper))pos+=XYZ.BasisY*6*paper;
                used.Add(pos);
                if(pos.DistanceTo(mid)>6*paper)Segment(mid,pos-XYZ.BasisY*paper);
                string label=elevation?$"{m.Mark} ({a.Y*Units.MmPerFoot:0.#} / {b.Y*Units.MmPerFoot:0.#})":$"{m.Mark} · {a.DistanceTo(b)*Units.MmPerFoot:0.#}";
                Note(pos,label);
            }
            if(elevation)Segment(XYZ.Zero,new XYZ(Horizontal(baseline![1]-baseline[0]).GetLength(),0,0));
            else
            {
                void Dimension(XYZ a,XYZ b,XYZ delta)
                {
                    if(a.DistanceTo(b)<doc.Application.ShortCurveTolerance)return;
                    Segment(a,a+delta);Segment(b,b+delta);Segment(a+delta,b+delta);
                    Note((a+b)*.5+delta,$"{a.DistanceTo(b)*Units.MmPerFoot:0.#}");
                }
                Dimension(new(min,bottom,0),new(max,bottom,0),-XYZ.BasisY*10*paper);
                Dimension(new(min,bottom,0),new(min,top,0),-XYZ.BasisX*15*paper);
            }
            ModelProvenance.Write(view,new{generator=Name,elevation,ids=members.Select(m=>m.Id),baseline=baseline?.Select(Mm)});
            return view.Id.Value;
        }
        var result=Commit(doc,"КМ · Проекции фермы",preview,()=>new{horizontal=Draw(false),camber=baseline==null?(long?)null:Draw(true)});
        return JsonSerializer.Serialize(new{preview,member_ids=ids.Select(i=>i.Value),live=false,views=preview?null:result.Value,dimensions="axis endpoints, static mm",
            members=members.Select(m=>new{m.Id,m.Mark,start_mm=Mm(m.A),end_mm=Mm(m.B),length_mm=m.A.DistanceTo(m.B)*Units.MmPerFoot,
                horizontal_mm=Horizontal(m.B-m.A).GetLength()*Units.MmPerFoot}),result.Warnings});
    }
}
