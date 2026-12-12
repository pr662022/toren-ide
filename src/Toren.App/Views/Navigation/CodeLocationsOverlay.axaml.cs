using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Toren.App.Navigation.Models;

namespace Toren.App.Views.Navigation;

/// <summary>A small list of code locations (references or implementations) shown over the editor.</summary>
internal sealed partial class CodeLocationsOverlay : UserControl
{
    public CodeLocationsOverlay()
    {
        InitializeComponent();
    }

    public event EventHandler<CodeLocationItem>? LocationRequested;

    public event EventHandler? CloseRequested;

    public void Show(string title, IReadOnlyList<CodeLocationItem> items)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(items);

        TitleText.Text = title;
        ResultsList.ItemsSource = items;
        ResultsList.SelectedIndex = items.Count > 0 ? 0 : -1;
        IsVisible = true;
        Dispatcher.UIThread.Post(() => ResultsList.Focus(), DispatcherPriority.Input);
    }

    public void Hide()
    {
        IsVisible = false;
    }

    private void ResultsList_OnKeyDown(object? sender, KeyEventArgs eventArgs)
    {
        if (eventArgs.Key == Key.Enter)
        {
            RequestSelected();
            eventArgs.Handled = true;
        }
        else if (eventArgs.Key == Key.Escape)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
            eventArgs.Handled = true;
        }
    }

    private void ResultsList_OnDoubleTapped(object? sender, TappedEventArgs eventArgs)
    {
        RequestSelected();
        eventArgs.Handled = true;
    }

    private void RequestSelected()
    {
        if (ResultsList.SelectedItem is CodeLocationItem item)
        {
            LocationRequested?.Invoke(this, item);
        }
    }
}
