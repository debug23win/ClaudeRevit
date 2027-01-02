using System.Security.Cryptography;
using System.Text;
using Autodesk.Revit.DB.ExtensibleStorage;
using System.IO;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;
namespace ClaudeRevit.Tools;

// The library belongs to the model. It stores references and evidence, never live API objects.
internal sealed class SteelSolutions:IRevitTool
{
    public string Name=>"steel_solution_library";
    public string Description=>"List checked steel prototypes saved in this model, or save a named reviewed prototype with load/design reference. Requires explicit human confirmation. Changes invalidate reuse.";
    public bool RequiresTransaction=>false;
    public bool MutatesWithoutTransaction=>true;
    public bool RequiresNoTurnGroup=>true;
    public bool RequiresConfirmation=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["connection_id"]=Field("integer","Omit to list. Supply to audit and approve."),
        ["name"]=Field("string","Unique solution name."),
        ["design_reference"]=Field("string","Engineer-provided design/load document and revision."),
        ["min_edge_mm"]=Field("number","Engineer minimum axis-to-edge distance."),
        ["preview"]=Field("boolean","Default true.")});

    private static readonly Guid Key=new("9ef956c9-fc18-4886-9e28-4e02ac78a6cc");
    internal sealed record Solution(string Name,string Joint,string Evidence,string Reviewer,DateTime Utc,double Edge,string Stamp);
    internal static IEnumerable<Solution> All(Document doc)
    {
        var schema=Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(Key);
        if(schema==null)yield break;
        foreach(DataStorage store in new FilteredElementCollector(doc).OfClass(typeof(DataStorage)))
        {
            var data=store.GetEntity(schema);
            if(data.IsValid())yield return JsonSerializer.Deserialize<Solution>(data.Get<string>(schema.GetField("Solution")))!;
        }
    }
    internal static string Stamp(StructuralConnectionHandler h)
    {
        var doc=h.Document;
        var members=h.GetConnectedElementIds().Select(id=>doc.GetElement(id)).Select(e=>new{e.UniqueId,e.VersionGuid,type=doc.GetElement(e.GetTypeId())?.VersionGuid});
        var raw=JsonSerializer.Serialize(new{h.UniqueId,h.VersionGuid,type=doc.GetElement(h.GetTypeId()).VersionGuid,members});
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }
    internal static void Confirm(string title,string detail)
    {
        if(ToolDispatcher.ForceSuppress||BenchmarkRunner.IsRunning)throw new ToolInputException("Engineer review unavailable during benchmarks.");
        var prompt=new TaskDialog("Сталь · Подтверждение инженера"){
            MainInstruction=title,MainContent=detail,CommonButtons=TaskDialogCommonButtons.Yes|TaskDialogCommonButtons.No,DefaultButton=TaskDialogResult.No};
        if(prompt.Show()!=TaskDialogResult.Yes)throw new ToolInputException("Engineer declined.");
    }
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        var rows=All(doc).ToList();
        if(!input.ContainsKey("connection_id"))
            return JsonSerializer.Serialize(new{solutions=rows.Select(r=>{
                var h=doc.GetElement(r.Joint) as StructuralConnectionHandler;
                return new{r.Name,r.Evidence,r.Reviewer,r.Utc,r.Edge,id=h?.Id.Value,stale=h==null||Stamp(h)!=r.Stamp};
            })});
        SteelPlacement.Plan(doc,Name,input);
        var preview=Preview(input);
        var joint=SteelGeometry.Joint(doc,ToolInput.RequiredLong(input,"connection_id"));
        if(SteelRules.IsPrototype(ModelProvenance.Read(joint)))
            throw new ToolInputException("не проверено — drawing prototypes cannot be approved or replicated. Create a design joint from reviewed loads first.");
        if(joint.OverrideTypeParams)throw new ToolInputException("Use a dedicated type instead of instance overrides.");
        var name=ToolInput.RequiredString(input,"name");
        var design=ToolInput.RequiredString(input,"design_reference");
        if(name.Length>120||design.Length>2000||rows.Any(r=>r.Name==name))throw new ToolInputException("Use a unique short name and design reference.");
        var minimum=SteelGeometry.Minimum(input);
        var audit=SteelGeometry.Inspect(joint,minimum);
        if(audit.Blocked)throw new ToolInputException("Incomplete or failed geometry. Inspect audit_steel_connections and min_edge_mm.");
        var record=new Solution(name,joint.UniqueId,design,app.Application.Username,DateTime.UtcNow,minimum,Stamp(joint));
        if(!preview)
        {
            Confirm($"Согласовать узел {name} для тиражирования?",$"{doc.Title} · ID {joint.Id}\n{design}\nОтступ от оси до края ≥ {minimum} мм. Проверьте расчёт и виды узла.");
            Commit(doc,"Approve steel prototype",false,()=>{
                var schema=Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(Key);
                if(schema==null)
                {
                    var builder=new SchemaBuilder(Key);
                    builder.SetSchemaName("ClaudeRevitSteelSolution");
                    builder.SetReadAccessLevel(AccessLevel.Public);builder.SetWriteAccessLevel(AccessLevel.Public);
                    builder.AddSimpleField("Solution",typeof(string));
                    schema=builder.Finish();
                }
                var entity=new Entity(schema);
                entity.Set(schema.GetField("Solution"),JsonSerializer.Serialize(record));
                DataStorage.Create(doc).SetEntity(entity);
                return true;
            });
        }
        return JsonSerializer.Serialize(new{preview,record,audit});
    }
}

