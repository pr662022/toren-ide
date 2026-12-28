using Toren.Debugging.Models;

namespace Toren.App.Debugging.ViewModels;

/// <summary>A variable, field, collection element, element range or message in the Locals/Watch tree.</summary>
public partial class DebugVariableNodeViewModel : DebugExpandableViewModel
{
    public DebugVariableNodeViewModel(string name, string value, string? type, bool isMessage = false)
    {
        Name = name;
        Value = value;
        Type = type;
        IsMessage = isMessage;
    }

    public string Name { get; }

    public string Value { get; }

    public string? Type { get; }

    /// <summary>Placeholder or error text rather than a real variable.</summary>
    public bool IsMessage { get; }

    public bool IsVariable => !IsMessage;

    public static DebugVariableNodeViewModel FromVariable(DebugVariable variable, DebugVariableLoader loader)
    {
        ArgumentNullException.ThrowIfNull(variable);
        var node = new DebugVariableNodeViewModel(variable.Name, variable.Value, variable.Type);
        node.SetChildrenSource(
            variable.VariablesReference,
            variable.IndexedVariables,
            loader,
            namedVariables: variable.NamedVariables);
        return node;
    }

    public static DebugVariableNodeViewModel Range(
        int variablesReference,
        DebugVariablePage page,
        DebugVariableLoader loader)
    {
        ArgumentNullException.ThrowIfNull(page);
        var node = new DebugVariableNodeViewModel(
            $"[{page.Start}..{page.Start + page.Count - 1}]",
            string.Empty,
            null);
        node.SetChildrenSource(variablesReference, null, loader, page);
        return node;
    }

    public static DebugVariableNodeViewModel Message(string text) =>
        new(text, string.Empty, null, isMessage: true);
}
