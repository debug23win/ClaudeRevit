using System.Reflection;
using System.Text.Json;
using System.IO;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

public sealed class RevitApiLookup:IRevitTool
{
    public string Name=>"revit_api_lookup";
    public bool RequiresTransaction=>false;
    public string Description=>"Read real installed Revit API overloads, constructors, properties, enum names and obsolete messages without invoking members. Prefer before scripting and after C# errors.";
    public InputSchema InputSchema=>NativeToolUtil.Schema(new(){
        ["type"]=NativeToolUtil.Field("string","Simple or full Revit API type, e.g. Wall."),
        ["member"]=NativeToolUtil.Field("string","Member name substring"),
        ["offset"]=NativeToolUtil.Field("integer","Zero based offset")
    },"type");
    private static readonly Lazy<System.Type[]> Catalog=new(()=>new[]{typeof(Document).Assembly,typeof(UIApplication).Assembly}
        .SelectMany(a=>a.GetExportedTypes()).OrderBy(t=>t.FullName).ToArray());
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        string name=ToolInput.RequiredString(input,"type"),member=NativeToolUtil.Text(input,"member");
        int start=Math.Max(0,ToolInput.OptionalInt(input,"offset")??0);
        var types=Catalog.Value.Where(t=>string.Equals(t.FullName,name,StringComparison.OrdinalIgnoreCase)||string.Equals(t.Name,name,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(types.Length!=1)return Json.Serialize(new{matches=(types.Length==0?Catalog.Value.Where(t=>t.Name.Contains(name,StringComparison.OrdinalIgnoreCase)):types).Take(60).Select(t=>t.FullName)});
        var type=types[0];
        var entries=type.GetMembers(BindingFlags.Public|BindingFlags.Instance|BindingFlags.Static|BindingFlags.FlattenHierarchy)
            .Where(m=>m.Name.Contains(member,StringComparison.OrdinalIgnoreCase)&&m is not MethodInfo{IsSpecialName:true})
            .OrderBy(m=>m.Name).ThenBy(m=>m.ToString()).Skip(start).Take(41).ToArray();
        return Json.Serialize(new{version=app.Application.VersionNumber,type=type.FullName,obsolete=type.GetCustomAttribute<ObsoleteAttribute>()?.Message,
            members=entries.Take(40).Select(m=>new{m.Name,signature=m.ToString(),declared_by=m.DeclaringType?.FullName,
                parameters=(m as MethodBase)?.GetParameters().Select(p=>new{p.Name,type=p.ParameterType.ToString(),p.IsOut,p.IsOptional}),
                is_static=m is MethodBase method?method.IsStatic:m is PropertyInfo prop?prop.GetMethod?.IsStatic:(m as FieldInfo)?.IsStatic,
                writable=(m as PropertyInfo)?.SetMethod?.IsPublic,obsolete=m.GetCustomAttribute<ObsoleteAttribute>()?.Message}),
            next_offset=entries.Length>40?(int?)(start+40):null});
    }
}

public sealed class InspectModelFile:IRevitTool
{
    public string Name=>"inspect_model_file";
    public bool RequiresTransaction=>false;
    public string Description=>"Read Revit version and worksharing role of a local RVT/RFA/RTE/RFT before opening. Does not open or upgrade.";
    public InputSchema InputSchema=>NativeToolUtil.Schema(new(){["path"]=NativeToolUtil.Field("string","Absolute local file path")},"path");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        string path=ToolInput.RequiredString(input,"path");
        if(!Path.IsPathFullyQualified(path)||Path.GetFullPath(path).StartsWith(@"\\")||Path.GetExtension(path).ToLowerInvariant() is not (".rvt" or ".rfa" or ".rte" or ".rft"))
            throw new ToolInputException("Supply a local Revit file.");
        using var file=BasicFileInfo.Extract(path);
        return Json.Serialize(new{file.Format,file.IsWorkshared,file.IsCentral,file.IsLocal,file.IsSavedInLaterVersion,file.IsSavedInCurrentVersion,host_version=app.Application.VersionNumber});
    }
}

public sealed class FamilyTables:IRevitTool
{
    public string Name=>"family_lookup_tables";
    public bool RequiresTransaction=>false;
    public string Description=>"List family lookup tables and read paginated rows of displayed values.";
    public InputSchema InputSchema=>NativeToolUtil.Schema(new(){
        ["family_id"]=NativeToolUtil.Field("integer","Family ID, omit in family editor"),
        ["table"]=NativeToolUtil.Field("string","Table name, omit to list"),
        ["offset"]=NativeToolUtil.Field("integer","Starting row")
    });
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=NativeToolUtil.Doc(app);
        var family=doc.IsFamilyDocument?doc.OwnerFamily:NativeToolUtil.Element(doc,ToolInput.RequiredLong(input,"family_id")) as Family;
        if(family==null)throw new ToolInputException("Expected a family.");
        using var manager=FamilySizeTableManager.GetFamilySizeTableManager(doc,family.Id);
        var name=NativeToolUtil.Text(input,"table");
        if(manager==null||name.Length==0)return Json.Serialize(new{tables=manager?.GetAllSizeTableNames().ToArray()??[]});
        if(!manager.HasSizeTable(name))throw new ToolInputException("Table not found.");
        using var table=manager.GetSizeTable(name);
        int offset=Math.Clamp(ToolInput.OptionalInt(input,"offset")??0,0,table.NumberOfRows);
        var cols=Enumerable.Range(0,table.NumberOfColumns).ToArray();
        int n=Math.Min(30,table.NumberOfRows-offset);
        return Json.Serialize(new{columns=cols.Select(i=>table.GetColumnHeader(i).Name),rows=Enumerable.Range(offset,n).Select(r=>cols.Select(c=>table.AsValueString(r,c))),
            next_offset=offset+n<table.NumberOfRows?(int?)(offset+n):null});
    }
}

public sealed class KnowledgeHealth:IRevitTool
{
    public string Name=>"knowledge_health";
    public bool RequiresTransaction=>false;
    public string Description=>"Check global and project notes for exact repeats and conflicting key=value rules. Returns a deduplicated proposal without altering saved history.";
    public InputSchema InputSchema=>NativeToolUtil.Schema(new());
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=NativeToolUtil.Doc(app);
        var global=MemoryStore.Load();var local=MemoryStore.LoadProject(doc.Title,doc.PathName);
        var merged=AssistantDiagnostics.Notes(global+"\n"+local);
        var project=AssistantDiagnostics.Notes(local);var common=AssistantDiagnostics.Notes(global);
        return Json.Serialize(new{global_duplicates=common.Duplicates,project_duplicates=project.Duplicates,conflicts=merged.Conflicts,
            suggested_project=project.Duplicates>0?project.Clean:null,suggested_global=common.Duplicates>0?common.Clean:null});
    }
}
