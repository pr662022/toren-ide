using NUnit.Framework;
using Toren.App.Debugging.Services;
using Toren.App.Debugging.ViewModels;
using Toren.App.Execution.Models;
using Toren.App.Execution.ViewModels;
using Toren.Core.Results;
using Toren.Debugging.Contracts;
using Toren.Debugging.Models;
using Toren.DotNet.Execution.Contracts;
using Toren.DotNet.Execution.Models;
using Toren.Workspaces.Models;

namespace Toren.UnitTests.Debugging;

[TestFixture]
public sealed class StartDebuggingServiceTests
{
    private string _directory = string.Empty;
    private string _projectPath = string.Empty;
    private string _assemblyPath = string.Empty;

    [SetUp]
    public void CreateProject()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"toren-start-debugging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_directory, "bin"));
        _projectPath = Path.Combine(_directory, "App.csproj");
        _assemblyPath = Path.Combine(_directory, "bin", "App.dll");
        File.WriteAllText(_assemblyPath, string.Empty);
    }

    [TearDown]
    public void DeleteProject() => Directory.Delete(_directory, recursive: true);

    [Test]
    public async Task BuildsTheStartupProjectThenLaunchesItWithTheProfileAndCurrentBreakpoints()
    {
        var commands = new ScriptedCommandService(exitCode: 0);
        var sessions = new CapturingSessionService();
        using var execution = CreateExecution(commands);
        execution.SetLaunchProfiles(
            [new DotNetLaunchProfile("App", false, null, null, new Dictionary<string, string>(), "--port 8080")]);
        await using var coordinator = new DebugSessionCoordinator(sessions);
        var debug = new DebugSessionViewModel(coordinator);
        await debug.AddBreakpointAsync(Path.Combine(_directory, "Program.cs"), 12, "count > 3");
        var service = new StartDebuggingService(
            execution,
            new FixedTargetResolver(_projectPath, _assemblyPath),
            coordinator,
            debug,
            static () => "/opt/dotnet/dotnet");

        var started = await service.StartAsync();

        Assert.That(started.IsSuccess, Is.True, () => started.Error.Message);
        var build = commands.Requests.Single();
        var launch = sessions.LaunchRequest!;
        var breakpoints = sessions.Configuration!.Breakpoints.Single();
        string[] expectedArguments = [_assemblyPath, "--port", "8080"];
        Assert.Multiple(() =>
        {
            Assert.That(build.Kind, Is.EqualTo(DotNetCommandKind.Build));
            Assert.That(build.TargetPath, Is.EqualTo(Path.GetFullPath(_projectPath)), "Only the startup project is built.");
            Assert.That(build.Configuration, Is.EqualTo("Debug"));
            Assert.That(launch.Program, Is.EqualTo("/opt/dotnet/dotnet"));
            Assert.That(launch.Arguments, Is.EqualTo(expectedArguments));
            Assert.That(breakpoints.Breakpoints.Single(), Is.EqualTo(new DebugSourceBreakpoint(12, "count > 3")));
            Assert.That(coordinator.IsAttached, Is.True);
            Assert.That(service.CanStart, Is.False, "No second session while one is running.");
        });
    }

    [Test]
    public async Task FailedBuildDoesNotStartTheDebugger()
    {
        var sessions = new CapturingSessionService();
        using var execution = CreateExecution(new ScriptedCommandService(exitCode: 1));
        await using var coordinator = new DebugSessionCoordinator(sessions);
        var service = new StartDebuggingService(
            execution,
            new FixedTargetResolver(_projectPath, _assemblyPath),
            coordinator,
            new DebugSessionViewModel(coordinator),
            static () => "dotnet");

        var started = await service.StartAsync();

        Assert.Multiple(() =>
        {
            Assert.That(started.Error.Code, Is.EqualTo("debug.start.build-failed"));
            Assert.That(sessions.LaunchRequest, Is.Null);
        });
    }

    [Test]
    public async Task WithoutAStartupProjectNothingIsBuilt()
    {
        var commands = new ScriptedCommandService(exitCode: 0);
        using var execution = new WorkspaceExecutionViewModel(commands);
        execution.SetWorkspace(new WorkspaceDescriptor(_directory, "Workspace", WorkspaceKind.Folder));
        await using var coordinator = new DebugSessionCoordinator(new CapturingSessionService());
        var service = new StartDebuggingService(
            execution,
            new FixedTargetResolver(_projectPath, _assemblyPath),
            coordinator,
            new DebugSessionViewModel(coordinator));

        var started = await service.StartAsync();

        Assert.Multiple(() =>
        {
            Assert.That(started.Error.Code, Is.EqualTo("debug.start.no-startup-project"));
            Assert.That(commands.Requests, Is.Empty);
        });
    }

    private WorkspaceExecutionViewModel CreateExecution(IDotNetCommandService commands)
    {
        var execution = new WorkspaceExecutionViewModel(commands);
        execution.SetWorkspace(new WorkspaceDescriptor(_directory, "Workspace", WorkspaceKind.Folder));
        execution.SetRunTargets([new WorkspaceExecutionTarget(_projectPath, "App", ["net10.0"])]);
        return execution;
    }

    private sealed class ScriptedCommandService(int exitCode) : IDotNetCommandService
    {
        public List<DotNetCommandRequest> Requests { get; } = [];

        public Task<Result<DotNetCommandResult>> ExecuteAsync(
            DotNetCommandRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Result.Success(new DotNetCommandResult(request.Kind, exitCode, string.Empty, string.Empty)));
        }
    }

    private sealed class FixedTargetResolver(string projectPath, string assemblyPath) : IDotNetLaunchTargetResolver
    {
        public Task<Result<DotNetLaunchTarget>> ResolveAsync(
            string requestedProjectPath,
            string configuration,
            string? targetFramework,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(new DotNetLaunchTarget(projectPath, assemblyPath)));
    }

    private sealed class CapturingSessionService : IDebugSessionService
    {
        public DebugLaunchRequest? LaunchRequest { get; private set; }

        public DebugSessionConfiguration? Configuration { get; private set; }

        public Task<Result<IDebugSession>> AttachAsync(
            int processId,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure<IDebugSession>(OperationError.Create("test.attach", "Not used.")));

        public Task<Result<IDebugSession>> LaunchAsync(
            DebugLaunchRequest request,
            DebugSessionConfiguration configuration,
            CancellationToken cancellationToken = default)
        {
            LaunchRequest = request;
            Configuration = configuration;
            return Task.FromResult(Result.Success<IDebugSession>(new IdleSession()));
        }
    }

    /// <summary>A session that is running and never stops; enough for starting and disposing.</summary>
    private sealed class IdleSession : IDebugSession
    {
        private static readonly Result<bool> Done = Result.Success(true);

        public int ProcessId => 1234;

        public Task<Result<DebugStopInfo>> WaitForStopAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure<DebugStopInfo>(OperationError.Create("test.idle", "Idle.")));

        public Task<Result<IReadOnlyList<DebugBreakpoint>>> SetBreakpointsAsync(
            string sourcePath,
            IReadOnlyList<DebugSourceBreakpoint> breakpoints,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<DebugBreakpoint>>(
                breakpoints.Select(static breakpoint => new DebugBreakpoint(1, true, breakpoint.Line)).ToArray()));

        public Task<Result<IReadOnlyList<DebugStackFrame>>> GetStackTraceAsync(int threadId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<DebugStackFrame>>([]));

        public Task<Result<IReadOnlyList<DebugScope>>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<DebugScope>>([]));

        public Task<Result<IReadOnlyList<DebugVariable>>> GetVariablesAsync(int variablesReference, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<DebugVariable>>([]));

        public Task<Result<DebugEvaluationResult>> EvaluateAsync(
            string expression,
            int? frameId = null,
            DebugEvaluationContext context = DebugEvaluationContext.Watch,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(new DebugEvaluationResult(string.Empty, null, 0)));

        public Task<Result<bool>> ContinueAsync(int threadId, CancellationToken cancellationToken = default) => Task.FromResult(Done);

        public Task<Result<bool>> PauseAsync(int threadId, CancellationToken cancellationToken = default) => Task.FromResult(Done);

        public Task<Result<bool>> StepOverAsync(int threadId, CancellationToken cancellationToken = default) => Task.FromResult(Done);

        public Task<Result<bool>> StepIntoAsync(int threadId, CancellationToken cancellationToken = default) => Task.FromResult(Done);

        public Task<Result<bool>> StepOutAsync(int threadId, CancellationToken cancellationToken = default) => Task.FromResult(Done);

        public Task<Result<bool>> RunToCursorAsync(
            int threadId,
            string sourcePath,
            int line,
            int? column = null,
            CancellationToken cancellationToken = default) => Task.FromResult(Done);

        public Task<Result<bool>> RestartAsync(CancellationToken cancellationToken = default) => Task.FromResult(Done);

        public Task<Result<bool>> StopAsync(CancellationToken cancellationToken = default) => Task.FromResult(Done);

        public Task<Result<bool>> DisconnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(Done);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
