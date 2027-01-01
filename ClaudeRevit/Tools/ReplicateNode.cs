using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;

namespace ClaudeRevit.Tools;

internal sealed class ReplicateNode : IRevitTool
{
    public string Name=>"replicate_connection_node";
    public string Description=>"Trial and atomic replication of a checked managed prototype. Requires reviewed evidence, a passing preview plan_token and on-screen engineer approval. Only placements and same-type reference hosts may vary.";
    public bool RequiresTransaction=>false;
    public bool RequiresNoTurnGroup=>true;
    public bool MutatesWithoutTransaction=>true;
    public bool RequiresConfirmation=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["node_key"]=Field("string","Existing approved prototype with calculation and documentation evidence."),
        ["targets"]=NativeToolUtil.Array("object","1..25 {node_key,spec} as in upsert_connection_node."),
        ["review_views"]=NativeToolUtil.Array("integer","Six reviewed view IDs: front, side, top, section, 3D, context."),
        ["preview"]=Field("boolean","Default true. All trials rolled back."),
        ["plan_token"]=Field("string","Mandatory on apply.")},"node_key","targets","review_views");

    internal static void Guard(Document doc,IEnumerable<ElementId> ids)
    {
        var bound=ConnectionNodes.All(doc).SelectMany(n=>n.Record.Bindings.Values).Where(b=>b.Owned).Select(b=>b.UniqueId).ToHashSet();
        if(bound.Count>0&&ids.Any(id=>doc.GetElement(id) is {} e&&bound.Contains(e.UniqueId)))
            throw new ToolInputException("Managed connection parts require replicate_connection_node.");
    }

    private static string Shape(Document doc,ConnectionSpec source)
    {
        var copy=JsonSerializer.Deserialize<ConnectionSpec>(JsonSerializer.Serialize(source,ConnectionSpec.Options),ConnectionSpec.Options)!;
        double[]? first=null;
        foreach(var p in copy.Parts)
        {
            if(p.ElementId is long id)
            {
                if(p.FamilyTypeId!=null||p.AxisX!=null||p.OffsetMm!=null||p.Parameters.Count!=0||p.RelativeTo!=null||p.FaceReference!=null||p.PointMm!=null)
                    throw new ToolInputException("Reference hosts must be read-only.");
                p.ElementId=NativeToolUtil.Element(doc,id).GetTypeId().Value;
            }
            if(p.PointMm!=null)
            {
                first??=p.PointMm;
                p.PointMm=p.PointMm.Select((v,i)=>Math.Round(v-first[i],5)).ToArray();
            }
            if(p.FaceReference!=null)p.FaceReference="face";
        }
        foreach(var r in copy.Rules)if(r.FaceReference!=null)r.FaceReference="face";
        return JsonSerializer.Serialize(copy,ConnectionSpec.Options);
    }
    private static void Verify(Document doc,NodeRecord node)
    {
        var c=ConnectionNodeValidation.Check(doc,node);
        if(node.NeedsRefresh||node.LastUpdateError!=null||c.Failed+c.Incomplete!=0||c.Passed==0||
           string.IsNullOrWhiteSpace(node.Spec.CalculationEvidence)||string.IsNullOrWhiteSpace(node.Spec.DocumentationEvidence))
            throw new ToolInputException($"Failed, stale or incomplete prototype/target {node.Key}.");
        var checkedParts=node.Spec.Rules.Where(r=>r.Kind is "contact" or "bolt").SelectMany(r=>r.StackParts.Append(r.A).Append(r.B)).ToHashSet();
        if(node.Spec.Parts.Any(p=>!checkedParts.Contains(p.Key)))throw new ToolInputException("Every part needs a contact or bolt check.");
    }
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        var original=ConnectionNodes.Find(doc,ToolInput.RequiredString(input,"node_key")).Record??throw new ToolInputException("Unknown prototype.");
        Verify(doc,original);
        var template=Shape(doc,original.Spec);
        var targets=ToolInput.RequiredArray(input,"targets");
        if(targets.GetArrayLength() is <1 or >25)throw new ToolInputException("Supply 1..25 targets.");
        var views=Ids(ToolInput.RequiredArray(input,"review_views"),6).Select(id=>doc.GetElement(id) as View).ToList();
        if(views.Count!=6||views.Any(v=>v==null||v.IsTemplate)||views[3] is not ViewSection||views[4] is not View3D)
            throw new ToolInputException("Six different review views including section and 3D required.");
        var bound=original.Bindings.Values.Select(b=>ConnectionNodes.Resolve(doc,b).Id).ToHashSet();
        foreach(var view in views)
        {
            if(!FilteredElementCollector.IsViewValidForElementIteration(doc,view!.Id)||
                !new FilteredElementCollector(doc,view.Id).WhereElementIsNotElementType().Any(e=>bound.Contains(e.Id)))
                throw new ToolInputException("Each review view must show prototype elements.");
        }
        var directions=views.Take(3).Select(v=>v!.ViewDirection).ToArray();
        if(directions.SelectMany((u,i)=>directions.Skip(i+1).Select(v=>Math.Abs(u.DotProduct(v)))).Any(dot=>dot>.01))
            throw new ToolInputException("Front, side and top views must be orthogonal.");
        bool preview=Preview(input);
        if(!preview)
        {
            if(WritePlans.Check(DocKey.For(doc),Name,input)==null)throw new ToolInputException("Preview first.");
            var prompt=new TaskDialog("Проверка узла"){
                MainInstruction=$"Подтверждаете тиражирование {original.Key} (ред. {original.Revision}) на {targets.GetArrayLength()} позиций?",
                MainContent=$"{doc.Title}\n{original.Spec.CalculationEvidence}\n{original.Spec.DocumentationEvidence}\n"+string.Join(", ",views.Select(v=>v!.Name))+"\nТребуется проверка инженером нагрузок, узла и видов.",
                CommonButtons=TaskDialogCommonButtons.Yes|TaskDialogCommonButtons.No,DefaultButton=TaskDialogResult.No};
            if(prompt.Show()!=TaskDialogResult.Yes)throw new ToolInputException("Engineer approval declined.");
        }
        using var group=new TransactionGroup(doc,"Checked node replication");
        group.Start();
        var keys=new List<string>();
        var locations=new HashSet<(long,double,double,double)>();
        void Remember(NodeRecord record)
        {
            foreach(var binding in record.Bindings.Values.Where(b=>b.Owned))
            {
                var part=ConnectionNodes.Resolve(doc,binding);
                var p=ConnectionNodes.Frame(part).Origin;
                if(!locations.Add((part.GetTypeId().Value,Math.Round(p.X,6),Math.Round(p.Y,6),Math.Round(p.Z,6))))
                    throw new ToolInputException("Duplicate managed part at the same origin.");
            }
        }
        Remember(original);
        foreach(var target in targets.EnumerateArray())
        {
            ToolContext.ReportProgress(keys.Count,targets.GetArrayLength(),"Проверка узлов");
            var spec=target.GetProperty("spec").Deserialize<ConnectionSpec>(ConnectionSpec.Options)!;
            spec.OrderedParts();
            if(Shape(doc,spec)!=template)throw new ToolInputException("Prototype mismatch.");
            var args=new Dictionary<string,JsonElement>{{"node_key",target.GetProperty("node_key")},{"spec",target.GetProperty("spec")},{"expected_revision",JsonSerializer.SerializeToElement(0)},{"preview",JsonSerializer.SerializeToElement(false)}};
            new UpsertConnectionNode().Execute(args,app);
            keys.Add(ToolInput.RequiredString(args,"node_key"));
            var current=ConnectionNodes.Find(doc,keys.Last()).Record!;
            Verify(doc,current);
            Remember(current);
        }
        var final=ConnectionNodes.All(doc).ToDictionary(x=>x.Record.Key,x=>x.Record);
        foreach(var key in keys.Append(original.Key))Verify(doc,final[key]);
        ToolContext.ThrowIfCancelled();
        if(preview)group.RollBack();else if(group.Assimilate()!=TransactionStatus.Committed)throw new InvalidOperationException("Replication failed.");
        return JsonSerializer.Serialize(new{preview,keys,prototype=original.Key,original.Revision,reviewer=preview?null:app.Application.Username});
    }
}
