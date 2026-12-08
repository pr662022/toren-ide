namespace Toren.Debugging.Models;

/// <summary>The debug session ended (after exit, disconnect or stop).</summary>
public sealed record DebugTerminatedEvent : DebugSessionEvent;
