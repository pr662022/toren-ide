using Toren.Core.Execution.Contracts;
using Toren.Core.Execution.Models;
using Toren.Core.Results;
using Toren.DotNet.Execution.Contracts;
using Toren.DotNet.Execution.Errors;
using Toren.DotNet.Execution.Models;

namespace Toren.DotNet.Execution.Services;

/// <summary>
/// Uses "dotnet msbuild -getProperty:TargetPath", so the assembly path is exactly what MSBuild builds,
/// including custom output paths, assembly names and Directory.Build.props settings.
/// </summary>
public sealed class MsBuildDotNetLaunchTargetResolver(IProcessRunner processRunner) : IDotNetLaunchTargetResolver
{
    private readonly IProcessRunner _processRunner = processRunner
        ?? throw new ArgumentNullException(nameof(processRunner));

    public async Task<Result<DotNetLaunchTarget>> ResolveAsync(
        string projectPath,
        string configuration,
        string? targetFramework,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration);

        var fullProjectPath = Path.GetFullPath(projectPath);
        var arguments = new List<string>
        {
            "msbuild",
            fullProjectPath,
            "-nologo",
            "-getProperty:TargetPath",
            $"-property:Configuration={configuration}",
        };
        if (!string.IsNullOrWhiteSpace(targetFramework))
        {
            arguments.Add($"-property:TargetFramework={targetFramework}");
        }

        var run = await _processRunner
            .RunAsync(
                new ProcessRequest("dotnet", arguments, Path.GetDirectoryName(fullProjectPath)),
                cancellationToken)
            .ConfigureAwait(false);
        if (run.IsFailure)
        {
            return Result.Failure<DotNetLaunchTarget>(run.Error);
        }

        if (!run.Value!.Succeeded)
        {
            var details = string.IsNullOrWhiteSpace(run.Value.StandardError)
                ? run.Value.StandardOutput
                : run.Value.StandardError;
            return Result.Failure<DotNetLaunchTarget>(
                DotNetLaunchTargetErrors.QueryFailed(fullProjectPath, details.Trim()));
        }

        // With a single -getProperty, MSBuild prints just the value. A multi-targeting project
        // without a chosen target framework has no single TargetPath and prints nothing.
        var lines = run.Value.StandardOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var targetPath = lines.Length > 0 ? lines[^1] : null;
        return string.IsNullOrWhiteSpace(targetPath)
            ? Result.Failure<DotNetLaunchTarget>(DotNetLaunchTargetErrors.NoTargetPath(fullProjectPath))
            : Result.Success(new DotNetLaunchTarget(fullProjectPath, Path.GetFullPath(targetPath)));
    }
}
