namespace Toren.Debugging.Models;

/// <summary>Details of the exception the debuggee stopped on (DAP "exceptionInfo").</summary>
public sealed record DebugExceptionInfo(
    string ExceptionId,
    string? Description,
    string? BreakMode,
    string? TypeName,
    string? Message,
    string? StackTrace)
{
    /// <summary>The most specific type name the adapter reported.</summary>
    public string DisplayType => TypeName ?? ExceptionId;

    /// <summary>The exception message, or the adapter's description when there is no message.</summary>
    public string? DisplayMessage => Message ?? Description;
}
