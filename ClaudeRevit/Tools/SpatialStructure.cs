using Autodesk.Revit.DB.Structure;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;

namespace ClaudeRevit.Tools;

internal sealed class SpatialStructure : IRevitTool
{
    public string Name=>"create_spatial_structure";
    public string Description=>"Native arc ribs, adaptive shell/precast panels or tendon paths with mapped family parameters. Explicit grid in mm. Tendons model geometry only. Use create_rebar_geometry free_form for bars.";
    public bool RequiresTransaction=>false;
    public bool MutatesWithoutTransaction=>true;
    public bool RequiresNoTurnGroup=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["mode"]=Field("string","ribs, shell, precast, tendon or rebar"),
        ["type_id"]=Field("integer","Structural framing type for ribs. Otherwise an adaptive family type."),
        ["level_id"]=Field("integer","Required for ribs."),
        ["grid_mm"]=Any("Rectangular rows of XYZ vertices. Ribs: start,mid,end per row. Shell/precast: four consecutive corners per cell. Tendon/rebar: one path per row."),
        ["host_id"]=Field("integer","Rebar host."),
        ["bar_type_name"]=Field("string","Rebar type."),
        ["parameters"]=NativeToolUtil.Array("object","Approved instance values {name,value,unit:internal|mm} including prestress when supported by the family."),
        ["provenance"]=Any("Sources and dimensions."),
        ["preview"]=Field("boolean","Default true.")},"mode","grid_mm");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        string mode=ToolInput.RequiredString(input,"mode");
        var rows=ToolInput.RequiredArray(input,"grid_mm");
        if(rows.GetArrayLength() is <1 or >200||rows.EnumerateArray().Any(r=>r.GetArrayLength() is <2 or >100))throw new ToolInputException("Supply 1..200 rows of 2..100 points.");
        if(mode=="rebar")
        {
            var tool=new CreateRebarGeometry();
            if(!ToolPolicy.IsEnabled(tool))throw new ToolInputException("Rebar disabled.");
            var args=input.ToDictionary(p=>p.Key,p=>p.Value);
            args["mode"]=JsonSerializer.SerializeToElement("free_form");
            args["bars_mm"]=rows;
            return tool.Execute(args,app);
        }
        if(mode is not ("ribs" or "shell" or "precast" or "tendon"))throw new ToolInputException("Unknown mode.");
        var grid=rows.EnumerateArray().Select(r=>r.EnumerateArray().Select(v=>Point(v)).ToArray()).ToArray();
        var symbol=NativeToolUtil.Element(doc,ToolInput.RequiredLong(input,"type_id")) as FamilySymbol??throw new ToolInputException("FamilySymbol required.");
        var paths=new List<XYZ[]>();
        if(mode is "shell" or "precast")
        {
            if(grid.Length<2||grid.Any(r=>r.Length!=grid[0].Length)||(grid.Length-1)*(grid[0].Length-1)>200)throw new ToolInputException("Supply a rectangular grid up to 200 cells.");
            for(int i=1;i<grid.Length;i++)
                for(int j=1;j<grid[i].Length;j++)
                    paths.Add([grid[i-1][j-1],grid[i-1][j],grid[i][j],grid[i][j-1]]);
        }
        else paths.AddRange(grid);
        Level? level=null;
        if(mode=="ribs")
        {
            if(symbol.Category.Id.Value!=(long)BuiltInCategory.OST_StructuralFraming||paths.Any(r=>r.Length!=3))throw new ToolInputException("Arc ribs require a framing type and triples.");
            level=NativeToolUtil.Element(doc,ToolInput.RequiredLong(input,"level_id")) as Level??throw new ToolInputException("Level required.");
        }
        var parameters=input.TryGetValue("parameters",out var raw)?raw.Deserialize<List<ConnectionParameter>>(ConnectionSpec.Options)??[]:new List<ConnectionParameter>();
        if(parameters.Any(p=>p.ValueFrom!=null||p.Unit is not ("internal" or "mm")))throw new ToolInputException("Explicit parameter values only.");
        var preview=Preview(input);
        var created=new List<ElementId>();
        var result=Commit(doc,"Spatial "+mode,preview,()=>{
            if(!symbol.IsActive){symbol.Activate();doc.Regenerate();}
            foreach(var points in paths)
            {
                ToolContext.ReportProgress(created.Count,paths.Count,mode);
                FamilyInstance instance;
                if(mode=="ribs")
                    instance=doc.Create.NewFamilyInstance(Arc.Create(points[0],points[2],points[1]),symbol,level,StructuralType.Beam);
                else
                {
                    instance=AdaptiveComponentInstanceUtils.CreateAdaptiveComponentInstance(doc,symbol);
                    var ids=AdaptiveComponentInstanceUtils.GetInstancePlacementPointElementRefIds(instance);
                    if(ids.Count!=points.Length)throw new ToolInputException("Adaptive point count differs from supplied path.");
                    for(int i=0;i<ids.Count;i++)((ReferencePoint)doc.GetElement(ids[i])).Position=points[i];
                }
                ConnectionNodes.Parameters(instance,parameters,new Dictionary<string,Element>());
                ModelProvenance.Write(instance,new{generator=mode,points_mm=points.Select(Mm),provenance=input.TryGetValue("provenance",out var p)?p:(JsonElement?)null});
                created.Add(instance.Id);
            }
            return created.Count;
        },()=>{
            for(int i=0;i<created.Count;i++)
            {
                ToolContext.ThrowIfCancelled();
                if(doc.GetElement(created[i]) is not FamilyInstance fi||fi.GetTypeId()!=symbol.Id)throw new ToolInputException("Instance/type mismatch.");
                if(mode=="ribs")
                {
                    if(fi.Location is not LocationCurve c||c.Curve is not Arc arc||paths[i].Any(p=>arc.Distance(p)>.1/Units.MmPerFoot))
                        throw new ToolInputException("Rib placement mismatch.");
                }
                else
                {
                    var points=AdaptiveComponentInstanceUtils.GetInstancePlacementPointElementRefIds(fi);
                    if(points.Count!=paths[i].Length||points.Where((id,j)=>((ReferencePoint)doc.GetElement(id)).Position.DistanceTo(paths[i][j])>.1/Units.MmPerFoot).Any())
                        throw new ToolInputException("Adaptive placement mismatch.");
                }
            }
        });
        return JsonSerializer.Serialize(new{preview,count=result.Value,ids=preview?null:created.Select(i=>i.Value),result.Warnings,analysis="Geometry only. Prestress and load transfer require engineering review."});
    }
}
