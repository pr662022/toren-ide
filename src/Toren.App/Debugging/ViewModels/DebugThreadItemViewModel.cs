using CommunityToolkit.Mvvm.ComponentModel;
using Toren.Debugging.Models;

namespace Toren.App.Debugging.ViewModels;

/// <summary>One thread in the Threads view while the debuggee is paused.</summary>
public sealed partial class DebugThreadItemViewModel(DebugThread thread, bool isStoppedThread) : ObservableObject
{
    public int Id { get; } = thread.Id;

    public string Name { get; } = thread.Name;

    /// <summary>The thread the adapter reported as stopped (breakpoint, step, exception, ...).</summary>
    public bool IsStoppedThread { get; } = isStoppedThread;

    public string Description => IsStoppedThread ? $"#{Id} \u00B7 stopped here" : $"#{Id}";

    /// <summary>The thread whose call stack and locals are shown, and which Step/Continue act on.</summary>
    [ObservableProperty]
    private bool _isCurrent;
}
