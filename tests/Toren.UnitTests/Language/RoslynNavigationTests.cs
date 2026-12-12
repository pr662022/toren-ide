using NUnit.Framework;
using Toren.Language.CSharp.Models;
using Toren.Language.CSharp.Services;

namespace Toren.UnitTests.Language;

[TestFixture]
public sealed class RoslynNavigationTests
{
    private const string FilePath = "/work/Sample.cs";

    private static readonly string[] CoreLibrary = [typeof(object).Assembly.Location];

    private readonly RoslynCSharpNavigationService _navigation = new();
    private readonly RoslynCSharpSignatureHelpService _signatureHelp = new();

    private static CSharpSemanticContext Context(string code) =>
        new(FilePath, [new CSharpSourceDocument(FilePath, code)])
        {
            MetadataReferencePaths = CoreLibrary,
        };

    /// <summary>The offset of the first occurrence of <paramref name="marker"/> plus <paramref name="delta"/>.</summary>
    private static int Offset(string code, string marker, int delta = 0) =>
        code.IndexOf(marker, StringComparison.Ordinal) + delta;

    // ---- Find All References ----

    [Test]
    public async Task FindReferences_ReturnsDeclarationAndEveryCall()
    {
        const string code = """
            class Greeter
            {
                public void Hello() { }
                void Run() { Hello(); Hello(); }
            }
            """;

        var references = await _navigation.FindReferencesAsync(Context(code), Offset(code, "Hello"));

        Assert.That(references.Select(reference => reference.Location.Line), Is.EqualTo(new[] { 3, 4, 4 }));
        Assert.That(references.All(reference => reference.Location.FilePath == FilePath), Is.True);
    }

