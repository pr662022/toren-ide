using Toren.Core.Results;
using Toren.Debugging.Contracts;
using Toren.Debugging.Models;

namespace Toren.App.Debugging.Services;

public sealed class DebugSessionCoordinator(IDebugSessionService sessionService) : IAsyncDisposable
{
    private const string NoActiveSessionErrorCode = "debug.session.not-active";

    private readonly IDebugSessionService _sessionService = sessionService
        ?? throw new ArgumentNullException(nameof(sessionService));
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IDebugSession? _session;
    private CancellationTokenSource? _eventListening;
    private int _stoppedThreadId;
    private bool _disposed;

    public event EventHandler? StateChanged;

    /// <summary>The adapter reported a stop. Raised on a background thread.</summary>
    public event EventHandler<DebugStopInfo>? Stopped;

    /// <summary>The adapter reported output text. Raised on a background thread.</summary>
    public event EventHandler<DebugOutputEvent>? OutputReceived;

    public bool IsAttached => _session is not null;

    public int? ProcessId => _session?.ProcessId;

    /// <summary>What the attached adapter supports; nothing when no session is attached.</summary>
    public DebugCapabilities Capabilities => _session?.Capabilities ?? DebugCapabilities.None;

    public int? StoppedThreadId
    {
        get
        {
            var threadId = Volatile.Read(ref _stoppedThreadId);
            return threadId > 0 ? threadId : null;
        }
    }

    public Task<Result<bool>> AttachAsync(
        int processId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        return StartSessionAsync(
            token => _sessionService.AttachAsync(processId, cancellationToken: token),
            cancellationToken);
    }

    /// <summary>Starts a program under the debugger, replacing any current session.</summary>
    public Task<Result<bool>> LaunchAsync(
        DebugLaunchRequest request,
        DebugSessionConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(configuration);
        return StartSessionAsync(
            token => _sessionService.LaunchAsync(request, configuration, token),
            cancellationToken);
    }

    private async Task<Result<bool>> StartSessionAsync(
        Func<CancellationToken, Task<Result<IDebugSession>>> start,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DisposeSessionAsync().ConfigureAwait(false);
            var started = await start(cancellationToken).ConfigureAwait(false);
            if (started.IsFailure)
            {
                return Result.Failure<bool>(started.Error);
            }

            _session = started.Value;
            Interlocked.Exchange(ref _stoppedThreadId, 0);
            StartListening(started.Value!);
            NotifyStateChanged();
            return Result.Success(true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Result<DebugStopInfo>> WaitForStopAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        IDebugSession? session;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            session = _session;
        }
        finally
        {
            _gate.Release();
        }

        if (session is null)
        {
            return NoActiveSession<DebugStopInfo>();
        }

        var stopped = await session.WaitForStopAsync(cancellationToken).ConfigureAwait(false);
        if (stopped.IsSuccess)
        {
            Interlocked.Exchange(ref _stoppedThreadId, stopped.Value!.ThreadId);
            NotifyStateChanged();
        }

        return stopped;
    }

    public Task<Result<IReadOnlyList<DebugBreakpoint>>> SetBreakpointsAsync(
        string sourcePath,
        IReadOnlyList<DebugSourceBreakpoint> breakpoints,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(breakpoints);
        return WithSessionAsync(
            session => session.SetBreakpointsAsync(sourcePath, breakpoints, cancellationToken),
            cancellationToken);
    }

    public Task<Result<bool>> SetExceptionBreakpointsAsync(
        IReadOnlyList<string> filters,
        CancellationToken cancellationToken = default) =>
        WithSessionAsync(
            session => session.SetExceptionBreakpointsAsync(filters, cancellationToken),
            cancellationToken);

    public Task<Result<DebugExceptionInfo>> GetExceptionInfoAsync(
        int threadId,
        CancellationToken cancellationToken = default) =>
        WithSessionAsync(
            session => session.GetExceptionInfoAsync(threadId, cancellationToken),
            cancellationToken);

