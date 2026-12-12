using NUnit.Framework;

namespace Toren.IntegrationTests.Debugging.Infrastructure;

/// <summary>Finds files in the repository relative to the test output folder.</summary>
internal static class RepositoryPaths
{
    private static readonly Lazy<string> Root = new(FindRoot);

    public static string DebuggeeProject => Path.Combine(
        Root.Value, "tests", "Toren.IntegrationTests.Debuggee", "Toren.IntegrationTests.Debuggee.csproj");

    public static string DebuggeeProgram => Path.Combine(
        Root.Value, "tests", "Toren.IntegrationTests.Debuggee", "Program.cs");

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Toren.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not find Toren.slnx above the test output folder.");
    }
}
