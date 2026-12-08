namespace Toren.Debugging.Models;

/// <summary>An exception breakpoint filter offered by the adapter (for example "all" or "user-unhandled").</summary>
public sealed record DebugExceptionFilter(
    string Filter,
    string Label,
    bool IsDefault);
