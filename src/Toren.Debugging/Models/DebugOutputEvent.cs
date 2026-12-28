namespace Toren.Debugging.Models;

/// <summary>Text from the debuggee or the adapter. <paramref name="Category"/> is e.g. "console", "stdout" or "stderr".</summary>
public sealed record DebugOutputEvent(
    string Category,
    string Output) : DebugSessionEvent;
