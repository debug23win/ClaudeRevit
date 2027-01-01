using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.UI;
using ClaudeRevit.Services;

namespace ClaudeRevit.Tools;

public sealed class AnalysisJobs : IRevitTool
{
    public string Name => "analysis_jobs";
    public string Description => "Automatic retries for transient read failures and splitting timed-out sheet batches. Explicit auto_recover for crash restart, disarmed by pause or cancel. Run up to 50 read-only steps in background with status, pause/resume between steps, cancel, result per step. Separate Revit calls yield between steps. Jobs continue after chat returns. After reopening, restart saved plan from scratch to avoid mixing revisions. Use run_checkpoint_job for persistent edits.";
    public InputSchema InputSchema => NativeToolUtil.Schema(new()
    {
        ["action"] = NativeToolUtil.Field("string", "team, brief, start, status, pause, resume, cancel, result, list, restart"),
        ["auto_recover"] = NativeToolUtil.Field("boolean","Opt in for this read-only job. Restart once from scratch after crash on next open within 24h. Never retries edits."),
        ["sheet_ids"] = NativeToolUtil.Array("integer","team: 1..240 explicit sheets. Collect warnings, quantities and sheet reviews. Use brief then result for evidence."),
        ["steps"] = NativeToolUtil.Array("object", "Each {tool,arguments}. Allowed: project_data (query/aggregate/compare/join/list), audit_drawings, audit_spds_schedule, get_model_statistics, filter_elements, find_tag_overlaps."),
        ["job_id"] = NativeToolUtil.Field("string", "ID returned by start"),
        ["step"] = NativeToolUtil.Field("integer", "1-based result step")
    }, "action");
    public bool RequiresTransaction => false;
    public string Execute(IReadOnlyDictionary<string, JsonElement> input, UIApplication app) => throw new ToolInputException("Use outside batches.");

