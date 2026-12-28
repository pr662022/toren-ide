using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using NUnit.Framework;
using Toren.Core.Results;
using Toren.Debugging.Contracts;
using Toren.Debugging.Models;
using Toren.Debugging.Protocol;
using Toren.Debugging.Services;

namespace Toren.UnitTests.Debugging;

[TestFixture]
public sealed class DapDebugSessionServiceTests
{
    private static readonly string[] ExpectedAttachCommands =
        ["initialize", "attach", "configurationDone"];
    private static readonly string[] ExpectedLaunchCommands =
        ["initialize", "launch", "setBreakpoints", "setExceptionBreakpoints", "configurationDone"];
    private static readonly string[] ExpectedConfiguredAttachCommands =
        ["initialize", "attach", "setBreakpoints", "configurationDone"];
    private static readonly string[] LaunchArguments = ["app.dll", "--fast"];
    private static readonly string[] AllExceptions = ["all"];
    private static readonly string[] ExpectedAdapterArguments =
        ["--interpreter=vscode"];

    [Test]
    public async Task AttachInitializesAdapterAndCreatesProcessSession()
    {
        var client = new RecordingDebugAdapterClient();
        var transportFactory = new RecordingTransportFactory();
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            transportFactory,
            new RecordingClientFactory(client));

        var result = await service.AttachAsync(42, "/workspace");

