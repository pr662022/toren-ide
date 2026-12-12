using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Toren.Language.CSharp.Contracts;
using Toren.Language.CSharp.Models;

namespace Toren.Language.CSharp.Services;

/// <summary>
/// Basic Extract Method and Change Signature. Both only compute edits. Anything they cannot
/// do safely (for example a selection with "return", or a virtual method whose overrides
/// would also have to change) is reported as an error instead of producing broken code.
/// </summary>
public sealed class RoslynCSharpRefactoringService(ICSharpNavigationService navigationService) : ICSharpRefactoringService
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private readonly ICSharpNavigationService _navigationService = navigationService
        ?? throw new ArgumentNullException(nameof(navigationService));

    // ---------------------------------------------------------------- Extract Method

    public Task<CSharpRefactoringResult> ExtractMethodAsync(
        CSharpSemanticContext context,
        int selectionStart,
        int selectionLength,
        string methodName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(methodName);

        return Task.Run(
            () => ExtractMethod(context, selectionStart, selectionLength, methodName.Trim(), cancellationToken),
            cancellationToken);
    }

    private static CSharpRefactoringResult ExtractMethod(
        CSharpSemanticContext context,
        int selectionStart,
        int selectionLength,
        string methodName,
        CancellationToken cancellationToken)
    {
        if (!SyntaxFacts.IsValidIdentifier(methodName))
        {
            return CSharpRefactoringResult.Failure($"'{methodName}' is not a valid method name.");
        }

        var roslynContext = RoslynCompilationContextFactory.Create(context, cancellationToken);
        if (roslynContext is null)
        {
            return CSharpRefactoringResult.Failure("The document could not be analyzed.");
        }

        var text = roslynContext.SourceText;
        var span = TrimSelection(text, selectionStart, selectionLength);
        if (span is null)
        {
            return CSharpRefactoringResult.Failure("Select the statements you want to extract.");
        }

        var root = roslynContext.ActiveTree.GetRoot(cancellationToken);
        var (selected, problem) = FindSelectedStatements(root, span.Value);
        if (problem is not null)
        {
            return CSharpRefactoringResult.Failure(problem);
        }

        var first = selected[0];
        var last = selected[^1];

        // The preview shows exactly what is extracted, so a selection that only touches a statement
        // (or includes a comment) is widened to whole statements instead of being refused.
        var widened = first.SpanStart != span.Value.Start || last.Span.End != span.Value.End;
        var method = first.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
        if (method is null)
        {
            return CSharpRefactoringResult.Failure("The selection must be inside a method.");
        }

        if (first.Ancestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, method))
                .Any(static ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
        {
            return CSharpRefactoringResult.Failure("Extract Method does not support code inside lambdas or local functions yet.");
        }

        if (method is MethodDeclarationSyntax { TypeParameterList: not null })
        {
            return CSharpRefactoringResult.Failure("Extract Method does not support generic methods yet.");
        }

        if (selected.Any(static statement => statement.DescendantNodesAndSelf()
                .Any(static node => node is AwaitExpressionSyntax or YieldStatementSyntax)))
        {
            return CSharpRefactoringResult.Failure("Extract Method does not support await or yield yet.");
        }

        var model = roslynContext.SemanticModel;
        var control = model.AnalyzeControlFlow(first, last);
        if (control is null || !control.Succeeded)
        {
            return CSharpRefactoringResult.Failure("The selection could not be analyzed.");
        }

        if (control.ExitPoints.Length > 0)
        {
            return CSharpRefactoringResult.Failure("The selection contains return, break, continue or goto statements that leave it.");
        }

        var data = model.AnalyzeDataFlow(first, last);
        if (data is null || !data.Succeeded)
        {
            return CSharpRefactoringResult.Failure("The selection could not be analyzed.");
        }

        // Values that flow in become parameters.
        var inputs = new List<ISymbol>();
        foreach (var symbol in data.DataFlowsIn)
        {
            if (symbol is IParameterSymbol { RefKind: not RefKind.None })
            {
                return CSharpRefactoringResult.Failure($"'{symbol.Name}' is a ref or out parameter, which Extract Method does not support yet.");
            }

            if (symbol is not ILocalSymbol and not IParameterSymbol)
            {
                return CSharpRefactoringResult.Failure($"The selection uses '{symbol.Name}', which cannot be passed as a parameter yet.");
            }

            inputs.Add(symbol);
        }

        inputs = inputs.OrderBy(static symbol => symbol.Locations.FirstOrDefault()?.SourceSpan.Start ?? 0).ToList();

        // A value that flows out and is used afterwards becomes the return value.
        var outputs = data.DataFlowsOut.ToList();
        if (outputs.Count > 1)
        {
            return CSharpRefactoringResult.Failure("More than one value is used after the selection; Extract Method returns at most one value yet.");
        }

        if (outputs.Count == 1 && outputs[0] is not ILocalSymbol and not IParameterSymbol)
        {
            return CSharpRefactoringResult.Failure($"'{outputs[0].Name}' cannot be returned from an extracted method yet.");
        }

        var parameterTexts = new List<string>();
        foreach (var input in inputs)
        {
            if (!TryGetTypeName(input, out var inputType))
            {
                return CSharpRefactoringResult.Failure($"The type of '{input.Name}' cannot be written out (for example an anonymous type).");
            }

            parameterTexts.Add($"{inputType} {input.Name}");
        }

        var returnType = "void";
        var output = outputs.Count == 1 ? outputs[0] : null;
        if (output is not null && !TryGetTypeName(output, out returnType))
        {
            return CSharpRefactoringResult.Failure($"The type of '{output.Name}' cannot be written out (for example an anonymous type).");
        }

        var enclosing = model.GetDeclaredSymbol(method, cancellationToken);
        if (enclosing is null)
        {
            return CSharpRefactoringResult.Failure("The enclosing method could not be analyzed.");
        }

        if (enclosing.ContainingType.GetMembers(methodName).Length > 0)
        {
            return CSharpRefactoringResult.Failure($"A member named '{methodName}' already exists in {enclosing.ContainingType.Name}.");
        }

        // The new method text.
        var newline = GetNewLine(text);
        var baseIndent = LeadingWhitespace(text.Lines.GetLineFromPosition(method.SpanStart).ToString());
        var indentUnit = baseIndent.Contains('\t') ? "\t" : "    ";
        var bodyIndent = baseIndent + indentUnit;
        var firstLineIndent = LeadingWhitespace(text.Lines.GetLineFromPosition(first.SpanStart).ToString());
        var selectedLines = text.ToString(TextSpan.FromBounds(first.SpanStart, last.Span.End))
            .Replace("\r\n", "\n")
            .Split('\n');

        var newMethod = new StringBuilder();
        newMethod.Append(newline).Append(newline).Append(baseIndent)
            .Append("private ").Append(enclosing.IsStatic ? "static " : string.Empty)
            .Append(returnType).Append(' ').Append(methodName)
            .Append('(').Append(string.Join(", ", parameterTexts)).Append(')')
            .Append(newline).Append(baseIndent).Append('{');
        for (var index = 0; index < selectedLines.Length; index++)
        {
            var line = selectedLines[index];
            if (index > 0 && line.StartsWith(firstLineIndent, StringComparison.Ordinal))
            {
                line = line[firstLineIndent.Length..];
            }

            newMethod.Append(newline);
            if (line.Length > 0)
            {
                newMethod.Append(bodyIndent).Append(line);
            }
        }

        if (output is not null)
        {
            newMethod.Append(newline).Append(bodyIndent).Append("return ").Append(output.Name).Append(';');
        }

        newMethod.Append(newline).Append(baseIndent).Append('}');

        // The call that replaces the selection.
        var call = $"{methodName}({string.Join(", ", inputs.Select(static input => input.Name))})";
        var callStatement = output is null
            ? $"{call};"
            : data.VariablesDeclared.Any(declared => SymbolEqualityComparer.Default.Equals(declared, output))
                ? $"var {output.Name} = {call};"
                : $"{output.Name} = {call};";

        var edits = new[]
        {
            new CSharpTextEdit("",first.SpanStart, last.Span.End - first.SpanStart, callStatement),
            new CSharpTextEdit("",method.Span.End, 0, newMethod.ToString()),
        };
        return CSharpRefactoringResult.Success(
            [new CSharpFileChange(roslynContext.ActiveTree.FilePath, edits)],
            widened ? ["The selection was extended to whole statements."] : null);
    }

    private static TextSpan? TrimSelection(SourceText text, int start, int length)
    {
        var from = Math.Clamp(start, 0, text.Length);
        var to = Math.Clamp(start + length, from, text.Length);
        while (from < to && char.IsWhiteSpace(text[from]))
        {
            from++;
        }

        while (to > from && char.IsWhiteSpace(text[to - 1]))
        {
            to--;
        }

        return from < to ? TextSpan.FromBounds(from, to) : null;
    }

    /// <summary>The statements of one block that the selection touches, or the reason there are none.</summary>
    private static (List<StatementSyntax> Statements, string? Problem) FindSelectedStatements(SyntaxNode root, TextSpan span)
    {
        var node = root.FindNode(span, getInnermostNodeForTie: true);
        var block = node as BlockSyntax;

        // A selected nested block "{ ... }" is one statement of its parent block, not a container.
        if (block is not null && block.Parent is BlockSyntax parent && span.Contains(block.Span))
        {
            block = parent;
        }

        block ??= node.AncestorsAndSelf().OfType<BlockSyntax>().FirstOrDefault();
        if (block is null)
        {
            return ([], "The selection must be inside a method body. Top-level statements and expression-bodied members are not supported yet.");
        }

        var touched = block.Statements.Where(statement => statement.Span.OverlapsWith(span)).ToList();
        return touched.Count == 0
            ? ([], "The selection does not contain a statement. Select the code you want to move into a new method.")
            : (touched, null);
    }

    private static bool TryGetTypeName(ISymbol symbol, out string typeName)
    {
        var type = symbol switch
        {
            ILocalSymbol local => local.Type,
            IParameterSymbol parameter => parameter.Type,
            _ => null,
        };

        typeName = type?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) ?? string.Empty;
        return type is not null
            && type.TypeKind != TypeKind.Error
            && !typeName.Contains("<anonymous", StringComparison.Ordinal);
    }

    private static string LeadingWhitespace(string line)
    {
        var length = 0;
        while (length < line.Length && line[length] is ' ' or '\t')
        {
            length++;
        }

        return line[..length];
    }

    private static string GetNewLine(SourceText text)
    {
        if (text.Lines.Count < 2)
        {
            return "\n";
        }

        var firstLine = text.Lines[0];
        return firstLine.EndIncludingLineBreak - firstLine.End == 2 ? "\r\n" : "\n";
    }

    // ---------------------------------------------------------------- Change Signature

    public Task<CSharpMethodSignatureResult> GetMethodSignatureAsync(
        CSharpSemanticContext context,
        int offset,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.Run(() =>
        {
            var roslynContext = RoslynCompilationContextFactory.Create(context, cancellationToken);
            if (roslynContext is null)
            {
                return new CSharpMethodSignatureResult(null, "The document could not be analyzed.");
            }

            var resolved = ResolveMethod(roslynContext, context, offset, cancellationToken);
            return resolved.Error is not null
                ? new CSharpMethodSignatureResult(null, resolved.Error)
                : new CSharpMethodSignatureResult(
                    new CSharpMethodSignature(
                        resolved.Method!.Name,
                        string.Join(", ", resolved.Declaration!.ParameterList.Parameters.Select(static parameter => parameter.ToString()))),
                    null);
        }, cancellationToken);
    }

    public async Task<CSharpRefactoringResult> ChangeSignatureAsync(
        CSharpSemanticContext context,
        int offset,
        string newParameterList,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(newParameterList);

        var parsed = SyntaxFactory.ParseParameterList($"({newParameterList})");
        if (parsed.GetDiagnostics().Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            || parsed.Parameters.Any(static parameter => parameter.Type is null || parameter.Identifier.IsMissing))
        {
            return CSharpRefactoringResult.Failure("The parameter list is not valid. Write it as in C#, for example: int a, string b = \"x\"");
        }

        if (parsed.Parameters.Any(static parameter => parameter.Modifiers.Any(SyntaxKind.ParamsKeyword)))
        {
            return CSharpRefactoringResult.Failure("Change Signature does not support params parameters yet.");
        }

        if (parsed.Parameters.Select(static parameter => parameter.Identifier.ValueText).Distinct().Count() != parsed.Parameters.Count)
        {
            return CSharpRefactoringResult.Failure("Parameter names must be unique.");
        }

        var references = await _navigationService
            .FindReferencesAsync(context, offset, cancellationToken)
            .ConfigureAwait(false);
        return await Task.Run(
            () => ChangeSignature(context, offset, parsed, references, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private static CSharpRefactoringResult ChangeSignature(
        CSharpSemanticContext context,
        int offset,
        ParameterListSyntax parsed,
        IReadOnlyList<CSharpReference> references,
        CancellationToken cancellationToken)
    {
        var roslynContext = RoslynCompilationContextFactory.Create(context, cancellationToken);
        if (roslynContext is null)
        {
            return CSharpRefactoringResult.Failure("The document could not be analyzed.");
        }

        var resolved = ResolveMethod(roslynContext, context, offset, cancellationToken);
        if (resolved.Error is not null)
        {
            return CSharpRefactoringResult.Failure(resolved.Error);
        }

        var method = resolved.Method!;
        var declaration = resolved.Declaration!;
        var oldParameters = method.Parameters;
        var oldDeclared = declaration.ParameterList.Parameters;
        var newParameters = parsed.Parameters;

        if (newParameters.Count == oldDeclared.Count
            && Enumerable.Range(0, newParameters.Count)
                .All(index => newParameters[index].ToString() == oldDeclared[index].ToString()))
        {
            return CSharpRefactoringResult.Failure("The parameter list is unchanged.");
        }

        // Parameters are matched by name: the same name is the same parameter (it may move or
        // change type), a new name is an added parameter and a missing name a removed one.
        var oldIndexOfNew = newParameters
            .Select(parameter => IndexOfName(oldParameters, parameter.Identifier.ValueText))
            .ToArray();

        var edits = new Dictionary<string, List<CSharpTextEdit>>(PathComparer);
        var warnings = new List<string>();

        var declarationList = declaration.ParameterList;
        AddEdit(
            edits,
            declaration.SyntaxTree.FilePath,
            new CSharpTextEdit("",
                declarationList.OpenParenToken.Span.End,
                declarationList.CloseParenToken.SpanStart - declarationList.OpenParenToken.Span.End,
                string.Join(", ", newParameters.Select(static parameter => parameter.ToString()))));

        WarnAboutRemovedParametersStillUsed(roslynContext, declaration, oldParameters, oldIndexOfNew, warnings, cancellationToken);

        var notDirectCalls = 0;
        foreach (var reference in references)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reference.Location.FilePath is not { } path)
            {
                continue;
            }

            var tree = roslynContext.Compilation.SyntaxTrees.FirstOrDefault(candidate => PathComparer.Equals(candidate.FilePath, path));
            if (tree is null)
            {
                continue;
            }

            var sourceText = tree.GetText(cancellationToken);
            var lineIndex = reference.Location.Line - 1;
            if (lineIndex < 0 || lineIndex >= sourceText.Lines.Count)
            {
                continue;
            }

            var token = tree.GetRoot(cancellationToken).FindToken(sourceText.Lines[lineIndex].Start + reference.Location.Column - 1);
            if (token.Parent is MethodDeclarationSyntax declared && declared.Identifier == token)
            {
                continue;
            }

            var invocation = FindInvocation(token);
            if (invocation is null)
            {
                notDirectCalls++;
                continue;
            }

            var arguments = BuildArguments(invocation, oldParameters, oldDeclared, newParameters, oldIndexOfNew);
            if (arguments is null)
            {
                warnings.Add($"The call at {Path.GetFileName(path)}:{reference.Location.Line} was not updated because its arguments could not be matched.");
                continue;
            }

            var list = invocation.ArgumentList;
            var start = list.OpenParenToken.Span.End;
            var length = list.CloseParenToken.SpanStart - start;
            if (!sourceText.ToString(new TextSpan(start, length)).Equals(arguments, StringComparison.Ordinal))
            {
                AddEdit(edits, path, new CSharpTextEdit("", start, length, arguments));
            }
        }

        if (notDirectCalls > 0)
        {
            warnings.Add($"{notDirectCalls} usage(s) that are not direct calls (for example method groups) were not updated.");
        }

        var changes = new List<CSharpFileChange>();
        foreach (var (path, fileEdits) in edits)
        {
            var ordered = fileEdits.OrderBy(static edit => edit.StartOffset).ToList();
            for (var index = 1; index < ordered.Count; index++)
            {
                if (ordered[index].StartOffset < ordered[index - 1].StartOffset + ordered[index - 1].Length)
                {
                    return CSharpRefactoringResult.Failure("Calls of the method are nested inside each other's arguments, which Change Signature does not support yet.");
                }
            }

            changes.Add(new CSharpFileChange(path, ordered));
        }

        return CSharpRefactoringResult.Success(changes, warnings);
    }

    private sealed record ResolvedMethod(IMethodSymbol? Method, MethodDeclarationSyntax? Declaration, string? Error);

    /// <summary>Finds the method at the caret and checks that it is one this version can change safely.</summary>
    private static ResolvedMethod ResolveMethod(
        RoslynCompilationContext roslynContext,
        CSharpSemanticContext context,
        int offset,
        CancellationToken cancellationToken)
    {
        const string NotAMethod = "Place the caret on the name of a method.";

        var root = roslynContext.ActiveTree.GetRoot(cancellationToken);
        var position = Math.Clamp(offset, 0, Math.Max(0, root.FullSpan.End - 1));
        var token = root.FindToken(position);
        if (!token.IsKind(SyntaxKind.IdentifierToken) && position > 0)
        {
            token = root.FindToken(position - 1);
        }

        if (!token.IsKind(SyntaxKind.IdentifierToken))
        {
            return new ResolvedMethod(null, null, NotAMethod);
        }

        if (RoslynSymbolResolver.FindSymbol(roslynContext.SemanticModel, token.Parent, cancellationToken) is not IMethodSymbol symbol)
        {
            return new ResolvedMethod(null, null, NotAMethod);
        }

        var method = (symbol.ReducedFrom ?? symbol).OriginalDefinition;
        if (method.MethodKind != MethodKind.Ordinary)
        {
            return new ResolvedMethod(null, null, "Change Signature works on ordinary methods (not constructors, operators or local functions) yet.");
        }

        if (method.DeclaringSyntaxReferences.Length != 1
            || method.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken) is not MethodDeclarationSyntax declaration
            || !context.Documents.Any(document => PathComparer.Equals(document.Path, declaration.SyntaxTree.FilePath)))
        {
            return new ResolvedMethod(null, null, "The method must be declared once, in a document of this workspace.");
        }

        if (method.IsVirtual || method.IsOverride || method.IsAbstract || method.ExplicitInterfaceImplementations.Length > 0)
        {
            return new ResolvedMethod(null, null, "Virtual, override and abstract methods are not supported yet, because their overrides would have to change too.");
        }

        if (method.ContainingType.TypeKind == TypeKind.Interface || ImplementsInterfaceMember(method))
        {
            return new ResolvedMethod(null, null, "Methods that implement an interface are not supported yet, because the interface would have to change too.");
        }

        if (method.IsExtensionMethod)
        {
            return new ResolvedMethod(null, null, "Extension methods are not supported yet.");
        }

        if (method.Parameters.Any(static parameter => parameter.IsParams))
        {
            return new ResolvedMethod(null, null, "Methods with a params parameter are not supported yet.");
        }

        return new ResolvedMethod(method, declaration, null);
    }

    private static bool ImplementsInterfaceMember(IMethodSymbol method)
    {
        foreach (var implemented in method.ContainingType.AllInterfaces)
        {
            foreach (var member in implemented.GetMembers(method.Name))
            {
                if (SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void WarnAboutRemovedParametersStillUsed(
        RoslynCompilationContext roslynContext,
        MethodDeclarationSyntax declaration,
        System.Collections.Immutable.ImmutableArray<IParameterSymbol> oldParameters,
        int[] oldIndexOfNew,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        SyntaxNode? body = (SyntaxNode?)declaration.Body ?? declaration.ExpressionBody;
        if (body is null)
        {
            return;
        }

        var model = roslynContext.Compilation.GetSemanticModel(declaration.SyntaxTree, ignoreAccessibility: true);
        for (var index = 0; index < oldParameters.Length; index++)
        {
            if (oldIndexOfNew.Contains(index))
            {
                continue;
            }

            var removed = oldParameters[index];
            var stillUsed = body.DescendantNodes().OfType<IdentifierNameSyntax>().Any(identifier =>
                identifier.Identifier.ValueText == removed.Name
                && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier, cancellationToken).Symbol, removed));
            if (stillUsed)
            {
                warnings.Add($"The removed parameter '{removed.Name}' is still used in the body of {declaration.Identifier.ValueText}.");
            }
        }
    }

    private static InvocationExpressionSyntax? FindInvocation(SyntaxToken token)
    {
        for (var node = token.Parent; node is not null; node = node.Parent)
        {
            if (node is InvocationExpressionSyntax invocation && InvokedName(invocation.Expression) == token)
            {
                return invocation;
            }

            if (node is StatementSyntax or MemberDeclarationSyntax)
            {
                break;
            }
        }

        return null;
    }

    private static SyntaxToken InvokedName(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax identifier => identifier.Identifier,
        GenericNameSyntax generic => generic.Identifier,
        MemberAccessExpressionSyntax memberAccess => InvokedName(memberAccess.Name),
        MemberBindingExpressionSyntax binding => InvokedName(binding.Name),
        _ => default,
    };

    /// <summary>
    /// The arguments of a call after the signature change, written positionally. Arguments of
    /// removed parameters are dropped, added parameters get their default value (or "default")
    /// and optional arguments that were left out stay out as long as nothing follows them.
    /// </summary>
    private static string? BuildArguments(
        InvocationExpressionSyntax invocation,
        System.Collections.Immutable.ImmutableArray<IParameterSymbol> oldParameters,
        SeparatedSyntaxList<ParameterSyntax> oldDeclared,
        SeparatedSyntaxList<ParameterSyntax> newParameters,
        int[] oldIndexOfNew)
    {
        var arguments = invocation.ArgumentList.Arguments;
        var supplied = new ArgumentSyntax?[oldParameters.Length];
        for (var position = 0; position < arguments.Count; position++)
        {
            var argument = arguments[position];
            var index = argument.NameColon is { } nameColon
                ? IndexOfName(oldParameters, nameColon.Name.Identifier.ValueText)
                : position;
            if (index < 0 || index >= oldParameters.Length)
            {
                return null;
            }

            supplied[index] = argument;
        }

        var texts = new string?[newParameters.Count];
        for (var index = 0; index < texts.Length; index++)
        {
            var oldIndex = oldIndexOfNew[index];
            texts[index] = oldIndex >= 0
                ? supplied[oldIndex]?.WithNameColon(null).ToString()
                : newParameters[index].Default?.Value.ToString() ?? "default";
        }

        var lastSupplied = Array.FindLastIndex(texts, static text => text is not null);
        var parts = new List<string>();
        for (var index = 0; index <= lastSupplied; index++)
        {
            var oldIndex = oldIndexOfNew[index];
            parts.Add(texts[index] ?? (oldIndex >= 0 ? oldDeclared[oldIndex].Default?.Value.ToString() : null) ?? "default");
        }

        return string.Join(", ", parts);
    }

    private static int IndexOfName(System.Collections.Immutable.ImmutableArray<IParameterSymbol> parameters, string name)
    {
        for (var index = 0; index < parameters.Length; index++)
        {
            if (parameters[index].Name == name)
            {
                return index;
            }
        }

        return -1;
    }

    private static void AddEdit(Dictionary<string, List<CSharpTextEdit>> edits, string path, CSharpTextEdit edit)
    {
        if (!edits.TryGetValue(path, out var list))
        {
            edits[path] = list = [];
        }

        list.Add(edit);
    }
}