    internal sealed class Job(string document, string root, AnalysisStep[] steps, bool recover=false, McpAgentSelection? reviewers=null)
    {
        public readonly string Id = Guid.NewGuid().ToString("N");
        public readonly string Document = document;
        public readonly string Root = root;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public readonly CancellationTokenSource Stop = new();
        public volatile int Total = steps.Length;
        public int Replans, Retries;
        internal string Pending=>Path.Combine(Root, Id+".pending");
        private readonly object?[] briefs = new object?[100];
        internal readonly long ReviewVersion=WritePlans.Version(document);
        private ReviewVote[] votes=[];
        internal bool Accepted=>reviewers!=null&&Finished&&Stage=="completed"&&ReviewVote.Accepted(votes,true,Stale);
        public object Report() => new { job=Snapshot(),votes,accepted=Accepted, evidence=briefs.Take(Done).ToArray(), usable=Finished && !Stale && Stage=="completed" };
        public volatile int Done;
        public volatile bool Paused, Finished, Stale;
        private volatile bool armed=recover;
        internal void Disarm()
        {
            if(!armed)return;
            try { File.Delete(Pending); armed=false; }
            catch(Exception ex){ Log.Error("Job marker",ex); }
        }
        internal void Pause(){ Paused=!Finished; Disarm(); }
        internal void Cancel(){ Disarm(); Stop.Cancel(); }
        public volatile string Stage = "queued";
        public volatile string? Error;
        public long Last = Environment.TickCount64;
        internal string FileName(int i) => Path.Combine(Root, Id + "-" + i + ".json");
        public object Snapshot() => new
        {
            job_id = Id,
            stage = Stage,
            auto_recover = armed,
            replans = Replans,
            retries = Retries,
            paused = Paused,
            finished = Finished,
            stale = Stale,
            error = Error,
            completed = Done,
            total = Total,
            elapsed_s = (int)Clock.Elapsed.TotalSeconds,
            seconds_since_update = (Environment.TickCount64 - Interlocked.Read(ref Last)) / 1000
        };
        private async Task<string> ReadStep(AnalysisStep step,CancellationToken token)
        {
            if(Stale || BenchmarkRunner.IsRunning)throw new InvalidOperationException("Document changed or benchmark started.");
            Stage = $"{Done+1}/{Total} · {AnalysisPlan.Specialist(step)} · {step.Tool}";
            Interlocked.Exchange(ref Last, Environment.TickCount64);
            var tool = ToolRegistry.Instance.Get(step.Tool);
            if (tool is not (ProjectData or AuditDrawings or AuditSpdsSchedule or GetModelStatistics or FilterElements or FindTagOverlaps)
                || !ToolPolicy.IsEnabled(tool)) throw new InvalidOperationException("Unavailable tool: " + step.Tool);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(10));
            var raw = await ToolDispatcher.Instance.ExecuteAsync(step.Tool, step.Arguments, deadline.Token, Document);
            if (!ToolResult.LooksSuccessful(raw)) throw new InvalidOperationException(ToolResult.ErrorMessage(raw) ?? "Step failed.");
            return raw;
        }
        public async Task Run()
        {
            var token = Stop.Token;
            try
            {
                var plan=new List<AnalysisStep>(steps);
                var packets=new Dictionary<string,System.Text.StringBuilder>();
                var incomplete=new HashSet<string>();
                while(Done<plan.Count)
                {
                    while (Paused) await Task.Delay(300, token);
                    token.ThrowIfCancellationRequested();
                    if (Stale || BenchmarkRunner.IsRunning) throw new InvalidOperationException("Document changed or benchmark started. Restart analysis.");
                    var step=plan[Done];
                    string raw;
                    try { raw=await ReadStep(step,token); }
                    catch(Exception ex) when(!Stale && !token.IsCancellationRequested &&
                        ex is TimeoutException or OperationCanceledException or IOException)
                    {
                        var halves=AnalysisPlan.Split(step);
                        if(halves.Length==2 && plan.Count<100 && Replans<12)
                        {
                            plan.RemoveAt(Done);
                            plan.InsertRange(Done,halves);
                            Total=plan.Count;
                            Replans++;
                            continue;
                        }
                        if(Retries>=2)throw;
                        Stage="retry "+(++Retries);
                        await Task.Delay(1000*Retries,token);
                        continue;
                    }
                    if (Stale) throw new InvalidOperationException("Model changed during analysis. Restart.");
                    string path=FileName(Done+1);
                    await File.WriteAllTextAsync(path+".tmp",raw,token);
                    File.Move(path+".tmp",path,true);
                    using (var data = JsonDocument.Parse(raw))
                        {
                        var row=data.RootElement;
                        briefs[Done] = AnalysisPlan.Brief(step, row, Done+1);
                        if(reviewers!=null)
                        {
                            var role=AnalysisPlan.Specialist(step);
                            if(!packets.TryGetValue(role,out var buffer))packets[role]=buffer=new();
                            if(buffer.Length+raw.Length>48000||
                                new[]{"next_offset","next_cursor","next_finding_offset","next_after_id"}.Any(k=>row.TryGetProperty(k,out var v)&&v.ValueKind!=JsonValueKind.Null)||
                                new[]{"stale","truncated"}.Any(k=>row.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.True)||
                                role=="drawing"&&(row.GetProperty("count").GetInt32()!=0||row.GetProperty("incomplete_checks").GetInt32()!=0))
                                incomplete.Add(role);
                            else buffer.AppendLine($"Step {Done+1}: {raw}");
                        }
                    }
                    Done++;
                    await Task.Delay(50, token);
                }
                if(Stale)throw new InvalidOperationException("Model changed. Restart.");
                if(reviewers!=null)
                {
                    Stage="Независимая проверка Codex";
                    Interlocked.Exchange(ref Last,Environment.TickCount64);
                    var tasks=packets.Select(p=>incomplete.Contains(p.Key)
                        ?Task.FromResult(new ReviewVote(p.Key,"incomplete","Findings, pagination or evidence over 48000 characters. Inspect raw steps."))
                        :DesignReview.Review(p.Key,p.Value.ToString(),reviewers,token));
                    votes=await Task.WhenAll(tasks);
                    token.ThrowIfCancellationRequested();
                    if(Stale)throw new InvalidOperationException("Review expired.");
                }
                Stage = "completed";
            }
            catch (OperationCanceledException) { Stage = token.IsCancellationRequested ? "cancelled" : "timeout"; }
            catch (Exception ex) { Stage = "failed"; Error = ex.Message; }
            finally {
                Disarm();
                Clock.Stop(); Interlocked.Exchange(ref Last, Environment.TickCount64); Paused = false; Finished = true; }
        }
    }
    private static readonly ConcurrentDictionary<string, Job> Jobs = new();
    internal static Job[] List(string doc) => Jobs.Values.Where(j => j.Document == doc).OrderByDescending(j => j.Last).ToArray();
    internal static void Changed(string key)
    {
        foreach (var job in Jobs.Values.Where(j => j.Document == key)) job.Stale = true;
    }
    // Only an explicitly armed, interrupted plan is eligible. Claim before dispatch
    // so reopening a crashing model cannot produce a permanent restart loop.
    internal static void Recover(bool executing)
    {
        if(executing || BenchmarkRunner.IsRunning || ToolDispatcher.ForceSuppress ||
            ToolRegistry.Instance.Get("analysis_jobs") is not AnalysisJobs manager || !ToolPolicy.IsEnabled(manager))return;
        var current=DocumentSessions.Current;
        if(current.DocumentKey=="none")return;
        try
        {
            var folder=Path.Combine(current.Workspace.DirectoryPath,"analysis");
            if(!Directory.Exists(folder))return;
            foreach(var file in Directory.EnumerateFiles(folder,"*.pending").Take(32))
            {
                var id=Path.GetFileNameWithoutExtension(file);
                if(!Guid.TryParseExact(id,"N",out _) || Jobs.ContainsKey(id))continue;
                if(File.GetLastWriteTimeUtc(file)<DateTime.UtcNow.AddHours(-24)){ File.Delete(file); continue; }
                if(Jobs.Values.Count(j=>!j.Finished)>=3)break;
                File.Delete(file);
                Control(current.DocumentKey,new Dictionary<string,JsonElement>{
                    ["action"]=JsonSerializer.SerializeToElement("restart"),["job_id"]=JsonSerializer.SerializeToElement(id)});
            }
        }
        catch(Exception ex){Log.Error("Analysis recovery",ex);}
    }
    internal static void Shutdown()
    {
        foreach (var j in Jobs.Values) j.Cancel();
    }
    internal static void Close(string key)
    {
        DesignReview.Close(key);
        foreach (var job in List(key)) if (Jobs.TryRemove(job.Id, out _)) job.Cancel();
    }
    internal static string Control(string key, IReadOnlyDictionary<string, JsonElement> input,bool independent=false)
    {
        var session = DocumentSessions.Current;
        if (key == "none" || session.DocumentKey != key || BenchmarkRunner.IsRunning || ToolDispatcher.ForceSuppress)
            throw new ToolInputException("Requires active document outside benchmarks.");
        var action = ToolInput.RequiredString(input, "action");
        var root = Path.Combine(session.Workspace.DirectoryPath, "analysis");
        Directory.CreateDirectory(root);
        if (action == "list") return Json.Serialize(new
        {
            jobs = List(key).Select(j => j.Snapshot()),
            saved_plans = Directory.EnumerateFiles(root, "*.plan").Select(Path.GetFileNameWithoutExtension).Take(32)
        });
        string id = NativeToolUtil.Text(input, "job_id");
        if (action is not ("start" or "team") && !Guid.TryParseExact(id, "N", out _)) throw new ToolInputException("Invalid job_id.");
        if (action is "start" or "restart" or "team")
        {
            if(action=="restart" && new FileInfo(Path.Combine(root,id+".plan")).Length>256000)
                throw new ToolInputException("Invalid plan size.");
            var plan = action == "team" ? AnalysisPlan.Team(ToolInput.RequiredArray(input,"sheet_ids")) : action == "start" ? ToolInput.RequiredArray(input, "steps") :
                JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, id + ".plan")));
            var steps = AnalysisPlan.Parse(plan);
            lock (Jobs)
            {
                if (Jobs.Values.Count(j => !j.Finished) >= 3) throw new ToolInputException("Three jobs are already active.");
                bool armed=ToolInput.Flag(input,"auto_recover");
                var job = new Job(key, root, steps, armed, independent?SettingsStore.GetAgentSelection("codex"):null);
                ConversationWorkspace.AtomicWrite(Path.Combine(root, job.Id + ".plan"), plan.GetRawText());
                Jobs[job.Id] = job;
                if(armed)
                {
                    try { File.WriteAllText(job.Pending,"restart"); }
                    catch {Jobs.TryRemove(job.Id,out _);throw;}
                }
                using (ExecutionContext.SuppressFlow()) _ = Task.Run(job.Run);
                foreach (var path in Directory.EnumerateFiles(root, "*.plan").OrderByDescending(File.GetLastWriteTimeUtc).Skip(32))
                {
                    var old = Path.GetFileNameWithoutExtension(path);
                    if (!Guid.TryParseExact(old, "N", out _) || Jobs.TryGetValue(old, out var prior) && !prior.Finished) continue;
                    Jobs.TryRemove(old, out _);
                    try { foreach (var f in Directory.EnumerateFiles(root, old + "-*.json*")) File.Delete(f); File.Delete(Path.ChangeExtension(path,".pending")); File.Delete(path); } catch (IOException) { }
                }
                return Json.Serialize(job.Snapshot());
            }
        }
        if (!Jobs.TryGetValue(id, out var j) || j.Document != key) throw new ToolInputException("No current job. Use restart for a saved plan.");
        switch (action)
        {
            case "pause": j.Pause(); break;
            case "resume": j.Paused = false; break;
            case "cancel": j.Cancel(); break;
            case "status": break;
            case "brief": return Json.Serialize(j.Report());
            case "result":
                var step = ToolInput.RequiredInt(input, "step");
                if (step < 1 || step > j.Done) throw new ToolInputException("Step not ready.");
                var result = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(j.FileName(step)));
                return Json.Serialize(new { job = j.Snapshot(), step, result });
            default: throw new ToolInputException("Unknown action.");
        }
        return Json.Serialize(j.Snapshot());
    }
}
