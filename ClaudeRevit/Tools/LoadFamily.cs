using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ClaudeRevit.Tools;

public class LoadFamily : IRevitTool
{
    public string Name => "load_family";

    public string Description =>
        "Loads a Revit family file (.rfa) from a disk path into the active document. " +
        "If a family with the same name already exists, the new one replaces it (existing instance " +
        "parameter values are preserved). The user must supply an absolute file path.";

    public InputSchema InputSchema => new()
    {
        Properties = new Dictionary<string, JsonElement>
        {
            ["symbol_name"] = NativeToolUtil.Field("string","Load only this exact type via LoadFamilySymbol. Otherwise try whole family, falling back to filename as type name."),
            ["file_path"] = JsonSerializer.SerializeToElement(new
            {
                type = "string",
                description = "Absolute path to the .rfa file (e.g., 'C:\\\\Path\\\\To\\\\Door.rfa')."
            })
        },
        Required = ["file_path"]
    };

    // Keep family load outside run_batch and use an isolated transaction.
    public bool RequiresTransaction => false;
    public bool RequiresNoTurnGroup => true;

    // Adds or renames something the project catalog lists.
    public bool InvalidatesCatalog => true;
    public bool MutatesWithoutTransaction => true;

    public string Execute(IReadOnlyDictionary<string, JsonElement> input, UIApplication app)
    {
        var doc = ToolContext.UiDocument(app)?.Document
            ?? throw new InvalidOperationException("No document is open.");

        var path = ToolInput.RequiredText(input, "file_path")!;
        if (!File.Exists(path))
            throw new InvalidOperationException($"File not found: {path}");
        if (!path.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"File must be a .rfa family file (got: {Path.GetExtension(path)}).");

        var symbol=NativeToolUtil.Text(input,"symbol_name");
        return NativeToolUtil.Commit(doc,"Load family",false,()=>Load(doc,path,symbol)).Value;
    }

    internal static string Load(Document doc,string path,string symbol)
    {
        Family? family=null;
        string method="LoadFamily";
        long? selected=null;
        if(string.IsNullOrWhiteSpace(symbol))
        {
            try{if(!doc.LoadFamily(path,new SilentLoadOptions(),out family))family=null;}
            catch(Autodesk.Revit.Exceptions.ArgumentException){family=null;}
        }
        if(family==null)
        {
            method="LoadFamilySymbol";
            if(string.IsNullOrWhiteSpace(symbol))symbol=Path.GetFileNameWithoutExtension(path);
            if(!doc.LoadFamilySymbol(path,symbol,new SilentLoadOptions(),out var loaded)||loaded==null)
                throw new ToolInputException($"Revit rejected {Path.GetFileName(path)} / {symbol}. Supply an exact symbol_name or check the loaded family.");
            selected=loaded.Id.Value;
            family=loaded.Family;
        }
        var symbolIds = family.GetFamilySymbolIds();
        return Services.Json.Serialize(new
        {
            method, symbol_id=selected,
            family_id = family.Id.Value,
            family_name = family.Name,
            category = family.FamilyCategory?.Name,
            type_count = symbolIds.Count,
            type_ids = new List<long>(symbolIds.Count).Tap(list =>
            {
                foreach (var id in symbolIds) list.Add(id.Value);
            })
        });
    }

    private sealed class SilentLoadOptions : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
        {
            overwriteParameterValues = false;
            return true;
        }

        public bool OnSharedFamilyFound(
            Family sharedFamily, bool familyInUse,
            out FamilySource source, out bool overwriteParameterValues)
        {
            source = FamilySource.Project;
            overwriteParameterValues = false;
            return true;
        }
    }
}

internal static class ListTapExtensions
{
    public static List<T> Tap<T>(this List<T> list, Action<List<T>> action)
    {
        action(list);
        return list;
    }
}
