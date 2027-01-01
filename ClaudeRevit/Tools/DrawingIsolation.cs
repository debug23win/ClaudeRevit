using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;

namespace ClaudeRevit.Tools;

internal sealed class DrawingIsolation:IRevitTool
{
    public string Name=>"isolate_fabrication_details";
    public string Description=>"Preview or apply a hidden selection filter for explicit fabrication parts on affected KR views. Compare visible IDs after regeneration. Roll back if unrelated model elements disappear.";
    public bool RequiresTransaction=>false;
    public bool RequiresNoTurnGroup=>true;
    public bool MutatesWithoutTransaction=>true;
    public bool RequiresConfirmation=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["view_ids"]=NativeToolUtil.Array("integer","Up to 30 intended KR views."),
        ["element_ids"]=NativeToolUtil.Array("integer","Explicit fabrication IDs only."),
        ["name"]=Field("string","Unique selection filter name."),
        ["preview"]=Field("boolean","Default true. Applying requires plan_token.")},"view_ids","element_ids","name");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        bool preview=Preview(input);
        if(!preview&&WritePlans.Check(DocKey.For(doc),Name,input)==null)throw new ToolInputException("Preview first.");
        var ids=Ids(ToolInput.RequiredArray(input,"element_ids"));
        var targets=ids.ToHashSet();
        var views=Ids(ToolInput.RequiredArray(input,"view_ids"),30);
        foreach(var id in ids)
            if(doc.GetElement(id) is not {ViewSpecific:false,Category.CategoryType:CategoryType.Model} || doc.GetElement(id) is ElementType)
                throw new ToolInputException("Only existing model instances allowed.");
        HashSet<ElementId> Visible(ElementId view)
        {
            ToolContext.ThrowIfCancelled();
            using var collector=new FilteredElementCollector(doc,view);
            return collector.WhereElementIsNotElementType().Where(e=>e.Category?.CategoryType==CategoryType.Model).Select(e=>e.Id).ToHashSet();
        }
        var before=new Dictionary<ElementId,HashSet<ElementId>>();
        var impact=new List<object>();
        int total=0;
        foreach(var id in views)
        {
            if(doc.GetElement(id) is not View {IsTemplate:false} view||!view.AreGraphicsOverridesAllowed())
                throw new ToolInputException($"View {id} cannot accept filters.");
            var visible=Visible(id);
            var affected=visible.Intersect(targets).ToList();
            if(affected.Count==0)continue;
            total+=visible.Count;
            if(total>250000)throw new ToolInputException("Split this request into smaller view sets.");
            before.Add(id,visible);
            impact.Add(new{view=id.Value,count=affected.Count,sample=affected.Take(20).Select(i=>i.Value)});
        }
        if(before.Count==0)return JsonSerializer.Serialize(new{affected=0});
        var result=Commit(doc,"KR fabrication filter",preview,()=>{
            var filter=SelectionFilterElement.Create(doc,ToolInput.RequiredString(input,"name"));
            filter.SetElementIds(ids);
            foreach(var id in before.Keys)
            {
                var view=(View)doc.GetElement(id);
                view.AddFilter(filter.Id);
                view.SetFilterVisibility(filter.Id,false);
            }
            return filter.Id.Value;
        },()=>{
            foreach(var (id,prior) in before)
            {
                var current=Visible(id);
                prior.ExceptWith(targets);
                if(!current.SetEquals(prior))throw new ToolInputException($"View {id}: incomplete isolation or side effects. Check template and dependent elements.");
            }
        });
        return JsonSerializer.Serialize(new{preview,impact,filter_id=preview?(long?)null:result.Value,result.Warnings});
    }
}
