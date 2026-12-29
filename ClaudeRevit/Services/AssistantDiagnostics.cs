using System.Text.RegularExpressions;

namespace ClaudeRevit.Services;

internal static class AssistantDiagnostics
{
    internal static string Explain(string error)
    {
        string advice = error switch
        {
            _ when error.Contains("CS1061") || error.Contains("CS0117") || error.Contains("CS1501") || error.Contains("CS7036") ||
                error.Contains("CS1503") => "Inspect revit_api_lookup for the declaring type and overload in this Revit build. Check units, static vs instance and argument order.",
            _ when error.Contains("CS0246") || error.Contains("CS0104") || error.Contains("CS0234") => "Check the exact namespace and available API type with revit_api_lookup. Use its fully qualified name.",
            _ when error.Contains("CS0029") || error.Contains("CS0266") => "Check return types. Revit ElementId.Value uses Int64.",
            _ when error.Contains("ModificationOutsideTransaction") => "Inspect the transaction contract for execute_csharp before retrying. Only change a modifiable document.",
            _ when error.Contains("InvalidObjectException") => "Re-read the element from the bound document. Do not reuse objects after rollback or deletion.",
            _ when error.Contains("ArgumentException") => "Inspect document ownership, units, tolerances and permitted overloads before retrying.",
            _ when error.Contains("NullReferenceException") => "Check missing elements, category, parameter and active view before dereferencing.",
            _ => ""
        };
        return advice.Length==0?error:error+"\nDiagnostic: "+advice;
    }
    internal static (string Clean,int Duplicates,string[] Conflicts) Notes(string raw)
    {
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var conflicts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int duplicates=0;
        var kept=new List<string>();
        foreach(var paragraph in Regex.Split(raw,@"(?m)(?=^- )"))
        {
            var note=paragraph.Trim();
            if(note.Length==0) continue;
            if(!seen.Add(note)){duplicates++;continue;}
            kept.Add(paragraph);
            var eq=note.IndexOf('=');
            if(eq<3 || eq>80 || !note.StartsWith("- ") || note.Contains('\n'))continue;
            var key=note[2..eq].Trim();
            var value=note[(eq+1)..].Trim();
            if(values.TryGetValue(key,out var other) && value!=other)conflicts.Add(key);
            values[key]=value;
        }
        return (string.Concat(kept),duplicates,conflicts.ToArray());
    }
}
