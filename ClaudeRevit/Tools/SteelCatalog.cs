using System.IO;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;
namespace ClaudeRevit.Tools;

internal static class SteelCatalog
{
    internal sealed record Entry(long Id,string Name,Guid Guid,string Family);
    private sealed record Snapshot(long Version,Entry[] Types,string[] Profiles,long Stamp);
    private static readonly Dictionary<string,Snapshot> Sessions=new();
    internal static void Close(string doc)=>Sessions.Remove(doc);
    internal static Entry[] Types(Document doc)
    {
        var key=DocKey.For(doc);
        var version=WritePlans.Version(key);
        if(Sessions.TryGetValue(key,out var old)&&old.Version==version&&!doc.IsModifiable)return old.Types;
        var types=new FilteredElementCollector(doc).OfClass(typeof(StructuralConnectionHandlerType)).Cast<StructuralConnectionHandlerType>()
            .Where(t=>t.IsDetailed()&&!t.IsCustom()).Select(t=>new Entry(t.Id.Value,t.Name,t.ConnectionGuid,t.FamilyName)).ToArray();
        if(!doc.IsModifiable&&types.Length<=2000)Sessions[key]=new(version,types,old?.Profiles??[],old?.Stamp??0);
        return types;
    }
    internal static string[] Profiles(Document doc,bool refresh)
    {
        var key=DocKey.For(doc);
        if(Sessions.TryGetValue(key,out var old)&&!refresh&&old.Stamp!=0&&Environment.TickCount64-old.Stamp<30000)
            return old.Profiles; // Validate only selected files before loading.
        var roots=doc.Application.GetLibraryPaths().Values.Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Autodesk","RVT "+doc.Application.VersionNumber,"Libraries"));
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options=new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
        foreach(var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(!Directory.Exists(root))continue;
            foreach(var path in Directory.EnumerateFiles(root,"*.rfa",options))
            {
                ToolContext.ThrowIfCancelled();
                if(paths.Count>=25000)throw new ToolInputException("Over 25000 families. Use load_family with explicit file_path and symbol_name.");
                paths.Add(path);
            }
        }
        var files=paths.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Sessions[key]=new(old?.Version??-1,old?.Types??[],files,Environment.TickCount64);
        return files;
    }
}

internal sealed class LoadSteelProfiles:IRevitTool
{
    public string Name=>"load_steel_profiles";
    public string Description=>"Search installed Autodesk RFA libraries by path. Load selected native steel framing/column symbols in one transaction.";
    public bool RequiresTransaction=>false;
    public bool MutatesWithoutTransaction=>true;
    public bool RequiresNoTurnGroup=>true;
    public bool InvalidatesCatalog=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["search"]=Field("string","Path substring. Omit profiles to list."),
        ["profiles"]=NativeToolUtil.Array("object","1..30 {file_path,symbol_name} from catalog."),
        ["offset"]=Field("integer","Search offset, pages of 100."),
        ["refresh"]=Field("boolean","Rescan installed paths. Search cache expires in 30s."),
        ["preview"]=Field("boolean","Default true.")});
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        var files=SteelCatalog.Profiles(doc,ToolInput.Flag(input,"refresh"));
        if(!input.TryGetValue("profiles",out var rows))
        {
            var search=Text(input,"search");
            var matches=files.Where(f=>f.Contains(search,StringComparison.OrdinalIgnoreCase)).ToList();
            return JsonSerializer.Serialize(new{total=matches.Count,paths=matches.Skip(Math.Max(0,ToolInput.OptionalInt(input,"offset")??0)).Take(100)});
        }
        if(rows.GetArrayLength() is <1 or >30)throw new ToolInputException("1..30 profiles required.");
        var preview=Preview(input);
        var result=Commit(doc,"Steel profiles",preview,()=>{
            var loaded=new List<JsonElement>();
            foreach(var row in rows.EnumerateArray())
            {
                ToolContext.ThrowIfCancelled();
                var path=row.GetProperty("file_path").GetString();
                var symbol=row.GetProperty("symbol_name").GetString();
                if(string.IsNullOrWhiteSpace(path)||string.IsNullOrWhiteSpace(symbol)||!files.Contains(path,StringComparer.OrdinalIgnoreCase)||!File.Exists(path))
                    throw new ToolInputException("Select an installed RFA and exact symbol_name.");
                var item=JsonSerializer.Deserialize<JsonElement>(LoadFamily.Load(doc,path,symbol));
                var type=NativeToolUtil.Element(doc,item.GetProperty("symbol_id").GetInt64());
                if(type.Category?.Id.Value is not ((long)BuiltInCategory.OST_StructuralColumns) and not ((long)BuiltInCategory.OST_StructuralFraming))
                    throw new ToolInputException("Expected structural column or framing symbol.");
                loaded.Add(item);
            }
            return loaded;
        });
        return JsonSerializer.Serialize(new{preview,temporary_ids=preview,profiles=result.Value,result.Warnings});
    }
}

