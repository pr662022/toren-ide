namespace Toren.Language.CSharp.Models;

public sealed record CSharpSignatureHelp(IReadOnlyList<CSharpSignature> Signatures, int ActiveSignature, int ActiveParameter);

