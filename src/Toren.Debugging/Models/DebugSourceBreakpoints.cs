namespace Toren.Debugging.Models;

/// <summary>All breakpoints of one source file.</summary>
public sealed record DebugSourceBreakpoints(
    string SourcePath,
    IReadOnlyList<DebugSourceBreakpoint> Breakpoints);
