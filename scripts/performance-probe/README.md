# Workspace service performance probe

Run from the repository root after restoring the target solution:

```sh
dotnet build scripts/performance-probe/PerformanceProbe.csproj -c Release
dotnet scripts/performance-probe/bin/Release/net10.0/PerformanceProbe.dll /absolute/path/Target.sln /absolute/path/results.json
```

All operations use the production services and real filesystem/MSBuild processes, composed the way the application composes them; the application is not started. Each sample records elapsed time, the number of SDK process invocations, the managed bytes allocated and the peak working set of the probe process during that sample.

| Phase | Samples | What it measures |
| --- | ---: | --- |
| `file_index_*` | 5 | Workspace file listing |
| `quick_open:*` | 15 per query | Ranking up to 75 files |
| `text_search:*` | 3 per query | C# text search; one query stops at 200 matches, the missing token forces a full scan |
| `solution_tree` | 1 | Solution project discovery for the Explorer |
| `project_graph` | 3 | Cold project graph: evaluation plus design-time compiler inputs, a new service each time |
| `project_catalog` | 3 | Cold project list alone, as run targets, Packages and the test explorer request it |
| `project_graph_reuse` | 5 | A repeated graph request while inputs are unchanged |
| `project_graph_overlap_x2` | 1 | Two consumers requesting a cold graph at the same time |
| `problems_scope` | 3 | Problems scope index over the loaded graph |
| `semantic_context_active_*` | 4 | The project context one editor request needs for the active document |
| `semantic_context_workspace_warm` | 2 | Project contexts for workspace-wide diagnostics |
| `completion_active_first` / `_warm` | 1 / 5 | IntelliSense after typing ".": the active document's project context plus Roslyn completion, as the editor runs it. The first sample is the project's first Roslyn request |
| `completion_roslyn_only` | 5 | Roslyn completion alone on an already prepared context |
| `completion_after_edit` | 8 | Completion after the active document's text changed, as after each keystroke |
| `diagnostics_active_after_edit` | 8 | Diagnostics for the active document after its text changed |
| `diagnostics_active` | 5 | Context plus Roslyn diagnostics for the active document |
| `diagnostics_workspace` | 2 | Context plus Roslyn diagnostics for every project, one project after another |
| `diagnostics_workspace_parallel_x<n>` | 2 | The same through `WorkspaceDiagnosticsCoordinator`, as the application runs it: up to `n` projects at a time, largest first |
| `diagnostics_workspace_first_result_x<n>` | 2 | When the first project of that pass reported, i.e. when the Problems panel first updates |

Options:

- `--skip-graph` measures only indexing, quick open, text search and the solution tree.
- `--skip-overlap` skips the overlapping-consumer phase.
- `--per-project` evaluates with one SDK process per project, the fallback path, instead of one MSBuild invocation per stage.
- `--nodes <count>` sets the MSBuild node count of the shared invocation; the application uses up to four.
- `--compare-evaluation` adds an `evaluation_equivalence` phase that evaluates the solution both ways and fails if any project differs.
- `--compare-diagnostics` adds a `diagnostics_equivalence` phase that analyzes every document alone and fails if the result differs from whole-project analysis.
- `--active-document <file name>` selects the document for the editor phases; the default is `ContentItem.cs`.
- `--diagnostics-concurrency <count>` sets how many projects the coordinator analyzes at a time; the default is the application's, half the processors and at most three.
- `--open-document-first` runs semantic highlighting of the active document before the completion phases, as the editor does when a file opens (`open_document_highlighting`). The first completion then measures what a user waits for in the application rather than a cold process.
- `--completion-at <line:column>` sets the completion caret (1-based). By default it is placed right after the first member access (`name.`) in the document body, where typing "." opens completion.

The semantic and diagnostics phases need built project references. On a solution that is restored but not built they report the missing references, as the application does, and measure only the work up to that point.

Opening a workspace through the application itself is measured by `WorkspaceOpeningProbe` in tests/Toren.UnitTests/Ui, an explicit test that runs the real main window headless:

```sh
TOREN_PROBE_WORKSPACE=/absolute/path/Target.sln TOREN_PROBE_OUTPUT=/absolute/path/open.json \
  dotnet test tests/Toren.UnitTests -c Release --filter "FullyQualifiedName~WorkspaceOpeningProbe"
```

How the Test Explorer copes with thousands of discovered tests is measured by `TestExplorerScalingProbe` in the same folder (`TOREN_PROBE_TESTS`, default `500,2000,5000`; `TOREN_PROBE_OUTPUT`).

The JSON also records the path-string payload of the loaded graph. RSS is sampled every 100 ms for the probe process only, excluding child SDK processes; sample the process tree externally when that matters. Native UI timing, full compilation and build/run throughput require separate measurements. OS disk caches are not flushed. See docs/design/performance-review.md for the Orchard Core trials and their limits.
