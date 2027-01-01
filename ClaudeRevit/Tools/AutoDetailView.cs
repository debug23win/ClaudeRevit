using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;

namespace ClaudeRevit.Tools;

internal sealed class AutoDetailView : IRevitTool
{
    public string Name=>"auto_detail_view";
    public string Description=>"Dimension parallel straight grids in plan and place missing category tags with collision checks. Optional associated spots, sections, callouts in one rollback preview. Review rendered PDF afterwards.";
    public bool RequiresTransaction=>false;
    public bool MutatesWithoutTransaction=>true;
    public bool RequiresNoTurnGroup=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["view_id"]=Field("integer","Plan view ID."),
        ["grid_ids"]=NativeToolUtil.Array("integer","2..100 parallel straight grids."),
        ["tag_ids"]=NativeToolUtil.Array("integer","Up to 200 visible element IDs."),
        ["offset_mm"]=Field("number","Paper offset from grid ends, default 8."),
        ["annotations"]=NativeToolUtil.Array("object","Optional up to 20 {tool,arguments} for create_spot_elevation, create_callout or create_section in active plan."),
        ["preview"]=Field("boolean","Default true.")},"view_id");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        var view=NativeToolUtil.Element(doc,ToolInput.RequiredLong(input,"view_id")) as ViewPlan??throw new ToolInputException("Plan required.");
        var grids=input.TryGetValue("grid_ids",out var g)?Ids(g,100):new List<ElementId>();
        var tags=input.TryGetValue("tag_ids",out var a)?Ids(a,200):new List<ElementId>();
        var visible=new FilteredElementCollector(doc,view.Id).WhereElementIsNotElementType().ToElementIds().ToHashSet();
        if(grids.Concat(tags).Any(id=>!visible.Contains(id)))throw new ToolInputException("Targets must be visible.");
        var offset=ToolInput.OptionalDouble(input,"offset_mm")??8;
        if(!double.IsFinite(offset)||offset is <1 or >100)throw new ToolInputException("Offset outside 1..100 mm.");
        var preview=Preview(input);
        var made=new List<ElementId>();
        ElementId? dimension=null;
        var existing=new FilteredElementCollector(doc,view.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>()
            .SelectMany(t=>t.GetTaggedLocalElementIds()).ToHashSet();
        var extra=new List<JsonElement>();
        var result=Commit(doc,"Automatic plan details",preview,()=>{
            if(grids.Count!=0)
            {
                var lines=grids.Select(id=>(doc.GetElement(id) as Grid)?.Curve as Line??throw new ToolInputException("Straight grids only.")).ToList();
                var dir=lines[0].Direction;
                if(grids.Count<2||lines.Any(l=>dir.CrossProduct(l.Direction).GetLength()>1e-7))throw new ToolInputException("Supply parallel grids.");
                var normal=XYZ.BasisZ.CrossProduct(dir).Normalize();
                var end=lines.SelectMany(l=>new[]{l.GetEndPoint(0),l.GetEndPoint(1)}).Max(p=>dir.DotProduct(p));
                var origin=dir*(end+offset*view.Scale/Units.MmPerFoot)+XYZ.BasisZ*view.GenLevel.ProjectElevation;
                var sorted=grids.Select((id,i)=>(id,pos:normal.DotProduct(lines[i].GetEndPoint(0)))).OrderBy(p=>p.pos).ToList();
                var refs=new ReferenceArray();
                foreach(var pair in sorted)refs.Append(new Reference(doc.GetElement(pair.id)));
                dimension=doc.Create.NewDimension(view,Line.CreateBound(origin+normal*sorted.First().pos,origin+normal*sorted.Last().pos),refs).Id;
            }
            foreach(var id in tags.Where(id=>!existing.Contains(id)))
            {
                ToolContext.ThrowIfCancelled();
                var e=doc.GetElement(id);
                var b=e.get_BoundingBox(view)??throw new ToolInputException("No tag anchor.");
                made.Add(IndependentTag.Create(doc,view.Id,new Reference(e),false,TagMode.TM_ADDBY_CATEGORY,TagOrientation.Horizontal,(b.Min+b.Max)*.5).Id);
            }
            if(input.TryGetValue("annotations",out var more))
            {
                if(doc.ActiveView.Id!=view.Id||more.GetArrayLength()>20)throw new ToolInputException("Activate target plan and supply up to 20 annotations.");
                foreach(var step in more.EnumerateArray())
                {
                    var name=step.GetProperty("tool").GetString();
                    if(name is not ("create_spot_elevation" or "create_callout" or "create_section")||
                       ToolRegistry.Instance.Get(name) is not {} tool||!ToolPolicy.IsEnabled(tool))throw new ToolInputException("Unavailable annotation.");
                    var args=step.GetProperty("arguments").Deserialize<Dictionary<string,JsonElement>>()!;
                    tool.Preflight(args,app);
                    var raw=tool.Execute(args,app);
                    if(!ToolResult.LooksSuccessful(raw))throw new ToolInputException("Annotation failed.");
                    extra.Add(JsonSerializer.Deserialize<JsonElement>(raw));
                }
            }
            if(dimension==null&&made.Count+extra.Count==0)throw new ToolInputException("No new annotations.");
            if(made.Count>0)
            {
                doc.Regenerate();
                var boxes=TagLayout.Boxes(doc,view);
                foreach(var id in made)
                {
                    int i=boxes.FindIndex(b=>b.Id==id);
                    if(i<0)throw new ToolInputException("Missing tag bounds.");
                    var box=boxes[i];
                    double gap=view.Scale/Units.MmPerFoot;
                    if(!boxes.Any(b=>b.Id!=id&&b.Overlaps(box,gap)))continue;
                    var delta=TagLayout.FreeSpot(box,boxes,gap,3*gap,15)??throw new ToolInputException("No space for tag.");
                    ((IndependentTag)doc.GetElement(id)).TagHeadPosition+=new XYZ(delta.Dx,delta.Dy,0);
                    boxes[i]=box.Shift(delta.Dx,delta.Dy);
                }
            }
            return true;
        },()=>{
            if(dimension!=null&&(doc.GetElement(dimension) is not Dimension dim||dim.References.Size!=grids.Count||!dim.AreReferencesAvailable))
                throw new ToolInputException("Dimension lost a reference.");
            if(made.Any(id=>doc.GetElement(id) is not IndependentTag tag||tag.IsOrphaned)||
                made.Count>0&&TagLayout.Pairs(TagLayout.Boxes(doc,view),0).Any(p=>made.Contains(p.A.Id)||made.Contains(p.B.Id)))
                throw new ToolInputException("Orphan or overlapping tag after commit.");
        });
        return JsonSerializer.Serialize(new{preview,temporary_ids=preview,dimension=dimension?.Value,tags=made.Select(i=>i.Value),extra,result.Warnings});
    }
}
