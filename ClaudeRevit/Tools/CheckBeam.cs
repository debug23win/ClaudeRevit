using System.IO;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

public sealed class CheckBeam : IRevitTool
{
    public string Name=>"check_beam";
    public bool RequiresTransaction=>false;
    public bool RequiresConfirmation=>true;
    public string Description=>"Screen one horizontal beam as an isolated simply supported elastic span under full uniform load. Only use engineer-approved input properties and support assumptions. Check bending stress and deflection. Export OpenSeesPy job or verify its response against live inputs. Never a design approval.";
    public InputSchema InputSchema=>NativeToolUtil.Schema(new()
    {
        ["action"]=NativeToolUtil.Field("string","check (default), export or verify"),
        ["job_id"]=NativeToolUtil.Field("string","Required on verify, repeat all original arguments"),
        ["id"]=NativeToolUtil.Field("integer","Physical structural beam ID"),
        ["load_kn_m"]=NativeToolUtil.Field("number","Total downward line load including self-weight, kN/m"),
        ["e_mpa"]=NativeToolUtil.Field("number","Elastic modulus, MPa"),
        ["i_mm4"]=NativeToolUtil.Field("number","Second moment in bending plane, mm^4"),
        ["w_mm3"]=NativeToolUtil.Field("number","Elastic section modulus, mm^3"),
        ["limit_mpa"]=NativeToolUtil.Field("number","Stress threshold, MPa"),
        ["limit_mm"]=NativeToolUtil.Field("number","Deflection threshold, mm")
    },"id","load_kn_m","e_mpa","i_mm4","w_mm3","limit_mpa","limit_mm");

    private sealed record Response(string Solver, BeamCase Input, BeamResult Result);
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)
    {
        var doc=NativeToolUtil.Doc(app);
        if(doc.IsModifiable)throw new ToolInputException("Use a committed model.");
        if(NativeToolUtil.Element(doc,ToolInput.RequiredLong(input,"id")) is not FamilyInstance beam ||
           beam.StructuralType!=StructuralType.Beam || beam.Location is not LocationCurve axis || axis.Curve is not Line line ||
           Math.Abs(line.GetEndPoint(0).Z-line.GetEndPoint(1).Z)*304.8>0.1)
            throw new ToolInputException("Only straight horizontal beams are supported.");
        double N(string k)=>ToolInput.RequiredDouble(input,k);
        var data=new BeamCase(DocumentSessions.Key(doc),beam.UniqueId,beam.VersionGuid,beam.Symbol.VersionGuid,
            line.Length*304.8,N("load_kn_m"),N("e_mpa"),N("i_mm4"),N("w_mm3"),N("limit_mpa"),N("limit_mm"));
        var reference=data.Calculate();
        var action=NativeToolUtil.Text(input,"action","check");
        string? id=null,path=null;
        BeamResult? external=null;
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ClaudeRevit","OpenSees");
        if(action=="export")
        {
            if(ToolDispatcher.ForceSuppress || BenchmarkRunner.IsRunning || !ToolPolicy.IsEnabled(new ReviewPdf()))
                throw new ToolInputException("Export unavailable.");
            Directory.CreateDirectory(root);
            id=Guid.NewGuid().ToString("N");
            path=Path.Combine(root,id+".json");
            using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(file,data);
        }
        else if(action=="verify")
        {
            id=ToolInput.RequiredString(input,"job_id");
            if(!Guid.TryParseExact(id,"N",out _))throw new ToolInputException("Invalid job ID.");
            path=Path.Combine(root,id+".result.json");
            using var file=File.OpenRead(path);
            if(file.Length>32768)throw new ToolInputException("Oversized result.");
            var report=JsonSerializer.Deserialize<Response>(file);
            if(report?.Solver!="OpenSeesPy" || report.Input!=data || report.Result==null || !reference.Matches(report.Result))
                throw new ToolInputException("Changed beam, case or solver disagreement above 0.1%. Repeat and review assumptions.");
            external=report.Result;
        }
        else if(action!="check")throw new ToolInputException("Unknown action.");
        return Json.Serialize(new{job_id=id,path,inputs=data,reference,external,solver_verified=external!=null,
            stress_ratio=reference.StressMPa/data.LimitMPa,deflection_ratio=reference.DeflectionMm/data.LimitMm,
            limits_exceeded=reference.StressMPa>data.LimitMPa || reference.DeflectionMm>data.LimitMm,
            limitations="Location line span, pinned and roller supports assumed. No combinations, stability, joints, shear, cracking or code certification."});
    }
}
