using Toren.Core.Results;
using Toren.Debugging.Models;

namespace Toren.App.Debugging.ViewModels;

/// <summary>Loads the children of a variable (optionally one page of a large collection).</summary>
public delegate Task<Result<IReadOnlyList<DebugVariable>>> DebugVariableLoader(
    int variablesReference,
    DebugVariablePage? page,
    CancellationToken cancellationToken);