    [Test]
    public async Task FindReferences_WorksWhenTheCaretIsRightAfterTheName()
    {
        const string code = "class A { int Count; int Get() => Count; }";

        var references = await _navigation.FindReferencesAsync(Context(code), Offset(code, "Count", "Count".Length));

        Assert.That(references, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task FindReferences_DoesNotMixUpSymbolsWithTheSameName()
    {
        const string code = """
            class A { public void Run() { } }
            class B { public void Run() { } }
            class C { void Test(A a, B b) { a.Run(); b.Run(); } }
            """;

        var references = await _navigation.FindReferencesAsync(Context(code), Offset(code, "Run"));

        // The declaration in A and the call on "a" only.
        Assert.That(references, Has.Count.EqualTo(2));
        Assert.That(references.Select(reference => reference.Location.Line), Is.EqualTo(new[] { 1, 3 }));
    }

    [Test]
    public async Task FindReferences_OnWhitespace_ReturnsNothing()
    {
        const string code = "class A { }";

        var references = await _navigation.FindReferencesAsync(Context(code), Offset(code, " ", 0));

        Assert.That(references, Is.Empty);
    }

    // ---- Go to Implementation ----

    [Test]
    public async Task FindImplementations_OfAnInterface_ReturnsImplementingTypes()
    {
        const string code = """
            interface IShape { double Area(); }
            class Circle : IShape { public double Area() => 1; }
            class Square : IShape { public double Area() => 2; }
            class Unrelated { }
            """;

        var implementations = await _navigation.FindImplementationsAsync(Context(code), Offset(code, "IShape"));

        Assert.That(implementations.Select(symbol => symbol.Name), Is.EquivalentTo(new[] { "Circle", "Square" }));
    }

    [Test]
    public async Task FindImplementations_OfAnInterfaceMember_ReturnsTheImplementingMembers()
    {
        const string code = """
            interface IShape { double Area(); }
            class Circle : IShape { public double Area() => 1; }
            class Square : IShape { public double Area() => 2; }
            """;

        var implementations = await _navigation.FindImplementationsAsync(Context(code), Offset(code, "Area"));

        Assert.That(implementations.Select(symbol => symbol.ContainerName), Is.EquivalentTo(new[] { "Circle", "Square" }));
        Assert.That(implementations.Select(symbol => symbol.Location.Line), Is.EqualTo(new[] { 2, 3 }));
    }

    [Test]
    public async Task FindImplementations_OfAVirtualMethod_ReturnsOverrides()
    {
        const string code = """
            class Base { public virtual void Run() { } }
            class Derived : Base { public override void Run() { } }
            class Other { }
            """;

        var implementations = await _navigation.FindImplementationsAsync(Context(code), Offset(code, "Run"));

        Assert.That(implementations, Has.Count.EqualTo(1));
        Assert.That(implementations[0].ContainerName, Is.EqualTo("Derived"));
    }

    [Test]
    public async Task FindImplementations_OfABaseClass_ReturnsDerivedTypes()
    {
        const string code = """
            class Animal { }
            class Dog : Animal { }
            class Puppy : Dog { }
            """;

        var implementations = await _navigation.FindImplementationsAsync(Context(code), Offset(code, "Animal"));

        Assert.That(implementations.Select(symbol => symbol.Name), Is.EquivalentTo(new[] { "Dog", "Puppy" }));
    }

    [Test]
    public async Task FindImplementations_OfAPlainMethod_ReturnsNothing()
    {
        const string code = "class A { void Run() { } }";

        var implementations = await _navigation.FindImplementationsAsync(Context(code), Offset(code, "Run"));

        Assert.That(implementations, Is.Empty);
    }

    // ---- Signature help ----

    [Test]
    public async Task SignatureHelp_ListsOverloadsAndTheActiveParameter()
    {
        const string code = """
            class C
            {
                void M(int a) { }
                void M(int a, string b) { }
                void Test() { M(1, ); }
            }
            """;

        var help = await _signatureHelp.GetSignatureHelpAsync(Context(code), Offset(code, "M(1, ", "M(1, ".Length));

        Assert.That(help, Is.Not.Null);
        Assert.That(help!.Signatures, Has.Count.EqualTo(2));
        Assert.That(help.ActiveParameter, Is.EqualTo(1));
        Assert.That(help.Signatures[help.ActiveSignature].Parameters, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task SignatureHelp_RightAfterTheOpeningParenthesis_StartsAtTheFirstParameter()
    {
        const string code = "class C { void M(int a, int b) { } void Test() { M(); } }";

        var help = await _signatureHelp.GetSignatureHelpAsync(Context(code), Offset(code, "M()", 2));

        Assert.That(help, Is.Not.Null);
        Assert.That(help!.ActiveParameter, Is.EqualTo(0));
    }

    [Test]
    public async Task SignatureHelp_ForAConstructor_ListsConstructors()
    {
        const string code = """
            class P
            {
                public P(int x) { }
                public P(int x, int y) { }
                static void Test() { var p = new P(1, ); }
            }
            """;

        var help = await _signatureHelp.GetSignatureHelpAsync(Context(code), Offset(code, "new P(1, ", "new P(1, ".Length));

        Assert.That(help, Is.Not.Null);
        Assert.That(help!.Signatures, Has.Count.EqualTo(2));
        Assert.That(help.ActiveParameter, Is.EqualTo(1));
    }

    [Test]
    public async Task SignatureHelp_UsesTheInnermostCall()
    {
        const string code = """
            class C
            {
                static int Inner(int a, int b) => 0;
                static int Outer(int x) => 0;
                static void Test() { Outer(Inner(1, )); }
            }
            """;

        var help = await _signatureHelp.GetSignatureHelpAsync(Context(code), Offset(code, "Inner(1, ", "Inner(1, ".Length));

        Assert.That(help, Is.Not.Null);
        Assert.That(help!.Signatures[help.ActiveSignature].Label, Does.Contain("Inner"));
        Assert.That(help.ActiveParameter, Is.EqualTo(1));
    }

    [Test]
    public async Task SignatureHelp_OutsideACall_ReturnsNull()
    {
        const string code = "class C { void M(int a) { } void Test() { M(1); } }";

        var help = await _signatureHelp.GetSignatureHelpAsync(Context(code), Offset(code, "class"));

        Assert.That(help, Is.Null);
    }
}
