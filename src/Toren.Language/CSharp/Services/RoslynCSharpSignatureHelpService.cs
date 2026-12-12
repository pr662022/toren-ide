using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Toren.Language.CSharp.Contracts;
using Toren.Language.CSharp.Models;

namespace Toren.Language.CSharp.Services;

/// <summary>
/// Lists the overloads of the call whose arguments contain the caret and works out which
/// parameter the caret is on by counting the commas before it.
/// </summary>
public sealed class RoslynCSharpSignatureHelpService : ICSharpSignatureHelpService
{
    public Task<CSharpSignatureHelp?> GetSignatureHelpAsync(
        CSharpSemanticContext context,
        int offset,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.Run(() => GetSignatureHelp(context, offset, cancellationToken), cancellationToken);
    }

    private static CSharpSignatureHelp? GetSignatureHelp(
        CSharpSemanticContext context,
        int offset,
        CancellationToken cancellationToken)
    {
        var roslynContext = RoslynCompilationContextFactory.Create(context, cancellationToken);
        if (roslynContext is null)
        {
            return null;
        }

        var root = roslynContext.ActiveTree.GetRoot(cancellationToken);
        var position = Math.Clamp(offset, 0, Math.Max(0, root.FullSpan.End - 1));
        var start = root.FindToken(position).Parent;

        // The innermost call wins, so Outer(Inner(|)) describes Inner.
        foreach (var node in start?.AncestorsAndSelf() ?? Enumerable.Empty<SyntaxNode>())
        {
            var arguments = node switch
            {
                InvocationExpressionSyntax invocation => invocation.ArgumentList,
                ObjectCreationExpressionSyntax creation => creation.ArgumentList,
                ImplicitObjectCreationExpressionSyntax implicitCreation => implicitCreation.ArgumentList,
                _ => null,
            };
            if (arguments is null || !ContainsCaret(arguments, offset))
            {
                continue;
            }

            var help = Describe(roslynContext.SemanticModel, node, arguments, offset);
            if (help is not null)
            {
                return help;
            }
        }

        return null;
    }

    private static bool ContainsCaret(ArgumentListSyntax arguments, int offset)
    {
        var end = arguments.CloseParenToken.IsMissing
            ? arguments.Span.End
            : arguments.CloseParenToken.SpanStart;
        return offset >= arguments.OpenParenToken.Span.End && offset <= end;
    }

    private static CSharpSignatureHelp? Describe(
        SemanticModel model,
        SyntaxNode call,
        ArgumentListSyntax arguments,
        int offset)
    {
        var chosen = model.GetSymbolInfo(call).Symbol as IMethodSymbol;
        var candidates = call is InvocationExpressionSyntax invocation
            ? model.GetMemberGroup(invocation.Expression).OfType<IMethodSymbol>().ToList()
            : GetConstructors(model, call);

        if (candidates.Count == 0)
        {
            candidates = model.GetSymbolInfo(call).CandidateSymbols.OfType<IMethodSymbol>().ToList();
        }

        if (candidates.Count == 0 && chosen is not null)
        {
            candidates.Add(chosen);
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        var activeParameter = arguments.Arguments.GetSeparators().Count(separator => separator.Span.End <= offset);
        var activeSignature = chosen is null
            ? -1
            : candidates.FindIndex(candidate => SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, chosen.OriginalDefinition));
        if (activeSignature < 0)
        {
            // No overload was picked yet (the call is incomplete): take the first that has room for this argument.
            activeSignature = candidates.FindIndex(candidate =>
                candidate.Parameters.Length > activeParameter || candidate.Parameters.LastOrDefault()?.IsParams == true);
        }

        var signatures = candidates
            .Select(static candidate => new CSharpSignature(
                candidate.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                candidate.Parameters
                    .Select(static parameter => parameter.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))
                    .ToArray()))
            .ToArray();

        return new CSharpSignatureHelp(signatures, Math.Max(activeSignature, 0), activeParameter);
    }

    private static List<IMethodSymbol> GetConstructors(SemanticModel model, SyntaxNode creation)
    {
        if (model.GetTypeInfo(creation).Type is not INamedTypeSymbol type)
        {
            return [];
        }

        var accessible = type.InstanceConstructors
            .Where(constructor => model.IsAccessible(creation.SpanStart, constructor))
            .ToList();
        return accessible.Count > 0 ? accessible : type.InstanceConstructors.ToList();
    }
}
