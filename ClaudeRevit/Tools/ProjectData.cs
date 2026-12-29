using System.IO;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

public sealed partial class ProjectData : IRevitTool
{
    public string Name => "project_data";
    public string Description => "Disk SQLite analytics of active document categorized instances. Use facts for links, types and extended data. Automatically synchronize live before reading. Fields id,uid,category,name,type_id,level_id,mark,length_m,area_m2,volume_m3. Save a selection to reuse via source without rescanning. Compare source to other by id+uid. Historical results are not current evidence. Use native tools to verify IDs before edits.";
    public bool RequiresTransaction => false;
    public InputSchema InputSchema => NativeToolUtil.Schema(new()
    {
        ["dataset"]=NativeToolUtil.Field("string","facts: parameters, types, geometry, relations, drawings, warnings, links. Search filters keys; category restricts the indexed scope for element datasets."),
        ["link_id"]=NativeToolUtil.Field("integer","Optional loaded Revit link instance. Coordinates returned in host frame."),
        ["element_id"]=NativeToolUtil.Field("integer","Optional ID filter for facts"),
        ["action"] = NativeToolUtil.Field("string", "query (default), facts, health, history (last 32 syncs), aggregate, save, list, compare, join, export (CSV), drop (saved selection), rebuild"),
        ["source"] = NativeToolUtil.Field("string", "live or result_id from save"),
        ["other"] = NativeToolUtil.Field("string", "Second selection or live for compare/join"),
        ["category"] = NativeToolUtil.Field("string", "Exact localized category"),
        ["search"] = NativeToolUtil.Field("string", "Literal substring of name or mark"),
        ["level_id"] = NativeToolUtil.Field("integer", "Level ID"),
        ["type_id"] = NativeToolUtil.Field("integer", "Type ID"),
        ["group"] = NativeToolUtil.Field("string", "Comma separated category,level_id,type_id,name,mark"),
        ["measure"] = NativeToolUtil.Field("string", "volume_m3, length_m or area_m2. Missing values excluded."),
        ["offset"] = NativeToolUtil.Field("integer", "Row offset"),
        ["limit"] = NativeToolUtil.Field("integer", "1..200")
    });
    private sealed class State
    {
        public long Revision;
        // Keep the file in use across connection closures; other Revit instances must not reap it.
        public FileStream? Lease;
        public bool Full = true;
        public readonly HashSet<long> Dirty = new();
        public void Reset() { Full = true; Dirty.Clear(); }
    }
    // Revit API thread only. Never retain a Document, Element, geometry or SQLite connection.
    private static readonly Dictionary<string, State> States = new();
    private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeRevit", "Index");
    internal static void Shutdown()
    {
        foreach (var key in States.Keys.ToArray()) Close(key);
    }
    internal static void Close(string key)
    {
        if (!States.Remove(key, out var state)) return;
        state.Lease?.Dispose();
        try { File.Delete(Path.Combine(Root, key + ".db")); File.Delete(Path.Combine(Root, key + ".lock")); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    internal static void Changed(object? sender, DocumentChangedEventArgs args)
    {
        try
        {
            var doc = args.GetDocument();
            if (DocumentSessions.ExistingKey(doc) is not string key) return;
            AnalysisJobs.Changed(key);
            if (!States.TryGetValue(key, out var state)) return;
            state.Revision++;
            if (state.Full) return;
            var deleted = args.GetDeletedElementIds();
            var modified = args.GetModifiedElementIds();
            var added = args.GetAddedElementIds();
            if ((long)deleted.Count + modified.Count + added.Count > 4096) { state.Reset(); return; }
            foreach (var id in deleted.Concat(modified).Concat(added))
            {
                if (state.Dirty.Count >= 4096 || doc.GetElement(id) is ElementType or Family or Level or ProjectInfo)
                { state.Reset(); return; }
                state.Dirty.Add(id.Value);
            }
            if (state.Dirty.Count == 0) state.Reset();
        }
        catch { foreach (var state in States.Values) { state.Revision++; state.Reset(); } }
    }
    public string Execute(IReadOnlyDictionary<string, JsonElement> input, UIApplication app)
    {
        var doc = NativeToolUtil.Doc(app);
        if (doc.IsModifiable) throw new InvalidOperationException("Cannot index an uncommitted document.");
        var key = DocumentSessions.Key(doc);
        if (!States.TryGetValue(key, out var state))
        {
            Directory.CreateDirectory(Root);
            foreach (var path in Directory.EnumerateFiles(Root, "*.db"))
            {
                var stem = Path.GetFileNameWithoutExtension(path);
                if (!Guid.TryParseExact(stem, "N", out _) || States.ContainsKey(stem)) continue;
                try
                {
                    if (File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddDays(-2)) continue;
                    var marker = Path.ChangeExtension(path, ".lock");
                    using (var lease = File.Open(marker, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                    { File.Delete(path); File.Delete(path + "-journal"); }
                    File.Delete(marker);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            state = new State { Lease = File.Open(Path.Combine(Root, key + ".lock"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None) };
            States[key] = state;
        }
        string Text(string k, string fallback = "") => NativeToolUtil.Text(input, k, fallback);
        long? Id(string k) => input.TryGetValue(k, out var v) ? v.GetInt64() : null;
        var action = Text("action", "query");
        var q = new IndexQuery(action == "rebuild" ? "list" : action, Text("source", "live"), Text("other"), Text("category"), Text("search"), Text("group"),
            Text("measure", "volume_m3"), checked((int)(Id("offset") ?? 0)), checked((int)(Id("limit") ?? 100)), Id("level_id"), Id("type_id"));
        using var db = new ProjectIndex(Path.Combine(Root, key + ".db"));
        if(action=="health")return db.Health(state.Revision,state.Dirty.Count,state.Full);
        if(action=="facts")
            return ReadFacts(doc,db,state.Revision,Text("dataset"),q,Id("link_id"),Id("element_id"));
        if(input.ContainsKey("link_id")||input.ContainsKey("dataset")||input.ContainsKey("element_id"))
            throw new ToolInputException("Use action=facts for dataset, element_id or link_id.");
        if (action == "rebuild") {state.Revision++; state.Reset();}
        if (db.Revision("live") < 0) state.Reset();
        if (q.Source == "live" || q.Other == "live" || action == "rebuild")
        {
            if (!state.Full && state.Dirty.Count == 0 && db.Revision("live") != state.Revision) state.Reset();
            if (state.Full || state.Dirty.Count != 0)
            {
                using var collector = new FilteredElementCollector(doc);
                var all = collector.WhereElementIsNotElementType();
                var elements = state.Full ? all.Cast<Element?>() : state.Dirty.Select(id => doc.GetElement(new ElementId(id)));
                db.Sync(Rows(elements, state.Full ? all.GetElementCount() : state.Dirty.Count), state.Full ? null : state.Dirty, state.Revision, ToolContext.Current);
                state.Dirty.Clear(); state.Full = false;
            }
        }
        return db.Read(q, state.Revision, ToolContext.Current);
    }
    private static IEnumerable<IndexRow> Rows(IEnumerable<Element?> elements, int total)
    {
        int n = 0;
        foreach (var e in elements)
        {
            if ((n++ & 127) == 0) ToolContext.ReportProgress(n, total, "SQLite");
            if (e == null || e is ElementType || e.Category == null) continue;
            double? Metric(BuiltInParameter id, double factor) => e.get_Parameter(id) is { HasValue: true, StorageType: StorageType.Double } p ? p.AsDouble() * factor : null;
            const double m = 0.3048;
            yield return new(e.Id.Value, e.UniqueId, e.Category.Name, e.Name ?? "", e.GetTypeId().Value, e.LevelId.Value,
                e.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "",
                Metric(BuiltInParameter.CURVE_ELEM_LENGTH, m), Metric(BuiltInParameter.HOST_AREA_COMPUTED, m * m) ?? Metric(BuiltInParameter.ROOM_AREA, m * m),
                Metric(BuiltInParameter.HOST_VOLUME_COMPUTED, m * m * m) ?? Metric(BuiltInParameter.ROOM_VOLUME, m * m * m));
        }
    }
}
