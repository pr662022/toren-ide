namespace Toren.Debugging.Models;

/// <param name="HitCondition">
/// Optional hit count such as "5", ">= 5" or "% 5" (see <see cref="DebugHitCondition"/>).
/// </param>
public sealed record DebugSourceBreakpoint(
    int Line,
    string? Condition = null,
    string? HitCondition = null);
