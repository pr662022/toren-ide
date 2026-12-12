using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Toren.App.Navigation.Adapters;
using Toren.App.Navigation.Models;
using Toren.App.ViewModels;
using Toren.App.Views.Navigation;
using Toren.Language.CSharp.Services;

namespace Toren.App;

/// <summary>
/// Code navigation: Find All References (Shift+F12), Go to Implementation (Ctrl+F12) and
/// signature help (typing "(" or ",", or Ctrl+Shift+Space).
/// </summary>
internal sealed partial class MainWindow
{
    private CodeNavigationViewModel _navigation = null!;
    private CodeLocationsOverlay _locationsOverlay = null!;
    private SignatureHelpBar _signatureBar = null!;
    private CancellationTokenSource? _navigationCancellation;
    private CancellationTokenSource? _signatureCancellation;
    private int _signatureLine;

    private void InitializeNavigation()
    {
        // The services are created here to keep this feature self-contained; the composition
        // root can pass them in instead once navigation uses real project information.
        _navigation = new CodeNavigationViewModel(
            new RoslynCSharpNavigationService(),
            new RoslynCSharpSignatureHelpService(),
            new FolderSemanticContextProvider(),
            _viewModel.Documents);

        _locationsOverlay = new CodeLocationsOverlay();
        _locationsOverlay.LocationRequested += LocationsOverlay_OnLocationRequested;
        _locationsOverlay.CloseRequested += (_, _) => CloseNavigationPopups();
        _signatureBar = new SignatureHelpBar();

        // Both float over the editor area, which shares its cell with the welcome page.
        if (EditorArea.Parent is Panel host)
        {
            host.Children.Add(_signatureBar);
            host.Children.Add(_locationsOverlay);
        }

        AddHandler(KeyDownEvent, Navigation_OnKeyDown, RoutingStrategies.Tunnel);
        InitializeRefactoring();
        foreach (var pane in Panes)
        {
            var editor = pane.Editor;
            editor.TextArea.TextEntered += Editor_OnTextEntered;
            editor.TextArea.Caret.PositionChanged += (_, _) =>
            {
                // The help belongs to the line it was opened on.
                if (_signatureBar.IsVisible && editor.TextArea.Caret.Line != _signatureLine)
                {
                    _signatureBar.Hide();
                }
            };
        }
    }

    private async void Navigation_OnKeyDown(object? sender, KeyEventArgs eventArgs)
    {
        var control = eventArgs.KeyModifiers.HasFlag(KeyModifiers.Control)
            || eventArgs.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = eventArgs.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (eventArgs.Key == Key.F12 && shift && !control)
        {
            eventArgs.Handled = true;
            await ShowReferencesAsync().ConfigureAwait(true);
        }
        else if (eventArgs.Key == Key.F12 && control && !shift)
        {
            eventArgs.Handled = true;
            await ShowImplementationsAsync().ConfigureAwait(true);
        }
        else if (eventArgs.Key == Key.Space && control && shift)
        {
            eventArgs.Handled = true;
            await ShowSignatureHelpAsync().ConfigureAwait(true);
        }
        else if (eventArgs.Key == Key.Escape && (_locationsOverlay.IsVisible || _signatureBar.IsVisible))
        {
            CloseNavigationPopups();
            eventArgs.Handled = true;
        }
    }

    private async void Editor_OnTextEntered(object? sender, TextInputEventArgs eventArgs)
    {
        if (eventArgs.Text is "(" or ",")
        {
            await ShowSignatureHelpAsync().ConfigureAwait(true);
        }
        else if (eventArgs.Text == ")")
        {
            _signatureBar.Hide();
        }
    }

