using System.Globalization;
using NUnit.Framework;
using Toren.Debugging.Models;
using Toren.DotNet.Execution.Adapters;
using Toren.DotNet.Execution.Services;
using Toren.IntegrationTests.Debugging.Infrastructure;
using Toren.Platform.Execution.Adapters;

namespace Toren.IntegrationTests.Debugging;

/// <summary>
/// netcoredbg starts the debuggee itself ("launch"). Breakpoints and exception filters are sent
/// during configuration, before the program runs, so even code that runs immediately is covered.
/// </summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class NetCoreDbgLaunchTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(60);
    private static readonly string[] AllExceptions = ["all"];

    private string _debuggeeAssembly = string.Empty;
    private string _sourcePath = string.Empty;
    private int _startupLine;

    [OneTimeSetUp]
    public async Task BuildDebuggeeAsync()
    {
        if (!IntegrationDebugAdapter.IsInstalled)
        {
            Assert.Ignore("netcoredbg was not found. Set TOREN_NETCOREDBG_PATH or add netcoredbg to PATH.");
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        _debuggeeAssembly = await DebuggeeBuild.EnsureBuiltAsync(timeout.Token);
        _sourcePath = RepositoryPaths.DebuggeeProgram;
        _startupLine = SourceMarkers.FindLine(_sourcePath, "startup");
    }

    [Test]
    public async Task BreakpointInCodeThatRunsOnlyAtStartUpIsHit()
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        var log = new DapWireLog();
        var configuration = new DebugSessionConfiguration(
            [new DebugSourceBreakpoints(_sourcePath, [new DebugSourceBreakpoint(_startupLine)])],
            []);

        var launched = await IntegrationDebugAdapter
            .CreateSessionService(log)
            .LaunchAsync(CreateRequest(), configuration, timeout.Token);
        Assert.That(launched.IsSuccess, Is.True, () => launched.Error.Message);
        await using var session = launched.Value!;

        try
        {
            var stop = await session.WaitForStopAsync(timeout.Token);
            Assert.That(stop.IsSuccess, Is.True, () => stop.Error.Message);
            var stack = await session.GetStackTraceAsync(stop.Value!.ThreadId, timeout.Token);
            int? topFrameLine = stack.Value is { Count: > 0 } frames ? frames[0].Line : null;

            var entries = log.Snapshot();
            TestContext.Out.WriteLine(log.Format());
            var initialized = IndexOf(entries, DapWireDirection.FromAdapter, "initialized");
            var setBreakpoints = IndexOf(entries, DapWireDirection.ToAdapter, "setBreakpoints");
            var configurationDone = IndexOf(entries, DapWireDirection.ToAdapter, "configurationDone");

            Assert.Multiple(() =>
            {
                Assert.That(stop.Value.Reason, Is.EqualTo("breakpoint"));
                Assert.That(topFrameLine, Is.EqualTo(_startupLine), "Stopped on the start-up line.");
                Assert.That(initialized, Is.LessThan(setBreakpoints), "Breakpoints are sent after 'initialized'.");
                Assert.That(setBreakpoints, Is.LessThan(configurationDone), "... and before 'configurationDone'.");
            });
        }
        finally
        {
            await session.StopAsync(timeout.Token);
        }
    }

    [Test]
    public async Task AllExceptionsFilterCatchesTheVeryFirstException()
    {
        // Attaching missed exception #1 (filters arrived too late); launching must not.
        using var timeout = new CancellationTokenSource(TestTimeout);
        var log = new DapWireLog();
        var launched = await IntegrationDebugAdapter
            .CreateSessionService(log)
            .LaunchAsync(CreateRequest(), new DebugSessionConfiguration([], AllExceptions), timeout.Token);
        Assert.That(launched.IsSuccess, Is.True, () => launched.Error.Message);
        await using var session = launched.Value!;

        try
        {
            var stop = await session.WaitForStopAsync(timeout.Token);
            Assert.That(stop.IsSuccess, Is.True, () => stop.Error.Message);
            var info = await session.GetExceptionInfoAsync(stop.Value!.ThreadId, timeout.Token);
            TestContext.Out.WriteLine($"First stop: {stop.Value.Reason}, {info.Value?.DisplayMessage}");

            Assert.Multiple(() =>
            {
                Assert.That(stop.Value.Reason, Is.EqualTo("exception"));
                Assert.That(info.Value?.DisplayMessage, Is.EqualTo("Toren test exception #1"));
            });
        }
        finally
        {
            await session.StopAsync(timeout.Token);
        }
    }

    [Test]
    public async Task ProgramOutputAndProcessIdAreReported()
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        var launched = await IntegrationDebugAdapter
            .CreateSessionService(new DapWireLog())
            .LaunchAsync(CreateRequest(), DebugSessionConfiguration.Empty, timeout.Token);
        Assert.That(launched.IsSuccess, Is.True, () => launched.Error.Message);
        await using var session = launched.Value!;

        try
        {
            // Subscribing after the launch still sees the first lines (kept for the first listener).
            var output = new List<string>();
            int? readyProcessId = null;
            await foreach (var sessionEvent in session.ReadEventsAsync(timeout.Token))
            {
                if (sessionEvent is not DebugOutputEvent { Output: var text })
                {
                    continue;
                }

                output.Add(text);
                var ready = string.Concat(output)
                    .Split('\n')
                    .FirstOrDefault(static line => line.StartsWith("READY ", StringComparison.Ordinal));
                if (ready is not null)
                {
                    readyProcessId = int.Parse(ready["READY ".Length..].Trim(), CultureInfo.InvariantCulture);
                    break;
                }
            }

            TestContext.Out.WriteLine($"Program output: {string.Concat(output).Trim()}");
            TestContext.Out.WriteLine($"Process id: session={session.ProcessId}, program says={readyProcessId}");
            Assert.Multiple(() =>
            {
                Assert.That(string.Concat(output), Does.Contain("STARTING"));
                Assert.That(readyProcessId, Is.Not.Null, "The program's READY line must arrive as output.");
                Assert.That(session.ProcessId, Is.EqualTo(readyProcessId), "The session knows the launched process id.");
            });
        }
        finally
        {
            await session.StopAsync(timeout.Token);
        }
    }

    [Test]
    public async Task LaunchProfileArgumentsEnvironmentAndWorkingDirectoryReachTheProgram()
    {
        // The whole per-project path: launchSettings.json profile -> MSBuild TargetPath -> launch plan
        // -> netcoredbg launch. This is what Start Debugging in the app does after building.
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await DebuggeeBuild.EnsureBuiltInPlaceAsync(timeout.Token);
        var projectPath = RepositoryPaths.DebuggeeProject;

        var profiles = await new FileDotNetLaunchProfileProvider().GetProfilesAsync(projectPath, timeout.Token);
        Assert.That(profiles.IsSuccess, Is.True, () => profiles.Error.Message);
        var profile = profiles.Value!.Single(static candidate => candidate.Name == "Toren debug");
        var target = await new MsBuildDotNetLaunchTargetResolver(new SystemProcessRunner())
            .ResolveAsync(projectPath, "Debug", targetFramework: null, timeout.Token);
        Assert.That(target.IsSuccess, Is.True, () => target.Error.Message);
        var plan = DotNetLaunchPlanner.Create(target.Value!, profile, DotNetHost.Path);
        TestContext.Out.WriteLine($"TargetPath: {target.Value!.AssemblyPath} (exists: {File.Exists(target.Value.AssemblyPath)})");
        TestContext.Out.WriteLine($"Plan: {plan.Program} {string.Join(' ', plan.Arguments)}  (cwd {plan.WorkingDirectory})");

        var launched = await IntegrationDebugAdapter
            .CreateSessionService(new DapWireLog())
            .LaunchAsync(
                new DebugLaunchRequest(plan.Program, plan.Arguments, plan.WorkingDirectory, plan.EnvironmentVariables),
                DebugSessionConfiguration.Empty,
                timeout.Token);
        Assert.That(launched.IsSuccess, Is.True, () => launched.Error.Message);
        await using var session = launched.Value!;

        try
        {
            var output = await ReadOutputUntilAsync(session, "READY ", timeout.Token);
            TestContext.Out.WriteLine($"Program output:{Environment.NewLine}{output.Trim()}");
            var projectDirectory = Path.GetDirectoryName(projectPath)!;

            Assert.Multiple(() =>
            {
                Assert.That(output, Does.Contain("ARGS --greeting Hello world"), "commandLineArgs, split like dotnet run.");
                Assert.That(output, Does.Contain("PROFILE debug"), "environmentVariables from the profile.");
                Assert.That(output, Does.Contain($"CWD {projectDirectory}"), "Runs in the project directory.");
            });
        }
        finally
        {
            await session.StopAsync(timeout.Token);
        }
    }

    private static async Task<string> ReadOutputUntilAsync(
        Toren.Debugging.Contracts.IDebugSession session,
        string marker,
        CancellationToken cancellationToken)
    {
        var output = new System.Text.StringBuilder();
        await foreach (var sessionEvent in session.ReadEventsAsync(cancellationToken))
        {
            if (sessionEvent is DebugOutputEvent { Output: var text })
            {
                output.Append(text);
                if (output.ToString().Contains(marker, StringComparison.Ordinal))
                {
                    break;
                }
            }
        }

        return output.ToString();
    }

    private DebugLaunchRequest CreateRequest() =>
        new(
            DotNetHost.Path,
            [_debuggeeAssembly],
            Path.GetDirectoryName(_debuggeeAssembly),
            new Dictionary<string, string>(StringComparer.Ordinal));

    private static int IndexOf(IReadOnlyList<DapWireEntry> entries, DapWireDirection direction, string name)
    {
        for (var index = 0; index < entries.Count; index++)
        {
            if (entries[index].Direction == direction && entries[index].Name == name)
            {
                return index;
            }
        }

        return int.MaxValue;
    }
}
