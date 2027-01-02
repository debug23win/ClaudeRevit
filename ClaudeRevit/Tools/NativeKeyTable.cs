using System.IO;
using System.Text;
using System.Security.Cryptography;
using Autodesk.Revit.DB;
using static Autodesk.Revit.DB.BuiltInCategory;

namespace ClaudeRevit.Tools;

// Native key rows for composite data that cannot be bound to Revit subelements.
// No proxy model instances or annotation geometry. Retain the view when refreshing.
internal static class NativeKeyTable
{
    public static ViewSchedule Write(Document doc,string name,ViewSchedule? existing,
        IReadOnlyList<object?[]> rows,string[]? headers=null,double[]? widths=null)
    {
            var category=existing?.Definition.CategoryId??new[]{OST_GenericModel,OST_StructuralFraming,OST_StructuralColumns}
                .Select(c=>new ElementId(c)).FirstOrDefault(id=>ViewSchedule.IsValidCategoryForKeySchedule(id)
                    &&Autodesk.Revit.DB.Category.GetCategory(doc,id)?.AllowsBoundParameters==true)
                ??throw new ToolInputException("No compatible category for a key schedule in this project.");
            var fields=Bind(doc,category,headers,widths);
            var schedule=existing??ViewSchedule.CreateKeySchedule(doc,category);
            var d=schedule.Definition;
            if(existing==null)
            {
                schedule.Name=name;
                d.ShowTitle=true;d.ShowHeaders=true;d.ShowGridLines=true;
                foreach(var f in fields)
                {
                    var definition=SharedParameterElement.Lookup(doc,f.Guid);
                    var candidate=d.GetSchedulableFields().SingleOrDefault(sf=>sf.ParameterId==definition.Id)
                        ??throw new ToolInputException("Unavailable native schedule field "+f.Heading);
                    var column=d.AddField(candidate);
                    column.ColumnHeading=f.Heading;
                    column.GridColumnWidth=column.SheetColumnWidth=f.Width/Units.MmPerFoot;
                    if(f.Type==SpecTypeId.Mass)
                    {
                        using var fmt=new FormatOptions(UnitTypeId.Kilograms){UseDefault=false,Accuracy=.001};
                        column.SetFormatOptions(fmt);
                    }
                }
                d.GetField(0).IsHidden=true;
                doc.Regenerate();
            }
            var body=schedule.GetTableData().GetSectionData(SectionType.Body);
            var initial=new FilteredElementCollector(doc,schedule.Id).WhereElementIsNotElementType().ToElements();
            if(existing!=null)
            {
                var keyName=schedule.KeyScheduleParameterName;
                var rowIds=initial.Select(e=>e.Id).ToHashSet();
                if(new FilteredElementCollector(doc).OfCategoryId(category).WhereElementIsNotElementType()
                    .Any(e=>e.GetParameters(keyName).Any(p=>p.StorageType==StorageType.ElementId&&rowIds.Contains(p.AsElementId()))))
                    throw new ToolInputException("Schedule keys assigned to model elements. Refresh refused.");
            }
            int wanted=rows.Count;
            for(int i=initial.Count;i<wanted;i++)
            {
                ToolContext.ThrowIfCancelled();
                body.InsertRow(body.FirstRowNumber);
            }
            for(int i=initial.Count;i>wanted;i--)
            {
                ToolContext.ThrowIfCancelled();
                body.RemoveRow(body.LastRowNumber);
            }
            doc.Regenerate();
            var keys=new FilteredElementCollector(doc,schedule.Id).WhereElementIsNotElementType().ToElements();
            if(keys.Count!=wanted)throw new ToolInputException("Key row count differs from the requested steel bill.");
            for(int i=0;i<wanted;i++)
            {
                var key=keys[i];
                var values=rows[i];
                for(int j=0;j<fields.Length;j++)
                {
                    var param=key.get_Parameter(fields[j].Guid)??throw new ToolInputException("Missing key field "+fields[j].Heading);
                    bool ok=values[j] switch{
                        int number=>param.Set(number),
                        double mass=>param.Set(UnitUtils.ConvertToInternalUnits(mass,UnitTypeId.Kilograms)),
                        string text=>param.Set(text),
                        _=>!param.HasValue||param.ClearValue()};
                    if(!ok)throw new ToolInputException("Could not write key field "+fields[j].Heading);
                }
            }
            if(existing==null)d.AddSortGroupField(new ScheduleSortGroupField(d.GetField(1).FieldId));
            return schedule;
    }

    private sealed record Column(string Key,string Heading,double Width,ForgeTypeId Type,Guid Guid);
    private static Column[] Bind(Document doc,ElementId category,string[]? headers,double[]? widths)
    {
        Column Field(string key,string heading,double width,ForgeTypeId spec)
        {
            var bytes=SHA256.HashData(Encoding.UTF8.GetBytes($"ClaudeRevit.SteelBill.v1|{category.Value}|{key}"));
            return new(key,heading,width,spec,new Guid(bytes[..16]));
        }
        Column[] fields=[Field("Order","№",12,SpecTypeId.Int.Integer),Field("Mark","Марка",24,SpecTypeId.String.Text),
            Field("Part","Вид",28,SpecTypeId.String.Text),Field("Item","Обозначение, мм",80,SpecTypeId.String.Text),
            Field("Count","Кол.",16,SpecTypeId.Int.Integer),Field("Mass","Масса, кг",26,SpecTypeId.Mass),
            Field("Note","Примечание",36,SpecTypeId.String.Text)];
        if(headers!=null)
            fields=new[]{fields[0]}.Concat(headers.Select((h,i)=>Field("Text"+i,h,widths![i],SpecTypeId.String.Text))).ToArray();
        var missing=fields.Where(f=>SharedParameterElement.Lookup(doc,f.Guid)==null).ToArray();
        if(missing.Length==0)return fields;
        var app=doc.Application;var previous=app.SharedParametersFilename;
        var path=Path.Combine(Path.GetTempPath(),"ClaudeRevit-bill-"+Guid.NewGuid().ToString("N")+".txt");
        try
        {
            File.WriteAllText(path,"# Steel bill\n*META\tVERSION\tMINVERSION\nMETA\t2\t1\n*GROUP\tID\tNAME\nGROUP\t1\tClaudeRevit\n",Encoding.UTF8);
            app.SharedParametersFilename=path;
            var group=app.OpenSharedParameterFile()?.Groups.get_Item("ClaudeRevit")??throw new ToolInputException("Cannot define bill fields.");
            var set=app.Create.NewCategorySet();set.Insert(Autodesk.Revit.DB.Category.GetCategory(doc,category));
            foreach(var f in missing)
            {
                var options=new ExternalDefinitionCreationOptions("CR_Bill_"+f.Key,f.Type)
                    {GUID=f.Guid,HideWhenNoValue=true,UserModifiable=false};
                if(!doc.ParameterBindings.Insert(group.Definitions.Create(options),app.Create.NewInstanceBinding(set),GroupTypeId.Data))
                    throw new ToolInputException("Cannot bind bill field "+f.Heading);
            }
            doc.Regenerate();
        }
        finally{app.SharedParametersFilename=previous;File.Delete(path);}
        return fields;
    }
}
