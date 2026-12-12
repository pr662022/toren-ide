using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Toren.App.Navigation.Adapters;
using Toren.App.ViewModels;
using Toren.App.Views.Refactoring;
using Toren.Language.CSharp.Services;

namespace Toren.App;

/// <summary>
/// Refactorings with a preview: Extract Method (Ctrl+Shift+M, with statements selected) and
/// Change Signature (Ctrl+Shift+P, caret on a method name). The overlay shows the changes as a
/// diff; nothing is edited until the user chooses Apply.
/// </summary>
internal sealed partial class MainWindow
{
    private enum RefactoringKind
    {
        ExtractMethod,
        ChangeSignature,
    }

    private RefactoringViewModel _refactoring = null!;
    private RefactoringPreviewOverlay _refactoringOverlay = null!;
    private CancellationTokenSource? _refactoringCancellation;
    private RefactoringKind _refactoringKind;
    private int _refactoringSelectionStart;
    private int _refactoringSelectionLength;
    private int _refactoringOffset;

    private void InitializeRefactoring()
    {
        _refactoring = new RefactoringViewModel(
            new RoslynCSharpRefactoringService(new RoslynCSharpNavigationService()),
            new FolderSemanticContextProvider(),
            _viewModel.Documents);

        _refactoringOverlay = new RefactoringPreviewOverlay();
        _refactoringOverlay.InputSubmitted += async (_, _) => await RefreshRefactoringPreviewAsync().ConfigureAwait(true);
        _refactoringOverlay.ApplyRequested += async (_, _) => await ApplyRefactoringAsync().ConfigureAwait(true);
        _refactoringOverlay.CancelRequested += (_, _) => CloseRefactoring();

        if (EditorArea.Parent is Panel host)
        {
            host.Children.Add(_refactoringOverlay);
        }

        AddHandler(KeyDownEvent, Refactoring_OnKeyDown, RoutingStrategies.Tunnel);
    }

    private async void Refactoring_OnKeyDown(object? sender, KeyEventArgs eventArgs)
    {
        var control = eventArgs.KeyModifiers.HasFlag(KeyModifiers.Control)
            || eventArgs.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!control
            || !eventArgs.KeyModifiers.HasFlag(KeyModifiers.Shift)
            || eventArgs.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            return;
        }

        if (eventArgs.Key == Key.M)
        {
            eventArgs.Handled = true;
            await StartExtractMethodAsync().ConfigureAwait(true);
        }
        else if (eventArgs.Key == Key.P)
        {
            eventArgs.Handled = true;
            await StartChangeSignatureAsync().ConfigureAwait(true);
        }
    }

    private async Task StartExtractMethodAsync()
    {
        if (!_refactoring.CanRefactor)
        {
            _viewModel.SetStatus("Extract Method works in C# files.");
            return;
        }

        var editor = _focusedPane.Editor;
        if (editor.SelectionLength == 0)
        {
            _viewModel.SetStatus("Select the statements you want to extract first.");
            return;
        }

        _refactoringKind = RefactoringKind.ExtractMethod;
        _refactoringSelectionStart = editor.SelectionStart;
        _refactoringSelectionLength = editor.SelectionLength;

        CloseNavigationPopups();
        _refactoringOverlay.Open("Extract Method", "Method name", "ExtractedMethod");
        await RefreshRefactoringPreviewAsync().ConfigureAwait(true);
    }

    private async Task StartChangeSignatureAsync()
    {
        if (!_refactoring.CanRefactor)
        {
            _viewModel.SetStatus("Change Signature works in C# files.");
            return;
        }

        var offset = _focusedPane.Editor.CaretOffset;
        var cancellation = ReplaceCancellation(ref _refactoringCancellation);
        try
        {
            var signature = await _refactoring.GetMethodSignatureAsync(offset, cancellation.Token).ConfigureAwait(true);
            if (signature.Signature is null)
            {
                _viewModel.SetStatus(signature.Error ?? "Place the caret on the name of a method.");
                return;
            }

            _refactoringKind = RefactoringKind.ChangeSignature;
            _refactoringOffset = offset;

            CloseNavigationPopups();
            _refactoringOverlay.Open($"Change Signature: {signature.Signature.MethodName}", "Parameters", signature.Signature.ParameterList);
            _refactoringOverlay.ShowHint("Edit the parameter list (reorder, remove or add parameters) and press Enter to preview the changes.");
        }
        catch (OperationCanceledException)
        {
            // A newer request replaced this one.
        }
    }

    private async Task RefreshRefactoringPreviewAsync()
    {
        var cancellation = ReplaceCancellation(ref _refactoringCancellation);
        _refactoringOverlay.ShowHint("Preparing the preview…");
        try
        {
            var result = _refactoringKind == RefactoringKind.ExtractMethod
                ? await _refactoring.PreviewExtractMethodAsync(
                    _refactoringSelectionStart,
                    _refactoringSelectionLength,
                    _refactoringOverlay.InputValue,
                    cancellation.Token).ConfigureAwait(true)
                : await _refactoring.PreviewChangeSignatureAsync(
                    _refactoringOffset,
                    _refactoringOverlay.InputValue,
                    cancellation.Token).ConfigureAwait(true);

            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            if (result.Preview is null)
            {
                _refactoringOverlay.ShowError(result.Error ?? "The refactoring could not be prepared.");
            }
            else
            {
                _refactoringOverlay.ShowPreview(result.Preview);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer preview replaced this one.
        }
    }

    private async Task ApplyRefactoringAsync()
    {
        var error = await _refactoring.ApplyAsync().ConfigureAwait(true);
        if (error is not null)
        {
            _refactoringOverlay.ShowError(error);
            return;
        }

        _refactoringOverlay.Close();
        _focusedPane.Editor.Focus();
        _viewModel.SetStatus("Refactoring applied. The changed files are modified; review them and save (Ctrl+Z undoes it).");
    }

    private void CloseRefactoring()
    {
        _refactoringCancellation?.Cancel();
        _refactoring.Discard();
        _refactoringOverlay.Close();
        _focusedPane.Editor.Focus();
    }
}
