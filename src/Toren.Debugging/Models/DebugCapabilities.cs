namespace Toren.Debugging.Models;

/// <summary>
/// What the debug adapter reported it supports in its "initialize" response.
/// A capability the adapter does not mention is treated as unsupported, as DAP specifies.
/// </summary>
public sealed record DebugCapabilities(
    bool SupportsConditionalBreakpoints,
    bool SupportsHitConditionalBreakpoints,
    bool SupportsLogPoints,
    bool SupportsExceptionInfoRequest,
    bool SupportsRestartRequest,
    bool SupportsGotoTargetsRequest,
    bool SupportsTerminateRequest,
    IReadOnlyList<DebugExceptionFilter> ExceptionFilters)
{
    public static DebugCapabilities None { get; } = new(
        SupportsConditionalBreakpoints: false,
        SupportsHitConditionalBreakpoints: false,
        SupportsLogPoints: false,
        SupportsExceptionInfoRequest: false,
        SupportsRestartRequest: false,
        SupportsGotoTargetsRequest: false,
        SupportsTerminateRequest: false,
        ExceptionFilters: []);
}
