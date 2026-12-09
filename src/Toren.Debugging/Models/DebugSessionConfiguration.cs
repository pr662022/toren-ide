namespace Toren.Debugging.Models;

/// <summary>
/// Breakpoints and exception filters sent while the adapter is still being configured, that is
/// after its "initialized" event and before "configurationDone", as DAP requires. Only then do they
/// apply to code that runs immediately after the program starts or the debugger attaches.
/// </summary>
public sealed record DebugSessionConfiguration(
    IReadOnlyList<DebugSourceBreakpoints> Breakpoints,
    IReadOnlyList<string> ExceptionFilters)
{
    public static DebugSessionConfiguration Empty { get; } = new([], []);

    public bool IsEmpty => Breakpoints.Count == 0 && ExceptionFilters.Count == 0;
}