internal sealed class ReplicateSteelConnections:IRevitTool
{
    public string Name=>"replicate_steel_connections";
    public string Description=>"Replicate an approved native type onto ordered same-section members. Recheck each instance after commit. Atomic preview, plan token and engineer approval required.";
    public bool RequiresTransaction=>false;
    public bool MutatesWithoutTransaction=>true;
    public bool RequiresNoTurnGroup=>true;
    public bool RequiresConfirmation=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["solution"]=Field("string","Exact steel_solution_library name."),
        ["targets"]=NativeToolUtil.Array("object","1..50 {member_ids:[...]} ordered like prototype. For columns the same physical end is used."),
        ["preview"]=Field("boolean","Default true.")},"solution","targets");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        SteelPlacement.Plan(doc,Name,input);
        bool preview=Preview(input);
        var solution=SteelSolutions.All(doc).SingleOrDefault(s=>s.Name==ToolInput.RequiredString(input,"solution"))
            ??throw new ToolInputException("Approve a prototype in steel_solution_library first.");
        if(doc.GetElement(solution.Joint) is not StructuralConnectionHandler source||source.OverrideTypeParams||SteelRules.IsPrototype(ModelProvenance.Read(source))||
            solution.Stamp!=SteelSolutions.Stamp(source))throw new ToolInputException("Prototype changed. Recheck and approve a new revision.");
        var audit=SteelGeometry.Inspect(source,solution.Edge);
        if(audit.Blocked)throw new ToolInputException("Prototype no longer passes.");
        var type=source.GetTypeId();
        var members=source.GetConnectedElementIds();
        var sections=members.Select(id=>doc.GetElement(id).GetTypeId()).ToArray();
        string? end=members.Count==1?(source.SingleElementEndIndex==SteelPlacement.End(doc,members[0],"top")?"top":"bottom"):null;
        static string Position(IEnumerable<ElementId> ids,int? end)=>string.Join(",",ids.Select(i=>i.Value).Order())+"/"+end;
        var occupied=new HashSet<string>();
        foreach(StructuralConnectionHandler h in new FilteredElementCollector(doc).OfClass(typeof(StructuralConnectionHandler)))
        {
            var ids=h.GetConnectedElementIds();
            occupied.Add(Position(ids,ids.Count==1?h.SingleElementEndIndex:null));
        }
        var raw=ToolInput.RequiredArray(input,"targets");
        if(raw.GetArrayLength() is <1 or >50)throw new ToolInputException("Provide 1..50 targets.");
        var targets=raw.EnumerateArray().Select(t=>{
            var ids=Ids(t.GetProperty("member_ids"),10);
            if(ids.Count!=sections.Length||!sections.SequenceEqual(ids.Select(id=>NativeToolUtil.Element(doc,id.Value).GetTypeId())))
                throw new ToolInputException("Member order, section or count differs from approved solution.");
            int? at=end==null?null:SteelPlacement.End(doc,ids[0],end);
            if(!occupied.Add(Position(ids,at)))throw new ToolInputException("Duplicate or occupied joint position.");
            return (ids,at);
        }).ToArray();
        if(!preview)SteelSolutions.Confirm($"Тиражировать {solution.Name} на {targets.Length} позиций?", $"{doc.Title}\n{solution.Evidence}\nПрототип {source.Id}, проверил {solution.Reviewer}.\nID элементов по позициям: {string.Join("; ",targets.Select(t=>string.Join(",",t.ids.Select(id=>id.Value))))}. Проверьте применимость решения и нагрузки.");
        var created=new List<StructuralConnectionHandler>();
        var checks=new List<object>();
        var result=Commit(doc,"Replicate steel connections",preview,()=>{
            foreach(var target in targets)
            {
                ToolContext.ReportProgress(created.Count,targets.Length,"Стальные соединения");
                var h=StructuralConnectionHandler.Create(doc,target.ids,type);
                if(target.at.HasValue)h.SingleElementEndIndex=target.at.Value;
                created.Add(h);
            }
            return created.Select(h=>h.Id.Value).ToArray();
        },()=>{
            for(int i=0;i<created.Count;i++)
            {
                ToolContext.ReportProgress(i,created.Count,"Проверка соединений");
                var h=created[i];
                SteelPlacement.CheckTarget(h,targets[i].ids,type,targets[i].at);
                var check=SteelGeometry.Inspect(h,solution.Edge);
                var match=check.Bodies.Select(b=>(b.Category,b.VolumeMm3)).Order().SequenceEqual(audit.Bodies.Select(b=>(b.Category,b.VolumeMm3)).Order());
                if(check.Blocked||!match||!SteelRules.SameEdges(
                    audit.Edges.Select(e=>(e.DiameterMm,e.AxisToEdgeMm)),
                    check.Edges.Select(e=>(e.DiameterMm,e.AxisToEdgeMm)))||h.OverrideTypeParams)
                    throw new ToolInputException($"Target {i+1} failed geometry validation. Batch rolled back.");
                checks.Add(new{target=i+1,members=targets[i].ids.Select(id=>id.Value),solids=check.Bodies.Length,check.Edges});
            }
        });
        return JsonSerializer.Serialize(new{preview,checks,created_ids=preview?null:result.Value,result.Warnings});
    }
}
