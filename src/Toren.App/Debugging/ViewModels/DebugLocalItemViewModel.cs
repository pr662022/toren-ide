namespace Toren.App.Debugging.ViewModels;

/// <summary>A top-level local variable of the selected stack frame.</summary>
public sealed class DebugLocalItemViewModel : DebugVariableNodeViewModel
{
    public DebugLocalItemViewModel(
        string scopeName,
        string name,
        string value,
        string? type,
        int variablesReference,
        DebugVariableLoader? loader = null,
        int? indexedVariables = null,
        int? namedVariables = null)
        : base(name, value, type)
    {
        ScopeName = scopeName;
        VariablesReference = variablesReference;
        SetChildrenSource(variablesReference, indexedVariables, loader, namedVariables: namedVariables);
    }

    public string ScopeName { get; }

    public int VariablesReference { get; }
}
