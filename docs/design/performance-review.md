# Orchard Core workspace performance review

Measured on macOS arm64 on 1 October 2026, using a Mac mini with an Apple M4 (10 cores), 16 GB RAM and .NET SDK 10.0.100.

This document records four passes on the same machine and checkout. The [first review](#first-review) found that project evaluation dominated workspace opening. The [second pass](#second-pass-shared-snapshot-and-batch-evaluation) removed most of that cost; its design is recorded in [ADR-0011](../decisions/0011-shared-project-snapshot-and-batch-evaluation.md). The [third pass](#third-pass-editor-analysis-and-application-level-opening) measured workspace opening through the application itself and reduced the cost of C# analysis per editor request. The [fourth pass](#fourth-pass-windows-workspace-diagnostics-test-explorer-and-the-performance-panel) adds Windows measurements, concurrent workspace diagnostics, a virtualized Test Explorer and an in-app Performance panel, and records two optimizations that were measured and not kept.

## Workload and method

The official [Orchard Core repository](https://github.com/OrchardCMS/OrchardCore/tree/v2.2.1) is pinned to v2.2.1, commit ab45e0c0abaa79167eaa21148f688a1814f02631. It contains 225 project files and 4,815 C# files; OrchardCore.sln includes 220 projects. Toren indexes 8,507 workspace files after excluding generated/build directories. NuGet restore succeeded before measurements.

The committed scripts/performance-probe invokes the real file-index, quick-open, text-search, solution-tree and project-graph services. Indexing has five samples, quick-open ranking has fifteen per query, text search has three per query, and the project graph/tree have one trial per version. Quick open ranks up to 75 results. ContentItem text search stops at 200 results; the missing-token query scans every included C# file. Timings below are service measurements, not UI input-to-paint measurements.

OS caches were not flushed. The final trial follows a Mac restart and a fresh clone/restore of the same commit. These observations are useful for identifying bottlenecks; the before/after graph comparison is indicative, with one trial each.

## First review

### Service results

| Operation | Samples | Median |
| --- | ---: | ---: |
| Workspace file index | 5 | 84.5 ms |
| Quick open: Startup.cs | 15 | 4.49 ms |
| Quick open: ContentItem | 15 | 4.41 ms |
| Quick open: OrchardCore.ContentManagement | 15 | 4.58 ms |
| C# text search: ContentItem (200 results) | 3 | 94.3 ms |
| C# text search: absent token (full scan) | 3 | 232.4 ms |
| Solution project tree | 1 | 118.5 ms |
| Metadata and reference graph, 220 projects | 1 | 113.58 s |

The original sequential graph took 184.06 seconds; the final graph took 113.58 seconds, about 38.3% less time in these trials. Each performs 661 SDK process calls, so process startup/evaluation remains the main cost. Batches retain solution order and propagate cancellation.

The initial parallel native trial exposed excessive MSBuild workers and UI stalls. A shared evaluation runner now limits background evaluations across metadata, references and compiler-reference consumers to four processes, with maxcpucount:1 and nodeReuse:false. Foreground build/run behavior is preserved. Unit tests cover overlapping consumers, foreground commands, cancellation while waiting/running and release after failure. The final standalone probe reached 834.8 MiB RSS including child processes, with at most four descendants; the probe itself reached 118.8 MiB. These are sampled peaks, not absolute lifetime maxima.

### Native application observation

The 20261001.7 branded macOS bundle opened the same restored solution. The project tree was present at the first observation, 4.32 seconds after the Open action including automation and accessibility snapshot overhead. Go to File opened ContentItem.cs while project evaluation continued; Settings filtering/Escape, Git clean status, Find in Files (200 capped results), theme switching and Terminal auto-start/pwd/Kill all responded during background work. Packages opened as an owned window while its project list was loading.

A 180-sample observation at roughly one-second intervals recorded an app RSS peak of 628.2 MiB and process-tree peak of 1656.2 MiB. At most five descendants were observed, including transient Git/terminal work in addition to the four-evaluation budget. The host reported zero swap usage at the end of this observation. No repeated UI stall occurred in this final observation.

Runnable-project preparation was still pending at 363 seconds. Multiple consumers requested a full graph during workspace opening, so the isolated 113.58-second graph result was not the time until every native feature was ready. Avoiding duplicate full evaluations and loading unused tools lazily was left as performance work, which the second pass below addresses. No persistent metadata cache was introduced, to avoid stale references/diagnostics.

Full Orchard compilation/run, complete semantic diagnostics/generator throughput, long-session memory, Windows and Linux performance were not measured in this pass. Native interactions are qualitative checks; no sub-millisecond UI latency claim is made. Raw timings, resource samples and QA artifacts accompany the delivered package.

## Second pass: shared snapshot and batch evaluation

### What was wrong

Tracing the consumers showed three separate costs behind the first review's numbers:

- every consumer of the project graph (startup-project selection, Packages, test explorer, Problems scopes, C# editor features) evaluated all projects again, with three SDK processes per project;
- every editor request for the active document first resolved compiler references for all projects, one more process each, sequentially;
- classifying files by owning project compared each file against every project's source list.

### Method

The probe was extended to measure these paths (see scripts/performance-probe/README.md). "Before" is commit 4dfb621 with the extended probe composed the way the application composed its services at that commit; "after" is the application's current composition. Both ran on the same restored Orchard Core v2.2.1 checkout as the first review. Cold graph and project-list figures are medians of three cold loads after the change and two before; other sample counts are given in the table. Process-tree RSS was sampled every 0.5 s. OS caches were not flushed.

The Orchard checkout is restored but not built, as in the first review. Semantic contexts therefore stop at the missing project references for most projects, in both versions. Toren's own solution, which is built, is used as a second workload for the Roslyn phases.

### Orchard Core, 220 projects

| Operation | Before | After | Change |
| --- | ---: | ---: | ---: |
| Cold project graph | 110.6 s and 111.2 s, 661 process invocations | 7.44 s, 3 invocations | −93.3% time, −99.5% invocations |
| Project list for startup-project selection, Packages and tests | 110.6 s (needed the full graph) | 1.24 s, 2 invocations | −98.9% |
| Two consumers requesting a cold graph together | 172.0 s, 1,322 invocations | 7.17 s, 3 invocations | −95.8% |
| Repeated graph request, inputs unchanged | 110.6 s, 661 invocations | 45.6 ms, none | |
| Project data for one editor request on the active document | 162.9 s, 220 invocations, in addition to a graph load | 47.8 ms, none | |
| Problems scope index (6 and 3 samples) | 4.21 s, 172 MB allocated | 0.11 s, 18.5 MB | −97.4% |
| Project contexts for workspace diagnostics (2 samples each) | 2.01–2.33 s | 0.20–0.23 s | about −90% |
| Workspace file index (20 samples each, alternating builds) | 79.5 ms | 46.4 ms | −41.7% |
| C# text search: ContentItem, 200 results (12 samples each) | 83.2 ms | 51.5 ms | −38.1% |
| C# text search: absent token, full scan (12 samples each) | 184.9 ms | 148.6 ms | −19.7% |
| Quick open (60 samples per query) | 4.6 ms | 4.6 ms | unchanged |
| Solution project tree (4 samples each) | 129.4 ms | 126.3 ms | unchanged |

The batch evaluation and the per-project evaluation it replaces were compared project by project with the probe's `--compare-evaluation` option: all 220 projects were identical, including the MSBuild error text of the three projects in that checkout that are not restored.

When a project cannot be handled by the shared invocation, evaluation falls back to one process per project. Forcing that path for the whole solution (`--per-project`) took 69.6 s and 441 invocations for the graph and 13.8 s and 221 invocations for the project list, because metadata and declared references now come from one evaluation instead of two.

### Memory

The snapshot's path strings are shared between projects: 85,673 references are held by 7,488 string instances (2.4 MiB) instead of 85,673 instances (20.9 MiB).

Evaluating in one invocation costs more memory while it runs. Sampled process-tree RSS peaked at 1,292–1,389 MiB during the roughly seven seconds of batch evaluation, with at most four MSBuild nodes. The per-project evaluation peaked at 791 MiB in a graph-only run and 1,244 MiB in a run that included overlapping consumers, but held that level for the 110–280 seconds it took. The node count trades time for memory:

| MSBuild nodes | Cold graph | Peak process-tree RSS |
| ---: | ---: | ---: |
| 4 (used) | 7.4 s | 1,361 MiB |
| 3 | 8.2 s | 1,214 MiB |
| 2 | 10.6 s | 1,074 MiB |
| 1 | 15.8 s | 997 MiB |

Splitting the solution into several smaller invocations was measured and rejected: at 110 projects per invocation the peak fell only to 1,180 MiB while the cold graph rose to 10.7 s, because every invocation still loads most of the solution as referenced projects.

### Toren solution, 10 projects, built

Both versions produced the same results at the same repository state: 57 documents in the active project's context, 10 project contexts and 1,098 workspace diagnostics.

| Operation | Before | After |
| --- | ---: | ---: |
| Cold project graph | 3.21 s, 31 process invocations | 1.20 s, 3 invocations |
| Project list | 3.21 s (needed the full graph) | 0.56 s, 2 invocations |
| Project data for the first editor request | 3.28 s, 10 invocations | 11.7 ms, none |
| Project data for later editor requests | 20.2 ms | 7.2 ms |
| Roslyn diagnostics for the active document (5 samples, first one cold) | 474 ms, 173 MB allocated | 429 ms, 137 MB |
| Roslyn diagnostics for the workspace (2 samples) | 9.82 s, 3.26 GB allocated | 8.45 s, 2.79 GB |
| Probe process peak RSS | 773 MiB | 706 MiB |

The Roslyn rows reflect sharing metadata references between compilations. In two further alternating runs with only that change toggled, the active-document pass was 465 ms and 397 ms (medians of eight warm samples) and peak RSS was 727–772 MiB and 642–646 MiB.

### Limits

- These are service measurements. The third pass adds application-level measurements of workspace opening.
- One machine and one operating system; Windows and Linux were not measured.
- Timings with a single sample are indicative. The overlap figure and the Toren graph "before" figure are single samples.
- A snapshot is re-evaluated whenever a file is added to or removed from the workspace, or a project or MSBuild import changes. On this workload that is one seven-second background evaluation; it is not incremental per project.
- Each Roslyn diagnostics pass in this pass still parsed and analyzed its whole project. The third pass addresses that.

## Third pass: editor analysis and application-level opening

### Opening a workspace through the application

`WorkspaceOpeningProbe` (tests/Toren.UnitTests/Ui) opens a workspace through the real composition — main window, view models, controllers and services — running headless. It reports when the Explorer tree, the startup-project selector and the first workspace diagnostics are ready, and every interval over 100 ms in which the UI thread could not run a 15 ms timer. It does not measure rendering or input latency in a native window. "Before" is commit 4dfb621 with the same probe.

Orchard Core, 220 projects (one run before, three after):

| | Before | After |
| --- | ---: | ---: |
| Explorer tree fully populated | 0.40 s | 1.09–1.30 s, filling from 0.2 s |
| Startup-project selector populated | 344.6 s | 1.71–1.83 s |
| First workspace diagnostics shown | 527.0 s | 12.0–12.8 s |
| Longest UI-thread stall | 1,205 ms | 0–128 ms |
| Peak working set of the application process | 718 MiB | 546–557 MiB |

The 344.6 seconds before the change agree with the first review's native observation that startup-project preparation was still pending at 363 seconds. Both versions reported the same 4 startup projects and 148 problems.

The stall was not caused by evaluation. The Explorer tree creates a visual container per node and is not virtualized; adding all 220 project nodes at once blocked the UI thread for about a second in both versions. Nodes are now added eight at a time, handing control back to the UI between steps, so the tree takes longer to complete but input is never blocked for long.

Toren solution, 10 projects (three alternating runs each, 1,133 problems in both):

| | Before | After |
| --- | ---: | ---: |
| Startup-project selector populated | 10.4–10.7 s | 0.72–0.73 s |
| First workspace diagnostics shown | 25.6–26.0 s | 11.8–12.0 s |
| Longest UI-thread stall | 164–323 ms | 106–109 ms |
| Peak working set | 748–868 MiB | 700–752 MiB |

### C# analysis per editor request

Profiling one diagnostics pass for the active document showed where the time went. In a 58-file project: parsing 9 ms, creating the compilation 11 ms, compiler diagnostics for the whole project about 45 ms, and 300–360 ms running 383 analyzers over the whole project to report on one file. In the 154-file application project the same pass spent about 0.4 s in source generators, which restarted from scratch on every request, and 2.2 s in analyzers.

Three changes follow from that:

- Diagnostics for the active document bind and analyze that document only. Analyzers that declare a compilation-end diagnostic still run over the project, concurrently, because their results for the document cannot be produced otherwise.
- Parsed syntax trees of unchanged documents and the incremental state of source generators are reused between requests for the same project, for the few most recently used projects. Every reused piece is checked against the current text or file state.
- Workspace-wide diagnostics are unchanged and do not use or fill that cache.

| Diagnostics pass for the active document (median of four warm samples) | Before | After |
| --- | ---: | ---: |
| `WorkspaceTreeService.cs`, 58-file project, 383 analyzers | 472 ms, 173 MB allocated | 147 ms, 48 MB |
| `MainWindowViewModel.cs`, 154-file project, 431 analyzers and 16 generators | 2.77 s, about 1.0 GB | 0.77 s, about 0.28 GB |

The probe's `--compare-diagnostics` option analyzes every document of a solution alone and compares the result with whole-project analysis. On the Toren solution all 527 documents were identical, covering 1,114 diagnostics.

### Decisions taken from measurements

- **Per-project re-evaluation was not built.** A change to a project or to the set of files re-evaluates the whole graph, which costs 7.4 s in the background on Orchard and 1.2 s on the Toren solution. Re-evaluating only affected projects cannot be made sound for added or removed files without knowing each project's glob patterns, which the MSBuild command line does not expose.
- **The per-request directory listing stays.** Validating the snapshot lists the workspace on each request, 46 ms on Orchard and 3 ms on the Toren solution. Replacing it with a file watcher would make detection of added files depend on event delivery, for a saving that is small next to analysis.

### Limits

- The application-level probe is headless. Rendering, input latency and responsiveness in a native window were not re-measured.
- One machine and one operating system. The test suite, including the tests that run the real SDK, passes on Windows, macOS and Linux in CI, but performance was measured on macOS only.
- The Explorer tree is still not virtualized; a node with thousands of children takes proportionally longer to complete.


## Fourth pass: Windows, workspace diagnostics, Test Explorer and the Performance panel

Measured on Windows 11 (x64 laptop) in December 2026 with .NET SDK 10. The workload is the Toren solution itself, 11 projects, built, with `WorkspaceTreeService.cs` as the active document. Earlier passes measured macOS only; these are the first Windows figures. They come from one machine, with few samples per phase, and OS caches were not flushed.

The probe was run as:

```sh
dotnet scripts/performance-probe/bin/Release/net10.0/PerformanceProbe.dll <repo>/Toren.slnx <out>.json \
  --skip-overlap --active-document WorkspaceTreeService.cs [--open-document-first]
```

### Baseline on Windows

| Operation | Median |
| --- | ---: |
| Solution project tree | 0.31 s, 1 invocation |
| Cold project graph (3 samples) | 3.24 s, 3 invocations |
| Project list alone (3 samples) | 1.44 s, 2 invocations |
| Repeated graph request, inputs unchanged | 14 ms |
| Project context for one editor request | 38–57 ms |
| Diagnostics for the active document | 364 ms |
| Diagnostics for the workspace, one project after another (2 samples) | 18.9–27.7 s, 3.6 GB allocated |

Opening a solution is therefore not where Windows users wait: the project list arrives in about 1.4 s and the graph in about 3.2 s, both in the background, and a repeated request is served from the snapshot. No persistent cache was added (see below).

### Workspace diagnostics: concurrent, shown as each project finishes

The workspace pass analyzed projects one after another and showed nothing in the Problems panel until all were done. `WorkspaceDiagnosticsCoordinator` now analyzes up to `min(processors / 2, 3)` projects at a time, largest first, and reports each project's diagnostics as soon as it finishes; the Problems panel merges them in and the completed pass then replaces the whole set, so files the pass no longer reports are cleared. The final snapshot is combined in project order, exactly as the sequential pass combined it, and a generation counter discards reports from a pass that has been superseded. The concurrency limit exists because each project in flight holds a full compilation.

Same run, same machine, concurrency 3:

| Workspace diagnostics | One project at a time | Concurrent |
| --- | ---: | ---: |
| First project in the Problems panel | 18.9–27.7 s (only at the end) | 1.15–1.21 s |
| Whole workspace | 19.4–27.7 s | 11.8–12.3 s |
| Diagnostics reported | 1,187 | 1,187 |
| Peak working set during the pass | 654–700 MB | 821–858 MB |

The total cannot fall below the largest project (Toren.App, 154 files), which is why it starts first. The probe phases are `diagnostics_workspace`, `diagnostics_workspace_parallel_x<n>` and `diagnostics_workspace_first_result_x<n>`; `--diagnostics-concurrency` changes the limit.

### Test Explorer with many tests

The panel nested an `ItemsControl` of tests inside an `ItemsControl` of projects inside a `ScrollViewer`, so every test created its controls when discovery finished. It is now one virtualized `ListBox` over a flat list of project headings and tests, replaced as a whole. `TestExplorerScalingProbe` (tests/Toren.UnitTests/Ui, explicit) measures it headless, 20 projects:

| Tests | Before: display / buttons / managed memory | After: display / buttons / managed memory |
| ---: | ---: | ---: |
| 500 | 2.62 s / 1,009 / 106 MB | 0.36 s / 25 / 2.5 MB |
| 2,000 | 4.04 s / 4,009 / 412 MB | 0.05 s / 25 / 2.5 MB |
| 5,000 | 8.06 s / 10,009 / 1,025 MB | 0.07 s / 25 / 3.2 MB |

Scrolling to the end now creates the lines it reaches, 73–84 ms instead of 4–7 ms; that is the trade virtualization makes.

### Performance panel

A Performance tab in the tool panel shows, for this session only, the working set, .NET heap, bytes allocated and garbage collections of the Toren process, refreshed every second while the tab is visible, and the count, last, median and slowest time of: opening a workspace until the Explorer is ready, the first project of a Problems pass, the whole Problems pass, and IntelliSense completion from the keystroke to a ready list. Timings are kept in memory (the last 100 per operation) and are never persisted or sent anywhere.

### IntelliSense: measured, no warm-up added

The probe gained `completion_active_first`, `completion_active_warm` and `completion_roslyn_only`. In a fresh process the first completion took 1.87–2.50 s and later ones 62–80 ms, of which Roslyn's own share was about 21 ms. That first figure is the cold start of Roslyn in the probe process, not what an editor user waits for: when a file opens, the editor already runs semantic highlighting, which fills the same project state. With `--open-document-first`, which reproduces that, the first completion took 0.21–0.26 s. A separate warm-up would have saved under 0.2 s at the cost of another background Roslyn pass per project, so none was added.

Highlighting a large file when it is first opened took 2.9–3.2 s; a completion requested during that time waits for it. That is a candidate for later work.

### Roslyn compilation: measured, change not kept

Syntax trees, generator state and metadata references were already reused per project; the compilation itself was created anew for each request. A version that derived each compilation from the previous one by replacing only the edited trees (`ReplaceSyntaxTree`, falling back to a new compilation whenever references, options or the set of documents changed) was built and measured with new probe phases that edit the active document before every request:

| After each edit (median of 8) | New compilation | Derived compilation |
| --- | ---: | ---: |
| Completion | 89 ms | 104 ms |
| Of which Roslyn | 24 ms | 21 ms |
| Diagnostics for the active document | 443 ms | 424 ms |
| Peak working set of the probe | 867 MB | 944 MB |

The differences are within the spread between samples of one phase (completion ranged 75–121 ms), while the retained compilations cost memory. Creating a compilation over reused trees and shared references is cheap; the time is in analyzers and in preparing the project context. The change was therefore not kept. The phases `completion_after_edit` and `diagnostics_active_after_edit`, and tests that compare reused project state with a fresh analysis after a reference, a document or a compilation option changes, remain.

### Not built

- **Persistent project-graph cache and per-project re-evaluation.** The reasons in the third pass stand, and on Windows the cold graph is 3.2 s in the background with the project list after 1.4 s. A cache on disk would have to be invalidated on every MSBuild input (project files, solution, `Directory.Build.*`, imports, SDK version), and per-project re-evaluation cannot know which project an added file belongs to without the project's globs. Neither is justified by these figures.
- **A virtualized Explorer tree.** `WorkspaceOpeningProbe` on a folder of 5,000 files on one level did not finish filling the tree within 60 s, blocked the UI thread 295 times for over 100 ms (longest 375 ms) and reached a 2.06 GB working set. It needs the same treatment as the Test Explorer, a flat virtualized list of visible nodes, but that replaces the `TreeView` that the Explorer's keyboard handling, selection and recent layout work rely on. It is left as separate work; .NET workspaces rarely have thousands of entries on one level, since build output is excluded.

### Limits

- One Windows machine; one or two samples for the cold and workspace-wide phases.
- The Test Explorer and Explorer measurements are headless; rendering is not timed.
- The Performance panel reports what this process measured in this session, not a benchmark.
