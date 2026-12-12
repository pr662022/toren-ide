namespace Toren.Language.CSharp.Models;
public sealed record CSharpFileChange(string FilePath, IReadOnlyList<CSharpTextEdit> Edits)
{
    /// <summary>Returns the text with every edit applied.</summary>
    public string ApplyTo(string originalText)
    {
        ArgumentNullException.ThrowIfNull(originalText);

        var text = originalText;
        var previousStart = int.MaxValue;

        // From the end of the file backwards, so earlier offsets stay valid.
        foreach (var edit in Edits.OrderByDescending(static edit => edit.StartOffset))
        {
            var end = edit.StartOffset + edit.Length;
            if (edit.StartOffset < 0 || edit.Length < 0 || end > originalText.Length || end > previousStart)
            {
                throw new InvalidOperationException("Text edits overlap or are out of range.");
            }

            text = text.Remove(edit.StartOffset, edit.Length).Insert(edit.StartOffset, edit.NewText);
            previousStart = edit.StartOffset;
        }

        return text;
    }
}
