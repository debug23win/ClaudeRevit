using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace ClaudeRevit.Tools;

public sealed class CreateStructuralConnection : IRevitTool
{
    public string Name => "create_structural_connection";
    public string Description => "Preferred steel-node tool: create a native StructuralConnectionHandler linking actual structural members. Inspect inspect_structural_capabilities/list_structural_connection_types first. connection_type_id selects a compatible loaded detailed connection; omit only when a generic logical link is explicitly wanted (no fabrication geometry). Generic Model family parts are not structural members. Verify generated geometry. Does not certify joint design. One Undo call.";
    public bool RequiresTransaction => true;
    public InputSchema InputSchema => NativeToolUtil.Schema(new()
    {
        ["end"]=NativeToolUtil.Field("string","For a single column only, bottom or top. Requires compatible detailed type."),
        ["member_ids"]=NativeToolUtil.Array("integer","1..10 native structural column/framing member IDs."),
        ["connection_type_id"]=NativeToolUtil.Field("integer","Optional loaded StructuralConnectionHandlerType from list_structural_connection_types.")
    },"member_ids");
    public void Preflight(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=NativeToolUtil.Doc(app);var ids=NativeToolUtil.Ids(ToolInput.Required(input, "member_ids"),10);
        if(ids.Count==1)
        {
            if(!input.ContainsKey("connection_type_id"))throw new ToolInputException("One column needs a compatible detailed type.");
            SteelPlacement.End(doc,ids[0],ToolInput.RequiredString(input,"end"));
        }
        else if(input.ContainsKey("end"))throw new ToolInputException("end only applies to a single column.");
        foreach(var id in ids)
        {
            var e=NativeToolUtil.Element(doc,id.Value);
            if(e is not FamilyInstance||e.Category?.Id.Value is not ((long)BuiltInCategory.OST_StructuralColumns) and not ((long)BuiltInCategory.OST_StructuralFraming))throw new ToolInputException("Member must be a native structural column or beam.");
        }
        if(input.TryGetValue("connection_type_id",out var type)&&NativeToolUtil.Element(doc,type.GetInt64()) is not StructuralConnectionHandlerType)throw new ToolInputException("connection_type_id is not a native connection type.");
    }
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        Preflight(input,app);var doc=NativeToolUtil.Doc(app);var ids=NativeToolUtil.Ids(ToolInput.Required(input, "member_ids"),10);
        var detailed=input.TryGetValue("connection_type_id",out var type);
        var connection=detailed?StructuralConnectionHandler.Create(doc,ids,new ElementId(type.GetInt64())):StructuralConnectionHandler.CreateGenericConnection(doc,ids);
        if(ids.Count==1)connection.SingleElementEndIndex=SteelPlacement.End(doc,ids[0],ToolInput.RequiredString(input,"end"));
        doc.Regenerate();
        if(ids.Count==1&&(!connection.IsDetailed()||connection.GetFailed()||connection.SingleElementEndIndex!=SteelPlacement.End(doc,ids[0],ToolInput.RequiredString(input,"end"))))
            throw new ToolInputException("Incompatible single-member connection type or end.");
        return Services.Json.Serialize(new { id=connection.Id.Value,representation="native StructuralConnectionHandler",connected_element_ids=connection.GetConnectedElementIds().Select(i=>i.Value).ToArray(),
            requested_detailed_type=detailed,warnings=detailed?Array.Empty<string>():new[]{"Generic logical connection: no plate/bolt fabrication geometry was generated."} });
    }
}

public sealed class ListStructuralConnectionTypes : IRevitTool
{
    public string Name=>"list_structural_connection_types";
    public string Description=>"List loaded native structural connection types by ID/name. An empty catalog means no detailed connection package is loaded; generic logical links remain available. Does not load commercial fabrication packages.";
    public bool RequiresTransaction=>false;
    public InputSchema InputSchema=>NativeToolUtil.Schema(new());
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)=>Services.Json.Serialize(new
    { types=new FilteredElementCollector(NativeToolUtil.Doc(app)).OfClass(typeof(StructuralConnectionHandlerType)).Cast<StructuralConnectionHandlerType>().Select(t=>new {id=t.Id.Value,name=t.Name}).ToArray() });
}
