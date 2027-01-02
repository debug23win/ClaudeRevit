using System.IO;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;
namespace ClaudeRevit.Tools;

internal static class SteelPlacement
{
    public static Curve Axis(Document doc,Element e)
    {
        if(e is FamilyInstance f&&f.Category?.BuiltInCategory==BuiltInCategory.OST_StructuralColumns)
            return CreateAnalyticalModel.ColumnLine(doc,f);
        if(e.Category?.BuiltInCategory==BuiltInCategory.OST_StructuralFraming&&e.Location is LocationCurve c)return c.Curve;
        throw new ToolInputException("Expected a column or framing member.");
    }
    public static int End(Document doc,ElementId id,string end)
    {
        if(doc.GetElement(id) is not FamilyInstance f||f.Category?.BuiltInCategory!=BuiltInCategory.OST_StructuralColumns)
            throw new ToolInputException("Expected a structural column.");
        var curve=Axis(doc,f);
        return SteelRules.End(curve.GetEndPoint(0).Z,curve.GetEndPoint(1).Z,end);
    }
    public static void Plan(Document doc,string name,IReadOnlyDictionary<string,JsonElement> input)
    {
        if(!Preview(input)&&WritePlans.Check(DocKey.For(doc),name,input)==null)
            throw new ToolInputException("Preview first, then repeat with preview=false and plan_token.");
    }
    public static void CheckTarget(StructuralConnectionHandler h,List<ElementId> ids,ElementId type,int? end)
    {
        if(h.GetFailed()||!h.IsDetailed()||h.GetTypeId()!=type||!ids.SequenceEqual(h.GetConnectedElementIds())||
            (end.HasValue&&h.SingleElementEndIndex!=end))
            throw new ToolInputException("Connection failed or changed type, members or end. Rolled back.");
    }
}

internal sealed class CreateSteelBase:IRevitTool
{
    public string Name=>"create_steel_base";
    public string Description=>"Create a native single-column base or cap with a loaded compatible detailed type. Verify end and report actual plate/anchor geometry. Apply requires preview token.";
    public bool RequiresTransaction=>false;
    public bool MutatesWithoutTransaction=>true;
    public bool RequiresNoTurnGroup=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["column_id"]=Field("integer","Structural column."),
        ["connection_type_id"]=Field("integer","Loaded single-member detailed type."),
        ["end"]=Field("string","bottom or top."),
        ["min_edge_mm"]=Field("number","Engineer minimum axis-to-edge distance."),
        ["preview"]=Field("boolean","Default true.")},"column_id","connection_type_id","end");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        SteelPlacement.Plan(doc,Name,input);
        var column=new ElementId(ToolInput.RequiredLong(input,"column_id"));
        var type=new ElementId(ToolInput.RequiredLong(input,"connection_type_id"));
        int end=SteelPlacement.End(doc,column,ToolInput.RequiredString(input,"end"));
        if(doc.GetElement(type) is not StructuralConnectionHandlerType t||!t.IsDetailed()||t.IsCustom())throw new ToolInputException("Select a loaded detailed type.");
        if(new FilteredElementCollector(doc).OfClass(typeof(StructuralConnectionHandler)).Cast<StructuralConnectionHandler>()
            .Any(h=>h.GetConnectedElementIds().SequenceEqual([column])&&h.SingleElementEndIndex==end))
            throw new ToolInputException("A single-column joint already exists at this end.");
        var preview=Preview(input);
        SteelGeometry.Audit? audit=null;
        StructuralConnectionHandler? joint=null;
        var result=Commit(doc,"Steel column connection",preview,()=>{
            joint=StructuralConnectionHandler.Create(doc,[column],type);
            joint.SingleElementEndIndex=end;
            return joint.Id.Value;
        },()=>{
            SteelPlacement.CheckTarget(joint!,[column],type,end);
            audit=SteelGeometry.Inspect(joint!,SteelGeometry.Minimum(input));
            if(!preview&&audit.Blocked)throw new ToolInputException("Incomplete or unacceptable geometry. Inspect preview and provide min_edge_mm.");
        });
        return JsonSerializer.Serialize(new{preview,id=preview?(long?)null:result.Value,end,audit,result.Warnings});
    }
}

internal sealed class GetSteelJointParameters:IRevitTool
{
    public string Name=>"get_steel_joint_parameters";
    public string Description=>"Read actual Advance Steel type filer keys and typed native values, subelement IDs/categories and Revit parameters. Preserve exact keys and original units.";
    public bool RequiresTransaction=>false;
    public InputSchema InputSchema=>Schema(new(){["connection_id"]=Field("integer","Native detailed connection.")},"connection_id");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var h=SteelGeometry.Joint(Doc(app),ToolInput.RequiredLong(input,"connection_id"));
        Dictionary<string,object>? parameters=null;
        string? unavailable=null;
        try{parameters=SteelBridge.Parameters(h);}
        catch(ToolInputException e){unavailable=e.Message;}
        var parts=h.GetSubelements().Select(p=>new{p.UniqueId,category=p.Category?.Name,parameters=p.GetAllParameters().Select(id=>{
            var v=p.GetParameterValue(id);
            return new{id=id.Value,name=h.Document.GetElement(id)?.Name??((BuiltInParameter)id.Value).ToString(),
                value=v switch{DoubleParameterValue d=>(object)d.Value,IntegerParameterValue i=>i.Value,StringParameterValue s=>s.Value,ElementIdParameterValue el=>el.Value.Value,_=>null}};
        }).ToArray()}).ToArray();
        return JsonSerializer.Serialize(new{type_id=h.GetTypeId().Value,h.OverrideTypeParams,parameters,unavailable,parts,
            units="Revit subelements in internal units. Filer fields retain provider units, verify against Steel dialog."});
    }
}

