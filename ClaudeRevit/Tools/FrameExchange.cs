using System.IO;
using Autodesk.Revit.DB.Structure;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;

namespace ClaudeRevit.Tools;

internal sealed class FrameExchange : IRevitTool
{
    public string Name=>"frame_exchange";
    public bool RequiresTransaction=>false;
    public bool RequiresConfirmation=>true;
    public string Description=>"Export planar XZ straight analytical frame for scripts/frame_exchange.py or inspect externally computed displacements, reactions and member forces. SI N, mm. Rechecks live geometry and inputs. No capacity certification.";
    public InputSchema InputSchema=>Schema(new(){
        ["action"]=Field("string","export or inspect"),
        ["members"]=NativeToolUtil.Array("object","1..500 {id,a,b,area_mm2,e_mpa,i_mm4} analytical id and integer endpoint node labels."),
        ["nodes"]=NativeToolUtil.Array("object","{id,fix:[0/1 X,Z,R],load:[Fx_N,Fz_N,M_Nmm]} for each endpoint label."),
        ["job_id"]=Field("string","On inspect, repeat original inputs.")},"action","members","nodes");
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=Doc(app);
        if(doc.IsModifiable||BenchmarkRunner.IsRunning||ToolDispatcher.ForceSuppress||!ToolPolicy.IsEnabled(new ReviewPdf()))
            throw new ToolInputException("Requires committed model and export enabled.");
        var members=ToolInput.RequiredArray(input,"members");
        var nodes=ToolInput.RequiredArray(input,"nodes");
        if(members.GetArrayLength() is <1 or >500||nodes.GetArrayLength() is <2 or >1000)throw new ToolInputException("Frame size outside limits.");
        var points=new Dictionary<int,XYZ>();
        var seen=new HashSet<long>();
        var lines=new List<object>();
        foreach(var m in members.EnumerateArray())
        {
            ToolContext.ThrowIfCancelled();
            long id=m.GetProperty("id").GetInt64();
            if(!seen.Add(id)||NativeToolUtil.Element(doc,id) is not AnalyticalMember member||member.GetCurve() is not Line line)
                throw new ToolInputException("Supply unique straight analytical members.");
            var a=m.GetProperty("a").GetInt32();
            var b=m.GetProperty("b").GetInt32();
            if(a==b)throw new ToolInputException("Coincident labels.");
            for(int i=0;i<2;i++)
            {
                int label=i==0?a:b;
                var p=line.GetEndPoint(i);
                if(label<=0||points.TryGetValue(label,out var old)&&p.DistanceTo(old)*Units.MmPerFoot>.01)
                    throw new ToolInputException("Invalid or inconsistent node.");
                points[label]=p;
            }
            double Positive(string k)=>m.GetProperty(k).GetDouble() is double v&&double.IsFinite(v)&&v>0?v:throw new ToolInputException("Positive finite properties required.");
            lines.Add(new{id,a,b,member.UniqueId,member.VersionGuid,area_mm2=Positive("area_mm2"),e_mpa=Positive("e_mpa"),i_mm4=Positive("i_mm4")});
        }
        if((points.Values.Max(p=>p.Y)-points.Values.Min(p=>p.Y))*Units.MmPerFoot>.01)throw new ToolInputException("Members must lie in one XZ plane.");
        var labels=new HashSet<int>();
        var joints=nodes.EnumerateArray().Select(n=>{
            int id=n.GetProperty("id").GetInt32();
            var fix=n.GetProperty("fix").EnumerateArray().Select(x=>x.GetInt32()).ToArray();
            var load=n.GetProperty("load").EnumerateArray().Select(x=>x.GetDouble()).ToArray();
            if(!labels.Add(id)||!points.TryGetValue(id,out var p)||fix.Length!=3||fix.Any(x=>x is not (0 or 1))||load.Length!=3||!load.All(double.IsFinite))
                throw new ToolInputException("Invalid node data.");
            return new{id,x=p.X*Units.MmPerFoot,z=p.Z*Units.MmPerFoot,fix,load};
        }).ToArray();
        if(labels.Count!=points.Count)throw new ToolInputException("Missing node data.");
        var key=DocKey.For(doc);
        var data=JsonSerializer.SerializeToUtf8Bytes(new{key,revision=WritePlans.Version(key),nodes=joints,members=lines});
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ClaudeRevit","Frames");
        if(Text(input,"action")=="export")
        {
            Directory.CreateDirectory(root);
            var job_id=Guid.NewGuid().ToString("N");
            var path=Path.Combine(root,job_id+".json");
            using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            stream.Write(data);
            return JsonSerializer.Serialize(new{job_id,path});
        }
        if(Text(input,"action")!="inspect"||!Guid.TryParseExact(Text(input,"job_id"),"N",out var job))throw new ToolInputException("Invalid action/job.");
        using var file=File.OpenRead(Path.Combine(root,job.ToString("N")+".result.json"));
        if(file.Length>2000000)throw new ToolInputException("Oversize result.");
        using var result=JsonDocument.Parse(file);
        var report=result.RootElement;
        if(report.GetProperty("sha256").GetString()!=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)))
            throw new ToolInputException("Case or document changed.");
        static void Check(JsonElement rows,HashSet<long> wanted,string field)
        {
            foreach(var row in rows.EnumerateArray())
            {
                var v=row.GetProperty(field);
                if(!wanted.Remove(row.GetProperty("id").GetInt64())||v.GetArrayLength()!=6||v.EnumerateArray().Any(n=>!double.IsFinite(n.GetDouble())))
                    throw new ToolInputException("Invalid external result.");
            }
            if(wanted.Count!=0)throw new ToolInputException("Incomplete external result.");
        }
        Check(report.GetProperty("nodes"),labels.Select(i=>(long)i).ToHashSet(),"values");
        Check(report.GetProperty("members"),seen,"forces");
        return JsonSerializer.Serialize(new{status="external_unverified",report});
    }
}
