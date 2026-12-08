namespace Toren.Debugging.Models;

/// <summary>The debuggee stopped (breakpoint, step, pause, exception, ...).</summary>
/// <param name="ThreadId">The stopped thread, or null when the adapter did not report a valid thread.</param>
/// <param name="AllThreadsStopped">True when every thread is paused, not only <paramref name="ThreadId"/>.</param>
/// <param name="HitBreakpointIds">Breakpoints that caused the stop, when the adapter reports them (netcoredbg does not).</param>
public sealed record DebugStoppedEvent(
    int? ThreadId,
    string? Reason,
    string? Description,
    bool AllThreadsStopped,
    IReadOnlyList<int> HitBreakpointIds) : DebugSessionEvent;
