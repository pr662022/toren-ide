using Toren.Core.Results;
using Toren.DotNet.Execution.Models;

namespace Toren.DotNet.Execution.Contracts;

public interface IDotNetLaunchTargetResolver
{
    /// <summary>Asks MSBuild which assembly the project builds for this configuration and target framework.</summary>
    Task<Result<DotNetLaunchTarget>> ResolveAsync(
        string projectPath,
        string configuration,
        string? targetFramework,
        CancellationToken cancellationToken = default);
}
