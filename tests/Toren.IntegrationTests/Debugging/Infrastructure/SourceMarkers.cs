namespace Toren.IntegrationTests.Debugging.Infrastructure;

/// <summary>Finds the 1-based line that carries a "BREAKPOINT:&lt;name&gt;" comment.</summary>
internal static class SourceMarkers
{
    public static int FindLine(string sourcePath, string markerName)
    {
        var marker = $"BREAKPOINT:{markerName}";
        var lines = File.ReadAllLines(sourcePath);
        for (var index = 0; index < lines.Length; index++)
        {
            if (lines[index].Contains(marker, StringComparison.Ordinal))
            {
                return index + 1;
            }
        }

        throw new InvalidOperationException($"Marker '{marker}' was not found in '{sourcePath}'.");
    }
}