internal sealed class EditSteelJoint:IRevitTool
{
    public string Name=>"edit_steel_joint";
    public string Description=>"Edit a private duplicate of a native Steel type via its Advance Steel filer. Use exact discovered field keys and native units. Check readback and geometry after commit. Roll back failures.";
    public bool RequiresTransaction=>false;
    public bool RequiresNoTurnGroup=>true;
    public bool MutatesWithoutTransaction=>true;
    public bool InvalidatesCatalog=>true;
    public bool RequiresConfirmation=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["connection_id"]=Field("integer","Native connection with no instance overrides."),
        ["changes"]=Any("Object of exact keys from get_steel_joint_parameters and typed values."),
        ["classification_only"]=Field("boolean","Explicit text-only grade/class change. Requires unchanged geometry and matching readback."),
        ["type_name"]=Field("string","Unique name for the private type."),
        ["min_edge_mm"]=Field("number","Engineer-approved minimum distance from axis."),
        ["preview"]=Field("boolean","Default true. Apply with plan_token.")},"connection_id","changes","type_name");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        SteelPlacement.Plan(doc,Name,input);
        bool preview=Preview(input);
        var joint=SteelGeometry.Joint(doc,ToolInput.RequiredLong(input,"connection_id"));
        var type=(StructuralConnectionHandlerType)doc.GetElement(joint.GetTypeId());
        var ids=joint.GetConnectedElementIds().ToList();
        int? end=ids.Count==1?joint.SingleElementEndIndex:null;
        var minimum=SteelGeometry.Minimum(input);
        var before=SteelGeometry.Inspect(joint,minimum);
        var provenance=ModelProvenance.Read(joint);
        var parameters=SteelBridge.Parameters(joint);
        var changes=ToolInput.Required(input,"changes");
        var classification=ToolInput.Flag(input,"classification_only");
        if(classification&&changes.EnumerateObject().Any(p=>p.Value.ValueKind!=JsonValueKind.String))
            throw new ToolInputException("Only text classifications support unchanged geometry.");
        Dictionary<string,object>? desired=null;
        SteelGeometry.Audit? after=null;
        StructuralConnectionHandlerType? edited=null;
        var result=Commit(doc,"Edit Steel joint",preview,()=>{
            edited=(StructuralConnectionHandlerType)type.Duplicate(ToolInput.RequiredString(input,"type_name"));
            desired=SteelBridge.Parameters(joint,changes,edited);
            var replacement=joint.ChangeTypeId(edited.Id);
            if(replacement!=ElementId.InvalidElementId)joint=SteelGeometry.Joint(doc,replacement.Value);
            if(end.HasValue)joint.SingleElementEndIndex=end.Value;
            if(provenance.HasValue)ModelProvenance.Write(joint,provenance.Value);
            return joint.Id.Value;
        },()=>{
            SteelPlacement.CheckTarget(joint,ids,edited!.Id,end);
            var actual=SteelBridge.Parameters(joint);
            foreach(var p in changes.EnumerateObject())
                if(!actual.TryGetValue(p.Name,out var v)||!Equals(v,desired![p.Name]))throw new ToolInputException("Steel readback mismatch: "+p.Name);
            after=SteelGeometry.Inspect(joint,minimum);
            bool sameGeometry=before.Signature()==after.Signature();
            if(!preview&&(after.Blocked||sameGeometry!=classification||changes.EnumerateObject().All(p=>Equals(parameters[p.Name],desired![p.Name]))))
                throw new ToolInputException("Geometry check failed, unchanged values or blocked distances. No edit retained.");
        });
        return JsonSerializer.Serialize(new{preview,id=preview?(long?)null:result.Value,before,after,
            geometry_changed=before.Signature()!=after!.Signature(),fields=changes.EnumerateObject().Select(p=>new{p.Name,previous=parameters[p.Name],current=p.Value}),result.Warnings});
    }
}

internal sealed class AuditSteelConnections:IRevitTool
{
    public string Name=>"audit_steel_connections";
    public string Description=>"Inspect built plate and fastener solids, measure cylindrical axes against exterior plate profiles, flag edge breakouts and unknown geometry. No structural certification.";
    public bool RequiresTransaction=>false;
    public InputSchema InputSchema=>Schema(new(){
        ["connection_ids"]=NativeToolUtil.Array("integer","Up to 50 detailed connections."),
        ["min_edge_mm"]=Field("number","Required for passing a fastener check. Axis to edge, mm.")},"connection_ids");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        var ids=Ids(ToolInput.RequiredArray(input,"connection_ids"),50);
        var reports=new List<SteelGeometry.Audit>();
        foreach(var id in ids)
        {
            ToolContext.ReportProgress(reports.Count,ids.Count,"Геометрия стальных узлов");
            reports.Add(SteelGeometry.Inspect(SteelGeometry.Joint(doc,id.Value),SteelGeometry.Minimum(input)));
        }
        return JsonSerializer.Serialize(new{reports,blocked=reports.Count(r=>r.Blocked),scope="Solid geometry and perpendicular cylindrical shafts only. Review welds, slotted holes and capacity separately."});
    }
}
