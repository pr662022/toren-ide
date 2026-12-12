using System;
using System.Collections.Generic;
using System.Text;

namespace Toren.Language.CSharp.Models;

public sealed record CSharpRefactoringResult(
    IReadOnlyList<CSharpFileChange> Changes,
    IReadOnlyList<string> Warnings,
    string? Error)
{
    public bool IsSuccess => Error is null;

    public static CSharpRefactoringResult Success(
        IReadOnlyList<CSharpFileChange> changes,
        IReadOnlyList<string>? warnings = null) => new(changes, warnings ?? [], null);

    public static CSharpRefactoringResult Failure(string error) => new([], [], error);
}
