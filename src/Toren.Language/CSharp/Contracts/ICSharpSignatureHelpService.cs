using Toren.Language.CSharp.Models;

namespace Toren.Language.CSharp.Contracts;

public interface ICSharpSignatureHelpService
{
    /// <summary>Returns null when the caret is not inside the arguments of a call.</summary>
    Task<CSharpSignatureHelp?> GetSignatureHelpAsync(
        CSharpSemanticContext context,
        int offset,
        CancellationToken cancellationToken = default);
}
