using Toren.App.Diagnostics.Models;
using Toren.Language.CSharp.Models;

namespace Toren.App.Diagnostics.Contracts;

public interface IWorkspaceDiagnosticsCoordinator : IDisposable
{
    Task<WorkspaceDiagnosticsSnapshot?> AnalyzeLatestAsync(
        string workspacePath,
        IReadOnlyList<CSharpSourceDocument> openDocuments,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Like <see cref="AnalyzeLatestAsync(string, IReadOnlyList{CSharpSourceDocument}, CancellationToken)"/>,
    /// and reports the diagnostics of each project as soon as that project has been analyzed.
    /// The returned snapshot remains the complete, authoritative result.
    /// </summary>
    Task<WorkspaceDiagnosticsSnapshot?> AnalyzeLatestAsync(
        string workspacePath,
        IReadOnlyList<CSharpSourceDocument> openDocuments,
        IProgress<IReadOnlyList<CSharpDocumentDiagnostics>>? projectCompleted,
        CancellationToken cancellationToken = default) =>
        AnalyzeLatestAsync(workspacePath, openDocuments, cancellationToken);

    void CancelPending();
}
