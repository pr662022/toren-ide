using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Toren.App.Refactoring.Models;

namespace Toren.App.Views.Refactoring;

/// <summary>
/// Shows what a refactoring would change (a diff per file) and lets the user apply or cancel it.
/// One input box holds the refactoring's parameter (method name or parameter list); Enter in it
/// asks for a new preview.
/// </summary>
internal sealed partial class RefactoringPreviewOverlay : UserControl
{
    public RefactoringPreviewOverlay()
    {
        InitializeComponent();
    }

    public event EventHandler? InputSubmitted;

    public event EventHandler? ApplyRequested;

    public event EventHandler? CancelRequested;

    public string InputValue => InputBox.Text ?? string.Empty;

    public bool IsOpen => IsVisible;

    public void Open(string title, string inputLabel, string inputValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        TitleText.Text = title;
        InputLabel.Text = inputLabel;
        InputBox.Text = inputValue;
        ClearPreview();
        MessageText.Text = string.Empty;
        IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    public void Close()
    {
        ClearPreview();
        IsVisible = false;
    }

    public void ShowHint(string message)
    {
        ClearPreview();
        MessageText.Text = message;
    }

    public void ShowError(string message)
    {
        ClearPreview();
        MessageText.Text = message;
    }

    public void ShowPreview(RefactoringPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);

        MessageText.Text = preview.Warnings.Count == 0
            ? "Review the changes, then choose Apply. Nothing is changed until you do."
            : "Warnings: " + string.Join(" ", preview.Warnings);
        FilesList.ItemsSource = preview.Files;
        FilesList.SelectedIndex = preview.Files.Count > 0 ? 0 : -1;
        ApplyButton.IsEnabled = preview.Files.Count > 0;
    }

    private void ClearPreview()
    {
        FilesList.ItemsSource = null;
        DiffList.ItemsSource = null;
        ApplyButton.IsEnabled = false;
    }

    private void FilesList_OnSelectionChanged(object? sender, SelectionChangedEventArgs eventArgs)
    {
        DiffList.ItemsSource = (FilesList.SelectedItem as RefactoringFilePreview)?.Diff;
    }

    private void InputBox_OnKeyDown(object? sender, KeyEventArgs eventArgs)
    {
        if (eventArgs.Key == Key.Enter)
        {
            InputSubmitted?.Invoke(this, EventArgs.Empty);
            eventArgs.Handled = true;
        }
    }

    private void Overlay_OnKeyDown(object? sender, KeyEventArgs eventArgs)
    {
        if (eventArgs.Key == Key.Escape)
        {
            CancelRequested?.Invoke(this, EventArgs.Empty);
            eventArgs.Handled = true;
        }
    }

    private void ApplyButton_OnClick(object? sender, RoutedEventArgs eventArgs) =>
        ApplyRequested?.Invoke(this, EventArgs.Empty);

    private void CancelButton_OnClick(object? sender, RoutedEventArgs eventArgs) =>
        CancelRequested?.Invoke(this, EventArgs.Empty);
}
