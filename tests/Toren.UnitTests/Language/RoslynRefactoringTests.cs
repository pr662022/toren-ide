using NUnit.Framework;
using Toren.App.Refactoring.Models;
using Toren.App.Refactoring.Services;
using Toren.Language.CSharp.Models;
using Toren.Language.CSharp.Services;

namespace Toren.UnitTests.Language;

[TestFixture]
public sealed class RoslynRefactoringTests
{
    private const string FilePath = "/work/Sample.cs";
    private const string OtherPath = "/work/Other.cs";

    private static readonly string[] CoreLibrary = [typeof(object).Assembly.Location];

    private readonly RoslynCSharpRefactoringService _refactoring =
        new(new RoslynCSharpNavigationService());

    private static CSharpSemanticContext Context(params (string Path, string Text)[] files) =>
        new(files[0].Path, files.Select(file => new CSharpSourceDocument(file.Path, file.Text)).ToArray())
        {
            MetadataReferencePaths = CoreLibrary,
        };

    private static int Offset(string text, string marker, int delta = 0) =>
        text.IndexOf(marker, StringComparison.Ordinal) + delta;

    /// <summary>The selection from the start of <paramref name="from"/> to the end of <paramref name="to"/>.</summary>
    private static (int Start, int Length) Select(string text, string from, string to)
    {
        var start = text.IndexOf(from, StringComparison.Ordinal);
        var end = text.IndexOf(to, start, StringComparison.Ordinal) + to.Length;
        return (start, end - start);
    }

    private static string Apply(CSharpRefactoringResult result, string path, string original) =>
        result.Changes.Single(change => change.FilePath == path).ApplyTo(original);

    // ---- Extract Method ----

    [Test]
    public async Task ExtractMethodWithValuesFlowingInCreatesParametersAndAVoidMethod()
    {
        const string code = """
            class C
            {
                void Run()
                {
                    int a = 1;
                    int b = a + 1;
                    int c = b * 2;
                }
            }
            """;
        var (start, length) = Select(code, "int b = a + 1;", "int c = b * 2;");

        var result = await _refactoring.ExtractMethodAsync(Context((FilePath, code)), start, length, "Compute");

        Assert.That(result.IsSuccess, Is.True, result.Error);
        var changed = Apply(result, FilePath, code);
        Assert.That(changed, Does.Contain("Compute(a);"));
        Assert.That(changed, Does.Contain("private void Compute(int a)"));
        Assert.That(changed, Does.Contain("int b = a + 1;"));
        Assert.That(changed, Does.Contain("int c = b * 2;"));
    }

    [Test]
    public async Task ExtractMethodWhenAValueIsUsedAfterwardsReturnsIt()
    {
        const string code = """
            class C
            {
                int Run()
                {
                    int a = 1;
                    int b = a + 1;
                    return b * 2;
                }
            }
            """;
        var (start, length) = Select(code, "int b = a + 1;", "int b = a + 1;");

        var result = await _refactoring.ExtractMethodAsync(Context((FilePath, code)), start, length, "AddOne");

        Assert.That(result.IsSuccess, Is.True, result.Error);
        var changed = Apply(result, FilePath, code);
        Assert.That(changed, Does.Contain("var b = AddOne(a);"));
        Assert.That(changed, Does.Contain("private int AddOne(int a)"));
        Assert.That(changed, Does.Contain("return b;"));
    }

    [Test]
    public async Task ExtractMethodChangingAnOuterVariablePassesItInAndAssignsTheResult()
    {
        const string code = """
            class C
            {
                void Run()
                {
                    int total = 0;
                    total += 5;
                    int copy = total;
                }
            }
            """;
        var (start, length) = Select(code, "total += 5;", "total += 5;");

        var result = await _refactoring.ExtractMethodAsync(Context((FilePath, code)), start, length, "AddFive");

        Assert.That(result.IsSuccess, Is.True, result.Error);
        var changed = Apply(result, FilePath, code);
        Assert.That(changed, Does.Contain("total = AddFive(total);"));
        Assert.That(changed, Does.Contain("private int AddFive(int total)"));
    }

