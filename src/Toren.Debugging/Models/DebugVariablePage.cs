namespace Toren.Debugging.Models;

/// <summary>
/// A slice of a variable's children: <paramref name="Count"/> children from index <paramref name="Start"/>,
/// counted among the <paramref name="Filter"/> kind of children.
/// </summary>
public sealed record DebugVariablePage(
    int Start,
    int Count,
    DebugVariableFilter Filter = DebugVariableFilter.Indexed);
