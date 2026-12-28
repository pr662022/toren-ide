using CommunityToolkit.Mvvm.ComponentModel;

namespace Toren.App.Debugging.ViewModels;

/// <summary>One "break on exceptions" choice offered by the adapter (for example "all").</summary>
public sealed partial class DebugExceptionFilterItemViewModel : ObservableObject
{
    private readonly Func<Task> _onChanged;
    private readonly bool _initialized;

    [ObservableProperty]
    private bool _isEnabled;

    public DebugExceptionFilterItemViewModel(string filter, string label, bool isEnabled, Func<Task> onChanged)
    {
        Filter = filter;
        Label = label;
        _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
        IsEnabled = isEnabled;
        _initialized = true;
    }

    public string Filter { get; }

    public string Label { get; }

    partial void OnIsEnabledChanged(bool value)
    {
        // Only the user's later changes are sent; the initial value is applied by the caller.
        if (_initialized)
        {
            _ = _onChanged();
        }
    }
}
