using Toren.App.Refactoring.Models;

namespace Toren.App.Refactoring.Services;

/// <summary>
/// A simple line diff for the refactoring preview: the common start and end of the two texts
/// are skipped, the lines in between are compared with a longest-common-subsequence table,
/// and only the changed lines with a few lines of context around them are returned.
/// </summary>
public static class LineDiff
{
    // Above this many table cells the middle part is shown as "all removed, all added".
    private const long MaximumTableCells = 4_000_000;

    public static IReadOnlyList<DiffLine> Compute(string oldText, string newText, int contextLines = 3)
    {
        ArgumentNullException.ThrowIfNull(oldText);
        ArgumentNullException.ThrowIfNull(newText);

        var oldLines = Split(oldText);
        var newLines = Split(newText);

        var prefix = 0;
        while (prefix < oldLines.Length && prefix < newLines.Length && oldLines[prefix] == newLines[prefix])
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < oldLines.Length - prefix
               && suffix < newLines.Length - prefix
               && oldLines[oldLines.Length - 1 - suffix] == newLines[newLines.Length - 1 - suffix])
        {
            suffix++;
        }

        var all = new List<DiffLine>();
        for (var index = 0; index < prefix; index++)
        {
            all.Add(new DiffLine(DiffLineKind.Context, oldLines[index]));
        }

        all.AddRange(DiffMiddle(
            oldLines[prefix..(oldLines.Length - suffix)],
            newLines[prefix..(newLines.Length - suffix)]));

        for (var index = oldLines.Length - suffix; index < oldLines.Length; index++)
        {
            all.Add(new DiffLine(DiffLineKind.Context, oldLines[index]));
        }

        return KeepChangesWithContext(all, contextLines);
    }

    private static string[] Split(string text) => text.Replace("\r\n", "\n").Split('\n');

    private static List<DiffLine> DiffMiddle(string[] oldLines, string[] newLines)
    {
        var result = new List<DiffLine>();
        if (oldLines.Length == 0 || newLines.Length == 0 || (long)oldLines.Length * newLines.Length > MaximumTableCells)
        {
            result.AddRange(oldLines.Select(static line => new DiffLine(DiffLineKind.Removed, line)));
            result.AddRange(newLines.Select(static line => new DiffLine(DiffLineKind.Added, line)));
            return result;
        }

        // lengths[i, j]: length of the common subsequence of oldLines[i..] and newLines[j..].
        var lengths = new int[oldLines.Length + 1, newLines.Length + 1];
        for (var i = oldLines.Length - 1; i >= 0; i--)
        {
            for (var j = newLines.Length - 1; j >= 0; j--)
            {
                lengths[i, j] = oldLines[i] == newLines[j]
                    ? lengths[i + 1, j + 1] + 1
                    : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        int row = 0, column = 0;
        while (row < oldLines.Length && column < newLines.Length)
        {
            if (oldLines[row] == newLines[column])
            {
                result.Add(new DiffLine(DiffLineKind.Context, oldLines[row]));
                row++;
                column++;
            }
            else if (lengths[row + 1, column] >= lengths[row, column + 1])
            {
                result.Add(new DiffLine(DiffLineKind.Removed, oldLines[row++]));
            }
            else
            {
                result.Add(new DiffLine(DiffLineKind.Added, newLines[column++]));
            }
        }

        while (row < oldLines.Length)
        {
            result.Add(new DiffLine(DiffLineKind.Removed, oldLines[row++]));
        }

        while (column < newLines.Length)
        {
            result.Add(new DiffLine(DiffLineKind.Added, newLines[column++]));
        }

        return result;
    }

    private static List<DiffLine> KeepChangesWithContext(List<DiffLine> lines, int contextLines)
    {
        var keep = new bool[lines.Count];
        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].Kind == DiffLineKind.Context)
            {
                continue;
            }

            for (var near = Math.Max(0, index - contextLines); near <= Math.Min(lines.Count - 1, index + contextLines); near++)
            {
                keep[near] = true;
            }
        }

        var result = new List<DiffLine>();
        var skipped = false;
        for (var index = 0; index < lines.Count; index++)
        {
            if (keep[index])
            {
                if (skipped)
                {
                    result.Add(new DiffLine(DiffLineKind.Separator, string.Empty));
                    skipped = false;
                }

                result.Add(lines[index]);
            }
            else
            {
                skipped = true;
            }
        }

        return result;
    }
}
