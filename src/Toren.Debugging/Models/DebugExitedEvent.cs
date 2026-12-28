namespace Toren.Debugging.Models;

/// <summary>The debuggee process exited.</summary>
public sealed record DebugExitedEvent(int? ExitCode) : DebugSessionEvent;
