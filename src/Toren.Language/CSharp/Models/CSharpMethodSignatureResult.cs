namespace Toren.Language.CSharp.Models;

public sealed record CSharpMethodSignature(string MethodName, string ParameterList);

public sealed record CSharpMethodSignatureResult(CSharpMethodSignature? Signature, string? Error);
