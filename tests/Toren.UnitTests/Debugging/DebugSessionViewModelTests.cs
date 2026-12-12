using NUnit.Framework;
using Toren.App.Debugging.Services;
using Toren.App.Debugging.ViewModels;
using Toren.Core.Results;
using Toren.Debugging.Contracts;
using Toren.Debugging.Models;

namespace Toren.UnitTests.Debugging;

[TestFixture]
public sealed class DebugSessionViewModelTests
{
    private static readonly string[] PersonMembers = ["Name", "Address"];

    [Test]
    public async Task StopRefreshPopulatesStackLocalsAndWatches()
    {
        var session = new StubSession();
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var viewModel = new DebugSessionViewModel(coordinator)
        {
            WatchExpression = "count + 1",
        };
        await coordinator.AttachAsync(session.ProcessId);
        await viewModel.AddWatchAsync();

        var stopped = await viewModel.WaitForStopAndRefreshAsync();

        Assert.Multiple(() =>
        {
            Assert.That(stopped.IsSuccess, Is.True);
            Assert.That(viewModel.IsStopped, Is.True);
            Assert.That(viewModel.StackFrames, Has.Count.EqualTo(1));
            Assert.That(viewModel.SelectedFrame?.Id, Is.EqualTo(101));
            Assert.That(viewModel.Locals, Has.Count.EqualTo(1));
            Assert.That(viewModel.Locals[0].Name, Is.EqualTo("count"));
            Assert.That(viewModel.Locals[0].Value, Is.EqualTo("5"));
            Assert.That(viewModel.Watches, Has.Count.EqualTo(1));
            Assert.That(viewModel.Watches[0].Value, Is.EqualTo("6"));
            Assert.That(viewModel.CanContinue, Is.True);
        });
    }

    [Test]
    public async Task BreakpointConditionIsForwardedAndResolved()
    {
        var session = new StubSession();
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var viewModel = new DebugSessionViewModel(coordinator);
        await coordinator.AttachAsync(session.ProcessId);

        await viewModel.AddBreakpointAsync("/workspace/Program.cs", 12, "count > 3");

        Assert.Multiple(() =>
        {
            Assert.That(session.RequestedBreakpoints, Has.Count.EqualTo(1));
            Assert.That(session.RequestedBreakpoints[0].Line, Is.EqualTo(12));
            Assert.That(session.RequestedBreakpoints[0].Condition, Is.EqualTo("count > 3"));
            Assert.That(viewModel.Breakpoints, Has.Count.EqualTo(1));
            Assert.That(viewModel.Breakpoints[0].IsVerified, Is.True);
        });
    }

    [Test]
    public async Task ContinueClearsPausedPresentationState()
    {
        var session = new StubSession();
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var viewModel = new DebugSessionViewModel(coordinator);
        await coordinator.AttachAsync(session.ProcessId);
        await viewModel.WaitForStopAndRefreshAsync();

        await viewModel.ContinueAsync();

        Assert.Multiple(() =>
        {
            Assert.That(session.ContinueCount, Is.EqualTo(1));
            Assert.That(viewModel.StackFrames, Is.Empty);
            Assert.That(viewModel.Locals, Is.Empty);
            Assert.That(viewModel.IsStopped, Is.False);
        });
    }

