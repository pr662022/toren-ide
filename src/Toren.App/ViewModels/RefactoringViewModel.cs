using AvaloniaEdit.Document;
using Toren.App.Navigation.Contracts;
using Toren.App.Refactoring.Models;
using Toren.App.Refactoring.Services;
using Toren.Language.CSharp.Contracts;
using Toren.Language.CSharp.Models;

namespace Toren.App.ViewModels;

/// <summary>
/// Runs a refactoring in two steps: first it prepares a preview (nothing is changed), and only
/// <see cref="ApplyAsync"/> edits the documents. Applying changes the documents in the editor,
/// as one undo step each, so the files are marked as modified and can still be reverted.
/// </summary>
public sealed class RefactoringViewModel(
    ICSharpRefactoringService refactoringService,
    ICSharpSemanticContextProvider contextProvider,
    DocumentHostViewModel documents)
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private readonly ICSharpRefactoringService _refactoringService = refactoringService
        ?? throw new ArgumentNullException(nameof(refactoringService));
    private readonly ICSharpSemanticContextProvider _contextProvider = contextProvider
        ?? throw new ArgumentNullException(nameof(contextProvider));
    private readonly DocumentHostViewModel _documents = documents
        ?? throw new ArgumentNullException(nameof(documents));

    private PendingRefactoring? _pending;

    public bool CanRefactor => _documents.ActiveDocument is { } document && IsCSharp(document.Path);

    public async Task<RefactoringPreviewResult> PreviewExtractMethodAsync(
        int selectionStart,
        int selectionLength,
        string methodName,
        CancellationToken cancellationToken = default)
    {
        var context = await CreateContextAsync(cancellationToken).ConfigureAwait(true);
        if (context is null)
        {
            return Failed("Extract Method works in C# files.");
        }

        var result = await _refactoringService
            .ExtractMethodAsync(context, selectionStart, selectionLength, methodName, cancellationToken)
            .ConfigureAwait(true);
        return BuildPreview("Extract Method", context, result);
    }

    /// <summary>The parameter list to prefill the Change Signature box with, or why there is none.</summary>
    public async Task<CSharpMethodSignatureResult> GetMethodSignatureAsync(
        int offset,
        CancellationToken cancellationToken = default)
    {
        var context = await CreateContextAsync(cancellationToken).ConfigureAwait(true);
        return context is null
            ? new CSharpMethodSignatureResult(null, "Change Signature works in C# files.")
            : await _refactoringService.GetMethodSignatureAsync(context, offset, cancellationToken).ConfigureAwait(true);
    }

    public async Task<RefactoringPreviewResult> PreviewChangeSignatureAsync(
        int offset,
        string parameterList,
        CancellationToken cancellationToken = default)
    {
        var context = await CreateContextAsync(cancellationToken).ConfigureAwait(true);
        if (context is null)
        {
            return Failed("Change Signature works in C# files.");
        }

        var result = await _refactoringService
            .ChangeSignatureAsync(context, offset, parameterList, cancellationToken)
            .ConfigureAwait(true);
        return BuildPreview("Change Signature", context, result);
    }

    public void Discard() => _pending = null;

    /// <summary>Applies the prepared preview. Returns an error message, or null when it succeeded.</summary>
    public async Task<string?> ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (_pending is null)
        {
            return "There is nothing to apply.";
        }

        var previouslyActive = _documents.ActiveDocument;
        var targets = new List<(OpenDocumentViewModel Document, CSharpFileChange Change)>();

        // Check every file before changing any, so a refactoring is applied completely or not at all.
        foreach (var change in _pending.Changes)
        {
            var document = _documents.OpenDocuments.FirstOrDefault(candidate =>
                PathComparer.Equals(candidate.Path, change.FilePath));
            if (document is null)
            {
                var opened = await _documents.OpenAsync(change.FilePath, cancellationToken).ConfigureAwait(true);
                if (!opened.IsSuccess)
                {
                    return opened.Error.Message;
                }

                document = opened.Value!;
            }

            if (!document.Text.Equals(_pending.OriginalTexts[change.FilePath], StringComparison.Ordinal))
            {
                return $"{document.Title} changed after the preview was made. Run the refactoring again.";
            }

            targets.Add((document, change));
        }

        foreach (var (document, change) in targets)
        {
            ApplyEdits(document.Document, change);
        }

        if (previouslyActive is not null && _documents.OpenDocuments.Contains(previouslyActive))
        {
            _documents.Activate(previouslyActive);
        }

        _pending = null;
        return null;
    }

    private static void ApplyEdits(TextDocument document, CSharpFileChange change)
    {
        // One update block is one undo step; edits go from the end of the file backwards.
        document.BeginUpdate();
        try
        {
            foreach (var edit in change.Edits.OrderByDescending(static edit => edit.StartOffset))
            {
                document.Replace(edit.StartOffset, edit.Length, edit.NewText);
            }
        }
        finally
        {
            document.EndUpdate();
        }
    }

    private RefactoringPreviewResult BuildPreview(
        string title,
        CSharpSemanticContext context,
        CSharpRefactoringResult result)
    {
        _pending = null;
        if (!result.IsSuccess)
        {
            return Failed(result.Error!);
        }

        var originals = new Dictionary<string, string>(PathComparer);
        var files = new List<RefactoringFilePreview>();
        foreach (var change in result.Changes)
        {
            var original = context.Documents.FirstOrDefault(document => PathComparer.Equals(document.Path, change.FilePath));
            if (original is null)
            {
                return Failed($"{Path.GetFileName(change.FilePath)} is not part of the analyzed documents.");
            }

            string changed;
            try
            {
                changed = change.ApplyTo(original.Text);
            }
            catch (InvalidOperationException exception)
            {
                return Failed(exception.Message);
            }

            originals[change.FilePath] = original.Text;
            files.Add(new RefactoringFilePreview(change.FilePath, original.Text, changed, LineDiff.Compute(original.Text, changed)));
        }

        if (files.Count == 0)
        {
            return Failed("The refactoring does not change anything.");
        }

        _pending = new PendingRefactoring(result.Changes, originals);
        return new RefactoringPreviewResult(new RefactoringPreview(title, files, result.Warnings), null);
    }

    private Task<CSharpSemanticContext?> CreateContextAsync(CancellationToken cancellationToken)
    {
        if (_documents.ActiveDocument is not { } active || !IsCSharp(active.Path))
        {
            return Task.FromResult<CSharpSemanticContext?>(null);
        }

        var openDocuments = _documents.OpenDocuments
            .Where(static document => IsCSharp(document.Path))
            .Select(static document => new CSharpSourceDocument(document.Path, document.Text))
            .ToArray();
        return _contextProvider.CreateAsync(_documents.WorkspaceRoot, active.Path, openDocuments, cancellationToken);
    }

    private static RefactoringPreviewResult Failed(string error) => new(null, error);

    private static bool IsCSharp(string path) =>
        Path.GetExtension(path).Equals(".cs", StringComparison.OrdinalIgnoreCase);

    private sealed record PendingRefactoring(
        IReadOnlyList<CSharpFileChange> Changes,
        Dictionary<string, string> OriginalTexts);
}
