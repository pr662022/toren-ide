namespace Toren.App.Refactoring.Models;

public enum DiffLineKind
{
    Context,
    Added,
    Removed,
    Separator,
}

/// <summary>One line of a diff as shown in the preview.</summary>
public sealed record DiffLine(DiffLineKind Kind, string Text)
{
    public bool IsAdded => Kind == DiffLineKind.Added;

    public bool IsRemoved => Kind == DiffLineKind.Removed;

    public bool IsSeparator => Kind == DiffLineKind.Separator;

    public string Display => Kind switch
    {
        DiffLineKind.Added => "+ " + Text,
        DiffLineKind.Removed => "- " + Text,
        DiffLineKind.Separator => "...",
        _ => "  " + Text,
    };
}

/// <summary>The before/after of one file touched by a refactoring.</summary>
public sealed record RefactoringFilePreview(
    string FilePath,
    string OldText,
    string NewText,
    IReadOnlyList<DiffLine> Diff)
{
    public string FileName => Path.GetFileName(FilePath);

    public int AddedCount => Diff.Count(static line => line.IsAdded);

    public int RemovedCount => Diff.Count(static line => line.IsRemoved);

    public string Summary => $"{FileName}   +{AddedCount} -{RemovedCount}";
}

public sealed record RefactoringPreview(
    string Title,
    IReadOnlyList<RefactoringFilePreview> Files,
    IReadOnlyList<string> Warnings);

/// <summary>Either a preview to show or the reason there is none.</summary>
public sealed record RefactoringPreviewResult(RefactoringPreview? Preview, string? Error);
