using Toren.Language.CSharp.Models;

namespace Toren.Language.CSharp.Contracts;

/// <summary>
/// Computes refactorings as text edits. Nothing is changed by the service itself, so the caller
/// can show the edits as a preview first and apply them only when the user agrees.
/// </summary>
public interface ICSharpRefactoringService
{
    /// <summary>Moves the selected statements into a new private method and replaces them with a call.</summary>
    Task<CSharpRefactoringResult> ExtractMethodAsync(
        CSharpSemanticContext context,
        int selectionStart,
        int selectionLength,
        string methodName,
        CancellationToken cancellationToken = default);

    /// <summary>The current parameter list of the method at <paramref name="offset"/>, or why it cannot be changed.</summary>
    Task<CSharpMethodSignatureResult> GetMethodSignatureAsync(
        CSharpSemanticContext context,
        int offset,
        CancellationToken cancellationToken = default);

    /// <summary>Changes the parameters of the method at <paramref name="offset"/> and updates its calls.</summary>
    /// <param name="newParameterList">The parameters as written in C#, without parentheses.</param>
    Task<CSharpRefactoringResult> ChangeSignatureAsync(
        CSharpSemanticContext context,
        int offset,
        string newParameterList,
        CancellationToken cancellationToken = default);
}
