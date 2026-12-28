using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Toren.App.Debugging.Services;
using Toren.Core.IO;
using Toren.Core.Results;
using Toren.Debugging.Models;

namespace Toren.App.Debugging.ViewModels;

public sealed partial class DebugSessionViewModel(DebugSessionCoordinator coordinator) : ObservableObject
{
    private static readonly StringComparer PathComparer = FileSystemPath.Comparer;

    private readonly DebugSessionCoordinator _coordinator = coordinator
        ?? throw new ArgumentNullException(nameof(coordinator));
    private readonly Dictionary<string, List<BreakpointDefinition>> _breakpointsBySource =
        new(PathComparer);
    private int _lastThreadId;

    // Incremented whenever the paused state is cleared or refreshed. A refresh that finds the
    // number changed after an await was overtaken by a newer stop or a resume, and gives up.
    private int _refreshGeneration;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEvaluate))]
    private DebugStackFrame? _selectedFrame;

    [ObservableProperty]
    private string _statusText = "No debug session.";

    [ObservableProperty]
    private string _watchExpression = string.Empty;

    [ObservableProperty]
    private string _consoleExpression = string.Empty;

    [ObservableProperty]
    private string _breakpointCondition = string.Empty;

    [ObservableProperty]
    private string _breakpointHitCondition = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasException))]
    [NotifyPropertyChangedFor(nameof(ExceptionTypeText))]
    [NotifyPropertyChangedFor(nameof(ExceptionMessageText))]
    private DebugExceptionInfo? _currentException;

    // The user's exception filter choices, kept across debug sessions.
    private readonly Dictionary<string, bool> _exceptionFilterChoices = new(StringComparer.Ordinal);

    public ObservableCollection<DebugThreadItemViewModel> Threads { get; } = new();

    public ObservableCollection<DebugExceptionFilterItemViewModel> ExceptionFilters { get; } = new();

    public bool HasExceptionFilters => ExceptionFilters.Count > 0;

    public bool HasException => CurrentException is not null;

    public string? ExceptionTypeText => CurrentException is null ? null : $"Exception: {CurrentException.DisplayType}";

    public string? ExceptionMessageText => CurrentException?.DisplayMessage;

    public ObservableCollection<DebugStackFrame> StackFrames { get; } = new();

    public ObservableCollection<DebugLocalItemViewModel> Locals { get; } = new();

    public ObservableCollection<DebugWatchItemViewModel> Watches { get; } = new();

    public ObservableCollection<DebugBreakpointItemViewModel> Breakpoints { get; } = new();

    public ObservableCollection<DebugConsoleLineViewModel> ConsoleLines { get; } = new();

    public bool IsAttached => _coordinator.IsAttached;

    public bool IsStopped => _coordinator.StoppedThreadId.HasValue;

    public bool CanContinue => IsStopped && _lastThreadId > 0;

    public bool CanPause => IsAttached && !IsStopped && _lastThreadId > 0;

    public bool CanStep => CanContinue;

    public bool CanRestart => IsAttached;

    public bool CanStop => IsAttached;

    public bool CanRunToCursor => CanContinue;

    public bool CanEvaluate => IsStopped && SelectedFrame is not null;

    public bool HasThreads => Threads.Count > 0;

    public bool HasStackFrames => StackFrames.Count > 0;

    public bool HasLocals => Locals.Count > 0;

    public bool HasWatches => Watches.Count > 0;

    public bool HasBreakpoints => Breakpoints.Count > 0;

    public bool HasConsoleLines => ConsoleLines.Count > 0;

    public void RefreshSessionState()
    {
        if (!IsAttached)
        {
            ClearPausedState();
            _lastThreadId = 0;
            StatusText = "No debug session.";
        }
        else if (!IsStopped)
        {
            StatusText = $"Debugging process {_coordinator.ProcessId}.";
        }

        NotifyStateProperties();
    }

    public async Task<Result<DebugStopInfo>> WaitForStopAndRefreshAsync(
        CancellationToken cancellationToken = default)
    {
        var stopped = await _coordinator.WaitForStopAsync(cancellationToken).ConfigureAwait(true);
        if (stopped.IsFailure)
        {
            return stopped;
        }

        _lastThreadId = stopped.Value!.ThreadId;
        await RefreshStoppedStateAsync(stopped.Value.ThreadId, stopped.Value.Reason, cancellationToken)
            .ConfigureAwait(true);
        return stopped;
    }

    /// <param name="reason">Why the debuggee stopped; "exception" also loads the exception details.</param>
    public async Task RefreshStoppedStateAsync(
        int threadId,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threadId);
        _lastThreadId = threadId;
        CurrentException = null;
        Threads.Clear();
        StackFrames.Clear();
        Locals.Clear();
        SelectedFrame = null;
        var generation = ++_refreshGeneration;

        // All threads are paused together (netcoredbg reports allThreadsStopped), so list them all.
        var threads = await _coordinator.GetThreadsAsync(cancellationToken).ConfigureAwait(true);
        if (generation != _refreshGeneration)
        {
            return;
        }

        if (threads.IsSuccess)
        {
            foreach (var thread in threads.Value!)
            {
                Threads.Add(new DebugThreadItemViewModel(thread, thread.Id == threadId)
                {
                    IsCurrent = thread.Id == threadId,
                });
            }
        }

        if (!await LoadStackAsync(threadId, generation, cancellationToken).ConfigureAwait(true))
        {
            return;
        }

        StatusText = StackFrames.Count > 0
            ? $"Paused: {StackFrames[0].Name}"
            : $"Paused on thread {threadId}.";

        if (string.Equals(reason, "exception", StringComparison.Ordinal)
            && _coordinator.Capabilities.SupportsExceptionInfoRequest)
        {
            var exception = await _coordinator.GetExceptionInfoAsync(threadId, cancellationToken).ConfigureAwait(true);
            if (generation != _refreshGeneration)
            {
                return;
            }

            if (exception.IsSuccess)
            {
                CurrentException = exception.Value;
                StatusText = $"Paused on exception: {exception.Value!.DisplayType}";
            }
        }

        NotifyCollectionProperties();
        NotifyStateProperties();
    }

    /// <summary>
    /// Rebuilds the "break on exceptions" choices from what the attached adapter offers, keeps the
    /// user's earlier choices (or the adapter's defaults) and sends them to the adapter.
    /// </summary>
    public async Task ApplyExceptionFiltersAsync(CancellationToken cancellationToken = default)
    {
        ExceptionFilters.Clear();
        foreach (var filter in _coordinator.Capabilities.ExceptionFilters)
        {
            var isEnabled = _exceptionFilterChoices.TryGetValue(filter.Filter, out var chosen)
                ? chosen
                : filter.IsDefault;
            DebugExceptionFilterItemViewModel? item = null;
            item = new DebugExceptionFilterItemViewModel(
                filter.Filter,
                DescribeExceptionFilter(filter),
                isEnabled,
                () =>
                {
                    _exceptionFilterChoices[item!.Filter] = item.IsEnabled;
                    return SendExceptionFiltersAsync(CancellationToken.None);
                });
            ExceptionFilters.Add(item);
        }

        OnPropertyChanged(nameof(HasExceptionFilters));
        if (ExceptionFilters.Count > 0)
        {
            await SendExceptionFiltersAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Breakpoints and the user's exception filter choices, to apply before a launched program runs.
    /// </summary>
    public DebugSessionConfiguration CreateInitialConfiguration()
    {
        var breakpoints = _breakpointsBySource
            .Select(static entry => new DebugSourceBreakpoints(
                entry.Key,
                entry.Value
                    .Select(static definition => new DebugSourceBreakpoint(
                        definition.Line,
                        definition.Condition,
                        definition.HitCondition))
                    .ToArray()))
            .ToArray();
        var exceptionFilters = _exceptionFilterChoices
            .Where(static choice => choice.Value)
            .Select(static choice => choice.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return new DebugSessionConfiguration(breakpoints, exceptionFilters);
    }

    private async Task SendExceptionFiltersAsync(CancellationToken cancellationToken)
    {
        if (!IsAttached)
        {
            return;
        }

        var enabled = ExceptionFilters
            .Where(static item => item.IsEnabled)
            .Select(static item => item.Filter)
            .ToArray();
        var result = await _coordinator.SetExceptionBreakpointsAsync(enabled, cancellationToken).ConfigureAwait(true);
        if (result.IsFailure)
        {
            StatusText = result.Error.Message;
        }
    }

    private static string DescribeExceptionFilter(DebugExceptionFilter filter) => filter.Filter switch
    {
        // netcoredbg labels its filters with their ids; give the two it offers readable names.
        "all" when filter.Label == filter.Filter => "All exceptions, when thrown",
        "user-unhandled" when filter.Label == filter.Filter => "Exceptions not handled by user code",
        _ => filter.Label,
    };

    /// <summary>
    /// Shows another paused thread: its call stack, locals and watches. Step and Continue then act on it.
    /// </summary>
    public async Task SelectThreadAsync(
        DebugThreadItemViewModel thread,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(thread);
        if (!IsStopped || thread.Id == _lastThreadId)
        {
            return;
        }

        _lastThreadId = thread.Id;
        foreach (var item in Threads)
        {
            item.IsCurrent = item.Id == thread.Id;
        }

        StackFrames.Clear();
        Locals.Clear();
        SelectedFrame = null;
        var generation = ++_refreshGeneration;
        if (!await LoadStackAsync(thread.Id, generation, cancellationToken).ConfigureAwait(true))
        {
            return;
        }

        StatusText = StackFrames.Count > 0
            ? $"Thread {thread.Name}: {StackFrames[0].Name}"
            : $"Thread {thread.Name} has no stack frames to show.";
        NotifyCollectionProperties();
        NotifyStateProperties();
    }

    /// <summary>Loads the call stack of a thread, selects its top frame and refreshes watches.</summary>
    /// <returns>False when a newer refresh took over or the stack could not be read.</returns>
    private async Task<bool> LoadStackAsync(int threadId, int generation, CancellationToken cancellationToken)
    {
        var stack = await _coordinator.GetStackTraceAsync(threadId, cancellationToken).ConfigureAwait(true);
        if (generation != _refreshGeneration)
        {
            return false;
        }

        if (stack.IsFailure)
        {
            StatusText = stack.Error.Message;
            NotifyCollectionProperties();
            NotifyStateProperties();
            return false;
        }

        foreach (var frame in stack.Value!)
        {
            StackFrames.Add(frame);
        }

        if (StackFrames.Count > 0)
        {
            await SelectFrameAsync(StackFrames[0], cancellationToken).ConfigureAwait(true);
        }

        await RefreshWatchesAsync(cancellationToken).ConfigureAwait(true);
        return generation == _refreshGeneration;
    }

    public async Task SelectFrameAsync(
        DebugStackFrame frame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        SelectedFrame = frame;
        Locals.Clear();
        var generation = _refreshGeneration;

        var scopes = await _coordinator.GetScopesAsync(frame.Id, cancellationToken).ConfigureAwait(true);
        if (generation != _refreshGeneration)
        {
            return;
        }

        if (scopes.IsFailure)
        {
            StatusText = scopes.Error.Message;
            OnPropertyChanged(nameof(HasLocals));
            return;
        }

        foreach (var scope in scopes.Value!)
        {
            if (scope.VariablesReference == 0)
            {
                continue;
            }

            var variables = await _coordinator
                .GetVariablesAsync(scope.VariablesReference, cancellationToken)
                .ConfigureAwait(true);
            if (generation != _refreshGeneration)
            {
                return;
            }

            if (variables.IsFailure)
            {
                StatusText = variables.Error.Message;
                continue;
            }

            foreach (var variable in variables.Value!)
            {
                Locals.Add(new DebugLocalItemViewModel(
                    scope.Name,
                    variable.Name,
                    variable.Value,
                    variable.Type,
                    variable.VariablesReference,
                    LoadVariablesAsync,
                    variable.IndexedVariables,
                    variable.NamedVariables));
            }
        }

        OnPropertyChanged(nameof(HasLocals));
        OnPropertyChanged(nameof(CanEvaluate));
    }

    public async Task AddWatchAsync(CancellationToken cancellationToken = default)
    {
        var expression = WatchExpression.Trim();
        if (expression.Length == 0)
        {
            return;
        }

        var existing = Watches.FirstOrDefault(item =>
            item.Expression.Equals(expression, StringComparison.Ordinal));
        if (existing is null)
        {
            existing = new DebugWatchItemViewModel(expression);
            Watches.Add(existing);
        }

        WatchExpression = string.Empty;
        await RefreshWatchAsync(existing, cancellationToken).ConfigureAwait(true);
        OnPropertyChanged(nameof(HasWatches));
    }

    public void RemoveWatch(DebugWatchItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Watches.Remove(item);
        OnPropertyChanged(nameof(HasWatches));
    }

    public async Task EvaluateConsoleAsync(CancellationToken cancellationToken = default)
    {
        var expression = ConsoleExpression.Trim();
        if (expression.Length == 0)
        {
            return;
        }

        ConsoleExpression = string.Empty;
        ConsoleLines.Add(new DebugConsoleLineViewModel($"> {expression}"));
        if (!CanEvaluate)
        {
            ConsoleLines.Add(new DebugConsoleLineViewModel(
                "Debugger must be paused on a stack frame before evaluating expressions.",
                IsError: true));
            OnPropertyChanged(nameof(HasConsoleLines));
            return;
        }

        var result = await _coordinator.EvaluateAsync(
            expression,
            SelectedFrame!.Id,
            DebugEvaluationContext.Repl,
            cancellationToken).ConfigureAwait(true);
        ConsoleLines.Add(result.IsSuccess
            ? new DebugConsoleLineViewModel(result.Value!.Value)
            : new DebugConsoleLineViewModel(result.Error.Message, IsError: true));
        OnPropertyChanged(nameof(HasConsoleLines));
    }

    /// <summary>Shows text reported by the debug adapter (debugger messages, or program output when launched).</summary>
    public void AppendOutput(DebugOutputEvent output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var text = output.Output.TrimEnd('\r', '\n');
        if (text.Length == 0)
        {
            return;
        }

        ConsoleLines.Add(new DebugConsoleLineViewModel(
            text,
            IsError: string.Equals(output.Category, "stderr", StringComparison.Ordinal)));
        OnPropertyChanged(nameof(HasConsoleLines));
    }

    public void ClearConsole()
    {
        ConsoleLines.Clear();
        OnPropertyChanged(nameof(HasConsoleLines));
    }

    /// <returns>False when the hit condition is invalid; <see cref="StatusText"/> then explains why.</returns>
    public async Task<bool> AddBreakpointAsync(
        string sourcePath,
        int line,
        string? condition = null,
        string? hitCondition = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(line);
        var normalizedHitCondition = NormalizeCondition(hitCondition);
        if (normalizedHitCondition is not null && !DebugHitCondition.TryParse(normalizedHitCondition, out _))
        {
            StatusText = $"'{normalizedHitCondition}' is not a valid hit count. Use for example 5, >= 5 or % 5.";
            return false;
        }

        var fullPath = Path.GetFullPath(sourcePath);
        if (!_breakpointsBySource.TryGetValue(fullPath, out var definitions))
        {
            definitions = [];
            _breakpointsBySource.Add(fullPath, definitions);
        }

        definitions.RemoveAll(item => item.Line == line);
        definitions.Add(new BreakpointDefinition(line, NormalizeCondition(condition), normalizedHitCondition));
        definitions.Sort(static (left, right) => left.Line.CompareTo(right.Line));
        await ApplySourceBreakpointsAsync(fullPath, cancellationToken).ConfigureAwait(true);
        return true;
    }

    public async Task RemoveBreakpointAsync(
        DebugBreakpointItemViewModel item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!_breakpointsBySource.TryGetValue(item.SourcePath, out var definitions))
        {
            return;
        }

        definitions.RemoveAll(definition => definition.Line == item.Line);
        if (definitions.Count == 0)
        {
            _breakpointsBySource.Remove(item.SourcePath);
        }

        await ApplySourceBreakpointsAsync(item.SourcePath, cancellationToken).ConfigureAwait(true);
    }

    public async Task ApplyAllBreakpointsAsync(CancellationToken cancellationToken = default)
    {
        foreach (var sourcePath in _breakpointsBySource.Keys.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ApplySourceBreakpointsAsync(sourcePath, cancellationToken).ConfigureAwait(true);
        }
    }

    public async Task ContinueAsync(CancellationToken cancellationToken = default)
    {
        if (!CanContinue)
        {
            return;
        }

        await ResumeAsync(
            _coordinator.ContinueAsync(_lastThreadId, cancellationToken),
            "Continuing…").ConfigureAwait(true);
    }

    public async Task PauseAsync(CancellationToken cancellationToken = default)
    {
        if (!CanPause)
        {
            return;
        }

        var paused = await _coordinator.PauseAsync(_lastThreadId, cancellationToken).ConfigureAwait(true);
        StatusText = paused.IsSuccess ? "Pause requested…" : paused.Error.Message;
    }

    public async Task StepOverAsync(CancellationToken cancellationToken = default) =>
        await StepAsync(_coordinator.StepOverAsync, "Stepping over…", cancellationToken).ConfigureAwait(true);

    public async Task StepIntoAsync(CancellationToken cancellationToken = default) =>
        await StepAsync(_coordinator.StepIntoAsync, "Stepping into…", cancellationToken).ConfigureAwait(true);

    public async Task StepOutAsync(CancellationToken cancellationToken = default) =>
        await StepAsync(_coordinator.StepOutAsync, "Stepping out…", cancellationToken).ConfigureAwait(true);

    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRestart)
        {
            return;
        }

        await ResumeAsync(_coordinator.RestartAsync(cancellationToken), "Restarting…").ConfigureAwait(true);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (!CanStop)
        {
            return;
        }

        var stopped = await _coordinator.StopAsync(cancellationToken).ConfigureAwait(true);
        StatusText = stopped.IsSuccess ? "Debug session stopped." : stopped.Error.Message;
        RefreshSessionState();
    }

    public async Task RunToCursorAsync(
        string sourcePath,
        int line,
        int? column = null,
        CancellationToken cancellationToken = default)
    {
        if (!CanRunToCursor)
        {
            return;
        }

        var result = _coordinator.RunToCursorAsync(
            _lastThreadId,
            sourcePath,
            line,
            column,
            cancellationToken);
        await ResumeAsync(result, "Running to cursor…").ConfigureAwait(true);
    }

    public void ResetSession()
    {
        ClearPausedState();
        ExceptionFilters.Clear();
        OnPropertyChanged(nameof(HasExceptionFilters));
        _lastThreadId = 0;
        StatusText = "No debug session.";
        foreach (var watch in Watches)
        {
            watch.Value = string.Empty;
            watch.Type = null;
            watch.ErrorMessage = null;
            watch.SetChildrenSource(0, null, null);
        }

        NotifyStateProperties();
        NotifyCollectionProperties();
    }

    private async Task StepAsync(
        Func<int, CancellationToken, Task<Result<bool>>> action,
        string statusText,
        CancellationToken cancellationToken)
    {
        if (!CanStep)
        {
            return;
        }

        await ResumeAsync(action(_lastThreadId, cancellationToken), statusText).ConfigureAwait(true);
    }

    private async Task ResumeAsync(Task<Result<bool>> operation, string statusText)
    {
        // Clear before awaiting: the next stop may be shown while the command is still completing,
        // and clearing afterwards would wipe that fresh stack.
        ClearPausedState();
        StatusText = statusText;
        NotifyStateProperties();
        NotifyCollectionProperties();

        var result = await operation.ConfigureAwait(true);
        if (result.IsFailure)
        {
            StatusText = result.Error.Message;
            if (_coordinator.StoppedThreadId is { } threadId)
            {
                // The command was rejected, so the debuggee is still paused: show it again.
                await RefreshStoppedStateAsync(threadId).ConfigureAwait(true);
                StatusText = result.Error.Message;
            }
        }

        NotifyStateProperties();
        NotifyCollectionProperties();
    }

    private async Task RefreshWatchesAsync(CancellationToken cancellationToken)
    {
        foreach (var watch in Watches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await RefreshWatchAsync(watch, cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task RefreshWatchAsync(
        DebugWatchItemViewModel watch,
        CancellationToken cancellationToken)
    {
        if (!CanEvaluate)
        {
            watch.Value = string.Empty;
            watch.Type = null;
            watch.ErrorMessage = null;
            watch.SetChildrenSource(0, null, null);
            return;
        }

        var result = await _coordinator.EvaluateAsync(
            watch.Expression,
            SelectedFrame!.Id,
            DebugEvaluationContext.Watch,
            cancellationToken).ConfigureAwait(true);
        if (result.IsSuccess)
        {
            watch.Value = result.Value!.Value;
            watch.Type = result.Value.Type;
            watch.ErrorMessage = null;
            watch.SetChildrenSource(
                result.Value.VariablesReference,
                result.Value.IndexedVariables,
                LoadVariablesAsync,
                namedVariables: result.Value.NamedVariables);
        }
        else
        {
            watch.Value = string.Empty;
            watch.Type = null;
            watch.ErrorMessage = result.Error.Message;
            watch.SetChildrenSource(0, null, null);
        }
    }

    private async Task ApplySourceBreakpointsAsync(
        string sourcePath,
        CancellationToken cancellationToken)
    {
        _breakpointsBySource.TryGetValue(sourcePath, out var definitions);
        definitions ??= [];
        var requested = definitions
            .Select(static definition => new DebugSourceBreakpoint(
                definition.Line,
                definition.Condition,
                definition.HitCondition))
            .ToArray();

        RemoveDisplayedBreakpoints(sourcePath);
        if (!IsAttached)
        {
            foreach (var definition in definitions)
            {
                Breakpoints.Add(new DebugBreakpointItemViewModel(
                    sourcePath,
                    definition.Line,
                    definition.Condition,
                    IsVerified: false,
                    Message: "Pending debug session.",
                    HitCondition: definition.HitCondition));
            }

            OnPropertyChanged(nameof(HasBreakpoints));
            return;
        }

        var result = await _coordinator
            .SetBreakpointsAsync(sourcePath, requested, cancellationToken)
            .ConfigureAwait(true);
        if (result.IsFailure)
        {
            StatusText = result.Error.Message;
            foreach (var definition in definitions)
            {
                Breakpoints.Add(new DebugBreakpointItemViewModel(
                    sourcePath,
                    definition.Line,
                    definition.Condition,
                    IsVerified: false,
                    result.Error.Message,
                    definition.HitCondition));
            }

            OnPropertyChanged(nameof(HasBreakpoints));
            return;
        }

        for (var index = 0; index < definitions.Count; index++)
        {
            var definition = definitions[index];
            var resolved = index < result.Value!.Count ? result.Value[index] : null;
            Breakpoints.Add(new DebugBreakpointItemViewModel(
                sourcePath,
                resolved?.Line > 0 ? resolved.Line : definition.Line,
                definition.Condition,
                resolved?.Verified ?? false,
                resolved?.Message,
                definition.HitCondition));
        }

        OnPropertyChanged(nameof(HasBreakpoints));
    }

    private void RemoveDisplayedBreakpoints(string sourcePath)
    {
        for (var index = Breakpoints.Count - 1; index >= 0; index--)
        {
            if (PathComparer.Equals(Breakpoints[index].SourcePath, sourcePath))
            {
                Breakpoints.RemoveAt(index);
            }
        }
    }

    private void ClearPausedState()
    {
        _refreshGeneration++;
        CurrentException = null;
        Threads.Clear();
        StackFrames.Clear();
        Locals.Clear();
        SelectedFrame = null;

        // Expanded watch children belong to the stop that just ended; their values are stale now.
        foreach (var watch in Watches)
        {
            watch.SetChildrenSource(0, null, null);
        }
    }

    private Task<Result<IReadOnlyList<DebugVariable>>> LoadVariablesAsync(
        int variablesReference,
        DebugVariablePage? page,
        CancellationToken cancellationToken) =>
        _coordinator.GetVariablesAsync(variablesReference, page, cancellationToken);

    private void NotifyStateProperties()
    {
        OnPropertyChanged(nameof(IsAttached));
        OnPropertyChanged(nameof(IsStopped));
        OnPropertyChanged(nameof(CanContinue));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanStep));
        OnPropertyChanged(nameof(CanRestart));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanRunToCursor));
        OnPropertyChanged(nameof(CanEvaluate));
    }

    private void NotifyCollectionProperties()
    {
        OnPropertyChanged(nameof(HasThreads));
        OnPropertyChanged(nameof(HasStackFrames));
        OnPropertyChanged(nameof(HasLocals));
        OnPropertyChanged(nameof(HasWatches));
        OnPropertyChanged(nameof(HasBreakpoints));
        OnPropertyChanged(nameof(HasConsoleLines));
    }

    private static string? NormalizeCondition(string? condition)
    {
        var normalized = condition?.Trim();
        return string.IsNullOrEmpty(normalized) ? null : normalized;
    }

    private sealed record BreakpointDefinition(int Line, string? Condition, string? HitCondition = null);
}
