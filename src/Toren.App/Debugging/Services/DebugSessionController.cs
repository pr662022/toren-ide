using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaloniaEdit;
using Toren.App.Debugging.ViewModels;
using Toren.App.Execution.ViewModels;
using Toren.App.Shell;
using Toren.App.ViewModels;
using Toren.App.Views.Debugging;
using Toren.Debugging.Models;

namespace Toren.App.Debugging.Services;

internal sealed class DebugSessionController
{
    private readonly Window _window;
    private readonly MainWindowViewModel _shell;
    private readonly DebugSessionCoordinator _coordinator;
    private readonly DebugSessionViewModel _viewModel;
    private readonly Action<string> _setStatus;
    private readonly TextEditor _editor;
    private readonly Button _debugButton;
    private readonly SidebarController _sidebar;
    private readonly DebugPanel _panel;
    private readonly StartDebuggingService? _startDebugging;
    private readonly WorkspaceExecutionViewModel? _execution;
    private readonly Button? _startDebuggingButton;
    private bool _starting;
    private bool _wasAttached;
    private bool _detached;

    private DebugSessionController(
        Window window,
        MainWindowViewModel shell,
        DebugSessionCoordinator coordinator,
        DebugSessionViewModel viewModel,
        Action<string> setStatus,
        Button debugButton,
        StartDebuggingService? startDebugging,
        WorkspaceExecutionViewModel? execution)
    {
        _window = window;
        _startDebugging = startDebugging;
        _execution = execution;
        _shell = shell;
        _coordinator = coordinator;
        _viewModel = viewModel;
        _setStatus = setStatus;
        _debugButton = debugButton;
        _sidebar = SidebarController.For(window);
        _editor = window.FindControl<TextEditor>("DocumentEditor")
            ?? throw new InvalidOperationException("The document editor could not be located.");
        _panel = new DebugPanel
        {
            DataContext = viewModel,
            NavigateFrameAsync = NavigateFrameAsync,
            AddBreakpointAtCaretAsync = AddBreakpointAtCaretAsync,
            RunToCursorAtCaretAsync = RunToCursorAtCaretAsync,
        };
        _sidebar.Register(window, "DebugActivityButton", _panel);

        _debugButton.IsEnabled = true;
        ToolTip.SetTip(_debugButton, "Debug");
        _debugButton.Click += DebugButton_OnClick;
        _coordinator.StateChanged += Coordinator_OnStateChanged;
        _coordinator.Stopped += Coordinator_OnStopped;
        _coordinator.OutputReceived += Coordinator_OnOutputReceived;
        _window.KeyDown += Window_OnKeyDown;
        _window.Closed += Window_OnClosed;

        _startDebuggingButton = window.FindControl<Button>("DebugStartupProjectButton");
        if (_startDebuggingButton is not null)
        {
            _startDebuggingButton.Click += StartDebuggingButton_OnClick;
        }

        if (_execution is not null)
        {
            _execution.PropertyChanged += Execution_OnPropertyChanged;
        }

        SynchronizeSession();
    }

    public static void Attach(
        Window window,
        MainWindowViewModel shell,
        DebugSessionCoordinator coordinator,
        DebugSessionViewModel viewModel,
        Action<string> setStatus,
        StartDebuggingService? startDebugging = null,
        WorkspaceExecutionViewModel? execution = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(setStatus);

        var debugButton = window.FindControl<Button>("DebugActivityButton");
        if (debugButton is null)
        {
            return;
        }

        _ = new DebugSessionController(
            window,
            shell,
            coordinator,
            viewModel,
            setStatus,
            debugButton,
            startDebugging,
            execution);
    }

    private void DebugButton_OnClick(object? sender, RoutedEventArgs eventArgs)
    {
        _sidebar.Show("DebugActivityButton");
        _setStatus(_viewModel.StatusText);
    }

    private async void StartDebuggingButton_OnClick(object? sender, RoutedEventArgs eventArgs)
    {
        await StartDebuggingAsync().ConfigureAwait(true);
    }

