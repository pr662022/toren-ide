using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Toren.App.Telemetry.Contracts;
using Toren.App.Telemetry.ViewModels;
using Toren.App.Views;
using Toren.App.Views.Telemetry;

namespace Toren.App.Telemetry.Services;

/// <summary>
/// Adds the Performance tab to the tool panel and keeps it current while it is the selected tab:
/// memory once a second, timings as they are recorded.
/// </summary>
internal sealed class PerformancePanelController
{
    private static readonly TimeSpan MemoryInterval = TimeSpan.FromSeconds(1);

    private readonly Window _window;
    private readonly IPerformanceTelemetry _telemetry;
    private readonly PerformancePanelViewModel _viewModel;
    private readonly TabControl _toolTabs;
    private readonly TabItem _tab;
    private readonly DispatcherTimer _timer;
    private int _refreshQueued;
    private bool _detached;

    private PerformancePanelController(
        Window window,
        IPerformanceTelemetry telemetry,
        PerformancePanelViewModel viewModel,
        TabControl toolTabs)
    {
        _window = window;
        _telemetry = telemetry;
        _viewModel = viewModel;
        _toolTabs = toolTabs;
        _tab = new TabItem
        {
            Header = new ToolTabHeader(window, "Performance", "TorenIconPanel"),
            Content = new PerformancePanel { DataContext = viewModel },
        };
        _toolTabs.Items.Add(_tab);
        _timer = new DispatcherTimer(MemoryInterval, DispatcherPriority.Background, Timer_OnTick);

        _toolTabs.SelectionChanged += ToolTabs_OnSelectionChanged;
        _telemetry.Changed += Telemetry_OnChanged;
        _window.Closed += Window_OnClosed;
        SynchronizeVisibility();
    }

    public static void Attach(Window window, IPerformanceTelemetry telemetry, PerformancePanelViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(telemetry);
        ArgumentNullException.ThrowIfNull(viewModel);

        var toolTabs = window.GetLogicalDescendants()
            .OfType<TabControl>()
            .FirstOrDefault(control => control.Classes.Contains("tool-tabs"));
        if (toolTabs is not null)
        {
            _ = new PerformancePanelController(window, telemetry, viewModel, toolTabs);
        }
    }

    private bool IsVisible => ReferenceEquals(_toolTabs.SelectedItem, _tab);

    private void ToolTabs_OnSelectionChanged(object? sender, SelectionChangedEventArgs eventArgs) =>
        SynchronizeVisibility();

    private void SynchronizeVisibility()
    {
        if (IsVisible && !_detached)
        {
            _viewModel.Refresh();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    private void Timer_OnTick(object? sender, EventArgs eventArgs) => _viewModel.Refresh();

    private void Telemetry_OnChanged(object? sender, EventArgs eventArgs)
    {
        // Timings arrive from any thread, sometimes in bursts; one queued refresh covers them all.
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref _refreshQueued, 0);
                if (IsVisible && !_detached)
                {
                    _viewModel.Refresh();
                }
            }, DispatcherPriority.Background);
        }
    }

    private void Window_OnClosed(object? sender, EventArgs eventArgs)
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        _timer.Stop();
        _toolTabs.SelectionChanged -= ToolTabs_OnSelectionChanged;
        _telemetry.Changed -= Telemetry_OnChanged;
        _window.Closed -= Window_OnClosed;
        _toolTabs.Items.Remove(_tab);
    }
}