    [Test]
    public async Task ExtractMethodFromAStaticMethodCreatesAStaticMethod()
    {
        const string code = """
            class C
            {
                static void Run()
                {
                    int a = 1;
                    int b = a + 1;
                }
            }
            """;
        var (start, length) = Select(code, "int b = a + 1;", "int b = a + 1;");

        var result = await _refactoring.ExtractMethodAsync(Context((FilePath, code)), start, length, "Compute");

        Assert.That(result.IsSuccess, Is.True, result.Error);
        Assert.That(Apply(result, FilePath, code), Does.Contain("private static void Compute(int a)"));
    }

    [Test]
    public async Task ExtractMethodWithAReturnInTheSelectionIsRejected()
    {
        const string code = """
            class C
            {
                int Run(int a)
                {
                    if (a > 0) return 1;
                    return 2;
                }
            }
            """;
        var (start, length) = Select(code, "if (a > 0) return 1;", "if (a > 0) return 1;");

        var result = await _refactoring.ExtractMethodAsync(Context((FilePath, code)), start, length, "Check");

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error, Does.Contain("return"));
    }

    [Test]
    public async Task ExtractMethodWithAPartialStatementSelectedIsRejected()
    {
        const string code = "class C { void Run() { int a = 1; int b = a + 1; } }";
        var (start, length) = Select(code, "a + 1", "a + 1");

        var result = await _refactoring.ExtractMethodAsync(Context((FilePath, code)), start, length, "Compute");

        Assert.That(result.IsSuccess, Is.False);
    }

    [Test]
    public async Task ExtractMethodWithAnInvalidOrTakenNameIsRejected()
    {
        const string code = """
            class C
            {
                void Run()
                {
                    int a = 1;
                    int b = a + 1;
                }

                void Taken() { }
            }
            """;
        var (start, length) = Select(code, "int b = a + 1;", "int b = a + 1;");
        var context = Context((FilePath, code));

        var invalid = await _refactoring.ExtractMethodAsync(context, start, length, "1abc");
        var taken = await _refactoring.ExtractMethodAsync(context, start, length, "Taken");

        Assert.That(invalid.IsSuccess, Is.False);
        Assert.That(taken.IsSuccess, Is.False);
    }

    [Test]
    public async Task ExtractMethodDoesNotChangeAnythingItself()
    {
        const string code = "class C { void Run() { int a = 1; int b = a + 1; } }";
        var (start, length) = Select(code, "int b = a + 1;", "int b = a + 1;");
        var context = Context((FilePath, code));

        await _refactoring.ExtractMethodAsync(context, start, length, "Compute");

        Assert.That(context.Documents[0].Text, Is.EqualTo(code));
    }

    // ---- Change Signature ----

    private const string Calculator = """
        class Calc
        {
            public int Add(int a, int b) => a + b;

            void Use()
            {
                var x = Add(1, 2);
                var y = Add(b: 3, a: 4);
            }
        }
        """;

    [Test]
    public async Task GetMethodSignatureReturnsTheCurrentParameters()
    {
        var result = await _refactoring.GetMethodSignatureAsync(Context((FilePath, Calculator)), Offset(Calculator, "Add"));

        Assert.That(result.Signature, Is.Not.Null);
        Assert.That(result.Signature!.MethodName, Is.EqualTo("Add"));
        Assert.That(result.Signature.ParameterList, Is.EqualTo("int a, int b"));
    }

    [Test]
    public async Task ChangeSignatureReorderUpdatesDeclarationAndEveryCall()
    {
        var result = await _refactoring.ChangeSignatureAsync(
            Context((FilePath, Calculator)), Offset(Calculator, "Add"), "int b, int a");

        Assert.That(result.IsSuccess, Is.True, result.Error);
        var changed = Apply(result, FilePath, Calculator);
        Assert.That(changed, Does.Contain("Add(int b, int a)"));
        Assert.That(changed, Does.Contain("Add(2, 1)"));
        Assert.That(changed, Does.Contain("Add(3, 4)"));
    }

    [Test]
    public async Task ChangeSignatureRemoveParameterDropsItsArguments()
    {
        var result = await _refactoring.ChangeSignatureAsync(
            Context((FilePath, Calculator)), Offset(Calculator, "Add"), "int a");

        Assert.That(result.IsSuccess, Is.True, result.Error);
        var changed = Apply(result, FilePath, Calculator);
        Assert.That(changed, Does.Contain("Add(int a)"));
        Assert.That(changed, Does.Contain("Add(1);"));
        Assert.That(changed, Does.Contain("Add(4);"));
        Assert.That(result.Warnings.Any(warning => warning.Contains("'b'")), Is.True, "b is still used in the body");
    }

    [Test]
    public async Task ChangeSignatureAddParameterWithDefaultInsertsTheDefaultAtCalls()
    {
        var result = await _refactoring.ChangeSignatureAsync(
            Context((FilePath, Calculator)), Offset(Calculator, "Add"), "int a, int b, int c = 5");

        Assert.That(result.IsSuccess, Is.True, result.Error);
        var changed = Apply(result, FilePath, Calculator);
        Assert.That(changed, Does.Contain("Add(1, 2, 5)"));
        Assert.That(changed, Does.Contain("Add(4, 3, 5)"));
    }

    [Test]
    public async Task ChangeSignatureAddParameterWithoutDefaultInsertsDefaultKeyword()
    {
        var result = await _refactoring.ChangeSignatureAsync(
            Context((FilePath, Calculator)), Offset(Calculator, "Add"), "int a, int b, string label");

        Assert.That(result.IsSuccess, Is.True, result.Error);
        Assert.That(Apply(result, FilePath, Calculator), Does.Contain("Add(1, 2, default)"));
    }

    [Test]
    public async Task ChangeSignatureUpdatesCallsInOtherDocuments()
    {
        const string other = "class User { int Test(Calc calc) => calc.Add(1, 2); }";

        var result = await _refactoring.ChangeSignatureAsync(
            Context((FilePath, Calculator), (OtherPath, other)), Offset(Calculator, "Add"), "int b, int a");

        Assert.That(result.IsSuccess, Is.True, result.Error);
        Assert.That(result.Changes.Select(change => change.FilePath), Is.EquivalentTo(new[] { FilePath, OtherPath }));
        Assert.That(Apply(result, OtherPath, other), Does.Contain("calc.Add(2, 1)"));
    }

    [Test]
    public async Task ChangeSignatureWithTheSameListIsRejected()
    {
        var result = await _refactoring.ChangeSignatureAsync(
            Context((FilePath, Calculator)), Offset(Calculator, "Add"), "int a, int b");

        Assert.That(result.IsSuccess, Is.False);
    }

    [Test]
    public async Task ChangeSignatureWithAnInvalidListIsRejected()
    {
        var result = await _refactoring.ChangeSignatureAsync(
            Context((FilePath, Calculator)), Offset(Calculator, "Add"), "int a b");

        Assert.That(result.IsSuccess, Is.False);
    }

    [Test]
    public async Task ChangeSignatureWithDuplicateNamesIsRejected()
    {
        var result = await _refactoring.ChangeSignatureAsync(
            Context((FilePath, Calculator)), Offset(Calculator, "Add"), "int a, int a");

        Assert.That(result.IsSuccess, Is.False);
    }

    [Test]
    public async Task ChangeSignatureOfAVirtualMethodIsRejected()
    {
        const string code = "class A { public virtual void Run(int a) { } }";

        var result = await _refactoring.ChangeSignatureAsync(Context((FilePath, code)), Offset(code, "Run"), "int b");

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error, Does.Contain("Virtual"));
    }

    [Test]
    public async Task ChangeSignatureOfAnInterfaceImplementationIsRejected()
    {
        const string code = """
            interface IRunner { void Run(int a); }
            class Runner : IRunner { public void Run(int a) { } }
            """;

        var result = await _refactoring.ChangeSignatureAsync(
            Context((FilePath, code)), code.LastIndexOf("Run", StringComparison.Ordinal), "int b");

        Assert.That(result.IsSuccess, Is.False);
    }

    [Test]
    public async Task ChangeSignatureWithNestedCallsIsRejectedInsteadOfProducingBrokenCode()
    {
        const string code = """
            class C
            {
                static int Add(int a, int b) => a + b;
                static int Use() => Add(Add(1, 2), 3);
            }
            """;

        var result = await _refactoring.ChangeSignatureAsync(Context((FilePath, code)), Offset(code, "Add"), "int b, int a");

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error, Does.Contain("nested"));
    }

    [Test]
    public async Task ChangeSignatureOffAMethodNameReportsWhy()
    {
        var result = await _refactoring.GetMethodSignatureAsync(Context((FilePath, Calculator)), Offset(Calculator, "class"));

        Assert.That(result.Signature, Is.Null);
        Assert.That(result.Error, Is.Not.Null);
    }
}