    public Task<Result<IReadOnlyList<DebugThread>>> GetThreadsAsync(
        CancellationToken cancellationToken = default) =>
        WithSessionAsync(
            session => session.GetThreadsAsync(cancellationToken),
            cancellationToken);

    public Task<Result<IReadOnlyList<DebugStackFrame>>> GetStackTraceAsync(
        int threadId,
        CancellationToken cancellationToken = default) =>
        WithSessionAsync(
            session => session.GetStackTraceAsync(threadId, cancellationToken),
            cancellationToken);

    public Task<Result<IReadOnlyList<DebugScope>>> GetScopesAsync(
        int frameId,
        CancellationToken cancellationToken = default) =>
        WithSessionAsync(
            session => session.GetScopesAsync(frameId, cancellationToken),
            cancellationToken);

    public Task<Result<IReadOnlyList<DebugVariable>>> GetVariablesAsync(
        int variablesReference,
        CancellationToken cancellationToken = default) =>
        WithSessionAsync(
            session => session.GetVariablesAsync(variablesReference, cancellationToken),
            cancellationToken);

    public Task<Result<IReadOnlyList<DebugVariable>>> GetVariablesAsync(
        int variablesReference,
        DebugVariablePage? page,
        CancellationToken cancellationToken = default) =>
        WithSessionAsync(
            session => session.GetVariablesAsync(variablesReference, page, cancellationToken),
            cancellationToken);

    public Task<Result<DebugEvaluationResult>> EvaluateAsync(
        string expression,
        int? frameId = null,
        DebugEvaluationContext context = DebugEvaluationContext.Watch,
        CancellationToken cancellationToken = default) =>
        WithSessionAsync(
            session => session.EvaluateAsync(expression, frameId, context, cancellationToken),
            cancellationToken);

    public Task<Result<bool>> ContinueAsync(
        int threadId,
        CancellationToken cancellationToken = default) =>
        ResumeAsync(
            session => session.ContinueAsync(threadId, cancellationToken),
            cancellationToken);

    public Task<Result<bool>> PauseAsync(
        int threadId,
        CancellationToken cancellationToken = default) =>
        WithSessionAsync(
            session => session.PauseAsync(threadId, cancellationToken),
            cancellationToken);

    public Task<Result<bool>> StepOverAsync(
        int threadId,
        CancellationToken cancellationToken = default) =>
        ResumeAsync(
            session => session.StepOverAsync(threadId, cancellationToken),
            cancellationToken);

    public Task<Result<bool>> StepIntoAsync(
        int threadId,
        CancellationToken cancellationToken = default) =>
        ResumeAsync(
            session => session.StepIntoAsync(threadId, cancellationToken),
            cancellationToken);

    public Task<Result<bool>> StepOutAsync(
        int threadId,
        CancellationToken cancellationToken = default) =>
        ResumeAsync(
            session => session.StepOutAsync(threadId, cancellationToken),
            cancellationToken);

    public Task<Result<bool>> RunToCursorAsync(
        int threadId,
        string sourcePath,
        int line,
        int? column = null,
        CancellationToken cancellationToken = default) =>
        ResumeAsync(
            session => session.RunToCursorAsync(
                threadId,
                sourcePath,
                line,
                column,
                cancellationToken),
            cancellationToken);

    public Task<Result<bool>> RestartAsync(CancellationToken cancellationToken = default) =>
        ResumeAsync(
            session => session.RestartAsync(cancellationToken),
            cancellationToken);

