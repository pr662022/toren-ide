using Toren.App.Navigation.Contracts;
using Toren.App.Navigation.Models;
using Toren.Language.CSharp.Contracts;
using Toren.Language.CSharp.Models;

namespace Toren.App.ViewModels;

/// <summary>
/// Connects the editor to the language services: takes the active document and the caret
/// offset, asks for references, implementations or signature help and returns display items.
/// A null result means the request does not apply (no C# document is active).
/// </summary>
public sealed class CodeNavigationViewModel(
    ICSharpNavigationService navigationService,
    ICSharpSignatureHelpService signatureHelpService,
    ICSharpSemanticContextProvider contextProvider,
    DocumentHostViewModel documents)
{
    private readonly ICSharpNavigationService _navigationService = navigationService
        ?? throw new ArgumentNullException(nameof(navigationService));
    private readonly ICSharpSignatureHelpService _signatureHelpService = signatureHelpService
        ?? throw new ArgumentNullException(nameof(signatureHelpService));
    private readonly ICSharpSemanticContextProvider _contextProvider = contextProvider
        ?? throw new ArgumentNullException(nameof(contextProvider));
    private readonly DocumentHostViewModel _documents = documents
        ?? throw new ArgumentNullException(nameof(documents));

    /// <summary>True while the active document is a C# file.</summary>
    public bool CanNavigate => _documents.ActiveDocument is { } document && IsCSharp(document.Path);

    public async Task<IReadOnlyList<CodeLocationItem>?> FindReferencesAsync(
        int offset,
        CancellationToken cancellationToken = default)
    {
        var context = await CreateContextAsync(cancellationToken).ConfigureAwait(true);
        if (context is null)
        {
            return null;
        }

        var references = await _navigationService
            .FindReferencesAsync(context, offset, cancellationToken)
            .ConfigureAwait(true);
        return references
            .Where(static reference => reference.Location.FilePath is not null)
            .Select(static reference => new CodeLocationItem(
                reference.Location.FilePath!,
                reference.Location.Line,
                reference.Location.Column,
                reference.LineText,
                $"{Path.GetFileName(reference.Location.FilePath)}:{reference.Location.Line}"))
            .ToArray();
    }

    public async Task<IReadOnlyList<CodeLocationItem>?> FindImplementationsAsync(
        int offset,
        CancellationToken cancellationToken = default)
    {
        var context = await CreateContextAsync(cancellationToken).ConfigureAwait(true);
        if (context is null)
        {
            return null;
        }

        var implementations = await _navigationService
            .FindImplementationsAsync(context, offset, cancellationToken)
            .ConfigureAwait(true);
        return implementations
            .Where(static symbol => symbol.Location.FilePath is not null)
            .Select(static symbol => new CodeLocationItem(
                symbol.Location.FilePath!,
                symbol.Location.Line,
                symbol.Location.Column,
                symbol.DisplayText,
                $"{Path.GetFileName(symbol.Location.FilePath)}:{symbol.Location.Line}"))
            .ToArray();
    }

    public async Task<CSharpSignatureHelp?> GetSignatureHelpAsync(
        int offset,
        CancellationToken cancellationToken = default)
    {
        var context = await CreateContextAsync(cancellationToken).ConfigureAwait(true);
        return context is null
            ? null
            : await _signatureHelpService.GetSignatureHelpAsync(context, offset, cancellationToken).ConfigureAwait(true);
    }

    private Task<CSharpSemanticContext?> CreateContextAsync(CancellationToken cancellationToken)
    {
        if (_documents.ActiveDocument is not { } active || !IsCSharp(active.Path))
        {
            return Task.FromResult<CSharpSemanticContext?>(null);
        }

        // Read on the UI thread, so the analysis sees exactly the text the caret offset refers to.
        var openDocuments = _documents.OpenDocuments
            .Where(static document => IsCSharp(document.Path))
            .Select(static document => new CSharpSourceDocument(document.Path, document.Text))
            .ToArray();
        return _contextProvider.CreateAsync(_documents.WorkspaceRoot, active.Path, openDocuments, cancellationToken);
    }

    private static bool IsCSharp(string path) =>
        Path.GetExtension(path).Equals(".cs", StringComparison.OrdinalIgnoreCase);
}