        Assert.That(result.IsSuccess, Is.True);
        await using var session = result.Value!;
        Assert.Multiple(() =>
        {
            Assert.That(session.ProcessId, Is.EqualTo(42));
            Assert.That(client.Commands, Is.EqualTo(ExpectedAttachCommands));
            Assert.That(client.Arguments[1], Does.Contain("\"processId\":42"));
            Assert.That(transportFactory.WorkingDirectory, Is.EqualTo("/workspace"));
        });
    }

    [Test]
    public async Task SessionParsesStoppedEventAndContinuesThread()
    {
        var stopped = new DapProtocolMessage(
            7,
            DapProtocolMessageKind.Event,
            Command: null,
            EventName: "stopped",
            RequestSequence: null,
            Success: null,
            Payload: """
                {"seq":7,"type":"event","event":"stopped","body":{"reason":"breakpoint","threadId":11}}
                """);
        var client = new RecordingDebugAdapterClient(stopped);
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new RecordingTransportFactory(),
            new RecordingClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;

        var stop = await session.WaitForStopAsync();
        Assert.That(stop.IsSuccess, Is.True);
        var continued = await session.ContinueAsync(stop.Value!.ThreadId);

        Assert.Multiple(() =>
        {
            Assert.That(stop.Value!.ThreadId, Is.EqualTo(11));
            Assert.That(stop.Value.Reason, Is.EqualTo("breakpoint"));
            Assert.That(continued.IsSuccess, Is.True);
            Assert.That(client.Commands[^1], Is.EqualTo("continue"));
            Assert.That(client.Arguments[^1], Does.Contain("\"threadId\":11"));
        });
    }

    [Test]
    public async Task AttachPropagatesLocatorFailureWithoutStartingTransport()
    {
        var transportFactory = new RecordingTransportFactory();
        var service = new DapDebugSessionService(
            new FailingLocator(),
            transportFactory,
            new RecordingClientFactory(new RecordingDebugAdapterClient()));

        var result = await service.AttachAsync(42);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsFailure, Is.True);
            Assert.That(result.Error.Code, Is.EqualTo("debug.adapter.not-found"));
            Assert.That(transportFactory.StartCount, Is.Zero);
        });
    }

    [Test]
    public async Task DisconnectPreventsForcedAdapterTerminationOnDispose()
    {
        var client = new RecordingDebugAdapterClient();
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new RecordingTransportFactory(),
            new RecordingClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        var session = attached.Value!;

        var disconnected = await session.DisconnectAsync();
        await session.DisposeAsync();

        Assert.Multiple(() =>
        {
            Assert.That(disconnected.IsSuccess, Is.True);
            Assert.That(client.Commands[^1], Is.EqualTo("disconnect"));
            Assert.That(client.IsTerminated, Is.False);
            Assert.That(client.IsDisposed, Is.True);
        });
    }

    [Test]
    public async Task AttachReadsAdapterCapabilitiesFromInitializeResponse()
    {
        var client = new RecordingDebugAdapterClient
        {
            InitializeBody = """
                {
                  "supportsConditionalBreakpoints": true,
                  "supportsHitConditionalBreakpoints": true,
                  "supportsExceptionInfoRequest": true,
                  "supportsLogPoints": false,
                  "exceptionBreakpointFilters": [
                    { "filter": "all", "label": "All exceptions" },
                    { "filter": "user-unhandled", "label": "User-unhandled", "default": true },
                    { "label": "missing filter id is ignored" }
                  ]
                }
                """,
        };
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new RecordingTransportFactory(),
            new RecordingClientFactory(client));

        var attached = await service.AttachAsync(42);

        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;
        var capabilities = session.Capabilities;
        Assert.Multiple(() =>
        {
            Assert.That(capabilities.SupportsConditionalBreakpoints, Is.True);
            Assert.That(capabilities.SupportsHitConditionalBreakpoints, Is.True);
            Assert.That(capabilities.SupportsExceptionInfoRequest, Is.True);
            Assert.That(capabilities.SupportsLogPoints, Is.False);
            Assert.That(capabilities.SupportsRestartRequest, Is.False, "Missing capabilities mean unsupported.");
            Assert.That(capabilities.ExceptionFilters, Is.EqualTo(new[]
            {
                new DebugExceptionFilter("all", "All exceptions", IsDefault: false),
                new DebugExceptionFilter("user-unhandled", "User-unhandled", IsDefault: true),
            }));
        });
    }

    [Test]
    public async Task AttachWithoutCapabilitiesBodyTreatsEverythingAsUnsupported()
    {
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new RecordingTransportFactory(),
            new RecordingClientFactory(new RecordingDebugAdapterClient()));

        var attached = await service.AttachAsync(42);

        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;
        Assert.Multiple(() =>
        {
            Assert.That(session.Capabilities.SupportsConditionalBreakpoints, Is.False);
            Assert.That(session.Capabilities.SupportsHitConditionalBreakpoints, Is.False);
            Assert.That(session.Capabilities.ExceptionFilters, Is.Empty);
        });
    }

    [Test]
    public async Task ReadEventsTranslatesEveryAdapterEventInOrder()
    {
        var client = new RecordingDebugAdapterClient(
            AdapterEvent(1, "thread", """{"reason":"started","threadId":11}"""),
            AdapterEvent(2, "output", """{"category":"stdout","output":"hello\n"}"""),
            AdapterEvent(3, "module", """{"reason":"new","module":{"id":"m1","name":"App.dll"}}"""),
            AdapterEvent(4, "stopped", """{"reason":"breakpoint","threadId":11,"allThreadsStopped":true,"hitBreakpointIds":[3]}"""),
            AdapterEvent(5, "continued", """{"threadId":11,"allThreadsContinued":true}"""),
            AdapterEvent(6, "breakpoint", """{"reason":"changed","breakpoint":{"id":3,"verified":true,"line":16}}"""),
            AdapterEvent(7, "exited", """{"exitCode":0}"""),
            AdapterEvent(8, "terminated", "{}"));
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new RecordingTransportFactory(),
            new RecordingClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var events = new List<DebugSessionEvent>();
        await foreach (var sessionEvent in session.ReadEventsAsync(timeout.Token))
        {
            events.Add(sessionEvent);
        }

        Assert.That(events, Has.Count.EqualTo(8));
        var stopped = (DebugStoppedEvent)events[3];
        Assert.Multiple(() =>
        {
            Assert.That(events[0], Is.EqualTo(new DebugThreadEvent(11, "started")));
            Assert.That(events[1], Is.EqualTo(new DebugOutputEvent("stdout", "hello\n")));
            Assert.That(events[2], Is.EqualTo(new DebugOtherEvent("module")));
            Assert.That(stopped.ThreadId, Is.EqualTo(11));
            Assert.That(stopped.Reason, Is.EqualTo("breakpoint"));
            Assert.That(stopped.AllThreadsStopped, Is.True);
            Assert.That(stopped.HitBreakpointIds.Single(), Is.EqualTo(3));
            Assert.That(events[4], Is.EqualTo(new DebugContinuedEvent(11, AllThreadsContinued: true)));
            Assert.That(
                events[5],
                Is.EqualTo(new DebugBreakpointChangedEvent("changed", new DebugBreakpoint(3, true, 16))));
            Assert.That(events[6], Is.EqualTo(new DebugExitedEvent(0)));
            Assert.That(events[7], Is.EqualTo(new DebugTerminatedEvent()));
        });
    }

    [Test]
    public async Task WaitForStopAndEventListenerBothReceiveTheSameStop()
    {
        var client = new RecordingDebugAdapterClient(
            AdapterEvent(1, "thread", """{"reason":"started","threadId":11}"""),
            AdapterEvent(2, "stopped", """{"reason":"step","threadId":11}"""));
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new RecordingTransportFactory(),
            new RecordingClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // Before the event pump existed, a second reader would have taken events away from the first.
        var listener = session.ReadEventsAsync(timeout.Token);
        var stop = await session.WaitForStopAsync(timeout.Token);
        var events = new List<DebugSessionEvent>();
        await foreach (var sessionEvent in listener)
        {
            events.Add(sessionEvent);
        }

        Assert.Multiple(() =>
        {
            Assert.That(stop.IsSuccess, Is.True);
            Assert.That(stop.Value!.ThreadId, Is.EqualTo(11));
            Assert.That(stop.Value.Reason, Is.EqualTo("step"));
            Assert.That(events.OfType<DebugThreadEvent>().Single().ThreadId, Is.EqualTo(11));
            Assert.That(events.OfType<DebugStoppedEvent>().Single().ThreadId, Is.EqualTo(11));
        });
    }

    [Test]
    public async Task HitConditionIsCountedByTorenWhenTheAdapterCannot()
    {
        // Adapter without supportsHitConditionalBreakpoints (like netcoredbg): Toren counts hits
        // using the top stack frame and silently resumes until "% 2" is met.
        var sourcePath = Path.GetFullPath("Program.cs");
        var live = Channel.CreateUnbounded<DapProtocolMessage>();
        var client = new RecordingDebugAdapterClient { LiveNotifications = live };
        client.ResponseBodies["setBreakpoints"] = """{"breakpoints":[{"id":1,"verified":true,"line":16}]}""";
        client.ResponseBodies["stackTrace"] = JsonSerializer.Serialize(new
        {
            stackFrames = new[] { new { id = 0, name = "Main", line = 16, column = 5, source = new { path = sourcePath } } },
        });
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new RecordingTransportFactory(),
            new RecordingClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var breakpoints = await session.SetBreakpointsAsync(
            sourcePath,
            [new DebugSourceBreakpoint(16, HitCondition: "% 2")],
            timeout.Token);
        var events = session.ReadEventsAsync(timeout.Token);
        for (var hit = 1; hit <= 4; hit++)
        {
            live.Writer.TryWrite(AdapterEvent(hit, "stopped", """{"reason":"breakpoint","threadId":11}"""));
        }

        live.Writer.TryComplete();
        using var sent = JsonDocument.Parse(client.Arguments[client.Commands.IndexOf("setBreakpoints")]);
        var sentHitCondition = sent.RootElement.GetProperty("breakpoints")[0].GetProperty("hitCondition");
        var stops = new List<DebugStoppedEvent>();
        await foreach (var sessionEvent in events)
        {
            if (sessionEvent is DebugStoppedEvent stopped)
            {
                stops.Add(stopped);
            }
        }

        Assert.Multiple(() =>
        {
            Assert.That(breakpoints.IsSuccess, Is.True);
            Assert.That(sentHitCondition.ValueKind, Is.EqualTo(JsonValueKind.Null), "Toren counts itself, so nothing is sent.");
            Assert.That(stops, Has.Count.EqualTo(2), "Only hits 2 and 4 should be shown.");
            Assert.That(client.Commands.Count(static command => command == "stackTrace"), Is.EqualTo(4));
            Assert.That(client.Commands.Count(static command => command == "continue"), Is.EqualTo(2));
        });
    }

    [Test]
    public async Task StopsAtOtherBreakpointsOrForOtherReasonsDoNotCount()
    {
        await using var harness = await HitCountHarness.StartAsync();
        await harness.SetAsync(new DebugSourceBreakpoint(16, HitCondition: "% 2"), new DebugSourceBreakpoint(20));

        bool[] shown =
        [
            await harness.HitAsync(threadId: 11, line: 20),                  // another breakpoint
            await harness.HitAsync(threadId: 11, line: 16, reason: "step"),  // stepping onto the line
            await harness.HitAsync(threadId: 11, line: 16),                  // hit 1 of "% 2"
            await harness.HitAsync(threadId: 11, line: 16),                  // hit 2 of "% 2"
        ];

        bool[] expected = [true, true, false, true];
        Assert.That(shown, Is.EqualTo(expected));
    }

    [Test]
    public async Task ThreadsHittingTheSameLineShareOneCountAndTheStoppedThreadIsResumed()
    {
        await using var harness = await HitCountHarness.StartAsync();
        await harness.SetAsync(new DebugSourceBreakpoint(16, HitCondition: "% 3"));

        bool[] shown =
        [
            await harness.HitAsync(threadId: 11, line: 16),  // hit 1
            await harness.HitAsync(threadId: 12, line: 16),  // hit 2, other thread
            await harness.HitAsync(threadId: 11, line: 16),  // hit 3 -> shown
            await harness.HitAsync(threadId: 12, line: 16),  // hit 4
        ];

        bool[] expectedShown = [false, false, true, false];
        int[] expectedResumed = [11, 12, 12];
        Assert.Multiple(() =>
        {
            Assert.That(shown, Is.EqualTo(expectedShown));
            Assert.That(harness.ResumedThreadIds, Is.EqualTo(expectedResumed), "Each counted hit resumes the thread that stopped.");
        });
    }

    [Test]
    public async Task RemovingABreakpointForgetsItsCount()
    {
        await using var harness = await HitCountHarness.StartAsync();
        var breakpoint = new DebugSourceBreakpoint(16, HitCondition: "% 3");
        await harness.SetAsync(breakpoint);
        bool[] beforeRemoval = [await harness.HitAsync(11, 16), await harness.HitAsync(11, 16)];

        await harness.SetAsync();
        var afterRemoval = await harness.HitAsync(11, 16);   // a stop already in flight is not counted

        await harness.SetAsync(breakpoint);
        bool[] afterReAdding = [await harness.HitAsync(11, 16), await harness.HitAsync(11, 16), await harness.HitAsync(11, 16)];

        bool[] twoCountedHits = [false, false];
        bool[] countedTwiceThenShown = [false, false, true];
        Assert.Multiple(() =>
        {
            Assert.That(beforeRemoval, Is.EqualTo(twoCountedHits));
            Assert.That(afterRemoval, Is.True);
            Assert.That(afterReAdding, Is.EqualTo(countedTwiceThenShown), "Re-added breakpoint counts from zero.");
        });
    }

    [Test]
    public async Task ResendingAnUnchangedBreakpointKeepsItsCountButANewConditionStartsOver()
    {
        await using var harness = await HitCountHarness.StartAsync();
        await harness.SetAsync(new DebugSourceBreakpoint(16, HitCondition: "% 3"));
        bool[] first = [await harness.HitAsync(11, 16), await harness.HitAsync(11, 16)];

        // Adding a breakpoint elsewhere in the file re-sends line 16 unchanged.
        await harness.SetAsync(new DebugSourceBreakpoint(16, HitCondition: "% 3"), new DebugSourceBreakpoint(20));
        var third = await harness.HitAsync(11, 16);

        await harness.SetAsync(new DebugSourceBreakpoint(16, HitCondition: "% 2"), new DebugSourceBreakpoint(20));
        bool[] afterChange = [await harness.HitAsync(11, 16), await harness.HitAsync(11, 16)];

        bool[] twoCountedHits = [false, false];
        bool[] countedThenShown = [false, true];
        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(twoCountedHits));
            Assert.That(third, Is.True, "The count survived the re-send, so this is hit 3.");
            Assert.That(afterChange, Is.EqualTo(countedThenShown), "A changed condition counts from zero.");
        });
    }

    /// <summary>
    /// Drives one session through an exact sequence of stops and reports, for each stop,
    /// whether it was shown to listeners or counted and resumed by Toren.
    /// </summary>
    private sealed class HitCountHarness : IAsyncDisposable
    {
        private readonly RecordingDebugAdapterClient _client;
        private readonly IDebugSession _session;
        private readonly Channel<DapProtocolMessage> _live;
        private readonly CancellationTokenSource _listening = new();
        private readonly List<DebugStoppedEvent> _shown = [];
        private readonly Task _listener;
        private readonly string _sourcePath = Path.GetFullPath("Program.cs");
        private int _sequence;

        private HitCountHarness(RecordingDebugAdapterClient client, IDebugSession session, Channel<DapProtocolMessage> live)
        {
            _client = client;
            _session = session;
            _live = live;
            var events = session.ReadEventsAsync(_listening.Token);
            _listener = Task.Run(async () =>
            {
                try
                {
                    await foreach (var sessionEvent in events)
                    {
                        if (sessionEvent is DebugStoppedEvent stopped)
                        {
                            lock (_shown)
                            {
                                _shown.Add(stopped);
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // Disposed.
                }
            });
        }

        public List<int> ResumedThreadIds
        {
            get
            {
                lock (_client.Commands)
                {
                    var threadIds = new List<int>();
                    for (var index = 0; index < _client.Commands.Count; index++)
                    {
                        if (_client.Commands[index] == "continue")
                        {
                            using var arguments = JsonDocument.Parse(_client.Arguments[index]);
                            threadIds.Add(arguments.RootElement.GetProperty("threadId").GetInt32());
                        }
                    }

                    return threadIds;
                }
            }
        }

        public static async Task<HitCountHarness> StartAsync()
        {
            var live = Channel.CreateUnbounded<DapProtocolMessage>();
            var client = new RecordingDebugAdapterClient { LiveNotifications = live, EchoBreakpoints = true };
            var service = new DapDebugSessionService(
                new SuccessfulLocator(),
                new RecordingTransportFactory(),
                new RecordingClientFactory(client));
            var attached = await service.AttachAsync(42);
            Assert.That(attached.IsSuccess, Is.True);
            return new HitCountHarness(client, attached.Value!, live);
        }

        public async Task SetAsync(params DebugSourceBreakpoint[] breakpoints)
        {
            var result = await _session.SetBreakpointsAsync(_sourcePath, breakpoints);
            Assert.That(result.IsSuccess, Is.True, () => result.Error.Message);
        }

        /// <summary>Reports one stop and waits until Toren either showed it or resumed the thread.</summary>
        /// <returns>True when the stop was shown.</returns>
        public async Task<bool> HitAsync(int threadId, int line, string reason = "breakpoint")
        {
            var shownBefore = ShownCount();
            var resumedBefore = ResumedThreadIds.Count;
            _client.StackTracePath = _sourcePath;
            _client.StackTraceLine = line;
            _live.Writer.TryWrite(AdapterEvent(
                Interlocked.Increment(ref _sequence),
                "stopped",
                $$"""{"reason":"{{reason}}","threadId":{{threadId}}}"""));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (ShownCount() == shownBefore && ResumedThreadIds.Count == resumedBefore)
            {
                await Task.Delay(5, timeout.Token);
            }

            return ShownCount() > shownBefore;
        }

        public async ValueTask DisposeAsync()
        {
            _live.Writer.TryComplete();
            await _listening.CancelAsync();
            await _session.DisposeAsync();
            await _listener;
            _listening.Dispose();
        }

        private int ShownCount()
        {
            lock (_shown)
            {
                return _shown.Count;
            }
        }
    }

    [Test]
    public async Task LaunchSendsTheConfigurationAfterInitializedAndBeforeConfigurationDone()
    {
        var live = Channel.CreateUnbounded<DapProtocolMessage>();
        var client = new RecordingDebugAdapterClient { LiveNotifications = live, EchoBreakpoints = true, EmitInitialized = true };
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new RecordingTransportFactory(),
            new RecordingClientFactory(client));
        var request = new DebugLaunchRequest(
            "dotnet",
            LaunchArguments,
            "/work",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["TOREN_MODE"] = "test" },
            StopAtEntry: true);
        var configuration = new DebugSessionConfiguration(
            [new DebugSourceBreakpoints("/work/Program.cs", [new DebugSourceBreakpoint(16)])],
            AllExceptions);

        var launched = await service.LaunchAsync(request, configuration);

        Assert.That(launched.IsSuccess, Is.True, () => launched.Error.Message);
        await using var session = launched.Value!;
        using var sent = JsonDocument.Parse(client.Arguments[client.Commands.IndexOf("launch")]);
        var launch = sent.RootElement;
        Assert.Multiple(() =>
        {
            Assert.That(client.Commands, Is.EqualTo(ExpectedLaunchCommands));
            Assert.That(launch.GetProperty("program").GetString(), Is.EqualTo("dotnet"));
            Assert.That(
                launch.GetProperty("args").EnumerateArray().Select(static argument => argument.GetString()),
                Is.EqualTo(LaunchArguments));
            Assert.That(launch.GetProperty("cwd").GetString(), Is.EqualTo("/work"));
            Assert.That(launch.GetProperty("env").GetProperty("TOREN_MODE").GetString(), Is.EqualTo("test"));
            Assert.That(launch.GetProperty("stopAtEntry").GetBoolean(), Is.True);
        });
    }

    [Test]
    public async Task AttachWithAConfigurationUsesTheSameStartUpOrder()
    {
        var live = Channel.CreateUnbounded<DapProtocolMessage>();
        var client = new RecordingDebugAdapterClient { LiveNotifications = live, EchoBreakpoints = true, EmitInitialized = true };
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new RecordingTransportFactory(),
            new RecordingClientFactory(client));

        var attached = await service.AttachAsync(
            42,
            new DebugSessionConfiguration([new DebugSourceBreakpoints("/work/Program.cs", [new DebugSourceBreakpoint(16)])], []));

        Assert.That(attached.IsSuccess, Is.True, () => attached.Error.Message);
        await using var session = attached.Value!;
        Assert.That(client.Commands, Is.EqualTo(ExpectedConfiguredAttachCommands));
    }

    [Test]
    public async Task ALaunchedProgramReportsItsProcessIdAndEarlyOutputIsKeptForTheFirstListener()
    {
        var live = Channel.CreateUnbounded<DapProtocolMessage>();
        var client = new RecordingDebugAdapterClient { LiveNotifications = live, EmitInitialized = true };
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new RecordingTransportFactory(),
            new RecordingClientFactory(client));
        var launched = await service.LaunchAsync(
            new DebugLaunchRequest("dotnet", LaunchArguments, null, new Dictionary<string, string>()),
            DebugSessionConfiguration.Empty);
        Assert.That(launched.IsSuccess, Is.True, () => launched.Error.Message);
        await using var session = launched.Value!;

        // The program prints before anyone listens; the process event comes after it.
        live.Writer.TryWrite(AdapterEvent(1, "output", """{"category":"stdout","output":"READY 4321\n"}"""));
        live.Writer.TryWrite(AdapterEvent(2, "process", """{"name":"app","systemProcessId":4321}"""));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (session.ProcessId != 4321)
        {
            await Task.Delay(5, timeout.Token);
        }

        var events = session.ReadEventsAsync(timeout.Token);
        live.Writer.TryComplete();
        var outputs = new List<string>();
        await foreach (var sessionEvent in events)
        {
            if (sessionEvent is DebugOutputEvent output)
            {
                outputs.Add(output.Output);
            }
        }

        Assert.That(outputs, Does.Contain("READY 4321\n"), "Output printed before the first listener must not be lost.");
    }

    [Test]
    public async Task HitConditionIsLeftToAnAdapterThatSupportsIt()
    {
        var client = new RecordingDebugAdapterClient
        {
            InitializeBody = """{"supportsHitConditionalBreakpoints":true}""",
        };
        client.ResponseBodies["setBreakpoints"] = """{"breakpoints":[{"id":1,"verified":true,"line":16}]}""";
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new RecordingTransportFactory(),
            new RecordingClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;

        var breakpoints = await session.SetBreakpointsAsync(
            "/workspace/Program.cs",
            [new DebugSourceBreakpoint(16, HitCondition: ">= 3")]);

        // Read the JSON instead of comparing text: the serializer may write ">" as "\u003E".
        using var sent = JsonDocument.Parse(client.Arguments[^1]);
        var hitCondition = sent.RootElement.GetProperty("breakpoints")[0].GetProperty("hitCondition").GetString();
        Assert.Multiple(() =>
        {
            Assert.That(breakpoints.IsSuccess, Is.True);
            Assert.That(hitCondition, Is.EqualTo(">= 3"));
        });
    }

    [Test]
    public async Task InvalidHitConditionIsRejectedBeforeAnythingIsSent()
    {
        var client = new RecordingDebugAdapterClient();
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new RecordingTransportFactory(),
            new RecordingClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;

        var breakpoints = await session.SetBreakpointsAsync(
            "/workspace/Program.cs",
            [new DebugSourceBreakpoint(16, HitCondition: "often")]);

        Assert.Multiple(() =>
        {
            Assert.That(breakpoints.IsFailure, Is.True);
            Assert.That(breakpoints.Error.Code, Is.EqualTo("debug.session.invalid-hit-condition"));
            Assert.That(client.Commands, Does.Not.Contain("setBreakpoints"));
        });
    }

    private static DapProtocolMessage AdapterEvent(int sequence, string eventName, string body) =>
        new(
            sequence,
            DapProtocolMessageKind.Event,
            Command: null,
            EventName: eventName,
            RequestSequence: null,
            Success: null,
            Payload: $$"""{"seq":{{sequence}},"type":"event","event":"{{eventName}}","body":{{body}}}""");

    private sealed class SuccessfulLocator : IDebugAdapterLocator
    {
        public Result<DebugAdapterDescriptor> Locate() =>
            Result.Success(new DebugAdapterDescriptor("netcoredbg", ExpectedAdapterArguments, "netcoredbg"));
    }

    private sealed class FailingLocator : IDebugAdapterLocator
    {
        public Result<DebugAdapterDescriptor> Locate() =>
            Result.Failure<DebugAdapterDescriptor>(
                OperationError.Create("debug.adapter.not-found", "missing"));
    }

    private sealed class RecordingTransportFactory : IDebugAdapterTransportFactory
    {
        public int StartCount { get; private set; }

        public string? WorkingDirectory { get; private set; }

        public Result<IDebugAdapterTransport> Start(
            DebugAdapterDescriptor adapter,
            string? workingDirectory = null)
        {
            StartCount++;
            WorkingDirectory = workingDirectory;
            return Result.Success<IDebugAdapterTransport>(new NullTransport());
        }
    }

    private sealed class RecordingClientFactory(RecordingDebugAdapterClient client) : IDebugAdapterClientFactory
    {
        public IDebugAdapterClient Create(IDebugAdapterTransport transport) => client;
    }

    private sealed class RecordingDebugAdapterClient(params DapProtocolMessage[] notifications) : IDebugAdapterClient
    {
        private readonly DapProtocolMessage[] _notifications = notifications;

        public List<string> Commands { get; } = [];

        public List<string> Arguments { get; } = [];

        public bool IsTerminated { get; private set; }

        public bool IsDisposed { get; private set; }

        /// <summary>Optional JSON object returned as the body of the "initialize" response.</summary>
        public string? InitializeBody { get; init; }

        /// <summary>Optional JSON response bodies by command, e.g. for "setBreakpoints" or "stackTrace".</summary>
        public Dictionary<string, string> ResponseBodies { get; } = new(StringComparer.Ordinal);

        /// <summary>When set, notifications come from this channel instead of the constructor list.</summary>
        public Channel<DapProtocolMessage>? LiveNotifications { get; init; }

        /// <summary>Answer setBreakpoints with one verified breakpoint per requested line.</summary>
        public bool EchoBreakpoints { get; init; }

        /// <summary>Like a real adapter, report "initialized" once launch/attach has been requested.</summary>
        public bool EmitInitialized { get; init; }

        /// <summary>When set, stackTrace answers with one frame at this file and line.</summary>
        public string? StackTracePath { get; set; }

        public int StackTraceLine { get; set; }

        public Task<Result<DapProtocolMessage>> SendRequestAsync(
            string command,
            object? arguments = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (Commands)
            {
                Commands.Add(command);
                Arguments.Add(arguments is null ? string.Empty : JsonSerializer.Serialize(arguments));
            }

            if (EmitInitialized && command is "launch" or "attach")
            {
                LiveNotifications?.Writer.TryWrite(AdapterEvent(900, "initialized", "{}"));
            }

            var responseBody = command == "initialize" ? InitializeBody : null;
            if (command == "setBreakpoints" && EchoBreakpoints && arguments is not null)
            {
                using var request = JsonDocument.Parse(JsonSerializer.Serialize(arguments));
                var lines = request.RootElement.GetProperty("breakpoints").EnumerateArray()
                    .Select(static breakpoint => breakpoint.GetProperty("line").GetInt32())
                    .ToArray();
                responseBody = JsonSerializer.Serialize(new
                {
                    breakpoints = lines.Select(static (line, index) => new { id = index + 1, verified = true, line }),
                });
            }

            if (command == "stackTrace" && StackTracePath is { } framePath)
            {
                responseBody = JsonSerializer.Serialize(new
                {
                    stackFrames = new[] { new { id = 0, name = "Main", line = StackTraceLine, column = 1, source = new { path = framePath } } },
                });
            }

            if (responseBody is null && ResponseBodies.TryGetValue(command, out var configuredBody))
            {
                responseBody = configuredBody;
            }

            var body = responseBody is not null
                ? $",\"body\":{responseBody}"
                : string.Empty;
            var response = new DapProtocolMessage(
                Commands.Count + 100,
                DapProtocolMessageKind.Response,
                command,
                EventName: null,
                RequestSequence: Commands.Count,
                Success: true,
                Payload: $$"""
                    {"seq":{{Commands.Count + 100}},"type":"response","request_seq":{{Commands.Count}},"success":true,"command":"{{command}}"{{body}}}
                    """);
            return Task.FromResult(Result.Success(response));
        }

        public IAsyncEnumerable<DapProtocolMessage> ReadNotificationsAsync(
            CancellationToken cancellationToken = default) =>
            EnumerateNotificationsAsync(cancellationToken);

        public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(0);
        }

        public void Terminate()
        {
            IsTerminated = true;
        }

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return ValueTask.CompletedTask;
        }

        private async IAsyncEnumerable<DapProtocolMessage> EnumerateNotificationsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (LiveNotifications is { } live)
            {
                await foreach (var notification in live.Reader.ReadAllAsync(cancellationToken))
                {
                    yield return notification;
                }

                yield break;
            }

            foreach (var notification in _notifications)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return notification;
                await Task.Yield();
            }
        }
    }

    private sealed class NullTransport : IDebugAdapterTransport
    {
        public Stream ReadStream => Stream.Null;

        public Stream WriteStream => Stream.Null;

        public TextReader ErrorReader => TextReader.Null;

        public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(0);
        }

        public void Terminate()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
