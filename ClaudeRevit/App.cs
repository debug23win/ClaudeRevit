using System;
using System.Reflection;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using ClaudeRevit.Services;
using ClaudeRevit.Tools;
using ClaudeRevit.UI;

namespace ClaudeRevit;

public class App : IExternalApplication
{
    public Result OnStartup(UIControlledApplication application)
    {
        try
        {
            ToolRegistry.Instance.Register(new FindTools());
            ToolRegistry.Instance.Register(new PluginSettings());
            ToolRegistry.Instance.Register(new BenchmarkControl());
            ToolRegistry.Instance.Register(new TestRevitConnection());
            ToolRegistry.Instance.Register(new RunBatch());
            ToolRegistry.Instance.Register(new GetActiveViewInfo());
            ToolRegistry.Instance.Register(new GetLevels());
            ToolRegistry.Instance.Register(new GetSelection());
            ToolRegistry.Instance.Register(new QueryElements());
            ToolRegistry.Instance.Register(new FilterElements());
            ToolRegistry.Instance.Register(new AnalyzeWarnings());
            // Documentation / QA workflows (BimStarter-inspired, implemented natively)
            ToolRegistry.Instance.Register(new AutonumberElements());
            ToolRegistry.Instance.Register(new DeriveParameters());
            ToolRegistry.Instance.Register(new AutoJoinGeometry());
            ToolRegistry.Instance.Register(new GetElementHosts());
            ToolRegistry.Instance.Register(new CalculateWeight());
            ToolRegistry.Instance.Register(new GetRebarShapeSketch());
            ToolRegistry.Instance.Register(new DiagnoseModel());
            ToolRegistry.Instance.Register(new ExportElementCoordinates());
            ToolRegistry.Instance.Register(new CleanModel());
            ToolRegistry.Instance.Register(new AssignWorksets());
            ToolRegistry.Instance.Register(new BatchExportSheets());
            ToolRegistry.Instance.Register(new GenerateSheetSet());
            ToolRegistry.Instance.Register(new CreateAssembly());
            ToolRegistry.Instance.Register(new QueryLinkedElements());
            ToolRegistry.Instance.Register(new ReportDrivingModel());
            ToolRegistry.Instance.Register(new CreateWall());
            ToolRegistry.Instance.Register(new CreateWallType());
            ToolRegistry.Instance.Register(new CreateFloor());
            ToolRegistry.Instance.Register(new CreateFloorType());
            ToolRegistry.Instance.Register(new CreateLevel());
            ToolRegistry.Instance.Register(new CreateGrid());
            ToolRegistry.Instance.Register(new CreateRoof());
            ToolRegistry.Instance.Register(new CreateDirectShape());
            ToolRegistry.Instance.Register(new CloneElementGeometry());
            ToolRegistry.Instance.Register(new CreateRoom());
            ToolRegistry.Instance.Register(new CreateView());
            ToolRegistry.Instance.Register(new CreateSection());
            ToolRegistry.Instance.Register(new CreateElevation());
            ToolRegistry.Instance.Register(new CreateSheet());
            ToolRegistry.Instance.Register(new PlaceViewOnSheet());
            ToolRegistry.Instance.Register(new PlaceDoor());
            ToolRegistry.Instance.Register(new PlaceWindow());
            ToolRegistry.Instance.Register(new MoveElements());
            ToolRegistry.Instance.Register(new RotateElements());
            ToolRegistry.Instance.Register(new CopyElements());
            ToolRegistry.Instance.Register(new DeleteElements());
            ToolRegistry.Instance.Register(new DeleteElementsChecked());
            ToolRegistry.Instance.Register(new GetMaterialQuantities());
            ToolRegistry.Instance.Register(new CreateBeamSystem());
            ToolRegistry.Instance.Register(new ColorElementsByParameter());
            ToolRegistry.Instance.Register(new GetDimensionReferences());
            ToolRegistry.Instance.Register(new CreateDimensionFromReferences());
            ToolRegistry.Instance.Register(new SetParameter());
            ToolRegistry.Instance.Register(new SetColorOverride());
            ToolRegistry.Instance.Register(new TagElements());
            ToolRegistry.Instance.Register(new PickPointInView());
            ToolRegistry.Instance.Register(new CreateDimension());
            ToolRegistry.Instance.Register(new GetElementParameters());
            ToolRegistry.Instance.Register(new GetElementBoundingBox());
            ToolRegistry.Instance.Register(new MeasureDistance());
            ToolRegistry.Instance.Register(new GetProjectInfo());
            ToolRegistry.Instance.Register(new GetProjectStandards());
            ToolRegistry.Instance.Register(new GetSharedParameterCatalog());
            ToolRegistry.Instance.Register(new ListFamilyTypes());
            ToolRegistry.Instance.Register(new ListMaterials());
            ToolRegistry.Instance.Register(new GetPhases());
            ToolRegistry.Instance.Register(new SetActiveView());
            ToolRegistry.Instance.Register(new HideElementsInView());
            ToolRegistry.Instance.Register(new IsolateElementsInView());
            ToolRegistry.Instance.Register(new MirrorElements());
            ToolRegistry.Instance.Register(new ArrayElements());
            ToolRegistry.Instance.Register(new PinElements());
            ToolRegistry.Instance.Register(new UnpinElements());
            ToolRegistry.Instance.Register(new CreateTextNote());
            ToolRegistry.Instance.Register(new CreateDetailLine());
            ToolRegistry.Instance.Register(new CreateFilledRegion());
            ToolRegistry.Instance.Register(new CreateReferencePlane());
            ToolRegistry.Instance.Register(new CreateSchedule());
            ToolRegistry.Instance.Register(new Create3DView());
            ToolRegistry.Instance.Register(new DuplicateView());
            ToolRegistry.Instance.Register(new ApplyViewTemplate());
            ToolRegistry.Instance.Register(new SetViewScale());
            ToolRegistry.Instance.Register(new PlaceFamilyInstance());
            ToolRegistry.Instance.Register(new LoadFamily());
            ToolRegistry.Instance.Register(new ReloadFamilyIntoDocument());
            ToolRegistry.Instance.Register(new ListLoadedFamilies());
            ToolRegistry.Instance.Register(new CreateStructuralColumn());
            ToolRegistry.Instance.Register(new CreateBeam());
            ToolRegistry.Instance.Register(new CreateOpeningInWall());
            ToolRegistry.Instance.Register(new CreateGroup());
            ToolRegistry.Instance.Register(new PlaceGroup());
            ToolRegistry.Instance.Register(new CreateViewFilter());
            ToolRegistry.Instance.Register(new ApplyFilterToView());
            ToolRegistry.Instance.Register(new ExportImage());
            ToolRegistry.Instance.Register(new InspectRevitWindow());
            ToolRegistry.Instance.Register(new SaveDocument());
            ToolRegistry.Instance.Register(new SelectSimilar());
            ToolRegistry.Instance.Register(new DuplicateSheet());
            ToolRegistry.Instance.Register(new GetSheetViews());
            ToolRegistry.Instance.Register(new MoveViewportOnSheet());
            ToolRegistry.Instance.Register(new ExportScheduleCsv());
            ToolRegistry.Instance.Register(new TagAllInView());
            ToolRegistry.Instance.Register(new PlaceRoomTag());
            ToolRegistry.Instance.Register(new LinkDwg());
            ToolRegistry.Instance.Register(new ListLinks());
            ToolRegistry.Instance.Register(new ReloadLink());
            ToolRegistry.Instance.Register(new HideCategoryInView());
            ToolRegistry.Instance.Register(new GetModelStatistics());
            ToolRegistry.Instance.Register(new CreateDraftingView());
            ToolRegistry.Instance.Register(new ExportPdf());
            ToolRegistry.Instance.Register(new ExportDwg());
            ToolRegistry.Instance.Register(new CreateCurtainWall());
            ToolRegistry.Instance.Register(new CreateTextWithLeader());
            ToolRegistry.Instance.Register(new DuplicateFamilyType());
            ToolRegistry.Instance.Register(new SetTypeParameter());
            ToolRegistry.Instance.Register(new UnloadFamily());
            ToolRegistry.Instance.Register(new CreateMaterial());
            ToolRegistry.Instance.Register(new SetElementMaterial());
            ToolRegistry.Instance.Register(new CreateCallout());
            ToolRegistry.Instance.Register(new CreateRevisionCloud());
            ToolRegistry.Instance.Register(new SetViewDetailLevel());
            ToolRegistry.Instance.Register(new DeleteView());
            ToolRegistry.Instance.Register(new ChangeElementType());
            ToolRegistry.Instance.Register(new CreateSelectionFilter());
            ToolRegistry.Instance.Register(new CreateShaftOpening());
            ToolRegistry.Instance.Register(new CreateDuct());
            ToolRegistry.Instance.Register(new CreatePipe());
            ToolRegistry.Instance.Register(new LinkRevitModel());
            ToolRegistry.Instance.Register(new SetProjectInfo());
            ToolRegistry.Instance.Register(new SetViewRange());
            ToolRegistry.Instance.Register(new CreateCameraView());
            ToolRegistry.Instance.Register(new SetViewPhase());
            ToolRegistry.Instance.Register(new ResetViewOverrides());
            ToolRegistry.Instance.Register(new FlipWall());
            ToolRegistry.Instance.Register(new PlaceSymbol());
            ToolRegistry.Instance.Register(new UngroupElements());
            ToolRegistry.Instance.Register(new DuplicateGroupType());
            ToolRegistry.Instance.Register(new SetElementPhases());
            ToolRegistry.Instance.Register(new CreateTopographyFromPoints());
            ToolRegistry.Instance.Register(new CreateModelLine());
            ToolRegistry.Instance.Register(new CreateIsolatedFoundation());
            ToolRegistry.Instance.Register(new CreateWallFoundation());
            ToolRegistry.Instance.Register(new ListWorksets());
            ToolRegistry.Instance.Register(new RenameElement());
            ToolRegistry.Instance.Register(new GetElementsInRoom());
            ToolRegistry.Instance.Register(new CreateSpotElevation());
            ToolRegistry.Instance.Register(new CreateSpotCoordinate());
            ToolRegistry.Instance.Register(new CreateRevision());
            ToolRegistry.Instance.Register(new CreateDependentView());
            ToolRegistry.Instance.Register(new SetCropBox());
            ToolRegistry.Instance.Register(new Set3DSectionBox());
            ToolRegistry.Instance.Register(new CreateSketchPlane());
            ToolRegistry.Instance.Register(new JoinGeometry());
            ToolRegistry.Instance.Register(new UnjoinGeometry());
            ToolRegistry.Instance.Register(new AddScheduleField());
            ToolRegistry.Instance.Register(new GetElementsOnLevel());
            ToolRegistry.Instance.Register(new GetIntersectingElements());
            ToolRegistry.Instance.Register(new AddCurtainGrid());
            ToolRegistry.Instance.Register(new GetTypeParameters());
            ToolRegistry.Instance.Register(new ListRebarTypes());
            ToolRegistry.Instance.Register(new CreateRebar());
            ToolRegistry.Instance.Register(new CreateRebarBatch());
            ToolRegistry.Instance.Register(new CreateAreaReinforcement());
            ToolRegistry.Instance.Register(new CreatePathReinforcement());
            ToolRegistry.Instance.Register(new GetRebarInHost());
            ToolRegistry.Instance.Register(new CreateRebarCoverType());
            ToolRegistry.Instance.Register(new ListRebarCoverTypes());
            ToolRegistry.Instance.Register(new SetRebarCover());
            ToolRegistry.Instance.Register(new ListViewTemplates());
            ToolRegistry.Instance.Register(new GetProjectCatalog());
            ToolRegistry.Instance.Register(new SaveMemory());
            ToolRegistry.Instance.Register(new SaveProjectMemory());
            // Family Editor suite: parametric family authoring (parameters, formulas,
            // associations, arrays) that previously had to go through execute_csharp.
            ToolRegistry.Instance.Register(new GetFamilyParameters());
            ToolRegistry.Instance.Register(new AnalyzeFamilyStructure());
            ToolRegistry.Instance.Register(new FlexFamily());
            ToolRegistry.Instance.Register(new CreateFamilyForm());
            ToolRegistry.Instance.Register(new CombineFamilyForms());
            ToolRegistry.Instance.Register(new OpenFamilyEditor());
            ToolRegistry.Instance.Register(new AddSharedFamilyParameter());
            ToolRegistry.Instance.Register(new PlaceNestedFamilyInstance());
            ToolRegistry.Instance.Register(new CreateRebarGeometry());
            ToolRegistry.Instance.Register(new CreateRebarType());
            ToolRegistry.Instance.Register(new CreateStructuralConnection());
            ToolRegistry.Instance.Register(new ListStructuralConnectionTypes());
            ToolRegistry.Instance.Register(new ValidateCSharp());
            ToolRegistry.Instance.Register(new GenerateFloorStack());
            ToolRegistry.Instance.Register(new GenerateFacadeGrid());
            ToolRegistry.Instance.Register(new GenerateSpire());
            ToolRegistry.Instance.Register(new SetModelProvenance());
            ToolRegistry.Instance.Register(new AuditModelProvenance());
            ToolRegistry.Instance.Register(new GetRebarConstraints());
            ToolRegistry.Instance.Register(new SetRebarConstraint());
            ToolRegistry.Instance.Register(new CreateRebarCoupler());
            ToolRegistry.Instance.Register(new BimStarterModelTools());
            ToolRegistry.Instance.Register(new GetBimStarterTools());
            ToolRegistry.Instance.Register(new RunBimStarterCommand());
            ToolRegistry.Instance.Register(new AuditBimStarterFamilies());
            ToolRegistry.Instance.Register(new CreateRebarScheduleImages());
            ToolRegistry.Instance.Register(new GetStandardWorkflows());
            ToolRegistry.Instance.Register(new ValidateProjectStandard());
            ToolRegistry.Instance.Register(new AddFamilyParameter());
            ToolRegistry.Instance.Register(new RemoveFamilyParameter());
            ToolRegistry.Instance.Register(new SetFamilyParameterFormula());
            ToolRegistry.Instance.Register(new SetFamilyParameterValue());
            ToolRegistry.Instance.Register(new SetFamilyParameterInstance());
            ToolRegistry.Instance.Register(new AssociateFamilyParameter());
            ToolRegistry.Instance.Register(new CreateLinearArray());
            ToolRegistry.Instance.Register(new CreateFamilyDimension());
            ToolRegistry.Instance.Register(new ListFamilyInstances());
            ToolRegistry.Instance.Register(new ListFamilyDimensions());
            ToolRegistry.Instance.Register(new ListReferencePlanes());
            ToolRegistry.Instance.Register(new GetDependentElements());
            ToolRegistry.Instance.Register(new GetElementLocations());
            ToolRegistry.Instance.Register(new GetScriptJournal());
            ToolRegistry.Instance.Register(new GenerateDiagnosticReport());
            ToolRegistry.Instance.Register(new GetFullResult());
            ToolRegistry.Instance.Register(new ProjectData());
            ToolRegistry.Instance.Register(new RevitApiLookup());
            ToolRegistry.Instance.Register(new InspectModelFile());
            ToolRegistry.Instance.Register(new FamilyTables());
            ToolRegistry.Instance.Register(new KnowledgeHealth());
            ToolRegistry.Instance.Register(new FixDrawing());
            ToolRegistry.Instance.Register(new AnalysisJobs());
            DocumentSessions.Closed += AnalysisJobs.Close;
            ToolRegistry.Instance.Register(new ReviewPdf());
            ToolRegistry.Instance.Register(new KrFrame());
            ToolRegistry.Instance.Register(new CheckBeam());
            ToolRegistry.Instance.Register(new KrIssue());
            ToolRegistry.Instance.Register(new AuditDrawings());
            ToolRegistry.Instance.Register(new ReviewParameters());
            application.ControlledApplication.DocumentChanged += ProjectData.Changed;
            DocumentSessions.Closed += ProjectData.Close;
            DocumentSessions.Closed += WritePlans.Close;
            DocumentSessions.Closed += SteelCatalog.Close;
            // Self-extension: create/remove persistent custom tools loaded from disk.
            ToolRegistry.Instance.Register(new SaveTool());
            ToolRegistry.Instance.Register(new DeleteTool());
            ToolRegistry.Instance.Register(new ListCustomTools());
            ToolRegistry.Instance.Register(new GetToolSource());
            ToolRegistry.Instance.Register(new EjectTool());
            // ExecuteCSharp is the DEFAULT escape hatch (compiled synchronously via
            // CSharpCompilation.Emit — the old CSharpScript sync-over-async deadlock is
            // gone; no Dynamo dependency). RunDynamoPython remains for Python-flavoured
            // scripts and proven community snippets; registered after C# on purpose.
            ToolRegistry.Instance.Register(new ExecuteCSharp());
            ToolRegistry.Instance.Register(new RunDynamoPython());
            ToolRegistry.Instance.Register(new RunPython());
            ToolRegistry.Instance.Register(new ReadAttachment());
            ToolRegistry.Instance.Register(new BrowseWeb());
            ToolRegistry.Instance.Register(new PluginDialog());
            ToolRegistry.Instance.Register(new InspectStructuralCapabilities());
            ToolRegistry.Instance.Register(new PlanTrussLayout());
            ToolRegistry.Instance.Register(new UpsertConnectionNode());
            ToolRegistry.Instance.Register(new DrawingIsolation());
            ToolRegistry.Instance.Register(new DesignReview());
            ToolRegistry.Instance.Register(new FrameExchange());
            ToolRegistry.Instance.Register(new SpatialStructure());
            ToolRegistry.Instance.Register(new ProjectDashboard());
            ToolRegistry.Instance.Register(new AutoDetailView());
            ToolRegistry.Instance.Register(new StructuralJoint());
            ToolRegistry.Instance.Register(new DrawingCheckpoint());
            ToolRegistry.Instance.Register(new ReplicateNode());
            ToolRegistry.Instance.Register(new StructuralAudit());
            ToolRegistry.Instance.Register(new GetConnectionNode());
            ToolRegistry.Instance.Register(new ValidateConnectionNode());
            ToolRegistry.Instance.Register(new CreateParametricSection());
            ToolRegistry.Instance.Register(new InspectFamilyFiles());
            ToolRegistry.Instance.Register(new VerifyModelResult());
            ToolRegistry.Instance.Register(new RunCheckpointJob());
            ToolRegistry.Instance.Register(new GetCheckpointJob());
            ToolRegistry.Instance.Register(new GetVerifiedExperience());
            ToolRegistry.Instance.Register(new GetSpdsTableProfiles());
            ToolRegistry.Instance.Register(new AuditSpdsSchedule());
            ToolRegistry.Instance.Register(new CreateSpdsSchedule());
            ToolRegistry.Instance.Register(new CreateSpdsTable());
            // QA, annotation, circulation and site (ideas from mcp-servers-for-revit forks, native code).
            ToolRegistry.Instance.Register(new DetectOffAxis());
            ToolRegistry.Instance.Register(new FixOffAxis());
            ToolRegistry.Instance.Register(new FindTagOverlaps());
            ToolRegistry.Instance.Register(new ResolveTagOverlaps());
            ToolRegistry.Instance.Register(new CreateStair());
            ToolRegistry.Instance.Register(new CreateRailing());
            ToolRegistry.Instance.Register(new CreateFloorOpening());
            ToolRegistry.Instance.Register(new GetProjectLocation());
            ToolRegistry.Instance.Register(new CreateToposolid());
            // Russian norm audit, documentation, PDF import, coordination and analytical model (ideas from
            // mcp-servers-for-revit forks, native code).
            ToolRegistry.Instance.Register(new AuditNorms());
            ToolRegistry.Instance.Register(new AnnotateNormFindings());
            ToolRegistry.Instance.Register(new ComputeTep());
            ToolRegistry.Instance.Register(new CreateRoomExplication());
            ToolRegistry.Instance.Register(new CreateFloorExplication());
            ToolRegistry.Instance.Register(new CreateFinishSchedule());
            ToolRegistry.Instance.Register(new FillTitleBlock());
            ToolRegistry.Instance.Register(new FitScheduleToSheet());
            ToolRegistry.Instance.Register(new NumberRooms());
            ToolRegistry.Instance.Register(new PdfToModel());
            ToolRegistry.Instance.Register(new CheckClashes());
            ToolRegistry.Instance.Register(new ExportIfc());
            ToolRegistry.Instance.Register(new ExportNwc());
            ToolRegistry.Instance.Register(new GetAnalyticalModel());
            ToolRegistry.Instance.Register(new CreateAnalyticalModel());
            ToolRegistry.Instance.Register(new CreateStructuralLoads());
            ToolRegistry.Instance.Register(new CreateBoundaryConditions());
            // Structural: rebar quality, fabric, steel connections, combinations, bar bending schedule.
            ToolRegistry.Instance.Register(new AuditRebar());
            ToolRegistry.Instance.Register(new CreateStirrupZones());
            ToolRegistry.Instance.Register(new CheckAnalyticalModel());
            ToolRegistry.Instance.Register(new CreateLoadCombinations());
            ToolRegistry.Instance.Register(new ListFabricTypes());
            ToolRegistry.Instance.Register(new CreateFabricSheetType());
            ToolRegistry.Instance.Register(new CreateFabricArea());
            ToolRegistry.Instance.Register(new CreateFabricSheet());
            ToolRegistry.Instance.Register(new GetSteelConnections());
            ToolRegistry.Instance.Register(new SteelTruss());
            ToolRegistry.Instance.Register(new SteelRollup());
            ToolRegistry.Instance.Register(new SteelBoltStack());
            ToolRegistry.Instance.Register(new SteelJointImages());
            ToolRegistry.Instance.Register(new DetectSteelJoints());
            ToolRegistry.Instance.Register(new SteelSolutions());
            ToolRegistry.Instance.Register(new ReplicateSteelConnections());
            ToolRegistry.Instance.Register(new CreateSteelBase());
            ToolRegistry.Instance.Register(new GetSteelJointParameters());
            ToolRegistry.Instance.Register(new EditSteelJoint());
            ToolRegistry.Instance.Register(new AuditSteelConnections());
            ToolRegistry.Instance.Register(new LoadSteelProfiles());
            ToolRegistry.Instance.Register(new LoadSteelConnections());
            ToolRegistry.Instance.Register(new SetSteelConnection());
            ToolRegistry.Instance.Register(new SteelSolidCuts());
            ToolRegistry.Instance.Register(new AddSteelFabricationInfo());
            ToolRegistry.Instance.Register(new SpliceRebar());
            ToolRegistry.Instance.Register(new UnifyRebars());
            ToolRegistry.Instance.Register(new ConvertReinforcementSystem());
            ToolRegistry.Instance.Register(new SetRebarRounding());
            ToolRegistry.Instance.Register(new CreateBarBendingSchedule());
            ToolRegistry.Instance.Register(new UndoLast());
            ToolRegistry.Instance.Register(new SurveyChangeImpact());
            ToolRegistry.Instance.Register(new DwgToModel());
            ToolRegistry.Instance.Register(new IfcToNative());
            ToolRegistry.Instance.Register(new SnapshotModel());
            ToolRegistry.Instance.Register(new CompareModelVersions());
            ToolRegistry.Instance.Register(new CheckModelPackage());
            ToolRegistry.Instance.Register(new GetModPlusTools());
            ToolRegistry.Instance.Register(new GetModPlusAlgorithm());
            ToolRegistry.Instance.Register(new ModPlusSumParameters());
            ToolRegistry.Instance.Register(new RunModPlusCommand());
#if REVIT2027
            if (ModPlus.Headless.ModPlusHeadlessRegistration.AliasesRequested)
                ModPlus.Headless.ModPlusHeadlessRegistration.RegisterBundled();
            ToolRegistry.Instance.Register(new RunModPlusHeadless());
#endif
            ToolDispatcher.Initialize(ToolRegistry.Instance);

            // Self-extension: load persistent custom tools written to %AppData%\ClaudeRevit\
            // tools\*.cs. Code execution is always enabled (dynamic tools are
            // arbitrary compiled code). A broken tool file is skipped, never fatal.
            //
            // Off the startup thread: this is a Roslyn compilation per tool file, and it used to
            // sit between the user double-clicking Revit and Revit appearing. The registry is
            // lock-guarded and the tools are only reachable once a chat turn asks for the list, so
            // registering them a moment later is safe — the first turn is seconds away at best.
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var dyn = Tools.DynamicToolLoader.LoadAll();
                    if (dyn.Loaded.Count > 0 || dyn.Errors.Count > 0)
                        Services.Log.Info(
                            $"Dynamic tools: loaded {dyn.Loaded.Count} ({string.Join(", ", dyn.Loaded)}); " +
                            $"errors {dyn.Errors.Count}.");
                }
                catch (Exception ex) { Services.Log.Error("Dynamic tool load failed", ex); }
            });

            // Learning mode: capture the model delta of script tool calls (see ScriptJournal).
            application.ControlledApplication.DocumentChanged += Tools.ToolDispatcher.InvalidateLevels;
            application.ControlledApplication.DocumentChanged += ScriptJournal.OnDocumentChanged;
            LiveSpdsUpdater.Register(application);
            LiveSpdsUpdater.RegisterMaterialTriggers();
            ConnectionNodeUpdater.Register(application);

            // Auto-dismiss Revit's modal warning/task dialogs WHILE ClaudeRevit is driving (a chat
            // turn or a benchmark) — otherwise an unattended run stalls on the first warning (e.g.
            // "elements joined but do not intersect" from an execute_csharp join). Gated by
            // ToolDispatcher.Suppressing so a user's own manual edits still get their warnings.
            application.ControlledApplication.FailuresProcessing += OnFailuresProcessing;
            application.DialogBoxShowing += OnDialogBoxShowing;

            // Fold the (rolling) journal into the durable pattern archive, so proven patterns from
            // months/years ago survive even after their raw journal lines have rolled off. Runs
            // before the experience digest is first built. Idempotent (timestamp watermark).
            // Also off the startup thread: the journal is a rolling file up to a couple of
            // megabytes, and nothing needs the folded archive until the first turn builds its
            // experience digest.
            System.Threading.Tasks.Task.Run(() =>
            {
                try { var n = Services.AttachmentStore.PruneOlderThan(TimeSpan.FromDays(30)); if (n > 0) Services.Log.Info($"Removed {n} attachment copies unused for 30 days."); }
                catch (Exception ex) { Services.Log.Error("Attachment cleanup failed", ex); }
            });
            System.Threading.Tasks.Task.Run(() =>
            {
                try { PatternArchive.FoldEntries(ScriptJournal.ReadRawLines()); }
                catch (Exception ex) { Services.Log.Error("Startup pattern fold failed", ex); }
            });

            DocumentSessions.Changed += AnalysisJobs.Recover;
            DocumentSessions.Initialize(application);
            SelectionService.Initialize(application);

            // Experimental: start the MCP server if the user enabled it, so Claude Code / Desktop
            // (subscription) can drive Revit. Off by default; failure is non-fatal.
            try { McpServer.ApplyFromSettings(); } catch (Exception ex) { Services.Log.Error("MCP start failed", ex); }

            ChatWindowHost.Initialize(SettingsStore.ChatUiMode == "window");
            System.Windows.FrameworkElement view = ChatWindowHost.UsesWindow ? ChatWindowHost.CreateLauncher() : new ChatPaneView();
            application.RegisterDockablePane(PaneIds.Chat, "Claude Chat", new ChatPaneProvider(view));

            const string tabName = "Claude";
            application.CreateRibbonTab(tabName);
            var panel = application.CreateRibbonPanel(tabName, "Claude AI");

            var assemblyPath = Assembly.GetExecutingAssembly().Location;
            var chatButton = new PushButtonData(
                name: "ShowChatButton",
                text: "Chat",
                assemblyName: assemblyPath,
                className: "ClaudeRevit.Commands.ShowChatPaneCommand"
            )
            {
                ToolTip = "Toggle the Claude chat pane.",
                LongDescription = "Opens or closes the dockable Claude AI chat panel."
            };
            panel.AddItem(chatButton);
            panel.AddItem(new PushButtonData("AnalysisJobs","Задачи",assemblyPath,"ClaudeRevit.Commands.AnalysisWindowCommand"));

            Services.Log.Info($"ClaudeRevit started (assembly {Assembly.GetExecutingAssembly().GetName().Version}).");
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            Services.Log.Error("OnStartup failed", ex);
            TaskDialog.Show("Claude Add-in", $"Failed to start: {ex.Message}");
            return Result.Failed;
        }
    }

    // While ClaudeRevit is driving, silently clear warnings so a commit never blocks on a modal
    // failure dialog (e.g. a non-intersecting join). Errors are left alone — they roll the
    // transaction back as usual. No-op when a user is doing their own editing.
    private static void OnFailuresProcessing(object? sender, FailuresProcessingEventArgs e)
    {
        if (FamilyInspectionFailures.Handle(e)) return;
        if (!ToolDispatcher.Suppressing) return;
        try
        {
            var acc = e.GetFailuresAccessor();
            var msgs = acc.GetFailureMessages();
            if (msgs.Count == 0) return;

            var acted = false;
            var unresolvable = false;
            foreach (var m in msgs)
            {
                if (m.GetSeverity() == Autodesk.Revit.DB.FailureSeverity.Warning)
                {
                    acc.DeleteWarning(m); acted = true;   // warnings: just clear and proceed
                }
                else
                {
                    // Errors ("необходимо исправить" — e.g. a door that can't cut its wall) block a
                    // commit with a modal until resolved. Apply Revit's own default resolution
                    // (usually "delete the offending instance"); if the error has none, we can't fix
                    // it silently, so we'll roll the transaction back rather than stall on a dialog.
                    try
                    {
                        if (m.HasResolutions()) { acc.ResolveFailure(m); acted = true; }
                        else unresolvable = true;
                    }
                    catch { unresolvable = true; }
                }
            }

            if (unresolvable)
                e.SetProcessingResult(Autodesk.Revit.DB.FailureProcessingResult.ProceedWithRollBack);
            else if (acted)
                e.SetProcessingResult(Autodesk.Revit.DB.FailureProcessingResult.ProceedWithCommit);
        }
        catch { /* never let dialog suppression itself throw into Revit */ }
    }

    // Auto-dismiss task/message dialogs (family prompts, "unresolved references", etc.) during
    // automation so an unattended benchmark or long build doesn't stall. Result 1 = OK/Close.
    private static void OnDialogBoxShowing(object? sender, DialogBoxShowingEventArgs e)
    {
        if (!ToolDispatcher.Suppressing) return;
        try { e.OverrideResult(1); }
        catch { /* some dialogs can't be overridden — let them show rather than crash */ }
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        try { LiveSpdsUpdater.Unregister(); } catch { }
        try { ConnectionNodeUpdater.Unregister(); } catch { }
        application.ControlledApplication.DocumentChanged -= ProjectData.Changed;
        DocumentSessions.Closed -= ProjectData.Close;
        DocumentSessions.Closed -= WritePlans.Close;
        DocumentSessions.Closed -= SteelCatalog.Close;
        DocumentSessions.Closed -= AnalysisJobs.Close;
        DocumentSessions.Changed -= AnalysisJobs.Recover;
        AnalysisJobs.Shutdown();
        ProjectData.Shutdown();
        ChatWindowHost.Shutdown();
        // Events registered in OnStartup must be unregistered here (Revit add-in contract).
        try { application.ControlledApplication.DocumentChanged -= Tools.ToolDispatcher.InvalidateLevels; } catch { }
        try { application.ControlledApplication.DocumentChanged -= ScriptJournal.OnDocumentChanged; }
        catch { /* shutting down anyway */ }
        try { application.ControlledApplication.FailuresProcessing -= OnFailuresProcessing; }
        catch { /* shutting down anyway */ }
        try { application.DialogBoxShowing -= OnDialogBoxShowing; }
        catch { /* shutting down anyway */ }
        try { McpServer.Stop(); } catch { /* shutting down anyway */ }
        try { DocumentSessions.Shutdown(application); } catch { }
        // Post-close learning report: summarize the accumulated Dynamo/C# scripts into a
        // developer-facing file so recurring patterns can be promoted to native tools.
        try { ExperienceStore.WriteDiagnosticReport(); }
        catch { /* shutting down anyway */ }
        // Spend persistence is debounced (30s) — flush the tail so short sessions don't
        // silently under-count and inflate the balance countdown.
        try { SettingsStore.FlushSpend(); }
        catch { /* shutting down anyway */ }
        return Result.Succeeded;
    }
}