    private async Task ShowReferencesAsync()
    {
        if (!_navigation.CanNavigate)
        {
            _viewModel.SetStatus("Find All References works in C# files.");
            return;
        }

        var cancellation = ReplaceCancellation(ref _navigationCancellation);
        _viewModel.SetStatus("Finding references…");
        try
        {
            var items = await _navigation
                .FindReferencesAsync(_focusedPane.Editor.CaretOffset, cancellation.Token)
                .ConfigureAwait(true);
            if (items is null || items.Count == 0)
            {
                _viewModel.SetStatus("No references found.");
                return;
            }

            _viewModel.SetStatus($"{items.Count} references found.");
            _locationsOverlay.Show($"{items.Count} references", items);
        }
        catch (OperationCanceledException)
        {
            // A newer request replaced this one.
        }
    }

    private async Task ShowImplementationsAsync()
    {
        if (!_navigation.CanNavigate)
        {
            _viewModel.SetStatus("Go to Implementation works in C# files.");
            return;
        }

        var cancellation = ReplaceCancellation(ref _navigationCancellation);
        _viewModel.SetStatus("Finding implementations…");
        try
        {
            var items = await _navigation
                .FindImplementationsAsync(_focusedPane.Editor.CaretOffset, cancellation.Token)
                .ConfigureAwait(true);
            if (items is null || items.Count == 0)
            {
                _viewModel.SetStatus("No implementations found.");
                return;
            }

            if (items.Count == 1)
            {
                _viewModel.SetStatus("Opened the implementation.");
                await NavigateToLocationAsync(items[0]).ConfigureAwait(true);
                return;
            }

            _viewModel.SetStatus($"{items.Count} implementations found.");
            _locationsOverlay.Show($"{items.Count} implementations", items);
        }
        catch (OperationCanceledException)
        {
            // A newer request replaced this one.
        }
    }

    private async Task ShowSignatureHelpAsync()
    {
        if (!_navigation.CanNavigate)
        {
            return;
        }

        var editor = _focusedPane.Editor;
        var cancellation = ReplaceCancellation(ref _signatureCancellation);
        try
        {
            var help = await _navigation.GetSignatureHelpAsync(editor.CaretOffset, cancellation.Token).ConfigureAwait(true);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            if (help is null)
            {
                _signatureBar.Hide();
                return;
            }

            _signatureLine = editor.TextArea.Caret.Line;
            _signatureBar.Show(help);
        }
        catch (OperationCanceledException)
        {
            // A newer keystroke replaced this request.
        }
    }

    private async void LocationsOverlay_OnLocationRequested(object? sender, CodeLocationItem item)
    {
        CloseNavigationPopups();
        await NavigateToLocationAsync(item).ConfigureAwait(true);
    }

    private async Task NavigateToLocationAsync(CodeLocationItem item)
    {
        var opened = await _viewModel.Documents.OpenAsync(item.FilePath).ConfigureAwait(true);
        if (!opened.IsSuccess)
        {
            _viewModel.SetStatus(opened.Error.Message);
            return;
        }

        // Activating shows the document in the focused editor before the first await.
        var diagnosticsRefresh = _viewModel.ActivateDocumentAsync(opened.Value);
        var editor = _focusedPane.Editor;
        var line = Math.Clamp(item.Line, 1, editor.Document.LineCount);
        var documentLine = editor.Document.GetLineByNumber(line);
        var column = Math.Clamp(item.Column, 1, documentLine.Length + 1);
        editor.CaretOffset = documentLine.Offset + column - 1;
        editor.ScrollTo(line, column);
        editor.Focus();
        _viewModel.SetStatus($"Opened {opened.Value.Title}:{line}");
        await diagnosticsRefresh.ConfigureAwait(true);
    }

    private void CloseNavigationPopups()
    {
        _locationsOverlay.Hide();
        _signatureBar.Hide();
        _focusedPane.Editor.Focus();
    }

    /// <summary>Cancels the request in <paramref name="source"/> and returns a fresh source for the next one.</summary>
    private static CancellationTokenSource ReplaceCancellation(ref CancellationTokenSource? source)
    {
        source?.Cancel();
        source?.Dispose();
        return source = new CancellationTokenSource();
    }
}
