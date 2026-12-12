using Toren.Core.Results;
using Toren.Debugging.Models;

namespace Toren.Debugging.Contracts;

public interface IDebugSessionService
{
    Task<Result<IDebugSession>> AttachAsync(
        int processId,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Attaches and applies <paramref name="configuration"/> before the adapter finishes configuring,
    /// so breakpoints and exception filters apply from the first instruction after attaching.
    /// </summary>
    Task<Result<IDebugSession>> AttachAsync(
        int processId,
        DebugSessionConfiguration configuration,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default) =>
        AttachAsync(processId, workingDirectory, cancellationToken);

    /// <summary>Starts a program under the debugger, applying <paramref name="configuration"/> before it runs.</summary>
    Task<Result<IDebugSession>> LaunchAsync(
        DebugLaunchRequest request,
        DebugSessionConfiguration configuration,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Failure<IDebugSession>(
            OperationError.Create("debug.session.launch-unsupported", "This debugger cannot launch programs.")));
}
