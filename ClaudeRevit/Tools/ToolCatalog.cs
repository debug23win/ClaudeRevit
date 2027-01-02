using System;
using System.Collections.Generic;
using System.Linq;

namespace ClaudeRevit.Tools;

// Groups tools into coarse categories so the user can switch whole groups off in Settings.
// The point is token budget: every request re-sends the full tool list (and on
// OpenAI-compatible providers there is no prompt caching, so it is re-counted every turn),
// which alone can blow a free tier's tokens-per-minute limit. Turning off the groups you
// don't need shrinks each request. Provider cache behavior varies. Categorisation is a coarse, class-name heuristic —
// it only has to be good enough to disable big chunks (MEP, sheets, schedules, views…).
public static class ToolCatalog
{
    // Display order for the settings checkboxes; unknown categories are appended after.
    public static readonly string[] Order =
    {
        "Query", "Modeling", "Family editor", "Rebar", "Annotation", "Views",
        "Visibility", "Sheets", "Schedules", "Documentation", "Coordination", "Structural analysis",
        "Groups", "MEP", "Export", "ModPlus", "ModPlus headless", "Code & learning"
    };

    public static string CategoryOf(IRevitTool tool)
    {
        var n = tool.GetType().Name;
        if(n=="SteelRollup")return "Schedules";
        if(n=="SteelTruss")return "Documentation";
        if(n.Contains("Steel",StringComparison.Ordinal))return "Modeling";
        if(n == "DrawingIsolation") return "Visibility";
        if(n == "DesignReview") return "Documentation";
        if(n == "FrameExchange") return "Structural analysis";
        if(n == "SpatialStructure") return "Modeling";
        if(n == "ProjectDashboard") return "Query";
        if(n == "AutoDetailView") return "Annotation";
        if(n == "StructuralJoint") return "Modeling";
        if(n == "DrawingCheckpoint") return "Documentation";
        if(n == "ReplicateNode") return "Modeling";
        if(n == "StructuralAudit") return "Structural analysis";
        if(n is "CheckBeam")return "Structural analysis";
        if(n is "AuditDrawings" or "FixDrawing") return "Documentation";
        if(n is "ReviewPdf" or "KrIssue") return "Export";
        if(n is "ReviewParameters" or "KrFrame") return "Modeling";
        if (tool.Name.StartsWith("modplus_mpr", StringComparison.Ordinal)) return "ModPlus headless";
        if (tool.Name == "run_modplus_headless" || n == "RunModPlusHeadless") return "ModPlus";
        if (n is "GetModPlusTools" or "GetModPlusAlgorithm" or "ModPlusSumParameters" or "RunModPlusCommand") return "ModPlus";
        if(n is "UpsertConnectionNode" or "PlanTrussLayout" or "RunCheckpointJob") return "Modeling";
        if(n is "CreateParametricSection" or "InspectFamilyFiles") return "Family editor";
        if(n.Contains("Spds",StringComparison.Ordinal))return "Schedules";
        bool Has(params string[] keys) => keys.Any(k => n.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
        if (n.StartsWith("Generate",StringComparison.Ordinal) || n is "SetModelProvenance") return "Modeling";
        if (n is "ValidateCSharp" or "GetVerifiedExperience" or "VerifyModelResult") return "Code & learning";
        if (n is "BimStarterModelTools" or "RunBimStarterCommand") return "Modeling";
        if (n is "AuditNorms" or "AnnotateNormFindings" or "ComputeTep" or "CreateRoomExplication" or "CreateFloorExplication"
                or "CreateFinishSchedule" or "FillTitleBlock" or "FitScheduleToSheet" or "NumberRooms") return "Documentation";
        if (n is "CheckClashes" or "ExportIfc" or "ExportNwc" or "DwgToModel" or "IfcToNative" or "SnapshotModel" or "CompareModelVersions" or "CheckModelPackage") return "Coordination";
        if (n is "GetAnalyticalModel" or "CreateAnalyticalModel" or "CreateStructuralLoads" or "CreateBoundaryConditions"
                or "CheckAnalyticalModel" or "CreateLoadCombinations") return "Structural analysis";
        if (n is "AuditRebar" or "CreateStirrupZones" or "ListFabricTypes" or "CreateFabricSheetType" or "CreateFabricArea" or "CreateFabricSheet"
                or "SpliceRebar" or "UnifyRebars" or "ConvertReinforcementSystem" or "SetRebarRounding" or "CreateBarBendingSchedule") return "Rebar";
        if (n is "GetSteelConnections" or "SetSteelConnection" or "SteelSolidCuts" or "AddSteelFabricationInfo") return "Modeling";
        if (n is "PdfToModel" or "CreateStair" or "CreateRailing" or "CreateToposolid") return "Modeling";

        // Specific groups first so a broad keyword (e.g. "Delete", "Family") doesn't steal a
        // tool that belongs to a narrower group.
        if (Has("Rebar", "Reinforcement")) return "Rebar";
        if (Has("FamilyParameter", "FamilyDimension", "LinearArray", "FamilyInstances", "ReferencePlanes", "AssociateFamily", "FamilyStructure", "FlexFamily", "FamilyForm", "FamilyEditor", "NestedFamily"))
            return "Family editor";
        if (Has("SaveTool", "DeleteTool", "EjectTool", "ToolSource", "CustomTools", "Memory", "Journal",
                "DiagnosticReport", "FullResult", "ExecuteCSharp", "RunDynamo", "DependentElements"))
            return "Code & learning";
        if (Has("Duct", "Pipe")) return "MEP";
        if (Has("Schedule")) return "Schedules";
        if (Has("Sheet", "Viewport")) return "Sheets";
        if (Has("Export")) return "Export";
        if (Has("Dimension", "Tag", "TextNote", "DetailLine", "FilledRegion", "Revision", "SpotElevation", "SpotCoordinate"))
            return "Annotation";
        if (Has("View", "Section", "Elevation", "Callout", "Camera", "Crop", "Scale", "Drafting"))
            return "Views";
        if (Has("Group")) return "Groups";
        if (Has("Hide", "Isolate", "Filter", "Color", "ResetView", "CategoryInView")) return "Visibility";
        if (Has("Wall", "Floor", "Roof", "Column", "Beam", "Foundation", "Room", "Grid", "Level",
                "CurtainWall", "Opening", "Topography", "ModelLine", "Shaft", "Material", "SketchPlane",
                "JoinGeometry", "Mirror", "Array", "Move", "Rotate", "Copy", "Delete", "Pin", "Rename",
                "FlipWall", "Symbol", "PlaceFamily", "LoadFamily", "Family", "Door", "Window", "ChangeElementType",
                "SetParameter", "SetType", "PlaceSymbol", "PlaceGroup", "Duplicate"))
            return "Modeling";
        return "Query";
    }

    // ------------------------------------------------------------------------------------------
    // Progressive tool loading. The single biggest token sink is the tool catalogue: ~180 tools
    // are re-sent on EVERY request (fully re-billed on alt providers, which have no prompt cache).
    // So we only ever send a small CORE set plus a find_tools meta-tool; the specialised long tail
    // (rebar, MEP, schedules, sheets, annotation, view creation, family-editor authoring, export,
    // groups, visibility) is loaded on demand — the model calls find_tools, or we pre-load a group
    // when the user's message clearly points at it. Everything stays reachable; it just isn't paid
    // for until needed. This trims the per-request catalogue by roughly two thirds.
    //
    // The curated core set + the search/prewarm scorer live in Services.ToolSearchLogic (a pure,
    // Revit-free class so they can be unit-tested). ToolCatalog is the thin Revit-side adapter.
    public static readonly HashSet<string> CoreToolNames = Services.ToolSearchLogic.CoreToolNames;

    // Custom tools (user's own saved patterns) are always visible — few in number, and they ARE
    // the user's proven work — never hidden behind a search.
    public static bool IsCustom(IRevitTool tool) => tool is DynamicToolProxy;

    public static bool IsCore(IRevitTool tool) =>
        IsCustom(tool) || CoreToolNames.Contains(tool.Name);

    // The opt-in ModPlus per-module aliases repeat run_modplus_headless's schema. API chat reaches
    // every module through that router, so a find_tools match must not load 85 copies of it.
    public static bool IsModPlusAlias(IRevitTool tool) =>
        tool.Name.StartsWith("modplus_mpr", StringComparison.Ordinal);

    // Groups to pre-load based on the user's message. Only deferred groups are returned.
    public static List<string> PrewarmCategories(string prompt) =>
        Services.ToolSearchLogic.Prewarm(prompt);

    // find_tools backend: adapt the registered tools to plain (name, desc, category, isCore)
    // records and delegate bounded individual-tool selection to the pure logic.
    public static Services.ToolSearchLogic.SearchResult Search(IEnumerable<IRevitTool> allTools, string query)
    {
        var infos = allTools.Select(t =>
            new Services.ToolSearchLogic.ToolInfo(t.Name, t.Description, CategoryOf(t), IsCore(t)));
        return Services.ToolSearchLogic.Search(infos, query);
    }

    // (category, count) over a set of tools, in display order.
    public static List<(string Category, int Count)> Summarize(IEnumerable<IRevitTool> tools)
    {
        var counts = new Dictionary<string, int>();
        foreach (var t in tools)
        {
            var c = CategoryOf(t);
            counts[c] = counts.GetValueOrDefault(c) + 1;
        }
        var ordered = Order.Where(counts.ContainsKey).Select(c => (c, counts[c]));
        var extra = counts.Keys.Except(Order).OrderBy(c => c).Select(c => (c, counts[c]));
        return ordered.Concat(extra).ToList();
    }
}