[TestFixture]
public sealed class CSharpFileChangeTests
{
    [Test]
    public void ApplyToAppliesEveryEditAgainstTheOriginalOffsets()
    {
        var change = new CSharpFileChange("/a.cs", [new CSharpTextEdit("",0, 1, "X"), new CSharpTextEdit("",4, 0, "!")]);

        Assert.That(change.ApplyTo("abc d"), Is.EqualTo("Xbc !d"));
    }

    [Test]
    public void ApplyToWithOverlappingEditsThrows()
    {
        var change = new CSharpFileChange("/a.cs", [new CSharpTextEdit("",0, 3, "X"), new CSharpTextEdit("",2, 1, "Y")]);

        Assert.That(() => change.ApplyTo("abcdef"), Throws.InvalidOperationException);
    }

    [Test]
    public void ApplyToWithAnEditOutsideTheTextThrows()
    {
        var change = new CSharpFileChange("/a.cs", [new CSharpTextEdit("",5, 10, "X")]);

        Assert.That(() => change.ApplyTo("abc"), Throws.InvalidOperationException);
    }
}

[TestFixture]
public sealed class LineDiffTests
{
    [Test]
    public void IdenticalTextsHaveNoDiff()
    {
        Assert.That(LineDiff.Compute("a\nb\nc", "a\nb\nc"), Is.Empty);
    }