    public async Task<Result<bool>> StopAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_session is null)
            {
                return NoActiveSession<bool>();
            }

            var stopped = await _session.StopAsync(cancellationToken).ConfigureAwait(false);
            if (stopped.IsFailure)
            {
                return stopped;
            }

            await DisposeSessionAsync().ConfigureAwait(false);
            Interlocked.Exchange(ref _stoppedThreadId, 0);
            NotifyStateChanged();
            return stopped;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Result<bool>> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_session is null)
            {
                return Result.Success(true);
            }

            var disconnected = await _session.DisconnectAsync(cancellationToken).ConfigureAwait(false);
            await DisposeSessionAsync().ConfigureAwait(false);
            Interlocked.Exchange(ref _stoppedThreadId, 0);
            NotifyStateChanged();
            return disconnected;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Interlocked.Exchange(ref _stoppedThreadId, 0);
            await DisposeSessionAsync().ConfigureAwait(false);
            NotifyStateChanged();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async Task<Result<bool>> ResumeAsync(
        Func<IDebugSession, Task<Result<bool>>> action,
        CancellationToken cancellationToken)
    {
        // Mark the debuggee as running BEFORE sending the command. A fast step can produce the next
        // "stopped" event before the command's response is processed; clearing afterwards would
        // overwrite that newer stop and leave the UI thinking the debuggee is running.
        var previousThreadId = Interlocked.Exchange(ref _stoppedThreadId, 0);
        var result = await WithSessionAsync(action, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            // Still paused: restore, unless a newer stop has arrived in the meantime.
            Interlocked.CompareExchange(ref _stoppedThreadId, previousThreadId, 0);
        }

        NotifyStateChanged();
        return result;
    }

    private void StartListening(IDebugSession session)
    {
        var cancellation = new CancellationTokenSource();
        _eventListening = cancellation;

        // Subscribe synchronously so no event between attach and the first read is missed.
        var events = session.ReadEventsAsync(cancellation.Token);
        _ = Task.Run(() => ListenAsync(session, events, cancellation.Token));
    }

    private async Task ListenAsync(
        IDebugSession session,
        IAsyncEnumerable<DebugSessionEvent> events,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var sessionEvent in events.ConfigureAwait(false))
            {
                if (!ReferenceEquals(Volatile.Read(ref _session), session))
                {
                    return;
                }

                switch (sessionEvent)
                {
                    case DebugStoppedEvent { ThreadId: { } threadId } stopped:
                        Interlocked.Exchange(ref _stoppedThreadId, threadId);
                        Stopped?.Invoke(this, new DebugStopInfo(threadId, stopped.Reason));
                        NotifyStateChanged();
                        break;

                    case DebugContinuedEvent:
                        if (Interlocked.Exchange(ref _stoppedThreadId, 0) != 0)
                        {
                            NotifyStateChanged();
                        }

                        break;

                    case DebugOutputEvent output when output.Category != "telemetry":
                        OutputReceived?.Invoke(this, output);
                        break;

                    case DebugTerminatedEvent:
                        await EndSessionAfterTerminationAsync(session).ConfigureAwait(false);
                        return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The session was replaced, stopped or disposed.
        }
    }

    private async Task EndSessionAfterTerminationAsync(IDebugSession session)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            // Stop/Disconnect may already have ended this session while we waited for the gate.
            if (!ReferenceEquals(_session, session))
            {
                return;
            }

            await DisposeSessionAsync().ConfigureAwait(false);
            Interlocked.Exchange(ref _stoppedThreadId, 0);
        }
        finally
        {
            _gate.Release();
        }

        NotifyStateChanged();
    }

    private async Task<Result<T>> WithSessionAsync<T>(
        Func<IDebugSession, Task<Result<T>>> action,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(action);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _session is null
                ? NoActiveSession<T>()
                : await action(_session).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static Result<T> NoActiveSession<T>() =>
        Result.Failure<T>(
            OperationError.Create(
                NoActiveSessionErrorCode,
                "No debug session is currently attached."));

    private async ValueTask DisposeSessionAsync()
    {
        if (_session is null)
        {
            return;
        }

        var session = _session;
        Volatile.Write(ref _session, null);
        if (_eventListening is { } listening)
        {
            _eventListening = null;
            await listening.CancelAsync().ConfigureAwait(false);
            listening.Dispose();
        }

        await session.DisposeAsync().ConfigureAwait(false);
    }

    private void NotifyStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
}
