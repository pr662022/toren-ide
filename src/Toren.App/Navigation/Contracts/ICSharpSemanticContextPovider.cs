using Toren.Language.CSharp.Models;

namespace Toren.App.Navigation.Contracts;

/// <summary>
/// Builds the compiler inputs (documents, references, options) that navigation needs for
/// the active document. Replace the default implementation to use real project information.
/// </summary>
public interface ICSharpSemanticContextProvider
{
    /// <param name="workspaceRoot">The open workspace folder, when there is one.</param>
    /// <param name="activeDocumentPath">The document the caret is in; it must be one of <paramref name="openDocuments"/>.</param>
    /// <param name="openDocuments">Open C# documents with their current (possibly unsaved) text.</param>
    Task<CSharpSemanticContext?> CreateAsync(
        string? workspaceRoot,
        string activeDocumentPath,
        IReadOnlyList<CSharpSourceDocument> openDocuments,
        CancellationToken cancellationToken = default);
}
