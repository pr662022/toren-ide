namespace Toren.Debugging.Models;

/// <summary>
/// An adapter event Toren does not interpret yet (for example "module" or "process").
/// It is still delivered, so nothing the adapter says is silently dropped.
/// </summary>
public sealed record DebugOtherEvent(string EventName) : DebugSessionEvent;
