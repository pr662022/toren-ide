using NUnit.Framework;
using Toren.DotNet.Execution.Services;

namespace Toren.UnitTests.DotNet;

[TestFixture]
public sealed class CommandLineArgumentsTests
{
    private static IEnumerable<TestCaseData> Cases()
    {
        string[] none = [];
        string[] separated = ["a", "b"];
        string[] grouped = ["--name", "Hello world", "x"];
        string[] escapedQuotes = ["say", "\"hi\""];
        string[] emptyQuoted = [string.Empty, "end"];
        string[] literalBackslashes = [@"C:\path\to", "dir"];
        string[] trailingBackslash = ["C:\\With Space\\"];

        yield return new TestCaseData(null, none).SetName("Null gives no arguments");
        yield return new TestCaseData("   ", none).SetName("Whitespace gives no arguments");
        yield return new TestCaseData("a  b", separated).SetName("Whitespace separates");
        yield return new TestCaseData("--name \"Hello world\" x", grouped).SetName("Quotes group words");
        yield return new TestCaseData("say \\\"hi\\\"", escapedQuotes).SetName("Escaped quotes are literal");
        yield return new TestCaseData("\"\" end", emptyQuoted).SetName("Empty quoted argument is kept");
        yield return new TestCaseData(@"C:\path\to dir", literalBackslashes).SetName("Backslashes are literal");
        yield return new TestCaseData("\"C:\\With Space\\\\\"", trailingBackslash)
            .SetName("Trailing backslash before closing quote");
    }

    [TestCaseSource(nameof(Cases))]
    public void SplitsLikeTheDotNetCommandLine(string? commandLine, string[] expected)
    {
        Assert.That(CommandLineArguments.Split(commandLine), Is.EqualTo(expected));
    }
}
