namespace Toren.Debugging.Models;

/// <summary>The debuggee resumed, announced by the adapter itself.</summary>
public sealed record DebugContinuedEvent(
    int? ThreadId,
    bool AllThreadsContinued) : DebugSessionEvent;
