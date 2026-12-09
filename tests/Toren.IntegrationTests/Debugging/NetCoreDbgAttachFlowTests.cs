using System.Globalization;
using System.Text.Json;
using NUnit.Framework;
using Toren.Debugging.Contracts;
using Toren.Debugging.Models;
using Toren.IntegrationTests.Debugging.Infrastructure;

namespace Toren.IntegrationTests.Debugging;

/// <summary>
/// Runs Toren's real DAP session code against a real netcoredbg and a real .NET process.
/// The first test is a characterization test: it records what actually happens on the wire
/// today, so changes to the attach sequence are based on observed behavior, not assumptions.
/// </summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class NetCoreDbgAttachFlowTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(60);
    private static readonly string[] NetCoreDbgExceptionFilters = ["all", "user-unhandled"];
    private static readonly string[] AllExceptions = ["all"];
    private static readonly string[] UserUnhandledExceptions = ["user-unhandled"];

    private string _debuggeeAssembly = string.Empty;
    private string _sourcePath = string.Empty;
    private int _loopLine;
    private int _workerLine;
    private int _sharedLine;
    private int _throwLine;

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
        _loopLine = SourceMarkers.FindLine(_sourcePath, "loop");
        _workerLine = SourceMarkers.FindLine(_sourcePath, "worker");
        _sharedLine = SourceMarkers.FindLine(_sourcePath, "shared");
        _throwLine = SourceMarkers.FindLine(_sourcePath, "throw");
    }

    [Test]
    public async Task AttachRecordsTheConfigurationSequenceOnTheWire()
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        var log = new DapWireLog();
        await using var debuggee = await DebuggeeProcess.StartAsync(_debuggeeAssembly, timeout.Token);

        var attached = await IntegrationDebugAdapter
            .CreateSessionService(log)
            .AttachAsync(debuggee.ProcessId, cancellationToken: timeout.Token);
        Assert.That(attached.IsSuccess, Is.True, () => attached.Error.Message);
        await using var session = attached.Value!;

        // This is the order the app uses today: attach first, breakpoints afterwards.
        var breakpoints = await session.SetBreakpointsAsync(
            _sourcePath,
            [new DebugSourceBreakpoint(_loopLine)],
            timeout.Token);
        var disconnected = await session.DisconnectAsync(timeout.Token);

        var entries = log.Snapshot();
        TestContext.Out.WriteLine("DAP messages, in wire order:");
        TestContext.Out.WriteLine(log.Format());
        TestContext.Out.WriteLine(DescribeConfigurationSequence(entries));

        Assert.Multiple(() =>
        {
            Assert.That(breakpoints.IsSuccess, Is.True, () => breakpoints.Error.Message);
            Assert.That(disconnected.IsSuccess, Is.True, () => disconnected.Error.Message);
            Assert.That(entries[0].Name, Is.EqualTo("initialize"), "initialize must be the first request.");
            Assert.That(
                IndexOf(entries, DapWireDirection.ToAdapter, "configurationDone"),
                Is.LessThan(IndexOf(entries, DapWireDirection.ToAdapter, "setBreakpoints")),
                "Characterization of the current code: configurationDone is sent before any breakpoints. "
                + "If this fails, the attach sequence was changed; update this test on purpose.");
        });
    }

    [Test]
    public async Task AdapterReportsItsCapabilities()
    {
        // Characterization: lists what this netcoredbg version says it supports
        // (hit conditions, log points, exception filters, ...) before we build on it.
        using var timeout = new CancellationTokenSource(TestTimeout);
        var log = new DapWireLog();
        await using var debuggee = await DebuggeeProcess.StartAsync(_debuggeeAssembly, timeout.Token);
        var attached = await IntegrationDebugAdapter
            .CreateSessionService(log)
            .AttachAsync(debuggee.ProcessId, cancellationToken: timeout.Token);
        Assert.That(attached.IsSuccess, Is.True, () => attached.Error.Message);
        await using var session = attached.Value!;
        var capabilities = session.Capabilities;
        await session.DisconnectAsync(timeout.Token);

        var description = string.Join(
            Environment.NewLine,
            "Capabilities from the 'initialize' response:",
            DescribeCapabilities(log.LastBody(DapWireDirection.FromAdapter, "initialize")),
            "Capabilities from the 'capabilities' event:",
            DescribeCapabilities(log.LastBody(DapWireDirection.FromAdapter, "capabilities")));
        TestContext.Out.WriteLine(description);

        // What Toren itself understood. These document netcoredbg 3.x; if a newer version adds
        // hit conditions, the hit-count feature can switch from Toren's own counting to the adapter.
        Assert.Multiple(() =>
        {
            Assert.That(description, Does.Contain("supports"), "The adapter reported no capabilities at all.");
            Assert.That(capabilities.SupportsConditionalBreakpoints, Is.True);
            Assert.That(capabilities.SupportsHitConditionalBreakpoints, Is.False);
            Assert.That(capabilities.SupportsExceptionInfoRequest, Is.True);
            Assert.That(
                capabilities.ExceptionFilters.Select(static filter => filter.Filter),
                Is.EquivalentTo(NetCoreDbgExceptionFilters));
        });
    }

    [Test]
    public async Task BreakpointSetAfterAttachIsHitWithStackLocalsAndEvaluation()
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        var log = new DapWireLog();
        await using var debuggee = await DebuggeeProcess.StartAsync(_debuggeeAssembly, timeout.Token);
        var attached = await IntegrationDebugAdapter
            .CreateSessionService(log)
            .AttachAsync(debuggee.ProcessId, cancellationToken: timeout.Token);
        Assert.That(attached.IsSuccess, Is.True, () => attached.Error.Message);
        await using var session = attached.Value!;

        var breakpoints = await session.SetBreakpointsAsync(
            _sourcePath,
            [new DebugSourceBreakpoint(_loopLine)],
            timeout.Token);
        Assert.That(breakpoints.IsSuccess, Is.True, () => breakpoints.Error.Message);
        TestContext.Out.WriteLine($"Breakpoint verified by adapter: {breakpoints.Value![0].Verified}");

        var stop = await WaitForBreakpointStopAsync(session, timeout.Token);
        var stack = await session.GetStackTraceAsync(stop.ThreadId, timeout.Token);
        Assert.That(stack.IsSuccess, Is.True, () => DescribeFailure(stack.Error.Message, log, "stackTrace"));
        var topFrame = stack.Value![0];

        var variableNames = await GetLocalNamesAsync(session, topFrame.Id, timeout.Token);
        var counter = await EvaluateCounterAsync(session, topFrame.Id, timeout.Token);

        TestContext.Out.WriteLine(log.Format());
        // Needed for hit counting: does netcoredbg say which breakpoint was hit (hitBreakpointIds)?
        TestContext.Out.WriteLine("Raw 'stopped' event:");
        TestContext.Out.WriteLine(log.LastBody(DapWireDirection.FromAdapter, "stopped"));
        TestContext.Out.WriteLine("Raw 'setBreakpoints' response:");
        TestContext.Out.WriteLine(log.LastBody(DapWireDirection.FromAdapter, "setBreakpoints"));
        Assert.Multiple(() =>
        {
            Assert.That(Path.GetFileName(topFrame.SourcePath), Is.EqualTo("Program.cs"));
            Assert.That(topFrame.Line, Is.EqualTo(_loopLine));
            Assert.That(variableNames, Does.Contain("counter"));
            Assert.That(counter, Is.GreaterThan(0));
        });

        await ReleaseAsync(session, stop.ThreadId, timeout.Token);
    }

    [Test]
    public async Task EventStreamDeliversEveryAdapterEventAlongsideWaitForStop()
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        await using var debuggee = await DebuggeeProcess.StartAsync(_debuggeeAssembly, timeout.Token);
        var attached = await IntegrationDebugAdapter
            .CreateSessionService(new DapWireLog())
            .AttachAsync(debuggee.ProcessId, cancellationToken: timeout.Token);
        Assert.That(attached.IsSuccess, Is.True, () => attached.Error.Message);
        await using var session = attached.Value!;

        // Subscribe first, then use WaitForStopAsync as the app does today: both must see the stop.
        var events = new List<DebugSessionEvent>();
        var stream = session.ReadEventsAsync(timeout.Token);
        var listening = Task.Run(async () =>
        {
            await foreach (var sessionEvent in stream)
            {
                lock (events)
                {
                    events.Add(sessionEvent);
                }
            }
        });

        var breakpoints = await session.SetBreakpointsAsync(
            _sourcePath,
            [new DebugSourceBreakpoint(_loopLine)],
            timeout.Token);
        Assert.That(breakpoints.IsSuccess, Is.True, () => breakpoints.Error.Message);
        var stop = await WaitForBreakpointStopAsync(session, timeout.Token);
        await ReleaseAsync(session, stop.ThreadId, timeout.Token);

        // Disposing the session ends the event stream, which completes the listener.
        await session.DisposeAsync();
        await listening.WaitAsync(timeout.Token);

        TestContext.Out.WriteLine("Events received by the subscriber:");
        foreach (var sessionEvent in events)
        {
            TestContext.Out.WriteLine($"  {sessionEvent}");
        }

        var stopped = events.OfType<DebugStoppedEvent>().FirstOrDefault(static e => e.Reason == "breakpoint");
        Assert.Multiple(() =>
        {
            Assert.That(stopped, Is.Not.Null, "The subscriber did not receive the breakpoint stop.");
            Assert.That(stopped?.ThreadId, Is.EqualTo(stop.ThreadId));
            Assert.That(stopped?.AllThreadsStopped, Is.True);
            Assert.That(events.OfType<DebugTerminatedEvent>(), Is.Not.Empty, "Disconnect should end with 'terminated'.");
        });
    }

    [Test]
    public async Task ConditionalBreakpointStopsOnlyWhenTheConditionHolds()
    {
        const int Divisor = 7;
        using var timeout = new CancellationTokenSource(TestTimeout);
        var log = new DapWireLog();
        await using var debuggee = await DebuggeeProcess.StartAsync(_debuggeeAssembly, timeout.Token);
        var attached = await IntegrationDebugAdapter
            .CreateSessionService(log)
            .AttachAsync(debuggee.ProcessId, cancellationToken: timeout.Token);
        Assert.That(attached.IsSuccess, Is.True, () => attached.Error.Message);
        await using var session = attached.Value!;

        var breakpoints = await session.SetBreakpointsAsync(
            _sourcePath,
            [new DebugSourceBreakpoint(_loopLine, $"counter % {Divisor} == 0")],
            timeout.Token);
        Assert.That(breakpoints.IsSuccess, Is.True, () => breakpoints.Error.Message);

        var first = await StopAndReadCounterAsync(session, log, timeout.Token);
        Assert.That(
            (await session.ContinueAsync(first.ThreadId, timeout.Token)).IsSuccess,
            Is.True);
        var second = await StopAndReadCounterAsync(session, log, timeout.Token);

        Assert.Multiple(() =>
        {
            Assert.That(first.Counter % Divisor, Is.Zero);
            Assert.That(second.Counter - first.Counter, Is.EqualTo(Divisor));
        });

        await ReleaseAsync(session, second.ThreadId, timeout.Token);
    }

    [Test]
    public async Task HitCountBreakpointStopsOnlyOnEveryNthHit()
    {
        // netcoredbg has no hit conditions; Toren counts hits itself and resumes in between.
        const int Every = 4;
        using var timeout = new CancellationTokenSource(TestTimeout);
        var log = new DapWireLog();
        await using var debuggee = await DebuggeeProcess.StartAsync(_debuggeeAssembly, timeout.Token);
        var attached = await IntegrationDebugAdapter
            .CreateSessionService(log)
            .AttachAsync(debuggee.ProcessId, cancellationToken: timeout.Token);
        Assert.That(attached.IsSuccess, Is.True, () => attached.Error.Message);
        await using var session = attached.Value!;

        var breakpoints = await session.SetBreakpointsAsync(
            _sourcePath,
            [new DebugSourceBreakpoint(_loopLine, HitCondition: $"% {Every}")],
            timeout.Token);
        Assert.That(breakpoints.IsSuccess, Is.True, () => breakpoints.Error.Message);

        var first = await StopAndReadCounterAsync(session, log, timeout.Token);
        Assert.That((await session.ContinueAsync(first.ThreadId, timeout.Token)).IsSuccess, Is.True);
        var second = await StopAndReadCounterAsync(session, log, timeout.Token);

        Assert.That(
            second.Counter - first.Counter,
            Is.EqualTo(Every),
            "Each loop iteration is one hit, so two shown stops must be exactly 4 iterations apart.");

        await ReleaseAsync(session, second.ThreadId, timeout.Token);
    }

    [Test]
    public async Task EveryThreadIsListedAndItsStackCanBeRead()
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        await using var debuggee = await DebuggeeProcess.StartAsync(_debuggeeAssembly, timeout.Token);
        var attached = await IntegrationDebugAdapter
            .CreateSessionService(new DapWireLog())
            .AttachAsync(debuggee.ProcessId, cancellationToken: timeout.Token);
        Assert.That(attached.IsSuccess, Is.True, () => attached.Error.Message);
        await using var session = attached.Value!;

        var breakpoints = await session.SetBreakpointsAsync(
            _sourcePath,
            [new DebugSourceBreakpoint(_loopLine)],
            timeout.Token);
        Assert.That(breakpoints.IsSuccess, Is.True, () => breakpoints.Error.Message);
        var stop = await WaitForBreakpointStopAsync(session, timeout.Token);

        var threads = await session.GetThreadsAsync(timeout.Token);
        Assert.That(threads.IsSuccess, Is.True, () => threads.Error.Message);
        TestContext.Out.WriteLine("Threads reported by netcoredbg:");
        foreach (var thread in threads.Value!)
        {
            TestContext.Out.WriteLine($"  {thread.Id}: {thread.Name}");
        }

        var worker = threads.Value.FirstOrDefault(static thread => thread.Name == "Toren worker");
        Assert.That(worker, Is.Not.Null, "The named worker thread should be listed.");
        var workerStack = await session.GetStackTraceAsync(worker!.Id, timeout.Token);
        Assert.That(workerStack.IsSuccess, Is.True, () => workerStack.Error.Message);
        TestContext.Out.WriteLine("Worker thread stack:");
        foreach (var frame in workerStack.Value!)
        {
            TestContext.Out.WriteLine($"  {frame.Name}  {frame.SourcePath}:{frame.Line}");
        }

        Assert.Multiple(() =>
        {
            Assert.That(threads.Value.Select(static thread => thread.Id), Does.Contain(stop.ThreadId));
            Assert.That(worker.Id, Is.Not.EqualTo(stop.ThreadId));
            Assert.That(
                workerStack.Value.Any(frame =>
                    Path.GetFileName(frame.SourcePath) == "Program.cs" && frame.Line == _workerLine),
                Is.True,
                "The paused worker thread should be inside its loop in Program.cs.");
        });

        await ReleaseAsync(session, stop.ThreadId, timeout.Token);
    }

    [Test]
    public async Task NestedObjectsAndLargeCollectionsCanBeExpanded()
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        var log = new DapWireLog();
        await using var debuggee = await DebuggeeProcess.StartAsync(_debuggeeAssembly, timeout.Token);
        var attached = await IntegrationDebugAdapter
            .CreateSessionService(log)
            .AttachAsync(debuggee.ProcessId, cancellationToken: timeout.Token);
        Assert.That(attached.IsSuccess, Is.True, () => attached.Error.Message);
        await using var session = attached.Value!;

        var breakpoints = await session.SetBreakpointsAsync(
            _sourcePath,
            [new DebugSourceBreakpoint(_loopLine)],
            timeout.Token);
        Assert.That(breakpoints.IsSuccess, Is.True, () => breakpoints.Error.Message);
        var stop = await WaitForBreakpointStopAsync(session, timeout.Token);
        var stack = await session.GetStackTraceAsync(stop.ThreadId, timeout.Token);
        Assert.That(stack.IsSuccess, Is.True, () => stack.Error.Message);

        var locals = await GetLocalsAsync(session, stack.Value![0].Id, timeout.Token);
        var order = locals.Single(static variable => variable.Name == "order");
        var orderMembers = await ExpandAsync(session, order, timeout.Token);
        var customer = orderMembers.Single(static variable => variable.Name == "Customer");
        var customerMembers = await ExpandAsync(session, customer, timeout.Token);
        var address = customerMembers.Single(static variable => variable.Name == "Address");
        var addressMembers = await ExpandAsync(session, address, timeout.Token);
        var items = orderMembers.Single(static variable => variable.Name == "Items");
        var itemsChildren = await ExpandAsync(session, items, timeout.Token);

        // netcoredbg shows List<T> as a plain object; its elements live in the backing array "_items",
        // and it reports array elements as NAMED children ([0], [1], ...), so page by name.
        var backingArray = itemsChildren.Single(static variable => variable.Name == "_items");
        var page = await session.GetVariablesAsync(
            backingArray.VariablesReference,
            new DebugVariablePage(100, 50, DebugVariableFilter.Named),
            timeout.Token);
        Assert.That(page.IsSuccess, Is.True, () => page.Error.Message);

        TestContext.Out.WriteLine($"order: {order.Value}  (ref {order.VariablesReference})");
        TestContext.Out.WriteLine($"order members: {string.Join(", ", orderMembers.Select(static v => v.Name))}");
        TestContext.Out.WriteLine($"Items: {items.Value}  {DescribeCounts(items)}");
        TestContext.Out.WriteLine($"Items members: {string.Join(", ", itemsChildren.Select(static v => v.Name))}");
        TestContext.Out.WriteLine($"_items: {backingArray.Value}  type={backingArray.Type}  {DescribeCounts(backingArray)}");
        TestContext.Out.WriteLine(
            $"_items page [100, 150): {page.Value!.Count}, first: {string.Join(", ", page.Value.Take(3).Select(static v => $"{v.Name}={v.Value}"))}");
        TestContext.Out.WriteLine("Raw 'variables' response for the page:");
        TestContext.Out.WriteLine(log.LastBody(DapWireDirection.FromAdapter, "variables"));

        Assert.Multiple(() =>
        {
            Assert.That(order.VariablesReference, Is.GreaterThan(0), "An object must be expandable.");
            Assert.That(customer.VariablesReference, Is.GreaterThan(0));
            Assert.That(addressMembers.Single(static v => v.Name == "City").Value, Is.EqualTo("\"Sarajevo\""));
            Assert.That(page.Value, Has.Count.EqualTo(50), "A page never has more elements than requested.");
            Assert.That(page.Value[0].Name, Is.EqualTo("[100]"), "The page must start at the requested index.");
            Assert.That(page.Value[0].Value, Is.EqualTo("101"), "Items are 1..250, so element [100] is 101.");
        });

        await ReleaseAsync(session, stop.ThreadId, timeout.Token);
    }

    private static string DescribeCounts(DebugVariable variable) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"indexed={variable.IndexedVariables?.ToString(CultureInfo.InvariantCulture) ?? "-"} named={variable.NamedVariables?.ToString(CultureInfo.InvariantCulture) ?? "-"}");

    private static async Task<IReadOnlyList<DebugVariable>> GetLocalsAsync(
        IDebugSession session,
        int frameId,
        CancellationToken cancellationToken)
    {
        var scopes = await session.GetScopesAsync(frameId, cancellationToken);
        Assert.That(scopes.IsSuccess, Is.True, () => scopes.Error.Message);
        var locals = new List<DebugVariable>();
        foreach (var scope in scopes.Value!.Where(static scope => scope.VariablesReference > 0))
        {
            var variables = await session.GetVariablesAsync(scope.VariablesReference, cancellationToken);
            Assert.That(variables.IsSuccess, Is.True, () => variables.Error.Message);
            locals.AddRange(variables.Value!);
        }

        return locals;
    }

    private static async Task<IReadOnlyList<DebugVariable>> ExpandAsync(
        IDebugSession session,
        DebugVariable variable,
        CancellationToken cancellationToken)
    {
        Assert.That(variable.VariablesReference, Is.GreaterThan(0), $"'{variable.Name}' has no children.");
        var children = await session.GetVariablesAsync(variable.VariablesReference, cancellationToken);
        Assert.That(children.IsSuccess, Is.True, () => children.Error.Message);
        return children.Value!;
    }

    [Test]
    public async Task HitCountIsSharedByThreadsHittingTheSameLine()
    {
        // Two real threads run the "shared" line. With "== 5" exactly one stop may be shown:
        // the 5th hit overall, whichever thread makes it. Every other hit is counted and resumed.
        using var timeout = new CancellationTokenSource(TestTimeout);
        var log = new DapWireLog();
        await using var debuggee = await DebuggeeProcess.StartAsync(_debuggeeAssembly, timeout.Token);
        var attached = await IntegrationDebugAdapter
            .CreateSessionService(log)
            .AttachAsync(debuggee.ProcessId, cancellationToken: timeout.Token);
        Assert.That(attached.IsSuccess, Is.True, () => attached.Error.Message);
        await using var session = attached.Value!;

        var breakpoints = await session.SetBreakpointsAsync(
            _sourcePath,
            [new DebugSourceBreakpoint(_sharedLine, HitCondition: "== 5")],
            timeout.Token);
        Assert.That(breakpoints.IsSuccess, Is.True, () => breakpoints.Error.Message);

        var shown = await WaitForBreakpointStopAsync(session, timeout.Token);
        Assert.That((await session.ContinueAsync(shown.ThreadId, timeout.Token)).IsSuccess, Is.True);

        // For a while, both threads keep hitting the line; none of those hits may be shown.
        using (var quietPeriod = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
        {
            quietPeriod.CancelAfter(TimeSpan.FromSeconds(1.5));
            try
            {
                var unexpected = await session.WaitForStopAsync(quietPeriod.Token);
                Assert.Fail($"Only the 5th hit should stop, but another stop was shown: {unexpected.Value}");
            }
            catch (OperationCanceledException) when (!timeout.IsCancellationRequested)
            {
                // Expected: no further stop within the quiet period.
            }
        }

        await session.SetBreakpointsAsync(_sourcePath, [], timeout.Token);
        await session.DisconnectAsync(timeout.Token);

        var hits = log.Snapshot()
            .Where(static entry => entry.Direction == DapWireDirection.FromAdapter && entry.Name == "stopped")
            .Select(static entry => ReadStoppedThreadId(entry.Body))
            .ToList();
        TestContext.Out.WriteLine(
            $"Breakpoint hits reported by netcoredbg: {hits.Count}, threads: {string.Join(", ", hits.Distinct())}");
        TestContext.Out.WriteLine($"Shown stop: thread {shown.ThreadId} (hit #5 was thread {(hits.Count >= 5 ? hits[4] : 0)})");

        Assert.Multiple(() =>
        {
            Assert.That(hits, Has.Count.GreaterThan(5), "Both threads kept hitting the line after the 5th hit.");
            Assert.That(hits[4], Is.EqualTo(shown.ThreadId), "The shown stop must be the 5th hit overall.");
            Assert.That(hits.Distinct().Count(), Is.GreaterThanOrEqualTo(2), "Both threads must have hit the line.");
        });
    }

    private static int ReadStoppedThreadId(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("body").GetProperty("threadId").GetInt32();
    }

    [Test]
    public async Task AllExceptionsFilterStopsWhereTheExceptionIsThrownWithDetails()
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        var log = new DapWireLog();
        await using var debuggee = await DebuggeeProcess.StartAsync(_debuggeeAssembly, timeout.Token);
        var attached = await IntegrationDebugAdapter
            .CreateSessionService(log)
            .AttachAsync(debuggee.ProcessId, cancellationToken: timeout.Token);
        Assert.That(attached.IsSuccess, Is.True, () => attached.Error.Message);
        await using var session = attached.Value!;

        var set = await session.SetExceptionBreakpointsAsync(AllExceptions, timeout.Token);
        Assert.That(set.IsSuccess, Is.True, () => set.Error.Message);
        var stop = await session.WaitForStopAsync(timeout.Token);
        Assert.That(stop.IsSuccess, Is.True, () => stop.Error.Message);
        var info = await session.GetExceptionInfoAsync(stop.Value!.ThreadId, timeout.Token);
        var stack = await session.GetStackTraceAsync(stop.Value.ThreadId, timeout.Token);
        int? topFrameLine = stack.Value is { Count: > 0 } frames ? frames[0].Line : null;

        TestContext.Out.WriteLine($"Stop reason: {stop.Value.Reason}");
        TestContext.Out.WriteLine("Raw 'exceptionInfo' response:");
        TestContext.Out.WriteLine(log.LastBody(DapWireDirection.FromAdapter, "exceptionInfo"));

        Assert.Multiple(() =>
        {
            Assert.That(stop.Value.Reason, Is.EqualTo("exception"));
            Assert.That(info.IsSuccess, Is.True, () => info.Error.Message);
            Assert.That(info.Value?.DisplayType, Does.Contain("InvalidOperationException"));
            Assert.That(info.Value?.DisplayMessage, Does.Contain("Toren test exception"));
            Assert.That(stack.IsSuccess, Is.True, () => stack.Error.Message);
            Assert.That(topFrameLine, Is.EqualTo(_throwLine), "Stops on the throwing line.");
        });

        await session.SetExceptionBreakpointsAsync([], timeout.Token);
        await session.ContinueAsync(stop.Value.ThreadId, timeout.Token);
        await session.DisconnectAsync(timeout.Token);
    }

    [Test]
    public async Task UserUnhandledFilterIgnoresExceptionsTheProgramHandles()
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        await using var debuggee = await DebuggeeProcess.StartAsync(_debuggeeAssembly, timeout.Token);
        var attached = await IntegrationDebugAdapter
            .CreateSessionService(new DapWireLog())
            .AttachAsync(debuggee.ProcessId, cancellationToken: timeout.Token);
        Assert.That(attached.IsSuccess, Is.True, () => attached.Error.Message);
        await using var session = attached.Value!;

        // The debuggee throws every 200 ms but always catches the exception itself.
        Assert.That((await session.SetExceptionBreakpointsAsync(UserUnhandledExceptions, timeout.Token)).IsSuccess, Is.True);
        using (var quietPeriod = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
        {
            quietPeriod.CancelAfter(TimeSpan.FromSeconds(1.5));
            try
            {
                var unexpected = await session.WaitForStopAsync(quietPeriod.Token);
                Assert.Fail($"A handled exception must not stop with 'user-unhandled': {unexpected.Value}");
            }
            catch (OperationCanceledException) when (!timeout.IsCancellationRequested)
            {
                // Expected: no stop.
            }
        }

        // Control: the same exceptions do stop with "all", so the quiet period above was meaningful.
        Assert.That((await session.SetExceptionBreakpointsAsync(AllExceptions, timeout.Token)).IsSuccess, Is.True);
        var stop = await session.WaitForStopAsync(timeout.Token);
        Assert.That(stop.IsSuccess, Is.True, () => stop.Error.Message);
        Assert.That(stop.Value!.Reason, Is.EqualTo("exception"));

        await session.SetExceptionBreakpointsAsync([], timeout.Token);
        await session.ContinueAsync(stop.Value.ThreadId, timeout.Token);
        await session.DisconnectAsync(timeout.Token);
    }

    private static async Task<DebugStopInfo> WaitForBreakpointStopAsync(
        IDebugSession session,
        CancellationToken cancellationToken)
    {
        // An adapter may report other stops first (for example "entry" or "pause").
        // Those are logged and resumed, so the test waits for the breakpoint itself.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var stop = await session.WaitForStopAsync(cancellationToken);
            Assert.That(stop.IsSuccess, Is.True, () => stop.Error.Message);
            if (stop.Value!.Reason == "breakpoint")
            {
                return stop.Value;
            }

            TestContext.Out.WriteLine($"Ignoring stop '{stop.Value.Reason}' on thread {stop.Value.ThreadId}.");
            await session.ContinueAsync(stop.Value.ThreadId, cancellationToken);
        }

        Assert.Fail("The debuggee never stopped on the breakpoint.");
        throw new InvalidOperationException("Unreachable.");
    }

    private static async Task<(int ThreadId, int Counter)> StopAndReadCounterAsync(
        IDebugSession session,
        DapWireLog log,
        CancellationToken cancellationToken)
    {
        var stop = await WaitForBreakpointStopAsync(session, cancellationToken);
        var stack = await session.GetStackTraceAsync(stop.ThreadId, cancellationToken);
        Assert.That(stack.IsSuccess, Is.True, () => DescribeFailure(stack.Error.Message, log, "stackTrace"));
        var counter = await EvaluateCounterAsync(session, stack.Value![0].Id, cancellationToken);
        return (stop.ThreadId, counter);
    }

    private static async Task<List<string>> GetLocalNamesAsync(
        IDebugSession session,
        int frameId,
        CancellationToken cancellationToken)
    {
        var scopes = await session.GetScopesAsync(frameId, cancellationToken);
        Assert.That(scopes.IsSuccess, Is.True, () => scopes.Error.Message);

        var names = new List<string>();
        foreach (var scope in scopes.Value!.Where(static scope => scope.VariablesReference > 0))
        {
            var variables = await session.GetVariablesAsync(scope.VariablesReference, cancellationToken);
            Assert.That(variables.IsSuccess, Is.True, () => variables.Error.Message);
            names.AddRange(variables.Value!.Select(static variable => variable.Name));
        }

        return names;
    }

    private static async Task<int> EvaluateCounterAsync(
        IDebugSession session,
        int frameId,
        CancellationToken cancellationToken)
    {
        var evaluation = await session.EvaluateAsync(
            "counter",
            frameId,
            DebugEvaluationContext.Watch,
            cancellationToken);
        Assert.That(evaluation.IsSuccess, Is.True, () => evaluation.Error.Message);
        Assert.That(
            int.TryParse(evaluation.Value!.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var counter),
            Is.True,
            $"Expected an integer, got '{evaluation.Value.Value}'.");
        return counter;
    }

    private static async Task ReleaseAsync(IDebugSession session, int threadId, CancellationToken cancellationToken)
    {
        // Remove breakpoints and let the debuggee run before detaching, so it is never left frozen.
        await session.SetBreakpointsAsync(RepositoryPaths.DebuggeeProgram, [], cancellationToken);
        await session.ContinueAsync(threadId, cancellationToken);
        await session.DisconnectAsync(cancellationToken);
    }

    private static string DescribeCapabilities(string json)
    {
        if (!json.StartsWith('{'))
        {
            return $"  {json}";
        }

        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object)
        {
            return "  (no body)";
        }

        // The initialize response carries capabilities directly in "body";
        // the "capabilities" event wraps them in "body.capabilities".
        var capabilities = body.TryGetProperty("capabilities", out var nested) && nested.ValueKind == JsonValueKind.Object
            ? nested
            : body;
        return string.Join(
            Environment.NewLine,
            capabilities
                .EnumerateObject()
                .OrderBy(static property => property.Name, StringComparer.Ordinal)
                .Select(static property => $"  {property.Name} = {property.Value.GetRawText()}"));
    }

    private static string DescribeFailure(string message, DapWireLog log, string command) =>
        $"{message}{Environment.NewLine}Raw '{command}' response from the adapter:{Environment.NewLine}"
        + log.LastBody(DapWireDirection.FromAdapter, command);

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

    private static string DescribeConfigurationSequence(IReadOnlyList<DapWireEntry> entries)
    {
        var initialized = IndexOf(entries, DapWireDirection.FromAdapter, "initialized");
        var attach = IndexOf(entries, DapWireDirection.ToAdapter, "attach");
        var configurationDone = IndexOf(entries, DapWireDirection.ToAdapter, "configurationDone");
        var setBreakpoints = IndexOf(entries, DapWireDirection.ToAdapter, "setBreakpoints");

        static string Position(int index) => index == int.MaxValue ? "never" : $"#{index + 1}";

        return string.Join(
            Environment.NewLine,
            "",
            "Summary:",
            $"  'initialized' event from adapter: {Position(initialized)}",
            $"  'attach' request:                 {Position(attach)}",
            $"  'configurationDone' request:      {Position(configurationDone)}",
            $"  first 'setBreakpoints' request:   {Position(setBreakpoints)}",
            initialized == int.MaxValue
                ? "  -> The adapter never sent 'initialized'."
                : initialized < configurationDone
                    ? "  -> 'initialized' arrived before configurationDone, so breakpoints could have been sent in between."
                    : "  -> 'initialized' arrived after configurationDone.");
    }
}
