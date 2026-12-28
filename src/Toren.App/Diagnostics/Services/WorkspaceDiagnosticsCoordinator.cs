using Toren.App.Diagnostics.Contracts;
using Toren.App.Diagnostics.Models;
using Toren.App.Editor.Contracts;
using Toren.Core.IO;
using Toren.Language.CSharp.Contracts;
using Toren.Language.CSharp.Models;

namespace Toren.App.Diagnostics.Services;

/// <summary>
/// Analyzes every project of a workspace. Projects are analyzed concurrently, up to a small
/// limit because each one holds a full compilation in memory, the largest first so that the
/// longest analysis does not start last. Each project's diagnostics can be reported as soon as
/// it finishes; the returned snapshot combines them in project order, exactly as a sequential
/// pass would.
/// </summary>
public sealed class WorkspaceDiagnosticsCoordinator(
    ICSharpSemanticContextProvider semanticContextProvider,
    ICSharpWorkspaceDiagnosticService workspaceDiagnosticService,
    ICSharpSyntaxService syntaxService,
    int? maxConcurrentProjects = null) : IWorkspaceDiagnosticsCoordinator
{
    private static readonly StringComparer PathComparer = FileSystemPath.Comparer;

    /// <summary>Half the processors, at most three: enough to overlap projects without multiplying peak memory.</summary>
    public static int DefaultMaxConcurrentProjects { get; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 3);

    private readonly int _maxConcurrentProjects = maxConcurrentProjects is { } limit
        ? limit >= 1 ? limit : throw new ArgumentOutOfRangeException(nameof(maxConcurrentProjects))
        : DefaultMaxConcurrentProjects;

    private readonly object _gate = new();
    private readonly ICSharpSemanticContextProvider _semanticContextProvider = semanticContextProvider
        ?? throw new ArgumentNullException(nameof(semanticContextProvider));
    private readonly ICSharpWorkspaceDiagnosticService _workspaceDiagnosticService = workspaceDiagnosticService
        ?? throw new ArgumentNullException(nameof(workspaceDiagnosticService));
    private readonly ICSharpSyntaxService _syntaxService = syntaxService
        ?? throw new ArgumentNullException(nameof(syntaxService));
    private CancellationTokenSource? _pendingAnalysis;
    private bool _disposed;

    public Task<WorkspaceDiagnosticsSnapshot?> AnalyzeLatestAsync(
        string workspacePath,
        IReadOnlyList<CSharpSourceDocument> openDocuments,
        CancellationToken cancellationToken = default) =>
        AnalyzeLatestAsync(workspacePath, openDocuments, projectCompleted: null, cancellationToken);

    public async Task<WorkspaceDiagnosticsSnapshot?> AnalyzeLatestAsync(
        string workspacePath,
        IReadOnlyList<CSharpSourceDocument> openDocuments,
        IProgress<IReadOnlyList<CSharpDocumentDiagnostics>>? projectCompleted,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspacePath);
        ArgumentNullException.ThrowIfNull(openDocuments);

        CancellationTokenSource analysisCancellation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pendingAnalysis?.Cancel();
            analysisCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _pendingAnalysis = analysisCancellation;
        }

        try
        {
            var contexts = await _semanticContextProvider
                .CreateWorkspaceProjectContextsAsync(
                    workspacePath,
                    openDocuments,
                    analysisCancellation.Token)
                .ConfigureAwait(false);
            if (contexts is null)
            {
                return null;
            }

            var projectContexts = contexts.ProjectContexts;
            var projectResults = new IReadOnlyList<CSharpDocumentDiagnostics>[projectContexts.Count];
            var largestFirst = Enumerable.Range(0, projectContexts.Count)
                .OrderByDescending(index => projectContexts[index].DocumentPaths.Count)
                .ThenBy(static index => index);
            await Parallel.ForEachAsync(
                largestFirst,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = _maxConcurrentProjects,
                    CancellationToken = analysisCancellation.Token,
                },
                async (index, token) =>
                {
                    var projectContext = projectContexts[index];
                    var projectDiagnostics = await _workspaceDiagnosticService
                        .AnalyzeDocumentsAsync(
                            projectContext.SemanticContext,
                            projectContext.DocumentPaths,
                            token)
                        .ConfigureAwait(false);
                    projectResults[index] = projectDiagnostics;
                    if (projectCompleted is not null && IsLatest(analysisCancellation))
                    {
                        projectCompleted.Report(projectDiagnostics);
                    }
                })
                .ConfigureAwait(false);

            // Combined in project order, so a file shared by several projects resolves the same
            // way as in a sequential pass however the analyses interleaved.
            var diagnostics = projectResults.SelectMany(static result => result).ToList();

            foreach (var document in contexts.LooseDocuments)
            {
                analysisCancellation.Token.ThrowIfCancellationRequested();
                var syntaxDiagnostics = await _syntaxService
                    .AnalyzeAsync(document.Text, analysisCancellation.Token)
                    .ConfigureAwait(false);
                diagnostics.Add(new CSharpDocumentDiagnostics(
                    Path.GetFullPath(document.Path),
                    syntaxDiagnostics));
            }

            var orderedDiagnostics = diagnostics
                .GroupBy(item => Path.GetFullPath(item.FilePath), PathComparer)
                .Select(group => group.Last())
                .OrderBy(item => item.FilePath, PathComparer)
                .ToArray();
            IReadOnlyList<ProblemDiagnostic> workspaceDiagnostics = contexts.ProjectSystemError.IsNone
                ? []
                : [new ProblemDiagnostic(
                    contexts.ProjectSystemError.Code,
                    contexts.ProjectSystemError.Message,
                    ProblemSeverity.Error,
                    "Project system")];
            var snapshot = new WorkspaceDiagnosticsSnapshot(orderedDiagnostics, workspaceDiagnostics);

            lock (_gate)
            {
                return ReferenceEquals(_pendingAnalysis, analysisCancellation)
                    ? snapshot
                    : null;
            }
        }
        catch (OperationCanceledException) when (analysisCancellation.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pendingAnalysis, analysisCancellation))
                {
                    _pendingAnalysis = null;
                }
            }

            analysisCancellation.Dispose();
        }
    }

    private bool IsLatest(CancellationTokenSource analysisCancellation)
    {
        lock (_gate)
        {
            return ReferenceEquals(_pendingAnalysis, analysisCancellation)
                && !analysisCancellation.IsCancellationRequested;
        }
    }

    public void CancelPending()
    {
        lock (_gate)
        {
            _pendingAnalysis?.Cancel();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _pendingAnalysis?.Cancel();
            _pendingAnalysis = null;
        }
    }
}
