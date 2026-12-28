namespace Toren.Debugging.Models;

/// <summary>The adapter changed a breakpoint by itself, for example verified it after a module loaded.</summary>
public sealed record DebugBreakpointChangedEvent(
    string Reason,
    DebugBreakpoint Breakpoint) : DebugSessionEvent;
