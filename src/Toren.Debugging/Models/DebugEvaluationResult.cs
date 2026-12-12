namespace Toren.Debugging.Models;

/// <param name="VariablesReference">Greater than 0 when the result has children that can be expanded.</param>
/// <param name="IndexedVariables">Number of indexed children, when the adapter reports it.</param>
/// <param name="NamedVariables">Number of named children, when the adapter reports it.</param>
public sealed record DebugEvaluationResult(
    string Value,
    string? Type,
    int VariablesReference,
    int? IndexedVariables = null,
    int? NamedVariables = null);
