using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;

namespace ClaudeRevit.Tools;

internal sealed class ProjectDashboard : IRevitTool
{
    public string Name=>"project_dashboard";
    public string Description=>"Live document, dirty state, revision, preview plans, jobs, checkpoints and PDF receipts. select_unknown highlights structural elements with unsupported or assumed metadata in the active project.";
    public bool RequiresTransaction=>false;
    public InputSchema InputSchema=>Schema(new(){["select_unknown"]=Field("boolean","Replace selection with unconfirmed structures (limit 10000).")});
    internal static Task<string> Show(string key,bool select)=>ToolDispatcher.Instance.ExecuteAsync("project_dashboard",
        new Dictionary<string,JsonElement>{{"select_unknown",JsonSerializer.SerializeToElement(select)}},documentKey:key);
    internal static bool Unknown(JsonElement? metadata)
    {
        if(metadata is not JsonElement p||p.ValueKind!=JsonValueKind.Object)return true;
        if(p.TryGetProperty("provenance",out var child))p=child;
        if(p.ValueKind!=JsonValueKind.Object||!p.TryGetProperty("sources",out var sources)||sources.ValueKind!=JsonValueKind.Array||
           !sources.EnumerateArray().Any(s=>s.ValueKind==JsonValueKind.String&&!string.IsNullOrWhiteSpace(s.GetString())))return true;
        static bool Known(JsonElement d)=>d.ValueKind==JsonValueKind.Object&&d.TryGetProperty("status",out var s)&&s.ValueKind==JsonValueKind.String&&s.GetString() is "measured" or "approved" or "verified";
        if(!p.TryGetProperty("dimensions",out var dims)||dims.ValueKind!=JsonValueKind.Array||dims.GetArrayLength()==0)return !Known(p);
        return dims.EnumerateArray().Any(d=>!Known(d));
    }
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        var key=DocKey.For(doc);
        var unknown=new List<ElementId>();
        bool select=ToolInput.Flag(input,"select_unknown");
        if(select)
        {
            if(DocKey.For(app.ActiveUIDocument.Document)!=key)throw new ToolInputException("Activate the project first.");
            BuiltInCategory[] categories=[BuiltInCategory.OST_StructuralFraming,BuiltInCategory.OST_StructuralColumns,BuiltInCategory.OST_Walls,BuiltInCategory.OST_Floors,BuiltInCategory.OST_StructuralFoundation,BuiltInCategory.OST_StructConnections];
            foreach(var e in new FilteredElementCollector(doc).WhereElementIsNotElementType().WherePasses(new ElementMulticategoryFilter(categories)))
            {
                ToolContext.ThrowIfCancelled();
                if(Unknown(ModelProvenance.Read(e)))unknown.Add(e.Id);
                if(unknown.Count>10000)break;
            }
            app.ActiveUIDocument.Selection.SetElementIds(unknown.Take(10000).ToList());
        }
        return JsonSerializer.Serialize(new{document=doc.Title,path=doc.PathName,time=DateTime.Now,revision=WritePlans.Version(key),
            unsaved=doc.IsModified,modifiable=doc.IsModifiable,previews=WritePlans.Pending(key),checkpoints=DrawingCheckpoint.ListFor(key),
            pdf=ReviewPdf.Recent(key,McpSession.Executing?.ChannelId),jobs=AnalysisJobs.List(key).Take(10).Select(j=>j.Snapshot()),
            selected=select?(int?)Math.Min(10000,unknown.Count):null,truncated=unknown.Count>10000});
    }
}
