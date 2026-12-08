namespace Toren.App.Debugging.ViewModels;

public sealed record DebugBreakpointItemViewModel(
    string SourcePath,
    int Line,
    string? Condition,
    bool IsVerified,
    string? Message,
    string? HitCondition = null)
{
    public string FileName => Path.GetFileName(SourcePath);

    public string? HitConditionText => HitCondition is null ? null : $"Hit count: {HitCondition}";
}
