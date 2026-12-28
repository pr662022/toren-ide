namespace Toren.App.Telemetry.Models;

/// <summary>The operations Toren times, in the order the Performance panel lists them.</summary>
public static class PerformanceMetrics
{
    public const string WorkspaceOpen = "Workspace open (Explorer ready)";
    public const string ProblemsFirstProject = "Problems: first project analyzed";
    public const string ProblemsComplete = "Problems: whole workspace analyzed";
    public const string Completion = "IntelliSense completion";

    public static IReadOnlyList<string> DisplayOrder { get; } =
        [WorkspaceOpen, ProblemsFirstProject, ProblemsComplete, Completion];
}
