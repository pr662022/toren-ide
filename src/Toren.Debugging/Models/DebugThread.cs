namespace Toren.Debugging.Models;

/// <summary>A thread of the debuggee, as reported by the adapter's "threads" request.</summary>
public sealed record DebugThread(int Id, string Name);
