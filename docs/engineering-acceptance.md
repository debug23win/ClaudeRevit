# Structural review acceptance · 5.0

Use an isolated model copy and the corresponding Revit build. The Sydney report supplied the failure cases. Its counts are historical observations. No source RVT is bundled. Record Revit build, document revision, input IDs, tolerance, elapsed time, process working set before and after, and issue evidence for each run.

| ID | Case | Expected evidence |
|---|---|---|
| S01 | Bearing chain | In the native harness run `structural_paths`. A rib points to a column and then to the foundation. The preview leaves no extra view. |
| S02 | Finish under a rib | Include a 300 mm finish in `finish_ids`. A finish-only chain has no confirmed foundation path. Review the 230 reported half-ribs individually. |
| S03 | Air gap | A planar 0.25 mm gap under a 1 mm probe must stay out of the support graph. Curved or inconclusive interfaces require review. |
| S04 | Unattached stops | Omit a contact rule, then test a failing one. Neither prototype can be replicated. Verify both stops on actual concrete. |
| S05 | Stale approval | Preview replication, edit a host manually, then submit the old token. Expect refusal and zero new parts. |
| S06 | Duplicate or mirrored detail | Duplicate a placement and check transaction rollback. Use `verify_model_result` to assert mirrored state, basis axes, host and material on a separate test instance. |
| S07 | Fabrication visibility | Capture KR sheets, add fabrication parts, compare category counts and preview `isolate_fabrication_details`. Check the 18 reported views. Verify visibility after rollback and after a confirmed apply. |
| S08 | Paper extents | Reproduce the two out-of-bounds viewports and the overlap on KR-01 and KR-04. Verify audit IDs, fix and re-render the PDF. |
| S09 | Missing quantities | Blank a designation and unit mass. Check actual row and column numbers, grouped totals, quantities and excluded sources. |
| S10 | Detail collision | Tag two close elements and dimension parallel grids. Check reference counts, persistent overlaps and one-step undo after application. |
| S11 | Calculation exchange | Solve the 1000 mm cantilever with OpenSeesPy. Expect 1000 N reaction and a −1.667 mm tip displacement. Modify a member and reject the old result. |
| S12 | Independent veto | Request `start_design_review`, inspect all three roles through `analysis_jobs`, simulate a veto and an edit. The same-session `kr_issue` path must block until fresh acceptance. |

## Coverage

Run `dotnet test ClaudeRevit.Tests -c Release` and `python -m unittest discover -s scripts -p test_frame_exchange.py`. The cantilever test requires OpenSeesPy and skips when unavailable. The CSV tests use synthetic exports. The Windows WPF pane and the native acceptance harness require separate runtime tests. No commercial solver or licensed fabrication extension is bundled.

The bearing graph uses two vertical solid probes and association data. It cannot determine structural capacity, transfer through arbitrary connections, or prestress losses. Reviewers receive warning rows, category aggregates and sheet findings through the selected Codex subscription after explicit consent. They have no direct access to Revit. Their acceptance covers those packets only. Review and sign-off remain the responsibility of the project team.