    private void Execution_OnPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName is nameof(WorkspaceExecutionViewModel.CanRun)
            or nameof(WorkspaceExecutionViewModel.IsRunning))
        {
            UpdateStartDebuggingButton();
        }
    }

    private void UpdateStartDebuggingButton()
    {
        if (_startDebuggingButton is not null)
        {
            _startDebuggingButton.IsEnabled = !_starting && _startDebugging?.CanStart == true;
        }
    }

    private async Task StartDebuggingAsync()
    {
        if (_startDebugging is null || _starting)
        {
            return;
        }

        if (!_startDebugging.CanStart)
        {
            _setStatus(_coordinator.IsAttached
                ? "A debug session is already running. Stop it first (Shift+F5)."
                : "Choose a startup project to debug.");
            return;
        }

        _starting = true;
        UpdateStartDebuggingButton();
        var project = _execution?.SelectedRunTarget?.DisplayName ?? "the startup project";
        _setStatus($"Building {project} for debugging\u2026");
        try
        {
            var started = await _startDebugging.StartAsync().ConfigureAwait(true);
            if (started.IsFailure)
            {
                _setStatus(started.Error.Message);
                return;
            }

            _sidebar.Show("DebugActivityButton");
            _setStatus($"Debugging {project}. Program output appears in the Debug Console.");
        }
        finally
        {
            _starting = false;
            UpdateStartDebuggingButton();
        }
    }

    private async void Window_OnKeyDown(object? sender, KeyEventArgs eventArgs)
    {
        // Visual Studio keys: F5 starts debugging (or continues when paused), Shift+F5 stops it.
        if (eventArgs.Key == Key.F5 && eventArgs.KeyModifiers == KeyModifiers.None && _startDebugging is not null)
        {
            eventArgs.Handled = true;
            if (_viewModel.CanContinue)
            {
                await _viewModel.ContinueAsync().ConfigureAwait(true);
                _setStatus(_viewModel.StatusText);
            }
            else if (!_coordinator.IsAttached)
            {
                await StartDebuggingAsync().ConfigureAwait(true);
            }

            return;
        }

        if (eventArgs.Key == Key.F5 && eventArgs.KeyModifiers == KeyModifiers.Shift && _coordinator.IsAttached)
        {
            eventArgs.Handled = true;
            await _viewModel.StopAsync().ConfigureAwait(true);
            _setStatus(_viewModel.StatusText);
            return;
        }

        if (eventArgs.Key != Key.F9 || eventArgs.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        var activeDocument = _shell.Documents.ActiveDocument;
        if (activeDocument is null)
        {
            _setStatus("Open a source document before toggling a breakpoint.");
            eventArgs.Handled = true;
            return;
        }

        var location = _editor.Document.GetLocation(_editor.CaretOffset);
        var added = await _viewModel
            .ToggleBreakpointAsync(activeDocument.Path, location.Line)
            .ConfigureAwait(true);
        _setStatus(added
            ? $"Breakpoint set at {activeDocument.Title}:{location.Line}."
            : $"Breakpoint removed from {activeDocument.Title}:{location.Line}.");
        eventArgs.Handled = true;
    }

    private void Coordinator_OnStateChanged(object? sender, EventArgs eventArgs)
    {
        Dispatcher.UIThread.Post(SynchronizeSession);
    }

    private void Coordinator_OnStopped(object? sender, DebugStopInfo stop)
    {
        Dispatcher.UIThread.Post(() => _ = ShowStopAsync(stop));
    }

    private void Coordinator_OnOutputReceived(object? sender, DebugOutputEvent output)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_detached)
            {
                _viewModel.AppendOutput(output);
            }
        });
    }

    private void SynchronizeSession()
    {
        if (_detached)
        {
            return;
        }

        _viewModel.RefreshSessionState();
        UpdateStartDebuggingButton();
        if (!_coordinator.IsAttached)
        {
            _wasAttached = false;
            _viewModel.ResetSession();
            return;
        }

        // Breakpoints and exception filters are sent once per new session,
        // not on every stop/continue state change.
        if (!_wasAttached)
        {
            _wasAttached = true;
            _ = _viewModel.ApplyAllBreakpointsAsync();
            _ = _viewModel.ApplyExceptionFiltersAsync();
        }
    }

    private async Task ShowStopAsync(DebugStopInfo stop)
    {
        // The debuggee may have resumed again before this ran on the UI thread.
        if (_detached || _coordinator.StoppedThreadId != stop.ThreadId)
        {
            return;
        }

        await _viewModel.RefreshStoppedStateAsync(stop.ThreadId, stop.Reason).ConfigureAwait(true);
        if (_detached)
        {
            return;
        }

        _sidebar.Show("DebugActivityButton");
        _setStatus(_viewModel.StatusText);
    }

    private async Task NavigateFrameAsync(DebugStackFrame frame)
    {
        if (string.IsNullOrWhiteSpace(frame.SourcePath) || frame.Line is not > 0)
        {
            _setStatus("The selected stack frame has no source location.");
            return;
        }

        await NavigateToSourceAsync(frame.SourcePath, frame.Line.Value, frame.Column ?? 1)
            .ConfigureAwait(true);
    }

    private async Task AddBreakpointAtCaretAsync()
    {
        var activeDocument = _shell.Documents.ActiveDocument;
        if (activeDocument is null)
        {
            _setStatus("Open a source document before adding a breakpoint.");
            return;
        }

        var location = _editor.Document.GetLocation(_editor.CaretOffset);
        var added = await _viewModel
            .AddBreakpointAsync(
                activeDocument.Path,
                location.Line,
                _viewModel.BreakpointCondition,
                _viewModel.BreakpointHitCondition)
            .ConfigureAwait(true);
        if (!added)
        {
            _setStatus(_viewModel.StatusText);
            return;
        }

        _viewModel.BreakpointCondition = string.Empty;
        _viewModel.BreakpointHitCondition = string.Empty;
        _setStatus($"Breakpoint set at {activeDocument.Title}:{location.Line}.");
    }

    private async Task RunToCursorAtCaretAsync()
    {
        var activeDocument = _shell.Documents.ActiveDocument;
        if (activeDocument is null)
        {
            _setStatus("Open a source document before running to cursor.");
            return;
        }

        var location = _editor.Document.GetLocation(_editor.CaretOffset);
        await _viewModel
            .RunToCursorAsync(activeDocument.Path, location.Line, location.Column)
            .ConfigureAwait(true);
        _setStatus(_viewModel.StatusText);
    }

    private async Task NavigateToSourceAsync(string sourcePath, int line, int column)
    {
        var filePath = Path.GetFullPath(sourcePath);
        if (!File.Exists(filePath))
        {
            _setStatus($"Debug source file not found: {filePath}");
            return;
        }

        var opened = await _shell.Documents.OpenAsync(filePath).ConfigureAwait(true);
        if (!opened.IsSuccess)
        {
            _setStatus(opened.Error.Message);
            return;
        }

        await _shell.ActivateDocumentAsync(opened.Value).ConfigureAwait(true);
        var targetLine = Math.Clamp(line, 1, _editor.Document.LineCount);
        var documentLine = _editor.Document.GetLineByNumber(targetLine);
        var targetColumn = Math.Clamp(column, 1, documentLine.Length + 1);
        _editor.CaretOffset = documentLine.Offset + targetColumn - 1;
        _editor.ScrollTo(targetLine, targetColumn);
        _editor.Focus();
        _setStatus($"Opened {opened.Value.Title}:{targetLine}");
    }

    private void Window_OnClosed(object? sender, EventArgs eventArgs)
    {
        Detach();
    }

    private void Detach()
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        _debugButton.Click -= DebugButton_OnClick;
        _coordinator.StateChanged -= Coordinator_OnStateChanged;
        _coordinator.Stopped -= Coordinator_OnStopped;
        _coordinator.OutputReceived -= Coordinator_OnOutputReceived;
        if (_startDebuggingButton is not null)
        {
            _startDebuggingButton.Click -= StartDebuggingButton_OnClick;
        }

        if (_execution is not null)
        {
            _execution.PropertyChanged -= Execution_OnPropertyChanged;
        }
        _window.KeyDown -= Window_OnKeyDown;
        _window.Closed -= Window_OnClosed;
        _panel.NavigateFrameAsync = null;
        _panel.AddBreakpointAtCaretAsync = null;
        _panel.RunToCursorAtCaretAsync = null;

    }
}
