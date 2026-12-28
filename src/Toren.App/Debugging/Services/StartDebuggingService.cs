using Toren.App.Debugging.ViewModels;
using Toren.App.Execution.ViewModels;
using Toren.Core.Results;
using Toren.Debugging.Models;
using Toren.DotNet.Execution.Contracts;
using Toren.DotNet.Execution.Services;

namespace Toren.App.Debugging.Services;

/// <summary>
/// "Start Debugging" for the selected startup project: build it, ask MSBuild which assembly it built,
/// turn the selected launchSettings.json profile into a launch plan and start it under the debugger,
/// with the current breakpoints and exception filters applied before the program runs.
/// </summary>
public sealed class StartDebuggingService
{
    private readonly WorkspaceExecutionViewModel _execution;
    private readonly IDotNetLaunchTargetResolver _targetResolver;
    private readonly DebugSessionCoordinator _coordinator;
    private readonly DebugSessionViewModel _debugSession;
    private readonly Func<string> _locateDotNetHost;

    public StartDebuggingService(
        WorkspaceExecutionViewModel execution,
        IDotNetLaunchTargetResolver targetResolver,
        DebugSessionCoordinator coordinator,
        DebugSessionViewModel debugSession,
        Func<string>? locateDotNetHost = null)
    {
        _execution = execution ?? throw new ArgumentNullException(nameof(execution));
        _targetResolver = targetResolver ?? throw new ArgumentNullException(nameof(targetResolver));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _debugSession = debugSession ?? throw new ArgumentNullException(nameof(debugSession));
        _locateDotNetHost = locateDotNetHost ?? DotNetHostLocator.Locate;
    }

    public bool CanStart => _execution.CanRun && !_coordinator.IsAttached;

    public async Task<Result<bool>> StartAsync(CancellationToken cancellationToken = default)
    {
        if (_execution.SelectedRunTarget is not { } target)
        {
            return Failure("debug.start.no-startup-project", "Choose a startup project to debug.");
        }

        if (_coordinator.IsAttached)
        {
            return Failure("debug.start.already-debugging", "A debug session is already running. Stop it first.");
        }

        if (!await _execution.BuildStartupProjectAsync(cancellationToken).ConfigureAwait(true))
        {
            return Failure("debug.start.build-failed", $"Building {target.DisplayName} failed. See Output for details.");
        }

        var resolved = await _targetResolver
            .ResolveAsync(target.ProjectPath, _execution.Configuration, _execution.TargetFramework, cancellationToken)
            .ConfigureAwait(true);
        if (resolved.IsFailure)
        {
            return Result.Failure<bool>(resolved.Error);
        }

        if (!File.Exists(resolved.Value!.AssemblyPath))
        {
            return Failure(
                "debug.start.assembly-missing",
                $"The build did not produce '{resolved.Value.AssemblyPath}'.");
        }

        var plan = DotNetLaunchPlanner.Create(resolved.Value, _execution.SelectedLaunchProfile, _locateDotNetHost());
        return await _coordinator
            .LaunchAsync(
                new DebugLaunchRequest(plan.Program, plan.Arguments, plan.WorkingDirectory, plan.EnvironmentVariables),
                _debugSession.CreateInitialConfiguration(),
                cancellationToken)
            .ConfigureAwait(true);
    }

    private static Result<bool> Failure(string code, string message) =>
        Result.Failure<bool>(OperationError.Create(code, message));
}
