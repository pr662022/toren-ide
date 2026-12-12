using Toren.Language.CSharp.Models;

namespace Toren.Language.CSharp.Contracts;

public interface ICSharpNavigationService
{
    /// <summary>Finds the uses of the symbol at <paramref name="offset"/> in the documents of the context.</summary>
    Task<IReadOnlyList<CSharpReference>> FindReferencesAsync(
        CSharpSemanticContext context,
        int offset,
        CancellationToken cancellationToken = default);

    /// <summary>Finds the types or members that implement or override the symbol at <paramref name="offset"/>.</summary>
    Task<IReadOnlyList<CSharpWorkspaceSymbol>> FindImplementationsAsync(
        CSharpSemanticContext context,
        int offset,
        CancellationToken cancellationToken = default);
}
