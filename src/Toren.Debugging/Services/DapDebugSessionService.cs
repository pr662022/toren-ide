using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Toren.Core.IO;
using Toren.Core.Results;
using Toren.Debugging.Contracts;
using Toren.Debugging.Models;
using Toren.Debugging.Protocol;

namespace Toren.Debugging.Services;

public sealed class DapDebugSessionService(
    IDebugAdapterLocator adapterLocator,
    IDebugAdapterTransportFactory transportFactory,
    IDebugAdapterClientFactory clientFactory) : IDebugSessionService
{
    private readonly IDebugAdapterLocator _adapterLocator = adapterLocator
        ?? throw new ArgumentNullException(nameof(adapterLocator));
    private readonly IDebugAdapterTransportFactory _transportFactory = transportFactory
        ?? throw new ArgumentNullException(nameof(transportFactory));
    private readonly IDebugAdapterClientFactory _clientFactory = clientFactory
        ?? throw new ArgumentNullException(nameof(clientFactory));

    private static readonly TimeSpan InitializedTimeout = TimeSpan.FromSeconds(10);

    public Task<Result<IDebugSession>> AttachAsync(
        int processId,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default) =>
        AttachAsync(processId, DebugSessionConfiguration.Empty, workingDirectory, cancellationToken);

    public Task<Result<IDebugSession>> AttachAsync(
        int processId,
        DebugSessionConfiguration configuration,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        ArgumentNullException.ThrowIfNull(configuration);
        return StartSessionAsync(
            "attach",
            new
            {
                name = "Attach .NET process",
                type = "coreclr",
                request = "attach",
                processId,
            },
            processId,
            configuration,
            // Without an initial configuration, keep the original sequence: the app sends
            // breakpoints right after attaching.
            waitForInitialized: !configuration.IsEmpty,
            workingDirectory,
            cancellationToken);
    }

    public Task<Result<IDebugSession>> LaunchAsync(
        DebugLaunchRequest request,
        DebugSessionConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Program);
        ArgumentNullException.ThrowIfNull(configuration);
        return StartSessionAsync(
            "launch",
            new
            {
                name = "Launch .NET program",
                type = "coreclr",
                request = "launch",
                program = request.Program,
                args = request.Arguments.ToArray(),
                cwd = request.WorkingDirectory,
                env = request.EnvironmentVariables,
                stopAtEntry = request.StopAtEntry,
            },
            processId: 0,
            configuration,
            waitForInitialized: true,
            request.WorkingDirectory,
            cancellationToken);
    }

    /// <summary>
    /// The DAP start-up sequence: initialize, then launch/attach, then — after the adapter's
    /// "initialized" event — breakpoints and exception filters, and finally configurationDone.
    /// </summary>
    private async Task<Result<IDebugSession>> StartSessionAsync(
        string startCommand,
        object startArguments,
        int processId,
        DebugSessionConfiguration configuration,
        bool waitForInitialized,
        string? workingDirectory,
        CancellationToken cancellationToken)
    {
        var adapterResult = _adapterLocator.Locate();
        if (adapterResult.IsFailure)
        {
            return Result.Failure<IDebugSession>(adapterResult.Error);
        }

        var transportResult = _transportFactory.Start(adapterResult.Value!, workingDirectory);
        if (transportResult.IsFailure)
        {
            return Result.Failure<IDebugSession>(transportResult.Error);
        }

        var client = _clientFactory.Create(transportResult.Value!);
        DapDebugSession? session = null;
        try
        {
            var initialize = await client.SendRequestAsync(
                "initialize",
                new
                {
                    clientID = "toren",
                    clientName = "Toren IDE",
                    adapterID = "coreclr",
                    pathFormat = "path",
                    linesStartAt1 = true,
                    columnsStartAt1 = true,
                    supportsVariableType = true,
                    supportsVariablePaging = true,
                },
                cancellationToken).ConfigureAwait(false);
            if (initialize.IsFailure)
            {
                return await FailAsync(client, initialize.Error).ConfigureAwait(false);
            }

            var capabilities = DapDebugCapabilitiesParser.ParseInitializeResponse(initialize.Value!.Payload);
            session = new DapDebugSession(processId, client, capabilities);
            var initialized = waitForInitialized ? session.WaitForInitializedAsync() : Task.CompletedTask;

            // Do not wait for the launch/attach response yet: an adapter may answer it only
            // after configurationDone, which comes later.
            var start = client.SendRequestAsync(startCommand, startArguments, cancellationToken);
            if (waitForInitialized)
            {
                var first = await Task.WhenAny(initialized, start).ConfigureAwait(false);
                if (first == start)
                {
                    var early = await start.ConfigureAwait(false);
                    if (early.IsFailure)
                    {
                        return await FailAsync(session, early.Error).ConfigureAwait(false);
                    }
                }

                // An adapter that never sends "initialized" must not block forever.
                await Task.WhenAny(initialized, Task.Delay(InitializedTimeout, cancellationToken)).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                await ApplyConfigurationAsync(session, configuration, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var started = await start.ConfigureAwait(false);
                if (started.IsFailure)
                {
                    return await FailAsync(session, started.Error).ConfigureAwait(false);
                }
            }

            var configurationDone = await client.SendRequestAsync(
                "configurationDone",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (configurationDone.IsFailure)
            {
                return await FailAsync(session, configurationDone.Error).ConfigureAwait(false);
            }

            var startResult = await start.ConfigureAwait(false);
            if (startResult.IsFailure)
            {
                return await FailAsync(session, startResult.Error).ConfigureAwait(false);
            }

            return Result.Success<IDebugSession>(session);
        }
        catch (OperationCanceledException)
        {
            if (session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
    }

    private static async Task ApplyConfigurationAsync(
        DapDebugSession session,
        DebugSessionConfiguration configuration,
        CancellationToken cancellationToken)
    {
        // Failures here are not fatal: the debug session still works, and the app re-applies
        // breakpoints afterwards and shows their state (for example "not verified").
        foreach (var source in configuration.Breakpoints)
        {
            await session.SetBreakpointsAsync(source.SourcePath, source.Breakpoints, cancellationToken)
                .ConfigureAwait(false);
        }

        if (configuration.ExceptionFilters.Count > 0)
        {
            await session.SetExceptionBreakpointsAsync(configuration.ExceptionFilters, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task<Result<IDebugSession>> FailAsync(IAsyncDisposable owner, OperationError error)
    {
        await owner.DisposeAsync().ConfigureAwait(false);
        return Result.Failure<IDebugSession>(error);
    }

    private sealed class DapDebugSession(
        int processId,
        IDebugAdapterClient client,
        DebugCapabilities capabilities) : IDebugSession
    {
        private const string EndedBeforeStopErrorCode = "debug.session.ended-before-stop";
        private const string InvalidBreakpointResponseErrorCode = "debug.session.invalid-breakpoints";
        private const string InvalidStopErrorCode = "debug.session.invalid-stop";
        private const string InvalidHitConditionErrorCode = "debug.session.invalid-hit-condition";

        private readonly IDebugAdapterClient _client = client;

        // Event pump: one reader of the adapter's notifications for the whole session.
        // Every event goes to all current subscribers; stop-related events are also queued
        // for WaitForStopAsync, so a stop is never lost while nobody is waiting.
        private readonly object _eventGate = new();
        private readonly List<Channel<DebugSessionEvent>> _subscribers = [];
        private readonly Channel<DebugSessionEvent> _stopEvents = Channel.CreateUnbounded<DebugSessionEvent>(
            new UnboundedChannelOptions { SingleWriter = true });
        private readonly CancellationTokenSource _pumpCancellation = new();
        private Task? _pump;
        private bool _pumpCompleted;

        // Hit counting done by Toren when the adapter cannot (netcoredbg): per source file,
        // the breakpoints that have a hit condition and how often each has been hit.
        private readonly object _hitGate = new();
        private readonly Dictionary<string, List<HitCounter>> _hitCountersBySource = new(FileSystemPath.Comparer);

        // Events that arrive before anyone subscribes are kept (up to a limit) for the first
        // subscriber, so e.g. the first output lines of a launched program are not lost.
        private const int BacklogLimit = 1000;
        private readonly Queue<DebugSessionEvent> _backlog = new();
        private bool _backlogDelivered;

        private readonly TaskCompletionSource _initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _processId = processId;
        private int _disconnected;
        private int _disposeState;

        /// <summary>The debuggee's process id; for a launched program it is set once the adapter reports it.</summary>
        public int ProcessId => Volatile.Read(ref _processId);

        public DebugCapabilities Capabilities { get; } = capabilities;

        public IAsyncEnumerable<DebugSessionEvent> ReadEventsAsync(
            CancellationToken cancellationToken = default)
        {
            // Register now (not on first MoveNext), so no event is missed between this call and enumeration.
            var subscriber = Channel.CreateUnbounded<DebugSessionEvent>(
                new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            lock (_eventGate)
            {
                if (!_backlogDelivered)
                {
                    _backlogDelivered = true;
                    foreach (var earlier in _backlog)
                    {
                        subscriber.Writer.TryWrite(earlier);
                    }

                    _backlog.Clear();
                }

                if (_pumpCompleted)
                {
                    subscriber.Writer.TryComplete();
                }
                else
                {
                    _subscribers.Add(subscriber);
                }
            }

            EnsurePumpStarted();
            return ReadSubscriberAsync(subscriber, cancellationToken);
        }

        public async Task<Result<DebugStopInfo>> WaitForStopAsync(
            CancellationToken cancellationToken = default)
        {
            EnsurePumpStarted();
            await foreach (var sessionEvent in _stopEvents.Reader
                .ReadAllAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                return sessionEvent switch
                {
                    DebugStoppedEvent { ThreadId: { } threadId } stopped =>
                        Result.Success(new DebugStopInfo(threadId, stopped.Reason)),
                    DebugStoppedEvent => Result.Failure<DebugStopInfo>(
                        OperationError.Create(
                            InvalidStopErrorCode,
                            "The debug adapter reported a stopped event without a valid thread id.")),
                    _ => Result.Failure<DebugStopInfo>(
                        OperationError.Create(
                            EndedBeforeStopErrorCode,
                            "The debuggee ended before the debugger reported a stopped thread.")),
                };
            }

            return Result.Failure<DebugStopInfo>(
                OperationError.Create(
                    EndedBeforeStopErrorCode,
                    "The debug adapter ended before reporting a stopped thread."));
        }

        public async Task<Result<bool>> SetExceptionBreakpointsAsync(
            IReadOnlyList<string> filters,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(filters);
            var response = await _client.SendRequestAsync(
                "setExceptionBreakpoints",
                new { filters = filters.ToArray() },
                cancellationToken).ConfigureAwait(false);
            return response.IsFailure
                ? Result.Failure<bool>(response.Error)
                : Result.Success(true);
        }

        public async Task<Result<DebugExceptionInfo>> GetExceptionInfoAsync(
            int threadId,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threadId);
            var response = await _client.SendRequestAsync(
                "exceptionInfo",
                new { threadId },
                cancellationToken).ConfigureAwait(false);
            return response.IsFailure
                ? Result.Failure<DebugExceptionInfo>(response.Error)
                : DapDebugInspectionParser.ParseExceptionInfo(response.Value!.Payload);
        }

        public async Task<Result<IReadOnlyList<DebugBreakpoint>>> SetBreakpointsAsync(
            string sourcePath,
            IReadOnlyList<DebugSourceBreakpoint> breakpoints,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
            ArgumentNullException.ThrowIfNull(breakpoints);
            var hitConditions = new DebugHitCondition?[breakpoints.Count];
            for (var index = 0; index < breakpoints.Count; index++)
            {
                var breakpoint = breakpoints[index];
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(breakpoint.Line);
                if (string.IsNullOrWhiteSpace(breakpoint.HitCondition))
                {
                    continue;
                }

                if (!DebugHitCondition.TryParse(breakpoint.HitCondition, out hitConditions[index]))
                {
                    return Result.Failure<IReadOnlyList<DebugBreakpoint>>(
                        OperationError.Create(
                            InvalidHitConditionErrorCode,
                            $"'{breakpoint.HitCondition}' is not a valid hit count. Use for example 5, >= 5 or % 5."));
                }
            }

            // Send hit conditions only to adapters that support them; otherwise Toren counts itself.
            var adapterCountsHits = Capabilities.SupportsHitConditionalBreakpoints;
            var response = await _client.SendRequestAsync(
                "setBreakpoints",
                new
                {
                    source = new { path = sourcePath },
                    breakpoints = breakpoints
                        .Select(breakpoint => new
                        {
                            line = breakpoint.Line,
                            condition = breakpoint.Condition,
                            hitCondition = adapterCountsHits ? breakpoint.HitCondition : null,
                        })
                        .ToArray(),
                    sourceModified = false,
                },
                cancellationToken).ConfigureAwait(false);
            if (response.IsFailure)
            {
                return Result.Failure<IReadOnlyList<DebugBreakpoint>>(response.Error);
            }

            var parsed = ParseBreakpoints(response.Value!.Payload, breakpoints);
            if (parsed.IsSuccess && !adapterCountsHits)
            {
                UpdateHitCounters(sourcePath, breakpoints, hitConditions, parsed.Value!);
            }

            return parsed;
        }

        public async Task<Result<IReadOnlyList<DebugThread>>> GetThreadsAsync(
            CancellationToken cancellationToken = default)
        {
            var response = await _client.SendRequestAsync(
                "threads",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return response.IsFailure
                ? Result.Failure<IReadOnlyList<DebugThread>>(response.Error)
                : DapDebugInspectionParser.ParseThreads(response.Value!.Payload);
        }

        public async Task<Result<IReadOnlyList<DebugStackFrame>>> GetStackTraceAsync(
            int threadId,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threadId);
            var response = await _client.SendRequestAsync(
                "stackTrace",
                new
                {
                    threadId,
                    startFrame = 0,
                    levels = 0,
                },
                cancellationToken).ConfigureAwait(false);
            return response.IsFailure
                ? Result.Failure<IReadOnlyList<DebugStackFrame>>(response.Error)
                : DapDebugInspectionParser.ParseStackTrace(response.Value!.Payload);
        }

        public async Task<Result<IReadOnlyList<DebugScope>>> GetScopesAsync(
            int frameId,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(frameId);
            var response = await _client.SendRequestAsync(
                "scopes",
                new { frameId },
                cancellationToken).ConfigureAwait(false);
            return response.IsFailure
                ? Result.Failure<IReadOnlyList<DebugScope>>(response.Error)
                : DapDebugInspectionParser.ParseScopes(response.Value!.Payload);
        }

        public Task<Result<IReadOnlyList<DebugVariable>>> GetVariablesAsync(
            int variablesReference,
            CancellationToken cancellationToken = default) =>
            GetVariablesAsync(variablesReference, page: null, cancellationToken);

        public async Task<Result<IReadOnlyList<DebugVariable>>> GetVariablesAsync(
            int variablesReference,
            DebugVariablePage? page,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(variablesReference);
            if (page is not null)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(page.Start);
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(page.Count);
            }

            // DAP paging: only the indexed (or named) children in [start, start + count).
            var response = await _client.SendRequestAsync(
                "variables",
                new
                {
                    variablesReference,
                    filter = page?.Filter switch
                    {
                        DebugVariableFilter.Named => "named",
                        DebugVariableFilter.Indexed => "indexed",
                        _ => null,
                    },
                    start = page?.Start,
                    count = page?.Count,
                },
                cancellationToken).ConfigureAwait(false);
            if (response.IsFailure)
            {
                return Result.Failure<IReadOnlyList<DebugVariable>>(response.Error);
            }

            var variables = DapDebugInspectionParser.ParseVariables(response.Value!.Payload);
            if (page is null || variables.IsFailure || variables.Value!.Count <= page.Count)
            {
                return variables;
            }

            // An adapter that ignores paging returns all children from the first one;
            // cut out the requested slice so the UI never shows more than one page.
            return Result.Success<IReadOnlyList<DebugVariable>>(
                variables.Value.Skip(page.Start).Take(page.Count).ToArray());
        }

        public async Task<Result<DebugEvaluationResult>> EvaluateAsync(
            string expression,
            int? frameId = null,
            DebugEvaluationContext context = DebugEvaluationContext.Watch,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(expression);
            if (frameId.HasValue)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(frameId.Value);
            }

            var response = await _client.SendRequestAsync(
                "evaluate",
                new
                {
                    expression,
                    frameId,
                    context = GetEvaluationContext(context),
                },
                cancellationToken).ConfigureAwait(false);
            return response.IsFailure
                ? Result.Failure<DebugEvaluationResult>(response.Error)
                : DapDebugInspectionParser.ParseEvaluation(response.Value!.Payload);
        }

        public Task<Result<bool>> ContinueAsync(
            int threadId,
            CancellationToken cancellationToken = default) =>
            SendThreadCommandAsync("continue", threadId, cancellationToken);

        public Task<Result<bool>> PauseAsync(
            int threadId,
            CancellationToken cancellationToken = default) =>
            SendThreadCommandAsync("pause", threadId, cancellationToken);

        public Task<Result<bool>> StepOverAsync(
            int threadId,
            CancellationToken cancellationToken = default) =>
            SendThreadCommandAsync("next", threadId, cancellationToken);

        public Task<Result<bool>> StepIntoAsync(
            int threadId,
            CancellationToken cancellationToken = default) =>
            SendThreadCommandAsync("stepIn", threadId, cancellationToken);

        public Task<Result<bool>> StepOutAsync(
            int threadId,
            CancellationToken cancellationToken = default) =>
            SendThreadCommandAsync("stepOut", threadId, cancellationToken);

        public async Task<Result<bool>> RunToCursorAsync(
            int threadId,
            string sourcePath,
            int line,
            int? column = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threadId);
            ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(line);
            if (column.HasValue)
            {
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(column.Value);
            }

            var targets = await _client.SendRequestAsync(
                "gotoTargets",
                new
                {
                    source = new { path = sourcePath },
                    line,
                    column,
                },
                cancellationToken).ConfigureAwait(false);
            if (targets.IsFailure)
            {
                return Result.Failure<bool>(targets.Error);
            }

            var targetId = DapDebugInspectionParser.ParseGotoTargetId(targets.Value!.Payload);
            if (targetId.IsFailure)
            {
                return Result.Failure<bool>(targetId.Error);
            }

            var goTo = await _client.SendRequestAsync(
                "goto",
                new
                {
                    threadId,
                    targetId = targetId.Value,
                },
                cancellationToken).ConfigureAwait(false);
            return goTo.IsFailure
                ? Result.Failure<bool>(goTo.Error)
                : Result.Success(true);
        }

        public async Task<Result<bool>> RestartAsync(CancellationToken cancellationToken = default)
        {
            var response = await _client.SendRequestAsync(
                "restart",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return response.IsFailure
                ? Result.Failure<bool>(response.Error)
                : Result.Success(true);
        }

        public Task<Result<bool>> StopAsync(CancellationToken cancellationToken = default) =>
            DisconnectCoreAsync(terminateDebuggee: true, cancellationToken);

        public Task<Result<bool>> DisconnectAsync(CancellationToken cancellationToken = default) =>
            DisconnectCoreAsync(terminateDebuggee: false, cancellationToken);

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposeState, 1) != 0)
            {
                return;
            }

            await _pumpCancellation.CancelAsync().ConfigureAwait(false);
            if (Volatile.Read(ref _disconnected) == 0)
            {
                _client.Terminate();
            }

            await _client.DisposeAsync().ConfigureAwait(false);

            Task? pump;
            lock (_eventGate)
            {
                pump = _pump;
            }

            if (pump is not null)
            {
                await pump.ConfigureAwait(false);
            }

            CompleteEventStreams();
            _pumpCancellation.Dispose();
        }

        /// <summary>Completes when the adapter reports "initialized" (or its event stream ends).</summary>
        public Task WaitForInitializedAsync()
        {
            EnsurePumpStarted();
            return _initialized.Task;
        }

        private void EnsurePumpStarted()
        {
            var completeNow = false;
            lock (_eventGate)
            {
                if (_pump is not null || _pumpCompleted)
                {
                    return;
                }

                if (Volatile.Read(ref _disposeState) != 0)
                {
                    completeNow = true;
                }
                else
                {
                    // Task.Run: the pump must not start running inside this lock.
                    _pump = Task.Run(() => PumpAsync(_pumpCancellation.Token));
                }
            }

            if (completeNow)
            {
                CompleteEventStreams();
            }
        }

        private async Task PumpAsync(CancellationToken cancellationToken)
        {
            try
            {
                await foreach (var message in _client
                    .ReadNotificationsAsync(cancellationToken)
                    .ConfigureAwait(false))
                {
                    if (message.Kind != DapProtocolMessageKind.Event)
                    {
                        continue;
                    }

                    var sessionEvent = DapDebugEventParser.Parse(message);
                    if (sessionEvent is DebugOtherEvent { EventName: "initialized" })
                    {
                        _initialized.TrySetResult();
                    }
                    else if (sessionEvent is DebugProcessEvent { ProcessId: { } reportedProcessId })
                    {
                        Volatile.Write(ref _processId, reportedProcessId);
                    }

                    if (sessionEvent is DebugStoppedEvent { ThreadId: { } threadId, Reason: "breakpoint" } stopped
                        && HasHitCounters()
                        && await ResumeIfHitConditionNotMetAsync(stopped, threadId, cancellationToken)
                            .ConfigureAwait(false))
                    {
                        // Toren counted this hit and resumed; nobody needs to see the stop.
                        continue;
                    }

                    if (sessionEvent is DebugStoppedEvent or DebugExitedEvent or DebugTerminatedEvent)
                    {
                        _stopEvents.Writer.TryWrite(sessionEvent);
                    }

                    Publish(sessionEvent);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The session is being disposed.
            }
            catch (ObjectDisposedException)
            {
                // The client was disposed before the pump started reading.
            }
            finally
            {
                CompleteEventStreams();
            }
        }

        private bool HasHitCounters()
        {
            lock (_hitGate)
            {
                return _hitCountersBySource.Count > 0;
            }
        }

        private void UpdateHitCounters(
            string sourcePath,
            IReadOnlyList<DebugSourceBreakpoint> requested,
            DebugHitCondition?[] hitConditions,
            IReadOnlyList<DebugBreakpoint> resolved)
        {
            var key = Path.GetFullPath(sourcePath);
            lock (_hitGate)
            {
                _hitCountersBySource.TryGetValue(key, out var previous);
                var counters = new List<HitCounter>();
                for (var index = 0; index < requested.Count; index++)
                {
                    if (hitConditions[index] is not { } condition)
                    {
                        continue;
                    }

                    var line = index < resolved.Count && resolved[index].Line > 0
                        ? resolved[index].Line
                        : requested[index].Line;
                    var id = index < resolved.Count ? resolved[index].Id : null;

                    // Re-sending the same breakpoint (e.g. when another one in the file changes)
                    // keeps its hit count; a new or changed hit condition starts from zero.
                    var hits = previous?.FirstOrDefault(counter =>
                        counter.Line == line && counter.Condition == condition)?.Hits ?? 0;
                    counters.Add(new HitCounter(id, line, condition) { Hits = hits });
                }

                if (counters.Count == 0)
                {
                    _hitCountersBySource.Remove(key);
                }
                else
                {
                    _hitCountersBySource[key] = counters;
                }
            }
        }

        /// <summary>
        /// Counts a breakpoint hit. Returns true when the hit condition is not met yet and the
        /// debuggee was resumed, so the stop must not be shown.
        /// </summary>
        private async Task<bool> ResumeIfHitConditionNotMetAsync(
            DebugStoppedEvent stopped,
            int threadId,
            CancellationToken cancellationToken)
        {
            var counter = stopped.HitBreakpointIds.Count > 0
                ? FindHitCounter(stopped.HitBreakpointIds)
                : await FindHitCounterAtTopFrameAsync(threadId, cancellationToken).ConfigureAwait(false);
            if (counter is null)
            {
                return false;
            }

            bool conditionMet;
            lock (_hitGate)
            {
                counter.Hits++;
                conditionMet = counter.Condition.IsMet(counter.Hits);
            }

            if (conditionMet)
            {
                return false;
            }

            var resumed = await _client.SendRequestAsync(
                "continue",
                new { threadId },
                cancellationToken).ConfigureAwait(false);

            // If resuming failed, show the stop rather than leave the debuggee silently paused.
            return resumed.IsSuccess;
        }

        private HitCounter? FindHitCounter(IReadOnlyList<int> breakpointIds)
        {
            lock (_hitGate)
            {
                return _hitCountersBySource.Values
                    .SelectMany(static counters => counters)
                    .FirstOrDefault(counter => counter.BreakpointId is { } id && breakpointIds.Contains(id));
            }
        }

        private async Task<HitCounter?> FindHitCounterAtTopFrameAsync(
            int threadId,
            CancellationToken cancellationToken)
        {
            // netcoredbg does not report which breakpoint was hit, so use where the thread stopped.
            var response = await _client.SendRequestAsync(
                "stackTrace",
                new { threadId, startFrame = 0, levels = 1 },
                cancellationToken).ConfigureAwait(false);
            if (response.IsFailure)
            {
                return null;
            }

            var frames = DapDebugInspectionParser.ParseStackTrace(response.Value!.Payload);
            if (frames.IsFailure
                || frames.Value!.Count == 0
                || frames.Value[0] is not { SourcePath: { } sourcePath, Line: { } line })
            {
                return null;
            }

            lock (_hitGate)
            {
                return _hitCountersBySource.TryGetValue(Path.GetFullPath(sourcePath), out var counters)
                    ? counters.FirstOrDefault(counter => counter.Line == line)
                    : null;
            }
        }

        private void Publish(DebugSessionEvent sessionEvent)
        {
            lock (_eventGate)
            {
                if (!_backlogDelivered)
                {
                    _backlog.Enqueue(sessionEvent);
                    if (_backlog.Count > BacklogLimit)
                    {
                        _backlog.Dequeue();
                    }

                    return;
                }

                foreach (var subscriber in _subscribers)
                {
                    subscriber.Writer.TryWrite(sessionEvent);
                }
            }
        }

        private void CompleteEventStreams()
        {
            _initialized.TrySetResult();
            lock (_eventGate)
            {
                _pumpCompleted = true;
                _stopEvents.Writer.TryComplete();
                foreach (var subscriber in _subscribers)
                {
                    subscriber.Writer.TryComplete();
                }
            }
        }

        private async IAsyncEnumerable<DebugSessionEvent> ReadSubscriberAsync(
            Channel<DebugSessionEvent> subscriber,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            try
            {
                await foreach (var sessionEvent in subscriber.Reader
                    .ReadAllAsync(cancellationToken)
                    .ConfigureAwait(false))
                {
                    yield return sessionEvent;
                }
            }
            finally
            {
                lock (_eventGate)
                {
                    _subscribers.Remove(subscriber);
                }
            }
        }

        private async Task<Result<bool>> DisconnectCoreAsync(
            bool terminateDebuggee,
            CancellationToken cancellationToken)
        {
            var response = await _client.SendRequestAsync(
                "disconnect",
                new
                {
                    restart = false,
                    terminateDebuggee,
                },
                cancellationToken).ConfigureAwait(false);
            if (response.IsFailure)
            {
                return Result.Failure<bool>(response.Error);
            }

            Interlocked.Exchange(ref _disconnected, 1);
            return Result.Success(true);
        }

        private async Task<Result<bool>> SendThreadCommandAsync(
            string command,
            int threadId,
            CancellationToken cancellationToken)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threadId);
            var response = await _client.SendRequestAsync(
                command,
                new { threadId },
                cancellationToken).ConfigureAwait(false);
            return response.IsFailure
                ? Result.Failure<bool>(response.Error)
                : Result.Success(true);
        }

        private static string GetEvaluationContext(DebugEvaluationContext context) => context switch
        {
            DebugEvaluationContext.Watch => "watch",
            DebugEvaluationContext.Repl => "repl",
            DebugEvaluationContext.Hover => "hover",
            _ => throw new ArgumentOutOfRangeException(nameof(context)),
        };

        private sealed class HitCounter(int? breakpointId, int line, DebugHitCondition condition)
        {
            public int? BreakpointId { get; } = breakpointId;

            public int Line { get; } = line;

            public DebugHitCondition Condition { get; } = condition;

            public int Hits { get; set; }
        }

        private static Result<IReadOnlyList<DebugBreakpoint>> ParseBreakpoints(
            string payload,
            IReadOnlyList<DebugSourceBreakpoint> requestedBreakpoints)
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (!root.TryGetProperty("body", out var body)
                || body.ValueKind != JsonValueKind.Object
                || !body.TryGetProperty("breakpoints", out var breakpointsElement)
                || breakpointsElement.ValueKind != JsonValueKind.Array)
            {
                return Result.Failure<IReadOnlyList<DebugBreakpoint>>(
                    OperationError.Create(
                        InvalidBreakpointResponseErrorCode,
                        "The debug adapter returned an invalid setBreakpoints response."));
            }

            var parsed = new List<DebugBreakpoint>();
            var index = 0;
            foreach (var element in breakpointsElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object
                    || !element.TryGetProperty("verified", out var verifiedProperty)
                    || verifiedProperty.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return Result.Failure<IReadOnlyList<DebugBreakpoint>>(
                        OperationError.Create(
                            InvalidBreakpointResponseErrorCode,
                            "The debug adapter returned a breakpoint without a verification state."));
                }

                int? id = element.TryGetProperty("id", out var idProperty)
                    && idProperty.TryGetInt32(out var parsedId)
                        ? parsedId
                        : null;
                var line = element.TryGetProperty("line", out var lineProperty)
                    && lineProperty.TryGetInt32(out var parsedLine)
                    && parsedLine > 0
                        ? parsedLine
                        : index < requestedBreakpoints.Count
                            ? requestedBreakpoints[index].Line
                            : 0;
                var message = element.TryGetProperty("message", out var messageProperty)
                    && messageProperty.ValueKind == JsonValueKind.String
                        ? messageProperty.GetString()
                        : null;
                parsed.Add(new DebugBreakpoint(id, verifiedProperty.GetBoolean(), line, message));
                index++;
            }

            return Result.Success<IReadOnlyList<DebugBreakpoint>>(parsed);
        }
    }
}
