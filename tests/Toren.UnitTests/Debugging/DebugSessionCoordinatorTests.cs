using System.Threading.Channels;
using NUnit.Framework;
using Toren.App.Debugging.Services;
using Toren.Core.Results;
using Toren.Debugging.Contracts;
using Toren.Debugging.Models;

namespace Toren.UnitTests.Debugging;

[TestFixture]
public sealed class DebugSessionCoordinatorTests
{
    private static readonly string[] ExpectedControlCommands =
        ["continue", "pause", "next", "stepIn", "stepOut"];

    [Test]
    public async Task StopAndControlCommandsFlowThroughCoordinator()
    {
        var session = new RecordingSession(2468);
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));

        var attached = await coordinator.AttachAsync(2468);
        var stopped = await coordinator.WaitForStopAsync();
        var breakpoints = await coordinator.SetBreakpointsAsync(
            "/workspace/Program.cs",
            [new DebugSourceBreakpoint(12, "count > 3")]);
        var continued = await coordinator.ContinueAsync(7);
        var paused = await coordinator.PauseAsync(7);
        var stepOver = await coordinator.StepOverAsync(7);
        var stepInto = await coordinator.StepIntoAsync(7);
        var stepOut = await coordinator.StepOutAsync(7);

        Assert.Multiple(() =>
        {
            Assert.That(attached.IsSuccess, Is.True);
            Assert.That(stopped.IsSuccess, Is.True);
            Assert.That(stopped.Value!.ThreadId, Is.EqualTo(7));
            Assert.That(breakpoints.IsSuccess, Is.True);
            Assert.That(continued.IsSuccess, Is.True);
            Assert.That(paused.IsSuccess, Is.True);
            Assert.That(stepOver.IsSuccess, Is.True);
            Assert.That(stepInto.IsSuccess, Is.True);
            Assert.That(stepOut.IsSuccess, Is.True);
            Assert.That(session.SourcePath, Is.EqualTo("/workspace/Program.cs"));
            Assert.That(session.LastThreadId, Is.EqualTo(7));
            Assert.That(session.ControlCommands, Is.EqualTo(ExpectedControlCommands));
            Assert.That(coordinator.StoppedThreadId, Is.Null);
        });
    }

    [Test]
    public async Task RunToCursorRestartAndStopUpdateCoordinatorState()
    {
        var session = new RecordingSession(2468);
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        await coordinator.AttachAsync(2468);
        await coordinator.WaitForStopAsync();

        var runToCursor = await coordinator.RunToCursorAsync(
            7,
            "/workspace/Program.cs",
            20,
            4);
        var restarted = await coordinator.RestartAsync();
        var stopped = await coordinator.StopAsync();

        Assert.Multiple(() =>
        {
            Assert.That(runToCursor.IsSuccess, Is.True);
            Assert.That(restarted.IsSuccess, Is.True);
            Assert.That(stopped.IsSuccess, Is.True);
            Assert.That(session.RunToCursorCount, Is.EqualTo(1));
            Assert.That(session.RestartCount, Is.EqualTo(1));
            Assert.That(session.StopCount, Is.EqualTo(1));
            Assert.That(session.DisposeCount, Is.EqualTo(1));
            Assert.That(coordinator.IsAttached, Is.False);
            Assert.That(coordinator.StoppedThreadId, Is.Null);
        });
    }

    [Test]
    public async Task WaitingForStopTracksStoppedThreadUntilExecutionResumes()
    {
        var session = new RecordingSession(1357);
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        await coordinator.AttachAsync(1357);

        var stopped = await coordinator.WaitForStopAsync();

        Assert.Multiple(() =>
        {
            Assert.That(stopped.IsSuccess, Is.True);
            Assert.That(coordinator.StoppedThreadId, Is.EqualTo(7));
        });

        await coordinator.StepOverAsync(7);
        Assert.That(coordinator.StoppedThreadId, Is.Null);
    }

    [Test]
    public async Task CommandsWithoutAttachedSessionReturnRecoverableFailure()
    {
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(new RecordingSession(1)));

        var result = await coordinator.ContinueAsync(1);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsFailure, Is.True);
            Assert.That(result.Error.Code, Is.EqualTo("debug.session.not-active"));
        });
    }

    [Test]
    public async Task StoppedAndContinuedEventsUpdateStateWithoutWaiting()
    {
        var session = new RecordingSession(2468);
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var stopped = new TaskCompletionSource<DebugStopInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.Stopped += (_, stop) => stopped.TrySetResult(stop);
        await coordinator.AttachAsync(2468);

        session.Events.Writer.TryWrite(new DebugStoppedEvent(7, "breakpoint", null, AllThreadsStopped: true, []));
        var stop = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Multiple(() =>
        {
            Assert.That(stop, Is.EqualTo(new DebugStopInfo(7, "breakpoint")));
            Assert.That(coordinator.StoppedThreadId, Is.EqualTo(7));
        });

        session.Events.Writer.TryWrite(new DebugContinuedEvent(7, AllThreadsContinued: true));
        await WaitUntilAsync(() => coordinator.StoppedThreadId is null);
    }

    [Test]
    public async Task StopReportedWhileAStepIsInFlightIsNotLost()
    {
        // Race: a fast step can report the next stop before the step response is processed.
        var session = new RecordingSession(2468);
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        await coordinator.AttachAsync(2468);
        await coordinator.WaitForStopAsync();
        session.WhileCommandIsInFlight = async () =>
        {
            session.Events.Writer.TryWrite(new DebugStoppedEvent(7, "step", null, AllThreadsStopped: true, []));
            await WaitUntilAsync(() => coordinator.StoppedThreadId == 7);
        };

        var stepped = await coordinator.StepOverAsync(7);

        Assert.Multiple(() =>
        {
            Assert.That(stepped.IsSuccess, Is.True);
            Assert.That(coordinator.StoppedThreadId, Is.EqualTo(7), "The newer stop must survive the step response.");
        });
    }

    [Test]
    public async Task RejectedResumeKeepsTheDebuggeePaused()
    {
        var session = new RecordingSession(2468);
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        await coordinator.AttachAsync(2468);
        await coordinator.WaitForStopAsync();
        session.FailControlCommands = true;

        var continued = await coordinator.ContinueAsync(7);

        Assert.Multiple(() =>
        {
            Assert.That(continued.IsFailure, Is.True);
            Assert.That(coordinator.StoppedThreadId, Is.EqualTo(7));
        });
    }

    [Test]
    public async Task OutputEventsAreForwardedExceptTelemetry()
    {
        var session = new RecordingSession(2468);
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var received = new TaskCompletionSource<DebugOutputEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.OutputReceived += (_, output) => received.TrySetResult(output);
        await coordinator.AttachAsync(2468);

        session.Events.Writer.TryWrite(new DebugOutputEvent("telemetry", "ignored"));
        session.Events.Writer.TryWrite(new DebugOutputEvent("console", "Loaded 'App.dll'"));
        var output = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(output, Is.EqualTo(new DebugOutputEvent("console", "Loaded 'App.dll'")));
    }

    [Test]
    public async Task TerminatedEventEndsTheSession()
    {
        var session = new RecordingSession(2468);
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        await coordinator.AttachAsync(2468);

        session.Events.Writer.TryWrite(new DebugTerminatedEvent());
        await WaitUntilAsync(() => !coordinator.IsAttached);

        Assert.That(session.DisposeCount, Is.EqualTo(1));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed class StubSessionService(IDebugSession session) : IDebugSessionService
    {
        public Task<Result<IDebugSession>> AttachAsync(
            int processId,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result.Success(session));
        }
    }

    private sealed class RecordingSession(int processId) : IDebugSession
    {
        public int ProcessId { get; } = processId;

        public string? SourcePath { get; private set; }

        public int LastThreadId { get; private set; }

        public int RunToCursorCount { get; private set; }

        public int RestartCount { get; private set; }

        public int StopCount { get; private set; }

        public int DisposeCount { get; private set; }

        public List<string> ControlCommands { get; } = [];

        /// <summary>Events the test pushes as if they came from the adapter.</summary>
        public Channel<DebugSessionEvent> Events { get; } = Channel.CreateUnbounded<DebugSessionEvent>();

        public bool FailControlCommands { get; set; }

        /// <summary>Runs while a control command is "in flight", before its response is returned.</summary>
        public Func<Task>? WhileCommandIsInFlight { get; set; }

        public IAsyncEnumerable<DebugSessionEvent> ReadEventsAsync(CancellationToken cancellationToken = default) =>
            Events.Reader.ReadAllAsync(cancellationToken);

        public Task<Result<DebugStopInfo>> WaitForStopAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result.Success(new DebugStopInfo(7, "breakpoint")));
        }

        public Task<Result<IReadOnlyList<DebugBreakpoint>>> SetBreakpointsAsync(
            string sourcePath,
            IReadOnlyList<DebugSourceBreakpoint> breakpoints,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SourcePath = sourcePath;
            return Task.FromResult(Result.Success<IReadOnlyList<DebugBreakpoint>>(
                breakpoints.Select(static breakpoint => new DebugBreakpoint(1, true, breakpoint.Line)).ToArray()));
        }

        public Task<Result<IReadOnlyList<DebugStackFrame>>> GetStackTraceAsync(
            int threadId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result.Success<IReadOnlyList<DebugStackFrame>>([]));
        }

        public Task<Result<IReadOnlyList<DebugScope>>> GetScopesAsync(
            int frameId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result.Success<IReadOnlyList<DebugScope>>([]));
        }

        public Task<Result<IReadOnlyList<DebugVariable>>> GetVariablesAsync(
            int variablesReference,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result.Success<IReadOnlyList<DebugVariable>>([]));
        }

        public Task<Result<DebugEvaluationResult>> EvaluateAsync(
            string expression,
            int? frameId = null,
            DebugEvaluationContext context = DebugEvaluationContext.Watch,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result.Success(new DebugEvaluationResult(string.Empty, null, 0)));
        }

        public Task<Result<bool>> ContinueAsync(int threadId, CancellationToken cancellationToken = default) =>
            RecordAsync("continue", threadId, cancellationToken);

        public Task<Result<bool>> PauseAsync(int threadId, CancellationToken cancellationToken = default) =>
            RecordAsync("pause", threadId, cancellationToken);

        public Task<Result<bool>> StepOverAsync(int threadId, CancellationToken cancellationToken = default) =>
            RecordAsync("next", threadId, cancellationToken);

        public Task<Result<bool>> StepIntoAsync(int threadId, CancellationToken cancellationToken = default) =>
            RecordAsync("stepIn", threadId, cancellationToken);

        public Task<Result<bool>> StepOutAsync(int threadId, CancellationToken cancellationToken = default) =>
            RecordAsync("stepOut", threadId, cancellationToken);

        public Task<Result<bool>> RunToCursorAsync(
            int threadId,
            string sourcePath,
            int line,
            int? column = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RunToCursorCount++;
            return Task.FromResult(Result.Success(true));
        }

        public Task<Result<bool>> RestartAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RestartCount++;
            return Task.FromResult(Result.Success(true));
        }

        public Task<Result<bool>> StopAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StopCount++;
            return Task.FromResult(Result.Success(true));
        }

        public Task<Result<bool>> DisconnectAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result.Success(true));
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return ValueTask.CompletedTask;
        }

        private async Task<Result<bool>> RecordAsync(
            string command,
            int threadId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastThreadId = threadId;
            ControlCommands.Add(command);
            if (WhileCommandIsInFlight is { } inFlight)
            {
                await inFlight();
            }

            return FailControlCommands
                ? Result.Failure<bool>(OperationError.Create("debug.test.rejected", "Rejected by test."))
                : Result.Success(true);
        }
    }
}
