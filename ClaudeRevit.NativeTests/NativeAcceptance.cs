using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClaudeRevit.Tools;

namespace ClaudeRevit.NativeTests;

// Loaded in a separate AssemblyLoadContext from the installed add-in. Its
// ExternalEvent runs after the launcher's transaction ends. No OnStartup, MCP
// server, pane, or global updater is started by this acceptance harness.
public static class NativeAcceptance
{
    private static readonly Handler HandlerInstance = new();
    private static ExternalEvent? _event;
    private static string? _pending;
    private static bool _running;
    public static string Queue(string requestPath)
    {
        if (_running || _pending != null) throw new InvalidOperationException("Acceptance job is already queued/running.");
        _event ??= ExternalEvent.Create(HandlerInstance);
        _pending = Path.GetFullPath(requestPath);
        var result = _event.Raise();
        if (result != ExternalEventRequest.Accepted) { _pending = null; throw new InvalidOperationException("ExternalEvent: " + result); }
        return "queued";
    }
    private static object StructuralPaths(UIApplication app)
    {
        var doc=app.Application.NewProjectDocument(UnitSystem.Metric);
        try
        {
            Target(doc);
            var type=typeof(IRevitTool).Assembly.GetType("ClaudeRevit.Tools.StructuralAudit",true)!;
            var audit=(IRevitTool)Activator.CreateInstance(type,true)!;
            long Box(BuiltInCategory category,double x,double z)
            {
                var shape=DirectShape.CreateElement(doc,new ElementId(category));
                XYZ[] p=[new(x,0,z),new(x+1,0,z),new(x+1,1,z),new(x,1,z)];
                var loop=new CurveLoop();
                for(int i=0;i<4;i++)loop.Append(Line.CreateBound(p[i],p[(i+1)%4]));
                shape.SetShape(new List<GeometryObject>{GeometryCreationUtilities.CreateExtrusionGeometry([loop],XYZ.BasisZ,1)});
                return shape.Id.Value;
            }
            using var tx=new Transaction(doc,"QA bearing");
            tx.Start();
            var root=Box(BuiltInCategory.OST_StructuralFoundation,0,0);
            var post=Box(BuiltInCategory.OST_StructuralColumns,0,1);
            var rib=Box(BuiltInCategory.OST_StructuralFraming,0,2);
            var finish=Box(BuiltInCategory.OST_StructuralFoundation,4,0);
            var unsupported=Box(BuiltInCategory.OST_StructuralColumns,4,1);
            var footing=Box(BuiltInCategory.OST_StructuralFoundation,8,0);
            var gap=Box(BuiltInCategory.OST_StructuralColumns,8,1+.25/304.8);
            if(tx.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Failed to create QA solids.");
            int Views()=>new FilteredElementCollector(doc).OfClass(typeof(View3D)).GetElementCount();
            int count=Views();
            var raw=audit.Execute(new Dictionary<string,JsonElement>{
                ["element_ids"]=JsonSerializer.SerializeToElement(new[]{root,post,rib,finish,unsupported,footing,gap}),
                ["finish_ids"]=JsonSerializer.SerializeToElement(new[]{finish}),
                ["create_view"]=JsonSerializer.SerializeToElement(true)
            },app);
            using var data=JsonDocument.Parse(raw);
            var rows=data.RootElement.GetProperty("rows").EnumerateArray().ToDictionary(r=>r.GetProperty("id").GetInt64(),r=>r.GetProperty("next_support"));
            if(rows[post].GetInt64()!=root||rows[rib].GetInt64()!=post||
               rows[unsupported].ValueKind!=JsonValueKind.Null||rows[gap].ValueKind!=JsonValueKind.Null||Views()!=count)
                throw new InvalidOperationException("Invalid support or leaked review view: "+raw);
            return new{passed=true,report=data.RootElement.Clone()};
        }
        finally{Target(null);doc.Close(false);}
    }

