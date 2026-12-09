using Toren.Core.Results;

namespace Toren.DotNet.Execution.Errors;

internal static class DotNetLaunchTargetErrors
{
    public static OperationError QueryFailed(string projectPath, string details) =>
        OperationError.Create(
            "dotnet.launch-target.query.failed",
            $"MSBuild could not tell which assembly '{Path.GetFileName(projectPath)}' builds. {details}".TrimEnd());

    public static OperationError NoTargetPath(string projectPath) =>
        OperationError.Create(
            "dotnet.launch-target.no-target-path",
            $"'{Path.GetFileName(projectPath)}' does not produce a single assembly. Choose a target framework.");
}
