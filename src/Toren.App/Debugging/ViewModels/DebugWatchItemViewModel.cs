using CommunityToolkit.Mvvm.ComponentModel;

namespace Toren.App.Debugging.ViewModels;

/// <summary>A watch expression; when its value is an object or collection it can be expanded like a local.</summary>
public sealed partial class DebugWatchItemViewModel(string expression) : DebugExpandableViewModel
{
    public string Expression { get; } = expression;

    [ObservableProperty]
    private string _value = string.Empty;

    [ObservableProperty]
    private string? _type;

    [ObservableProperty]
    private string? _errorMessage;
}
