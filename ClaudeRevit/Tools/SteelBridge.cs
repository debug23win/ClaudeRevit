using System.Reflection;
using System.Runtime.InteropServices;
using System.IO;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;
namespace ClaudeRevit.Tools;

// Advance Steel ships separately. Resolve only known Autodesk types already loaded by the host.
// Never accept a DLL, serialized buffer or method name from the agent.
internal static class SteelBridge
{
    internal sealed record PaletteItem(string Name,string Command,Guid Guid);
    private const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    private static Type Resolve(string type)
    {
        var assembly=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetName().Name=="Autodesk.SteelConnectionsDB");
        return assembly?.GetType("Autodesk.SteelConnectionsDB."+type)
            ??throw new ToolInputException("Autodesk Steel Connections API unavailable or incompatible. Open the Steel connection settings in Revit and retry.");
    }
    private static object Property(object o,string name)
    {
        var type=o as Type??o.GetType();
        return type.GetProperty(name,Flags)?.GetValue(o is Type?null:o)
            ??throw new ToolInputException($"Missing Steel property {type.Name}.{name}.");
    }
    private static object? Invoke(object o,string name,params object[] args)
    {
        var type=o as Type??o.GetType();
        var method=type.GetMethods(Flags).SingleOrDefault(m=>m.Name==name&&m.IsStatic==(o is Type)&&
            m.GetParameters().Length==args.Length&&m.GetParameters().Select((p,i)=>p.ParameterType.IsInstanceOfType(args[i])).All(x=>x))
            ??throw new ToolInputException($"Unsupported Steel API {type.Name}.{name}.");
        try{return method.Invoke(o is Type?null:o,args);}
        catch(TargetInvocationException e){throw new ToolInputException($"Steel {name}: {e.InnerException?.Message??e.Message}");}
    }
    internal static bool GetFailed(this StructuralConnectionHandler joint)=>Invoke(joint,"GetFailed") is not false;
    public static List<PaletteItem> Palette()
    {
        var catalog=Property(Resolve("ConnectionTypesContainer"),"Instance");
        var rows=(System.Collections.IDictionary)Property(catalog,"StructuralConnectionTypes");
        var result=new List<PaletteItem>();
        foreach(object item in rows.Values)
        {
            var id=(Guid)Property(item,"TypeId");
            if(id!=Guid.Empty)result.Add(new((string)Property(item,"Description"),(string)Property(item,"Command"),id));
        }
        return result;
    }
    public static Dictionary<string,object> Parameters(StructuralConnectionHandler handler,JsonElement? changes=null,StructuralConnectionHandlerType? destination=null)
    {
        if(handler.OverrideTypeParams)throw new ToolInputException("Instance has overrides. Type parameter edits would not reflect the built connection.");
        var filer=Invoke(Resolve("SteelModelCallback"),"GetIFilerFromSCHType",handler.Document,handler)
            ??throw new ToolInputException("No detailed type data. Initialize the joint in Revit Steel properties first.");
        using var resource=filer as IDisposable;
        var values=Invoke(filer,"GetItems") as IDictionary<string,object>??throw new ToolInputException("Unsupported joint data.");
        var copy=new Dictionary<string,object>(values,StringComparer.Ordinal);
        if(changes==null)return copy;
        if(destination==null||changes.Value.ValueKind!=JsonValueKind.Object)throw new ToolInputException("Expected changes object.");
        var keys=new HashSet<string>();
        foreach(var field in changes.Value.EnumerateObject())
        {
            if(!keys.Add(field.Name)||keys.Count>80||!copy.TryGetValue(field.Name,out var original))
                throw new ToolInputException($"Unknown or duplicate joint parameter: {field.Name}");
            var next=SteelRules.ConvertValue(original,field.Value);
            Invoke(filer,"WriteItem",next,field.Name);
            copy[field.Name]=next;
        }
        if(keys.Count==0)throw new ToolInputException("No joint parameters supplied.");
        using var stream=new MemoryStream();
        Invoke(Resolve("Utils.SteelModelUtilities"),"SaveTo",filer,stream);
        if(stream.Length is <1 or >4194304)throw new ToolInputException("Invalid Steel parameter buffer.");
        var handle=GCHandle.Alloc(stream.GetBuffer(),GCHandleType.Pinned);
        try{Invoke(destination,"SetDetailedParameters",handle.AddrOfPinnedObject(),checked((int)stream.Length),true);}
        finally{handle.Free();}
        return copy;
    }
}
