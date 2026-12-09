using Toren.Core.Results;
using Toren.Debugging.Models;

namespace Toren.Debugging.Contracts;

public interface IDebugSession : IAsyncDisposable
{
    int ProcessId { get; }

    /// <summary>
    /// Features the adapter reported in its "initialize" response.
    /// The default keeps simple test doubles compiling; real sessions override it.
    /// </summary>
    DebugCapabilities Capabilities => DebugCapabilities.None;

    Task<Result<DebugStopInfo>> WaitForStopAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Every event the adapter reports from now on (stopped, continued, thread, output, ...).
    /// Several callers can listen at the same time; each receives all events from the moment it subscribes.
    /// Events are buffered by the adapter client until the first listener (or <see cref="WaitForStopAsync"/>)
    /// starts reading, so subscribe right after attaching to see everything. Enumerate the result or
    /// cancel the token, otherwise the subscription stays open until the session ends.
    /// </summary>
    IAsyncEnumerable<DebugSessionEvent> ReadEventsAsync(CancellationToken cancellationToken = default) =>
        NoDebugSessionEvents.ReadAsync(cancellationToken);

    /// <summary>
    /// Enables exception breakpoints by filter id (see <see cref="DebugCapabilities.ExceptionFilters"/>);
    /// an empty list disables them. Implementations without exception breakpoints ignore the call.
    /// </summary>
    Task<Result<bool>> SetExceptionBreakpointsAsync(
        IReadOnlyList<string> filters,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Success(true));

    /// <summary>Details of the exception a thread stopped on.</summary>
    Task<Result<DebugExceptionInfo>> GetExceptionInfoAsync(
        int threadId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Failure<DebugExceptionInfo>(
            OperationError.Create("debug.session.exception-info-unsupported", "This debugger cannot describe exceptions.")));

    Task<Result<IReadOnlyList<DebugBreakpoint>>> SetBreakpointsAsync(
        string sourcePath,
        IReadOnlyList<DebugSourceBreakpoint> breakpoints,
        CancellationToken cancellationToken = default);

    /// <summary>All threads of the debuggee. Implementations without thread support return none.</summary>
    Task<Result<IReadOnlyList<DebugThread>>> GetThreadsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<DebugThread>>([]));

    Task<Result<IReadOnlyList<DebugStackFrame>>> GetStackTraceAsync(
        int threadId,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<DebugScope>>> GetScopesAsync(
        int frameId,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<DebugVariable>>> GetVariablesAsync(
        int variablesReference,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Children of a variable, optionally only one page of a large collection's elements.
    /// Implementations without paging return all children.
    /// </summary>
    Task<Result<IReadOnlyList<DebugVariable>>> GetVariablesAsync(
        int variablesReference,
        DebugVariablePage? page,
        CancellationToken cancellationToken = default) =>
        GetVariablesAsync(variablesReference, cancellationToken);

    Task<Result<DebugEvaluationResult>> EvaluateAsync(
        string expression,
        int? frameId = null,
        DebugEvaluationContext context = DebugEvaluationContext.Watch,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> ContinueAsync(int threadId, CancellationToken cancellationToken = default);

    Task<Result<bool>> PauseAsync(int threadId, CancellationToken cancellationToken = default);

    Task<Result<bool>> StepOverAsync(int threadId, CancellationToken cancellationToken = default);

    Task<Result<bool>> StepIntoAsync(int threadId, CancellationToken cancellationToken = default);

    Task<Result<bool>> StepOutAsync(int threadId, CancellationToken cancellationToken = default);

    Task<Result<bool>> RunToCursorAsync(
        int threadId,
        string sourcePath,
        int line,
        int? column = null,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> RestartAsync(CancellationToken cancellationToken = default);

    Task<Result<bool>> StopAsync(CancellationToken cancellationToken = default);

    Task<Result<bool>> DisconnectAsync(CancellationToken cancellationToken = default);
}
