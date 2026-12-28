namespace Toren.DotNet.Execution.Models;

/// <summary>Exactly what to start for a project: program, arguments, working directory and environment.</summary>
public sealed record DotNetLaunchPlan(
    string Program,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> EnvironmentVariables);
