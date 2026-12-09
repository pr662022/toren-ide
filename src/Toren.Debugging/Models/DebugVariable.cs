namespace Toren.Debugging.Models;

/// <param name="VariablesReference">Greater than 0 when the variable has children (fields, elements).</param>
/// <param name="IndexedVariables">Number of indexed children (collection elements), when the adapter reports it.</param>
/// <param name="NamedVariables">Number of named children (fields, properties), when the adapter reports it.</param>
public sealed record DebugVariable(
    string Name,
    string Value,
    string? Type,
    int VariablesReference,
    int? IndexedVariables = null,
    int? NamedVariables = null);
