namespace Toren.Debugging.Models;

/// <summary>The adapter reported the debuggee process (for example after launching it).</summary>
public sealed record DebugProcessEvent(int? ProcessId, string Name) : DebugSessionEvent;