    private sealed class Handler : IExternalEventHandler
    {
        public string GetName() => "ClaudeRevit native acceptance (disposable documents only)";
        public void Execute(UIApplication app)
        {
            var requestPath = _pending; _pending = null;
            if (requestPath == null) return;
            _running = true;
            var clock = Stopwatch.StartNew();
            var output = requestPath + ".result.json";
            var openBefore = app.Application.Documents.Cast<Document>().ToArray();
            var activeBefore = app.ActiveUIDocument?.Document;
            var modifiedBefore = openBefore.ToDictionary(d => d, d => d.IsModified);
            object? result = null; string? error = null;
            try
            {
                File.WriteAllText(requestPath + ".started.json", JsonSerializer.Serialize(new { utc = DateTime.UtcNow, state = "running" }));
                var failureType = typeof(InspectFamilyFiles).Assembly.GetType("ClaudeRevit.Tools.FamilyInspectionFailures", true)!;
                using var backgroundFailures = (IDisposable)Activator.CreateInstance(failureType, app.Application)!;
                using var request = JsonDocument.Parse(File.ReadAllText(requestPath));
                var root = request.RootElement;
                var action = root.GetProperty("action").GetString();
                if (action == "tool")
                {
                    var typeName = root.GetProperty("type").GetString()!;
                    var type = typeof(InspectFamilyFiles).Assembly.GetType("ClaudeRevit.Tools." + typeName, true)!;
                    if (Activator.CreateInstance(type) is not IRevitTool tool) throw new InvalidOperationException("Not a native tool.");
                    // This entry point inspects references only. Editing/model tests
                    // below must create their own disposable document explicitly.
                    if (tool is not (InspectFamilyFiles or AnalyzeFamilyStructure or FlexFamily)) throw new InvalidOperationException("Reference tool is not read-only or rollback-only.");
                    var input = root.GetProperty("arguments").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
                    result = JsonSerializer.Deserialize<JsonElement>(tool.Execute(input, app));
                }
                else if (action == "sections") result = SyntheticFixtures.Sections(app, root);
                else if (action == "checkpoint") result = SyntheticFixtures.Checkpoint(app, root);
                else if (action == "nested") result = SyntheticFixtures.Nested(app, root);
                else if (action == "live_schedule") result = SyntheticFixtures.LiveSchedule(app, root);
                else if (action == "benchmark_probe") result = SyntheticFixtures.BenchmarkProbe(app);
                else if (action == "dependent_node") result = SyntheticFixtures.DependentNode(app, root);
                else if (action == "bore") result = GeometryFixtures.Bore(app,root);
                else if (action == "reference_placement") result = GeometryFixtures.ReferencePlacement(app,root);
                else if (action == "schedule_forms") result = SyntheticFixtures.ScheduleForms(app,root);
                else if (action == "structural_paths") result = StructuralPaths(app);
                else if (action == "review_fixes") result = ReviewFixtures.Run(app);
                else if (action == "template_probe")
                {
                    var rows = new List<object>();
                    foreach (var template in root.GetProperty("templates").EnumerateArray())
                    {
                        Document? family = null;
                        try
                        {
                            family = app.Application.NewFamilyDocument(template.GetString()!);
                            rows.Add(new { template = template.GetString(), view = family.ActiveView?.Name, direction = family.ActiveView == null ? null : new[] { family.ActiveView.ViewDirection.X, family.ActiveView.ViewDirection.Y, family.ActiveView.ViewDirection.Z },
                                views = new FilteredElementCollector(family).OfClass(typeof(View)).Cast<View>().Where(v => !v.IsTemplate).Select(v => new { name = v.Name, kind = v.ViewType.ToString(), direction = new[] { v.ViewDirection.X, v.ViewDirection.Y, v.ViewDirection.Z } }).ToArray(),
                                parameters = family.FamilyManager.Parameters.Cast<FamilyParameter>().Select(p => new { name = p.Definition.Name, instance = p.IsInstance, spec = p.Definition.GetDataType().TypeId }).ToArray() });
                        }
                        finally { if (family is { IsValidObject: true }) family.Close(false); }
                    }
                    result = rows;
                }
                else throw new InvalidOperationException("Unknown acceptance action: " + action);
            }
            catch (Exception ex) { error = ex.ToString(); }
            finally
            {
                _running = false;
                var openAfter = app.Application.Documents.Cast<Document>().ToArray();
                var originalDocumentsPreserved = openBefore.All(d => d.IsValidObject && openAfter.Contains(d) && d.IsModified == modifiedBefore[d]);
                var activeAfter = app.ActiveUIDocument?.Document;
                // Revit may return a new managed wrapper for the same native document.
                var activePreserved = activeBefore == null ? activeAfter == null :
                    activeAfter != null && activeBefore.IsValidObject && activeBefore.Equals(activeAfter);
                File.WriteAllText(output, JsonSerializer.Serialize(new { utc = DateTime.UtcNow, revit = app.Application.VersionNumber, build = app.Application.VersionBuild,
                    assembly_sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(InspectFamilyFiles).Assembly.Location))).ToLowerInvariant(),
                    elapsed_seconds = clock.Elapsed.TotalSeconds, original_documents_preserved = originalDocumentsPreserved, active_document_preserved = activePreserved,
                    background_document_leaks = openAfter.Except(openBefore).Select(d => d.Title).ToArray(), result, error }, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
    }
    internal static void Target(Document? document)
    {
        var type = typeof(InspectFamilyFiles).Assembly.GetType("ClaudeRevit.Tools.ToolContext", true)!;
        if (document == null) type.GetMethod("Clear")!.Invoke(null, null);
        else type.GetMethod("Set")!.Invoke(null, new object?[] { CancellationToken.None, document, null });
    }
}
