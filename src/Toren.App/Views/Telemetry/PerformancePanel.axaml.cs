using Avalonia.Controls;
using Avalonia.Interactivity;
using Toren.App.Telemetry.ViewModels;

namespace Toren.App.Views.Telemetry;

internal sealed partial class PerformancePanel : UserControl
{
    public PerformancePanel()
    {
        InitializeComponent();
    }

    private void Reset_OnClick(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is PerformancePanelViewModel viewModel)
        {
            viewModel.Reset();
        }
    }
}