    [Test]
    public async Task ConsoleEvaluationUsesSelectedFrame()
    {
        var session = new StubSession();
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var viewModel = new DebugSessionViewModel(coordinator);
        await coordinator.AttachAsync(session.ProcessId);
        await viewModel.WaitForStopAndRefreshAsync();
        viewModel.ConsoleExpression = "count * 2";

        await viewModel.EvaluateConsoleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(session.LastEvaluationFrameId, Is.EqualTo(101));
            Assert.That(session.LastEvaluationContext, Is.EqualTo(DebugEvaluationContext.Repl));
            Assert.That(viewModel.ConsoleLines, Has.Count.EqualTo(2));
            Assert.That(viewModel.ConsoleLines[1].Text, Is.EqualTo("6"));
        });
    }

    [Test]
    public async Task AdapterOutputIsShownInConsoleTrimmedAndStderrMarkedAsError()
    {
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(new StubSession()));
        var viewModel = new DebugSessionViewModel(coordinator);

        viewModel.AppendOutput(new DebugOutputEvent("console", "Loaded 'App.dll'\r\n"));
        viewModel.AppendOutput(new DebugOutputEvent("stdout", "\n"));
        viewModel.AppendOutput(new DebugOutputEvent("stderr", "boom\n"));

        Assert.Multiple(() =>
        {
            Assert.That(viewModel.ConsoleLines, Has.Count.EqualTo(2));
            Assert.That(viewModel.ConsoleLines[0], Is.EqualTo(new DebugConsoleLineViewModel("Loaded 'App.dll'")));
            Assert.That(viewModel.ConsoleLines[1], Is.EqualTo(new DebugConsoleLineViewModel("boom", IsError: true)));
            Assert.That(viewModel.HasConsoleLines, Is.True);
        });
    }

    [Test]
    public async Task HitCountIsForwardedAndInvalidHitCountIsRejected()
    {
        var session = new StubSession();
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var viewModel = new DebugSessionViewModel(coordinator);
        await coordinator.AttachAsync(session.ProcessId);

        var rejected = await viewModel.AddBreakpointAsync("/workspace/Program.cs", 12, hitCondition: "sometimes");
        var added = await viewModel.AddBreakpointAsync("/workspace/Program.cs", 12, hitCondition: ">= 3");

        Assert.Multiple(() =>
        {
            Assert.That(rejected, Is.False);
            Assert.That(added, Is.True);
            Assert.That(session.RequestedBreakpoints, Has.Count.EqualTo(1));
            Assert.That(session.RequestedBreakpoints[0].HitCondition, Is.EqualTo(">= 3"));
            Assert.That(viewModel.Breakpoints[0].HitConditionText, Is.EqualTo("Hit count: >= 3"));
        });
    }

    [Test]
    public async Task StopListsAllThreadsAndSelectingAnotherThreadShowsItsStack()
    {
        var session = new StubSession();
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var viewModel = new DebugSessionViewModel(coordinator);
        await coordinator.AttachAsync(session.ProcessId);
        await viewModel.WaitForStopAndRefreshAsync();

        Assert.Multiple(() =>
        {
            Assert.That(viewModel.Threads, Has.Count.EqualTo(2));
            Assert.That(viewModel.Threads[0].Name, Is.EqualTo("Main Thread"));
            Assert.That(viewModel.Threads[1].Name, Is.EqualTo("Toren worker"));
            Assert.That(viewModel.Threads[0].IsStoppedThread, Is.True);
            Assert.That(viewModel.Threads[0].IsCurrent, Is.True);
            Assert.That(viewModel.Threads[1].IsCurrent, Is.False);
            Assert.That(viewModel.StackFrames[0].Name, Is.EqualTo("Program.Main()"));
        });

        await viewModel.SelectThreadAsync(viewModel.Threads[1]);
        Assert.Multiple(() =>
        {
            Assert.That(viewModel.StackFrames.Single().Name, Is.EqualTo("Worker.Run()"));
            Assert.That(viewModel.SelectedFrame?.Id, Is.EqualTo(201));
            Assert.That(viewModel.Threads[0].IsCurrent, Is.False);
            Assert.That(viewModel.Threads[1].IsCurrent, Is.True);
        });

        await viewModel.ContinueAsync();
        Assert.Multiple(() =>
        {
            Assert.That(session.LastContinueThreadId, Is.EqualTo(9), "Continue acts on the selected thread.");
            Assert.That(viewModel.Threads, Is.Empty, "Threads are only listed while paused.");
        });
    }

    [Test]
    public async Task ObjectLocalsExpandIntoNestedMembersOnlyWhenOpened()
    {
        var session = new StubSession();
        session.ExtraLocals.Add(new DebugVariable("person", "{Person}", "Person", 300));
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var viewModel = new DebugSessionViewModel(coordinator);
        await coordinator.AttachAsync(session.ProcessId);
        await viewModel.WaitForStopAndRefreshAsync();

        var count = viewModel.Locals[0];
        var person = viewModel.Locals[1];
        Assert.Multiple(() =>
        {
            Assert.That(count.HasChildren, Is.False);
            Assert.That(person.HasChildren, Is.True);
            Assert.That(person.Children.Single().IsMessage, Is.True, "Only a Loading placeholder before expanding.");
        });

        await person.LoadChildrenAsync();
        var address = person.Children[1];
        await address.LoadChildrenAsync();

        Assert.Multiple(() =>
        {
            Assert.That(person.Children.Select(static child => child.Name), Is.EqualTo(PersonMembers));
            Assert.That(person.Children[0].Value, Is.EqualTo("\"Ana\""));
            Assert.That(address.Children.Single().Name, Is.EqualTo("City"));
            Assert.That(address.Children.Single().Value, Is.EqualTo("\"Sarajevo\""));
        });
    }

    [Test]
    public async Task LargeCollectionsAreSplitIntoPagesThatLoadOnDemand()
    {
        var session = new StubSession();
        session.ExtraLocals.Add(new DebugVariable("items", "Count = 250", "List<int>", 500, IndexedVariables: 250));
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var viewModel = new DebugSessionViewModel(coordinator);
        await coordinator.AttachAsync(session.ProcessId);
        await viewModel.WaitForStopAndRefreshAsync();
        var items = viewModel.Locals[1];

        await items.LoadChildrenAsync();
        var lastRange = items.Children[2];
        await lastRange.LoadChildrenAsync();

        Assert.Multiple(() =>
        {
            Assert.That(items.Children, Has.Count.EqualTo(3));
            Assert.That(items.Children[0].Name, Is.EqualTo("[0..99]"));
            Assert.That(items.Children[1].Name, Is.EqualTo("[100..199]"));
            Assert.That(lastRange.Name, Is.EqualTo("[200..249]"));
            Assert.That(session.LastPage, Is.EqualTo(new DebugVariablePage(200, 50)));
            Assert.That(lastRange.Children, Has.Count.EqualTo(50));
            Assert.That(lastRange.Children[0].Name, Is.EqualTo("[200]"));
        });
    }

    [Test]
    public async Task ArraysReportedAsNamedChildrenArePagedByName()
    {
        // netcoredbg reports array elements as named children, e.g. int[150] -> namedVariables = 150.
        var session = new StubSession();
        session.ExtraLocals.Add(new DebugVariable("_items", "{int[150]}", "int[]", 600, NamedVariables: 150));
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var viewModel = new DebugSessionViewModel(coordinator);
        await coordinator.AttachAsync(session.ProcessId);
        await viewModel.WaitForStopAndRefreshAsync();
        var array = viewModel.Locals[1];

        await array.LoadChildrenAsync();
        await array.Children[1].LoadChildrenAsync();

        Assert.Multiple(() =>
        {
            Assert.That(array.Children, Has.Count.EqualTo(2));
            Assert.That(array.Children[1].Name, Is.EqualTo("[100..149]"));
            Assert.That(session.LastPage, Is.EqualTo(new DebugVariablePage(100, 50, DebugVariableFilter.Named)));
            Assert.That(array.Children[1].Children[0].Name, Is.EqualTo("[100]"));
        });
    }

    [Test]
    public async Task ObjectWatchCanBeExpandedAndForgetsChildrenWhenExecutionResumes()
    {
        var session = new StubSession();
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var viewModel = new DebugSessionViewModel(coordinator) { WatchExpression = "person" };
        await coordinator.AttachAsync(session.ProcessId);
        await viewModel.AddWatchAsync();
        await viewModel.WaitForStopAndRefreshAsync();
        var watch = viewModel.Watches.Single();

        await watch.LoadChildrenAsync();
        Assert.Multiple(() =>
        {
            Assert.That(watch.Value, Is.EqualTo("{Person}"));
            Assert.That(watch.HasChildren, Is.True);
            Assert.That(watch.Children.Select(static child => child.Name), Is.EqualTo(PersonMembers));
        });

        await viewModel.ContinueAsync();
        Assert.Multiple(() =>
        {
            Assert.That(watch.HasChildren, Is.False);
            Assert.That(watch.Children, Is.Empty);
        });
    }

    [Test]
    public async Task ExceptionFiltersFollowTheAdapterAndKeepTheUsersChoiceAcrossSessions()
    {
        var session = new StubSession();
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var viewModel = new DebugSessionViewModel(coordinator);
        await coordinator.AttachAsync(session.ProcessId);

        await viewModel.ApplyExceptionFiltersAsync();
        var all = viewModel.ExceptionFilters.Single(static item => item.Filter == "all");
        all.IsEnabled = true;
        await WaitUntilAsync(() => session.SentExceptionFilters.Count == 2);

        Assert.Multiple(() =>
        {
            Assert.That(all.Label, Is.EqualTo("All exceptions, when thrown"));
            Assert.That(session.SentExceptionFilters[0], Is.EqualTo(UserUnhandledOnly), "Adapter default is sent first.");
            Assert.That(session.SentExceptionFilters[1], Is.EqualTo(AllFilters), "Ticking a box sends it at once.");
        });

        // A new session (e.g. the next Debug Test) keeps the user's choice instead of the default.
        await coordinator.DisconnectAsync();
        viewModel.ResetSession();
        await coordinator.AttachAsync(session.ProcessId);
        await viewModel.ApplyExceptionFiltersAsync();

        Assert.That(session.SentExceptionFilters[^1], Is.EqualTo(AllFilters));
    }

    [Test]
    public async Task StopOnExceptionShowsItsTypeAndMessageUntilExecutionResumes()
    {
        var session = new StubSession();
        await using var coordinator = new DebugSessionCoordinator(new StubSessionService(session));
        var viewModel = new DebugSessionViewModel(coordinator);
        await coordinator.AttachAsync(session.ProcessId);
        await coordinator.WaitForStopAsync();

        await viewModel.RefreshStoppedStateAsync(7, "exception");
        Assert.Multiple(() =>
        {
            Assert.That(viewModel.HasException, Is.True);
            Assert.That(viewModel.ExceptionTypeText, Is.EqualTo("Exception: System.InvalidOperationException"));
            Assert.That(viewModel.ExceptionMessageText, Is.EqualTo("Boom happened"));
            Assert.That(viewModel.StatusText, Is.EqualTo("Paused on exception: System.InvalidOperationException"));
        });

        await viewModel.ContinueAsync();
        Assert.That(viewModel.HasException, Is.False);
    }

    private static readonly string[] UserUnhandledOnly = ["user-unhandled"];
    private static readonly string[] AllFilters = ["all", "user-unhandled"];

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

    private sealed class StubSession : IDebugSession
    {
        public int ProcessId => 4242;

        public int ContinueCount { get; private set; }

        public int? LastEvaluationFrameId { get; private set; }

        public DebugEvaluationContext LastEvaluationContext { get; private set; }

        public List<DebugSourceBreakpoint> RequestedBreakpoints { get; } = [];

        public int? LastContinueThreadId { get; private set; }

        public DebugCapabilities Capabilities { get; } = new(
            SupportsConditionalBreakpoints: true,
            SupportsHitConditionalBreakpoints: false,
            SupportsLogPoints: false,
            SupportsExceptionInfoRequest: true,
            SupportsRestartRequest: false,
            SupportsGotoTargetsRequest: false,
            SupportsTerminateRequest: true,
            ExceptionFilters:
            [
                new DebugExceptionFilter("all", "all", IsDefault: false),
                new DebugExceptionFilter("user-unhandled", "user-unhandled", IsDefault: true),
            ]);

        /// <summary>Every list of exception filters sent, in order.</summary>
        public List<string[]> SentExceptionFilters { get; } = [];

        public Task<Result<bool>> SetExceptionBreakpointsAsync(
            IReadOnlyList<string> filters,
            CancellationToken cancellationToken = default)
        {
            SentExceptionFilters.Add([.. filters]);
            return Task.FromResult(Result.Success(true));
        }

        public Task<Result<DebugExceptionInfo>> GetExceptionInfoAsync(
            int threadId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(new DebugExceptionInfo(
                "System.InvalidOperationException",
                "Exception thrown",
                "always",
                "System.InvalidOperationException",
                "Boom happened",
                null)));

        public Task<Result<IReadOnlyList<DebugThread>>> GetThreadsAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result.Success<IReadOnlyList<DebugThread>>(
                [new DebugThread(7, "Main Thread"), new DebugThread(9, "Toren worker")]));
        }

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
            RequestedBreakpoints.Clear();
            RequestedBreakpoints.AddRange(breakpoints);
            return Task.FromResult(Result.Success<IReadOnlyList<DebugBreakpoint>>(
                breakpoints
                    .Select(static breakpoint => new DebugBreakpoint(
                        1,
                        true,
                        breakpoint.Line))
                    .ToArray()));
        }

        public Task<Result<IReadOnlyList<DebugStackFrame>>> GetStackTraceAsync(
            int threadId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result.Success<IReadOnlyList<DebugStackFrame>>(
                threadId == 9
                    ? [new DebugStackFrame(201, "Worker.Run()", "/workspace/Worker.cs", 30, 9)]
                    : [new DebugStackFrame(101, "Program.Main()", "/workspace/Program.cs", 12, 5)]));
        }

        public Task<Result<IReadOnlyList<DebugScope>>> GetScopesAsync(
            int frameId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result.Success<IReadOnlyList<DebugScope>>(
                [new DebugScope("Locals", 200, false)]));
        }

        /// <summary>Extra locals returned for the "Locals" scope, after "count".</summary>
        public List<DebugVariable> ExtraLocals { get; } = [];

        public DebugVariablePage? LastPage { get; private set; }

        public Task<Result<IReadOnlyList<DebugVariable>>> GetVariablesAsync(
            int variablesReference,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<DebugVariable> variables = variablesReference switch
            {
                // person -> { Name, Address -> { City } }
                300 => [new DebugVariable("Name", "\"Ana\"", "string", 0), new DebugVariable("Address", "{Address}", "Address", 400)],
                400 => [new DebugVariable("City", "\"Sarajevo\"", "string", 0)],
                _ => [new DebugVariable("count", "5", "int", 0), .. ExtraLocals],
            };
            return Task.FromResult(Result.Success(variables));
        }

        public Task<Result<IReadOnlyList<DebugVariable>>> GetVariablesAsync(
            int variablesReference,
            DebugVariablePage? page,
            CancellationToken cancellationToken = default)
        {
            if (page is null)
            {
                return GetVariablesAsync(variablesReference, cancellationToken);
            }

            LastPage = page;
            return Task.FromResult(Result.Success<IReadOnlyList<DebugVariable>>(
                Enumerable.Range(page.Start, page.Count)
                    .Select(static index => new DebugVariable($"[{index}]", $"{index}", "int", 0))
                    .ToArray()));
        }

        public Task<Result<DebugEvaluationResult>> EvaluateAsync(
            string expression,
            int? frameId = null,
            DebugEvaluationContext context = DebugEvaluationContext.Watch,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastEvaluationFrameId = frameId;
            LastEvaluationContext = context;
            return Task.FromResult(Result.Success(expression == "person"
                ? new DebugEvaluationResult("{Person}", "Person", 300)
                : new DebugEvaluationResult("6", "int", 0)));
        }

        public Task<Result<bool>> ContinueAsync(int threadId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ContinueCount++;
            LastContinueThreadId = threadId;
            return Task.FromResult(Result.Success(true));
        }

        public Task<Result<bool>> PauseAsync(int threadId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(true));

        public Task<Result<bool>> StepOverAsync(int threadId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(true));

        public Task<Result<bool>> StepIntoAsync(int threadId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(true));

        public Task<Result<bool>> StepOutAsync(int threadId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(true));

        public Task<Result<bool>> RunToCursorAsync(
            int threadId,
            string sourcePath,
            int line,
            int? column = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(true));

        public Task<Result<bool>> RestartAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(true));

        public Task<Result<bool>> StopAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(true));

        public Task<Result<bool>> DisconnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(true));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