    [Test]
    public void ChangedLineIsShownAsRemovedAndAddedWithContext()
    {
        var diff = LineDiff.Compute("a\nb\nc", "a\nB\nc");

        Assert.That(diff.Select(line => line.Kind), Is.EqualTo(new[]
        {
            DiffLineKind.Context, DiffLineKind.Removed, DiffLineKind.Added, DiffLineKind.Context,
        }));
        Assert.That(diff.Single(line => line.IsRemoved).Text, Is.EqualTo("b"));
        Assert.That(diff.Single(line => line.IsAdded).Text, Is.EqualTo("B"));
    }

    [Test]
    public void InsertedLinesAreOnlyAdded()
    {
        var diff = LineDiff.Compute("a\nc", "a\nb\nc");

        Assert.That(diff.Count(line => line.IsAdded), Is.EqualTo(1));
        Assert.That(diff.Count(line => line.IsRemoved), Is.EqualTo(0));
    }

    [Test]
    public void ChangesFarApartAreSeparatedByAGap()
    {
        var oldText = string.Join("\n", Enumerable.Range(1, 30).Select(number => $"line{number}"));
        var newText = oldText.Replace("line2", "CHANGED2").Replace("line29", "CHANGED29");

        var diff = LineDiff.Compute(oldText, newText);

        Assert.That(diff.Any(line => line.IsSeparator), Is.True);
        Assert.That(diff.Count, Is.LessThan(30));
    }

    [Test]
    public void WindowsAndUnixLineEndingsAreTreatedAsTheSame()
    {
        Assert.That(LineDiff.Compute("a\r\nb", "a\nb"), Is.Empty);
    }
}
