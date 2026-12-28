using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Toren.Debugging.Models;

namespace Toren.App.Debugging.ViewModels;

/// <summary>
/// Something in the Locals or Watch tree that may have children. Children are loaded from the
/// adapter only when the node is first expanded; until then a "Loading…" placeholder makes the
/// expander arrow visible. Collections with more than <see cref="PageSize"/> elements are split
/// into range nodes ([0..99], [100..199], ...) so a huge list never floods the UI.
/// </summary>
public abstract partial class DebugExpandableViewModel : ObservableObject
{
    public const int PageSize = 100;

    private DebugVariableLoader? _loader;
    private int _variablesReference;
    private int _indexedVariables;
    private int _namedVariables;
    private DebugVariablePage? _page;
    private int _version;
    private bool _childrenRequested;

    [ObservableProperty]
    private bool _isExpanded;

    public ObservableCollection<DebugVariableNodeViewModel> Children { get; } = new();

    public bool HasChildren => _loader is not null && _variablesReference > 0;

    /// <summary>
    /// Points this node at new children (or none). Called when a value is (re)evaluated at a new stop;
    /// it collapses the node and forgets previously loaded children, which belong to the old stop.
    /// </summary>
    public void SetChildrenSource(
        int variablesReference,
        int? indexedVariables,
        DebugVariableLoader? loader,
        DebugVariablePage? page = null,
        int? namedVariables = null)
    {
        _version++;
        _loader = loader;
        _variablesReference = loader is null ? 0 : variablesReference;
        _indexedVariables = indexedVariables ?? 0;
        _namedVariables = namedVariables ?? 0;
        _page = page;
        _childrenRequested = false;
        IsExpanded = false;
        Children.Clear();
        if (HasChildren)
        {
            Children.Add(DebugVariableNodeViewModel.Message("Loading\u2026"));
        }

        OnPropertyChanged(nameof(HasChildren));
    }

    public async Task LoadChildrenAsync(CancellationToken cancellationToken = default)
    {
        if (_childrenRequested || !HasChildren)
        {
            return;
        }

        _childrenRequested = true;
        var version = _version;
        var loader = _loader!;
        var reference = _variablesReference;

        // Split whichever kind of children the adapter reports in large numbers. DAP expects
        // collection elements as "indexed", but netcoredbg reports array elements as "named".
        var (total, filter) = _indexedVariables > PageSize
            ? (_indexedVariables, DebugVariableFilter.Indexed)
            : _namedVariables > PageSize
                ? (_namedVariables, DebugVariableFilter.Named)
                : (0, DebugVariableFilter.Indexed);
        if (_page is null && total > 0)
        {
            Children.Clear();
            for (var start = 0; start < total; start += PageSize)
            {
                var count = Math.Min(PageSize, total - start);
                Children.Add(DebugVariableNodeViewModel.Range(
                    reference,
                    new DebugVariablePage(start, count, filter),
                    loader));
            }

            return;
        }

        var result = await loader(reference, _page, cancellationToken).ConfigureAwait(true);
        if (version != _version)
        {
            // The node was pointed at a newer stop while loading; these children are stale.
            return;
        }

        Children.Clear();
        if (result.IsFailure)
        {
            Children.Add(DebugVariableNodeViewModel.Message(result.Error.Message));
            return;
        }

        foreach (var variable in result.Value!)
        {
            Children.Add(DebugVariableNodeViewModel.FromVariable(variable, loader));
        }

        if (Children.Count == 0)
        {
            Children.Add(DebugVariableNodeViewModel.Message("(no members)"));
        }
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
        {
            _ = LoadChildrenAsync();
        }
    }
}
