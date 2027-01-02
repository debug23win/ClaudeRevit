using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;
using static ClaudeRevit.Tools.NativeToolUtil;
using static Autodesk.Revit.DB.BuiltInCategory;
using static Autodesk.Revit.DB.BuiltInParameter;

namespace ClaudeRevit.Tools;

internal sealed class SteelRollup:IRevitTool
{
    public string Name=>"steel_rollup";
    public string Description=>"Single unified steel bill for profiles, native plates, bolts, anchors and studs including connection subelements. Current model or explicit sources. Preview before creating a native Revit key schedule, refresh with schedule_id. Unknown quantities or weights are not zero.";
    public bool RequiresTransaction=>false;
    public bool RequiresNoTurnGroup=>true;
    public bool MutatesWithoutTransaction=>true;
    public InputSchema InputSchema=>Schema(new(){
        ["source_ids"]=NativeToolUtil.Array("integer","Explicit members, plates, hardware and/or connection owners. Omit for project."),
        ["name"]=Field("string","New native key schedule name."),
        ["schedule_id"]=Field("integer","Refresh an existing managed key schedule from the same scope in place."),
        ["schedule"]=NativeToolUtil.Array("object","Optional reference rows {mark,designation,count} to compare."),
        ["preview"]=Field("boolean","Default true. Use plan_token to apply.")});
    internal static readonly BuiltInCategory[] Native=[OST_StructConnectionPlates,OST_StructConnectionProfiles,
        OST_StructConnectionBolts,OST_StructConnectionAnchors,OST_StructConnectionShearStuds];
    private static readonly JsonElement MassMap=JsonSerializer.SerializeToElement(new{mass_kg=new{source="material_volumes"}});
    private record Row(string Id,string Kind,string Mark,string Designation,int? Count,double? Mass);
    public string Execute(IReadOnlyDictionary<string,JsonElement> input,UIApplication app)=>Build(input,Doc(app),false);
    internal static string? CheckCurrent(Document doc,ViewSchedule view)
    {
        if(ModelProvenance.Read(view) is not {} saved||!saved.TryGetProperty("generator",out var gen)||gen.GetString()!="steel_rollup")return null;
        try
        {
            var result=new SteelRollup().Build(new Dictionary<string,JsonElement>{{"schedule_id",JsonSerializer.SerializeToElement(view.Id.Value)}},doc,true);
            return result==""?null:result;
        }
        catch(Exception ex) when(ex is not OperationCanceledException){return $"Steel schedule {view.Id} cannot be verified: {ex.Message}";}
    }
    private string Build(IReadOnlyDictionary<string,JsonElement> input,Document doc,bool check)
    {
        var preview=Preview(input);
        if(!preview)SteelPlacement.Plan(doc,Name,input);
        var name=Text(input,"name","КМ — Сводная спецификация");
        var rows=new List<Row>();
        var issues=new List<string>();
        var seen=new HashSet<string>();
        var categories=Native.Concat(new[]{OST_StructuralFraming,OST_StructuralColumns}).ToList();
        var existing=input.TryGetValue("schedule_id",out var sid)?NativeToolUtil.Element(doc,sid.GetInt64()) as ViewSchedule
            ??throw new ToolInputException("Expected steel schedule."):null;
        bool scoped=input.TryGetValue("source_ids",out var raw);
        if(existing!=null)
        {
            if(ModelProvenance.Read(existing) is not {} saved||!saved.TryGetProperty("generator",out var gen)||gen.GetString()!=Name||
                !existing.Definition.IsKeySchedule)throw new ToolInputException("Refresh only managed steel key schedules.");
            if(scoped)throw new ToolInputException("Refresh uses saved sources. Omit source_ids.");
            scoped=saved.TryGetProperty("source_ids",out raw)&&raw.ValueKind==JsonValueKind.Array;
        }
        var ids=scoped?Ids(raw,5000):
            new FilteredElementCollector(doc).WhereElementIsNotElementType()
                .WherePasses(new LogicalOrFilter(new ElementMulticategoryFilter(categories),
                    new ElementClassFilter(typeof(StructuralConnectionHandler)))).Take(5001).Select(e=>e.Id).ToList();
        if(ids.Count>5000)throw new ToolInputException("Narrow scope to 5000 steel sources.");
        void Add(Element e,Subelement? sub)
        {
            var cat=(sub?.Category??e.Category)?.BuiltInCategory??BuiltInCategory.INVALID;
            if(!categories.Contains(cat))return;
            var id=sub?.UniqueId??e.UniqueId;
            if(!seen.Add(id))return;
            var parameters=sub?.GetAllParameters().ToHashSet();
            object? Read(BuiltInParameter field)
            {
                if(sub!=null)
                {
                    var pid=new ElementId(field);
                    if(!parameters!.Contains(pid))return null;
                    return sub.GetParameterValue(pid) switch{DoubleParameterValue d=>d.Value,IntegerParameterValue i=>i.Value,
                        StringParameterValue s=>s.Value,ElementIdParameterValue x=>doc.GetElement(x.Value)?.Name,_=>null};
                }
                var p=e.get_Parameter(field);
                return p?.StorageType switch{StorageType.Double=>p.AsDouble(),StorageType.Integer=>p.AsInteger(),
                    StorageType.String=>p.AsString(),StorageType.ElementId=>p.AsValueString(),_=>null};
            }
            string Size(BuiltInParameter field)=>Read(field) is double n&&n>0?(n*Units.MmPerFoot).ToString("0.##"):"?";
            var mark=(Read(STEEL_ELEM_SINGLE_PART_MARK)??Read(STEEL_ELEM_MARK)??Read(ALL_MODEL_MARK))?.ToString()??"";
            var kind=cat switch{OST_StructConnectionPlates=>"Пластина",OST_StructConnectionBolts=>"Болт",
                OST_StructConnectionAnchors=>"Анкер",OST_StructConnectionShearStuds=>"Упор",_=>"Профиль"};
            bool hardware=kind is "Болт" or "Анкер" or "Упор";
            var designation=cat switch{
                OST_StructConnectionPlates=>$"{Size(STEEL_ELEM_PLATE_THICKNESS)}×{Size(STEEL_ELEM_PLATE_WIDTH)}×{Size(STEEL_ELEM_PLATE_LENGTH)}",
                OST_StructConnectionBolts=>$"М{Size(STEEL_ELEM_BOLT_DIAMETER)}×{Size(STEEL_ELEM_BOLT_LENGTH)} {Read(STEEL_ELEM_BOLT_GRADE)} {Read(STEEL_ELEM_BOLT_STANDARD)}",
                OST_StructConnectionAnchors=>$"М{Size(STEEL_ELEM_ANCHOR_DIAMETER)}×{Size(STEEL_ELEM_ANCHOR_LENGTH)} {Read(STEEL_ELEM_ANCHOR_GRADE)}",
                OST_StructConnectionShearStuds=>$"Ø{Size(STEEL_ELEM_SHEARSTUD_DIAMETER)}×{Size(STEEL_ELEM_SHEARSTUD_LENGTH)} {Read(STEEL_ELEM_SHEARSTUD_GRADE)}",
                _=>$"{(sub==null?e.Name:Read(STEEL_ELEM_PROFILE_TYPE)??"?")} L={Size(sub==null?INSTANCE_LENGTH_PARAM:STEEL_ELEM_PROFILE_LENGTH)}"};
            if(!hardware)
            {
                var material=Read(STRUCTURAL_MATERIAL_PARAM)??Read(MATERIAL_ID_PARAM);
                if(material==null&&sub==null&&e.GetMaterialIds(false) is { Count:1 } mats)material=doc.GetElement(mats.First())?.Name;
                designation+=" "+(material??"?");
            }
            int? count=1;
            if(hardware)
            {
                count=Read(STEEL_ELEM_PATTERN_NUMBER) is int n&&n>0?n:null;
                if(count==null&&Read(STEEL_ELEM_PATTERN_NUMBER_X) is int x&&x>0&&Read(STEEL_ELEM_PATTERN_NUMBER_Y) is int y&&y>0)
                    count=checked(x*y);
            }
            var weight=cat switch{OST_StructConnectionPlates=>STEEL_ELEM_PLATE_EXACT_WEIGHT,OST_StructConnectionBolts=>STEEL_ELEM_BOLT_TOTAL_WEIGHT,
                OST_StructConnectionAnchors=>STEEL_ELEM_ANCHOR_TOTAL_WEIGHT,OST_StructConnectionShearStuds=>STEEL_ELEM_SHEARSTUD_TOTAL_WEIGHT,_=>STEEL_ELEM_EXACT_WEIGHT};
            double? kg=Read(weight) is double w&&w>0?UnitUtils.ConvertFromInternalUnits(w,UnitTypeId.Kilograms):null;
            if(kg==null&&sub==null&&!hardware)
                try{kg=SpdsSource.ReadElement(doc,e,MassMap).MassKg;}catch(ToolInputException){ }
            if(count==null||kg==null||designation.Contains('?')||mark=="")issues.Add($"{id}: incomplete mark, size, quantity or mass");
            rows.Add(new(id,kind,mark,designation.Trim(),count,kg));
        }
        foreach(var id in ids)
        {
            ToolContext.ThrowIfCancelled();
            var e=NativeToolUtil.Element(doc,id.Value);
            if(e.ViewSpecific)continue;
            if(!scoped&&e.Category?.BuiltInCategory is OST_StructuralFraming or OST_StructuralColumns)
            {
                if(e is not FamilyInstance f)continue;
                if(f.StructuralMaterialType!=Autodesk.Revit.DB.Structure.StructuralMaterialType.Steel)
                {
                    if(f.StructuralMaterialType.ToString()=="Undefined")issues.Add($"{id}: unknown structural material excluded");
                    continue;
                }
            }
            if(e is StructuralConnectionHandler h)
            {
                int n=rows.Count;
                foreach(var part in h.GetSubelements())Add(e,part);
                if(n==rows.Count)issues.Add($"{id}: no supported connection parts");
                if(SteelRules.IsPrototype(ModelProvenance.Read(e)))issues.Add($"{id}: не проверено");
            }
            else if(e.Category!=null&&categories.Contains(e.Category.BuiltInCategory))Add(e,null);
            else issues.Add($"{id}: unsupported category");
        }
        var groups=rows.GroupBy(r=>(r.Kind,r.Mark,r.Designation)).OrderBy(g=>g.Key.Kind).ThenBy(g=>g.Key.Mark)
            .Select(g=>new{g.Key.Kind,g.Key.Mark,g.Key.Designation,count=g.All(r=>r.Count!=null)?g.Sum(r=>r.Count):null,
                kg=g.All(r=>r.Mass!=null)?g.Sum(r=>r.Mass):null,sources=g.Select(r=>r.Id).ToArray()}).ToArray();
        var diff=input.TryGetValue("schedule",out var schedule)?SteelFabrication.Compare(
            groups.Where(g=>g.count.HasValue).Select(g=>new SteelFabrication.Item(g.Mark,g.Designation,g.count!.Value)),
            SteelBoltStack.Rows(schedule)):null;
        if(groups.Length is 0 or >500)throw new ToolInputException("Require 1..500 grouped rows. Check source_ids.");
        var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(rows.OrderBy(r=>r.Id,StringComparer.Ordinal)))));
        if(check)
        {
            var record=ModelProvenance.Read(existing!)!.Value;
            if(!record.TryGetProperty("fingerprint",out var stamp)||stamp.GetString()!=fingerprint)
                return $"Refresh steel_rollup schedule_id={existing!.Id.Value}. Source rows changed.";
            if(record.TryGetProperty("incomplete",out var incomplete)&&incomplete.GetBoolean())
                return $"Steel schedule {existing!.Id.Value} has unresolved evidence. Recheck sources and reference rows.";
            if(issues.Count!=0)return $"Steel schedule {existing!.Id.Value} has {issues.Count} incomplete or unverified sources.";
            return "";
        }
        if(diff is {Length:>0})issues.Add("Detail and schedule differ.");
        var total=issues.Count==0&&groups.All(g=>g.kg.HasValue)?groups.Sum(g=>g.kg):null;
        var result=Commit(doc,"КМ · Сводная спецификация",preview,()=>{
            var data=new List<object?[]>();
            for(int i=0;i<=groups.Length;i++)
            {
                var g=i<groups.Length?groups[i]:null;
                object?[] values=[i+1,g?.Mark??"",g?.Kind??"Итого",g?.Designation??$"Срез {DateTime.Now:dd.MM.yyyy HH:mm}",g?.count,
                    g==null?total:g.kg,g==null?(issues.Count>0?"не проверено":""):g.count==null||g.kg==null?"неполно":""];
                data.Add(values);
            }
            var schedule=NativeKeyTable.Write(doc,name,existing,data);
            ModelProvenance.Write(schedule,new{generator=Name,fingerprint,incomplete=issues.Count!=0,source_ids=scoped?ids.Select(k=>k.Value):null,updated=DateTime.UtcNow});
            return schedule.Id.Value;
        });
        return JsonSerializer.Serialize(new{preview,live=false,representation="ViewSchedule.KeySchedule",
            schedule_id=preview?(long?)null:result.Value,groups,total_kg=total,issues,differences=diff,result.Warnings});
    }

}
