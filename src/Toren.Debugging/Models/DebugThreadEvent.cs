namespace Toren.Debugging.Models;

/// <summary>A thread started or exited. <paramref name="Reason"/> is usually "started" or "exited".</summary>
public sealed record DebugThreadEvent(
    int ThreadId,
    string Reason) : DebugSessionEvent;
