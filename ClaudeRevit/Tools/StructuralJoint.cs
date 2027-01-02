using Autodesk.Revit.DB.Structure;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;

namespace ClaudeRevit.Tools;

internal sealed class StructuralJoint : IRevitTool
{
    public string Name=>"structural_joint";
    public string Description=>"Plan, create and inspect steel or RC joints. Checks surrounding access envelope candidates, creates six review views. Use mode=drawing_prototype for unverified steel geometry without loads. Design mode requires engineer loads and stiffness. Fabrication and anchorage need review.";
    public bool RequiresTransaction=>false;
    public bool RequiresNoTurnGroup=>true;
    public bool InvalidatesCatalog=>true;
    public bool MutatesWithoutTransaction=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["action"]=Field("string","plan, create_steel, create_rc, details or audit"),
        ["member_ids"]=NativeToolUtil.Array("integer","1..10 elements, include relevant plates/inserts for local bounds."),
        ["end"]=Field("string","For one column with a compatible detailed type: bottom or top."),
        ["center_mm"]=NativeToolUtil.Array("number","Joint center XYZ, internal coordinates."),
        ["radius_mm"]=Field("number","Half-width of installation space, default 500."),
        ["connection_name"]=Field("string","Exact native type name or Autodesk command/GUID. Automatically load a missing unambiguous type inside the preview transaction."),
        ["connection_type_id"]=Field("integer","Detailed native steel type for create_steel."),
        ["node_key"]=Field("string","For create_rc or saved managed node audit."),
        ["spec"]=Any("RC insert, anchor and member spec per upsert_connection_node with calculation_evidence."),
        ["mode"]=Field("string","design (default) or drawing_prototype, only for steel."),
        ["drawing_reference"]=Field("string","Drawing number, revision or source if known."),
        ["loads"]=Field("string","Design actions with units and source."),["stiffness"]=Field("string","Approved stiffness assumption."),
        ["preview"]=Field("boolean","Default true.")},"action","member_ids","center_mm");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        var action=ToolInput.RequiredString(input,"action");
        var ids=Ids(ToolInput.RequiredArray(input,"member_ids"),10);
        if(ids.Count<2&&action=="create_rc")throw new ToolInputException("RC joints require two or more members.");
        var center=Point(input["center_mm"]);
        var r=(ToolInput.OptionalDouble(input,"radius_mm")??500)/Units.MmPerFoot;
        if(!double.IsFinite(r)||r is <0.05 or >100)throw new ToolInputException("Invalid installation radius.");
        var d=new XYZ(r,r,r);
        using var outline=new Outline(center-d,center+d);
        var nearby=new FilteredElementCollector(doc).WhereElementIsNotElementType().Excluding(ids)
            .WherePasses(new BoundingBoxIntersectsFilter(outline)).Take(201).Select(e=>e.Id).ToList();
        var members=ids.Select(id=>NativeToolUtil.Element(doc,id.Value)).ToList();
        bool preview=Preview(input);
        if(action is "plan" or "audit")
        {
            var node=input.ContainsKey("node_key")?ConnectionNodes.Find(doc,ToolInput.RequiredString(input,"node_key")).Record??throw new ToolInputException("Unknown node."):null;
            return JsonSerializer.Serialize(new{members=members.Select(m=>new{id=m.Id.Value,actual=DrawingCheckpoint.Read(m)}),
                clearance_candidates=nearby.Take(200).Select(i=>i.Value),truncated=nearby.Count>200,
                detailed_types=new FilteredElementCollector(doc).OfClass(typeof(StructuralConnectionHandlerType)).Cast<StructuralConnectionHandlerType>().Take(100).Select(t=>new{id=t.Id.Value,t.Name}),
                validation=node==null?null:ConnectionNodeValidation.Check(doc,node),
                checklist=new[]{"load path and stiffness","plate contact, bolt bores, weld access","anchor embedment, cover and reinforcement interference","review six views"},
                status="review_required",scope="Axis-aligned envelope only. Verify actual tool access."});
        }
        if(action=="details")
        {
            if(!ToolPolicy.IsEnabled(new CreateSection()))throw new ToolInputException("Views disabled.");
            var result=Commit(doc,"Joint views",preview,()=>{
                var types=new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().ToList();
                var section=types.First(t=>t.ViewFamily==ViewFamily.Section).Id;
                long Cut(XYZ direction,XYZ up,double size,double depth)
                {
                    var t=Transform.Identity;
                    t.Origin=center;t.BasisZ=direction;t.BasisY=up;t.BasisX=up.CrossProduct(direction);
                    var box=new BoundingBoxXYZ{Transform=t,Min=new XYZ(-size,-size,-depth),Max=new XYZ(size,size,size)};
                    var view=ViewSection.CreateSection(doc,section,box);
                    view.Scale=10;
                    return view.Id.Value;
                }
                var iso=View3D.CreateIsometric(doc,types.First(t=>t.ViewFamily==ViewFamily.ThreeDimensional).Id);
                iso.SetSectionBox(new BoundingBoxXYZ{Min=center-d,Max=center+d});
                return new[]{Cut(XYZ.BasisY,XYZ.BasisZ,r,r),Cut(XYZ.BasisX,XYZ.BasisZ,r,r),
                    Cut(-XYZ.BasisZ,XYZ.BasisY,r,r),Cut(XYZ.BasisY,XYZ.BasisZ,r,0),iso.Id.Value,Cut(XYZ.BasisY,XYZ.BasisZ,4*r,4*r)};
            });
            return JsonSerializer.Serialize(new{preview,review_views=preview?null:result.Value,result.Warnings});
        }
        var mode=Text(input,"mode","design");
        bool prototype=SteelRules.Prototype(mode,action);
        if(prototype)SteelPlacement.Plan(doc,Name,input);
        var loads=prototype?null:ToolInput.RequiredString(input,"loads");
        var stiffness=prototype?null:ToolInput.RequiredString(input,"stiffness");
        if(action=="create_rc")
        {
            var spec=input["spec"].Deserialize<ConnectionSpec>(ConnectionSpec.Options)!;
            spec.OrderedParts();
            if(ids.Any(id=>!spec.Parts.Any(p=>p.ElementId==id.Value))||spec.Rules.Count==0||string.IsNullOrWhiteSpace(spec.CalculationEvidence))
                throw new ToolInputException("Bind members, supply interface rules and calculation evidence.");
            spec.CalculationEvidence+=$" | {loads} | {stiffness}";
            var args=input.ToDictionary(k=>k.Key,k=>k.Value);
            args["spec"]=JsonSerializer.SerializeToElement(spec,ConnectionSpec.Options);
            args["expected_revision"]=JsonSerializer.SerializeToElement(0);
            args["require_valid"]=JsonSerializer.SerializeToElement(true);
            return new UpsertConnectionNode().Execute(args,app);
        }
        if(action!="create_steel"||!ToolPolicy.IsEnabled(new CreateStructuralConnection()))
            throw new ToolInputException("Select an enabled steel creation command.");
        var connectionName=Text(input,"connection_name").Trim();
        long typeId=input.TryGetValue("connection_type_id",out var explicitType)?explicitType.GetInt64():0;
        if((typeId==0)==(connectionName.Length==0))throw new ToolInputException("Specify connection_type_id or connection_name.");
        SteelBridge.PaletteItem? missing=null;
        if(typeId==0)
        {
            var loaded=SteelCatalog.Types(doc);
            var matches=loaded.Where(t=>t.Name.Equals(connectionName,StringComparison.OrdinalIgnoreCase)).ToList();
            if(matches.Count==0)
            {
                var options=SteelBridge.Palette().Where(p=>Guid.TryParse(connectionName,out var guid)?p.Guid==guid:
                    string.Equals(connectionName,p.Command,StringComparison.OrdinalIgnoreCase)||
                    string.Equals(connectionName,p.Name,StringComparison.OrdinalIgnoreCase)).DistinctBy(p=>p.Guid).ToList();
                if(options.Count!=1)throw new ToolInputException("Use load_steel_connections to resolve the exact Autodesk command.");
                matches=loaded.Where(t=>t.Guid==options[0].Guid).ToList();
                if(matches.Count==0)missing=options[0];
            }
            if(matches.Count>1)throw new ToolInputException("Several variants. Choose the matching connection_type_id.");
            if(matches.Count==1)typeId=matches[0].Id;
        }
        var status=prototype?"не проверено":"review_required";
        var drawing=Text(input,"drawing_reference");
        long created=0;
        SteelGeometry.Audit? audit=null;
        var steel=Commit(doc,"Steel joint",preview,()=>{
            if(missing!=null)
            {
                if(!ToolPolicy.IsEnabled(new LoadSteelConnections()))throw new ToolInputException("Loading connections disabled.");
                var title=string.IsNullOrWhiteSpace(missing.Name)?missing.Command:missing.Name;
                var t=StructuralConnectionHandlerType.Create(doc,title,missing.Guid,title);
                if(!t.IsDetailed()||t.ConnectionGuid!=missing.Guid)throw new ToolInputException("Unexpected loaded connection.");
                typeId=t.Id.Value;
            }
            var args=input.ToDictionary(p=>p.Key,p=>p.Value);
            args["connection_type_id"]=JsonSerializer.SerializeToElement(typeId);
            using var raw=JsonDocument.Parse(new CreateStructuralConnection().Execute(args,app));
            created=raw.RootElement.GetProperty("id").GetInt64();
            var joint=SteelGeometry.Joint(doc,created);
            ModelProvenance.Write(joint,new{generator="steel_joint",mode,status,drawing,loads,stiffness});
            if(prototype)
            {
                joint.CodeCheckingStatus=StructuralConnectionCodeCheckingStatus.NotCalculated;
                var label=new FilteredElementCollector(doc).OfClass(typeof(StructuralConnectionApprovalType))
                    .FirstOrDefault(t=>t.Name==status)??StructuralConnectionApprovalType.Create(doc,status);
                joint.ApprovalTypeId=label.Id;
                var note=joint.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                if(note is {IsReadOnly:false})note.Set($"КМ · {status} · {drawing}");
            }
            return created;
        },()=>{
            var h=SteelGeometry.Joint(doc,created);
            SteelPlacement.CheckTarget(h,ids,new ElementId(typeId),
                ids.Count==1?SteelPlacement.End(doc,ids[0],Text(input,"end")):null);
            audit=SteelGeometry.Inspect(h,0);
            if(prototype&&audit.Bodies.Length==0&&!preview)
                throw new ToolInputException("No physical prototype geometry generated.");
        });
        return JsonSerializer.Serialize(new{preview,id=preview?(long?)null:steel.Value,steel.Warnings,status,mode,drawing,audit,temporary_ids=preview,loaded_type=missing?.Name});
    }
}