internal sealed class LoadSteelConnections:IRevitTool
{
    public string Name=>"load_steel_connections";
    public string Description=>"List installed Autodesk Steel palette and loaded native types. Load detailed connections by exact command/name or GUID.";
    public bool RequiresTransaction=>false;
    public bool MutatesWithoutTransaction=>true;
    public bool RequiresNoTurnGroup=>true;
    public bool InvalidatesCatalog=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["search"]=Field("string","Substring in installed command/description."),
        ["connections"]=NativeToolUtil.Array("string","1..30 exact palette names, commands or GUIDs. Omit to list."),
        ["preview"]=Field("boolean","Default true.")});
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        var loaded=SteelCatalog.Types(doc);
        List<SteelBridge.PaletteItem> palette;
        try{palette=SteelBridge.Palette();}
        catch(ToolInputException ex) when(!input.ContainsKey("connections"))
        {return JsonSerializer.Serialize(new{loaded,unavailable=ex.Message});}
        if(!input.TryGetValue("connections",out var rows))
            return JsonSerializer.Serialize(new{loaded,available=palette.Where(p=>(p.Command+" "+p.Name+" "+p.Guid).Contains(Text(input,"search"),StringComparison.OrdinalIgnoreCase))});
        if(rows.GetArrayLength() is <1 or >30)throw new ToolInputException("Select 1..30 connections.");
        var selected=rows.EnumerateArray().Select(r=>{
            var value=r.GetString()?.Trim();
            var matches=palette.Where(p=>Guid.TryParse(value,out var guid)?p.Guid==guid:
                StringComparer.OrdinalIgnoreCase.Equals(p.Name,value)||StringComparer.OrdinalIgnoreCase.Equals(p.Command,value)).DistinctBy(p=>p.Guid).ToList();
            return matches.Count==1?matches[0]:throw new ToolInputException("Missing or ambiguous connection. List the palette and use a GUID.");
        }).DistinctBy(p=>p.Guid).ToList();
        var preview=Preview(input);
        var result=Commit(doc,"Load steel connections",preview,()=>selected.Select(p=>{
            ToolContext.ThrowIfCancelled();
            var existing=loaded.Where(t=>t.Guid==p.Guid).ToArray();
            if(existing.Length!=0)return existing;
            var name=string.IsNullOrWhiteSpace(p.Name)?p.Command:p.Name;
            var type=StructuralConnectionHandlerType.Create(doc,name,p.Guid,name);
            if(type.ConnectionGuid!=p.Guid||!type.IsDetailed())throw new ToolInputException("Revit did not create the requested detailed type.");
            return new[]{new SteelCatalog.Entry(type.Id.Value,type.Name,type.ConnectionGuid,type.FamilyName)};
        }).SelectMany(v=>v).ToArray());
        return JsonSerializer.Serialize(new{preview,temporary_ids=preview,types=result.Value,result.Warnings});
    }
}
