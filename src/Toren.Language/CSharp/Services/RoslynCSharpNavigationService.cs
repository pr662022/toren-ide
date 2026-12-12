using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Toren.Language.CSharp.Contracts;
using Toren.Language.CSharp.Models;

namespace Toren.Language.CSharp.Services;

/// <summary>
/// Find All References and Go to Implementation over the compilation of one project. The
/// compilation is built by <see cref="RoslynCompilationContextFactory"/>, like for highlighting,
/// so generated code is part of it; results are limited to the documents of the context.
/// </summary>
public sealed class RoslynCSharpNavigationService : ICSharpNavigationService
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    public Task<IReadOnlyList<CSharpReference>> FindReferencesAsync(
        CSharpSemanticContext context,
        int offset,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.Run<IReadOnlyList<CSharpReference>>(
            () => FindReferences(context, offset, cancellationToken),
            cancellationToken);
    }

    public Task<IReadOnlyList<CSharpWorkspaceSymbol>> FindImplementationsAsync(
        CSharpSemanticContext context,
        int offset,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.Run<IReadOnlyList<CSharpWorkspaceSymbol>>(
            () => FindImplementations(context, offset, cancellationToken),
            cancellationToken);
    }

    private static CSharpReference[] FindReferences(
        CSharpSemanticContext context,
        int offset,
        CancellationToken cancellationToken)
    {
        var roslynContext = RoslynCompilationContextFactory.Create(context, cancellationToken);
        var target = roslynContext is null ? null : ResolveTarget(roslynContext, offset, cancellationToken);
        if (roslynContext is null || target is null)
        {
            return [];
        }

        var names = GetSearchNames(target);
        var documentPaths = new HashSet<string>(context.Documents.Select(static document => document.Path), PathComparer);
        var references = new List<CSharpReference>();

        foreach (var tree in roslynContext.Compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!documentPaths.Contains(tree.FilePath))
            {
                continue;
            }

            var text = tree.GetText(cancellationToken);
            SemanticModel? model = null;
            foreach (var token in tree.GetRoot(cancellationToken).DescendantTokens())
            {
                // Comparing names first avoids binding every identifier of every file.
                if (!token.IsKind(SyntaxKind.IdentifierToken) || !names.Contains(token.ValueText))
                {
                    continue;
                }

                model ??= roslynContext.Compilation.GetSemanticModel(tree, ignoreAccessibility: true);
                var symbol = RoslynSymbolResolver.FindSymbol(model, token.Parent, cancellationToken);
                if (symbol is null || !SymbolEqualityComparer.Default.Equals(Normalize(symbol), target))
                {
                    continue;
                }

                var position = tree.GetLineSpan(token.Span, cancellationToken).StartLinePosition;
                references.Add(new CSharpReference(
                    new CSharpSourceLocation(tree.FilePath, position.Line + 1, position.Character + 1),
                    text.Lines[position.Line].ToString().Trim()));
            }
        }

        return references
            .OrderBy(static reference => reference.Location.FilePath, PathComparer)
            .ThenBy(static reference => reference.Location.Line)
            .ThenBy(static reference => reference.Location.Column)
            .ToArray();
    }

    private static CSharpWorkspaceSymbol[] FindImplementations(
        CSharpSemanticContext context,
        int offset,
        CancellationToken cancellationToken)
    {
        var roslynContext = RoslynCompilationContextFactory.Create(context, cancellationToken);
        var target = roslynContext is null ? null : ResolveTarget(roslynContext, offset, cancellationToken);
        if (roslynContext is null || target is null)
        {
            return [];
        }

        var documentPaths = new HashSet<string>(context.Documents.Select(static document => document.Path), PathComparer);
        var found = new List<ISymbol>();
        foreach (var type in EnumerateTypes(roslynContext.Compilation.Assembly.GlobalNamespace))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (target is INamedTypeSymbol targetType)
            {
                if (!SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, targetType)
                    && InheritsFrom(type, targetType))
                {
                    found.Add(type);
                }
            }
            else if (target is IMethodSymbol or IPropertySymbol or IEventSymbol)
            {
                var implementation = FindMemberImplementation(type, target);
                if (implementation is not null)
                {
                    found.Add(implementation);
                }
            }
        }

        var results = new List<CSharpWorkspaceSymbol>();
        foreach (var symbol in found)
        {
            var location = symbol.Locations.FirstOrDefault(candidate =>
                candidate.IsInSource && documentPaths.Contains(candidate.SourceTree!.FilePath));
            if (location is null)
            {
                continue;
            }

            var position = location.SourceTree!.GetLineSpan(location.SourceSpan, cancellationToken).StartLinePosition;
            results.Add(new CSharpWorkspaceSymbol(
                symbol.Name,
                symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                RoslynSymbolMapper.MapKind(symbol.Kind),
                symbol.ContainingType?.Name ?? symbol.ContainingNamespace?.ToDisplayString(),
                new CSharpSourceLocation(location.SourceTree.FilePath, position.Line + 1, position.Character + 1)));
        }

        return results
            .OrderBy(static symbol => symbol.Location.FilePath, PathComparer)
            .ThenBy(static symbol => symbol.Location.Line)
            .ToArray();
    }

    /// <summary>The symbol under the caret, or just before it when the caret is right after a name.</summary>
    private static ISymbol? ResolveTarget(RoslynCompilationContext context, int offset, CancellationToken cancellationToken)
    {
        var root = context.ActiveTree.GetRoot(cancellationToken);
        var last = Math.Max(0, root.FullSpan.End - 1);
        var position = Math.Clamp(offset, 0, last);

        var token = root.FindToken(position);
        if (!token.IsKind(SyntaxKind.IdentifierToken) && position > 0)
        {
            token = root.FindToken(position - 1);
        }

        if (!token.IsKind(SyntaxKind.IdentifierToken))
        {
            return null;
        }

        var symbol = RoslynSymbolResolver.FindSymbol(context.SemanticModel, token.Parent, cancellationToken);
        return symbol is null ? null : Normalize(symbol);
    }

    /// <summary>
    /// Makes symbols comparable: constructed generics map to their definition, extension methods
    /// to the declared method and constructors to their type.
    /// </summary>
    private static ISymbol Normalize(ISymbol symbol)
    {
        if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor)
        {
            return constructor.ContainingType.OriginalDefinition;
        }

        if (symbol is IMethodSymbol { ReducedFrom: { } reduced })
        {
            symbol = reduced;
        }

        return symbol.OriginalDefinition;
    }

    private static HashSet<string> GetSearchNames(ISymbol target)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { target.Name };

        // [Foo] refers to FooAttribute.
        const string attributeSuffix = "Attribute";
        if (target.Name.Length > attributeSuffix.Length
            && target.Name.EndsWith(attributeSuffix, StringComparison.Ordinal))
        {
            names.Add(target.Name[..^attributeSuffix.Length]);
        }

        return names;
    }

    private static IEnumerable<INamedTypeSymbol> EnumerateTypes(INamespaceSymbol container)
    {
        foreach (var type in container.GetTypeMembers())
        {
            foreach (var nested in WithNestedTypes(type))
            {
                yield return nested;
            }
        }

        foreach (var child in container.GetNamespaceMembers())
        {
            foreach (var type in EnumerateTypes(child))
            {
                yield return type;
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> WithNestedTypes(INamedTypeSymbol type)
    {
        yield return type;
        foreach (var nestedType in type.GetTypeMembers())
        {
            foreach (var nested in WithNestedTypes(nestedType))
            {
                yield return nested;
            }
        }
    }

    private static bool InheritsFrom(INamedTypeSymbol type, INamedTypeSymbol target)
    {
        if (target.TypeKind == TypeKind.Interface)
        {
            return type.AllInterfaces.Any(candidate =>
                SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, target));
        }

        for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(baseType.OriginalDefinition, target))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The member of <paramref name="type"/> that implements or overrides <paramref name="target"/>.</summary>
    private static ISymbol? FindMemberImplementation(INamedTypeSymbol type, ISymbol target)
    {
        var containing = target.ContainingType;
        if (containing is null)
        {
            return null;
        }

        if (containing.TypeKind == TypeKind.Interface)
        {
            foreach (var implemented in type.AllInterfaces.Where(candidate =>
                         SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, containing)))
            {
                var interfaceMember = implemented.GetMembers(target.Name).FirstOrDefault(member =>
                    SymbolEqualityComparer.Default.Equals(member.OriginalDefinition, target));
                var implementation = interfaceMember is null ? null : type.FindImplementationForInterfaceMember(interfaceMember);

                // Report it on the type that declares it, not on every type that inherits it.
                if (implementation is not null
                    && SymbolEqualityComparer.Default.Equals(implementation.ContainingType, type))
                {
                    return implementation;
                }
            }

            return null;
        }

        if (!target.IsAbstract && !target.IsVirtual && !target.IsOverride)
        {
            return null;
        }

        foreach (var member in type.GetMembers(target.Name))
        {
            if (!member.IsOverride)
            {
                continue;
            }

            for (var overridden = GetOverridden(member); overridden is not null; overridden = GetOverridden(overridden))
            {
                if (SymbolEqualityComparer.Default.Equals(overridden.OriginalDefinition, target))
                {
                    return member;
                }
            }
        }

        return null;
    }

    private static ISymbol? GetOverridden(ISymbol member) => member switch
    {
        IMethodSymbol method => method.OverriddenMethod,
        IPropertySymbol property => property.OverriddenProperty,
        IEventSymbol @event => @event.OverriddenEvent,
        _ => null,
    };
}
