using NUnit.Framework;
using Toren.DotNet.Execution.Models;
using Toren.DotNet.Execution.Services;

namespace Toren.UnitTests.DotNet;

[TestFixture]
public sealed class DotNetLaunchPlannerTests
{
    private static readonly string ProjectDirectory = Path.GetFullPath(Path.Combine("work", "App"));
    private static readonly DotNetLaunchTarget DllTarget = new(
        Path.Combine(ProjectDirectory, "App.csproj"),
        Path.Combine(ProjectDirectory, "bin", "Debug", "net10.0", "App.dll"));

    [Test]
    public void FrameworkDependentAssemblyRunsThroughTheHostWithProfileArgumentsAfterIt()
    {
        var profile = Profile(commandLineArgs: "--name \"Hello world\"");

        var plan = DotNetLaunchPlanner.Create(DllTarget, profile, "/usr/share/dotnet/dotnet");

        string[] expected = [DllTarget.AssemblyPath, "--name", "Hello world"];
        Assert.Multiple(() =>
        {
            Assert.That(plan.Program, Is.EqualTo("/usr/share/dotnet/dotnet"));
            Assert.That(plan.Arguments, Is.EqualTo(expected));
            Assert.That(plan.WorkingDirectory, Is.EqualTo(ProjectDirectory), "Default is the project directory, like dotnet run.");
        });
    }

    [Test]
    public void AppHostRunsDirectly()
    {
        var target = DllTarget with { AssemblyPath = Path.Combine(ProjectDirectory, "bin", "App.exe") };

        var plan = DotNetLaunchPlanner.Create(target, profile: null, "dotnet");

        Assert.Multiple(() =>
        {
            Assert.That(plan.Program, Is.EqualTo(target.AssemblyPath));
            Assert.That(plan.Arguments, Is.Empty);
        });
    }

    [Test]
    public void ProfileEnvironmentIsSetAndApplicationUrlBecomesAspNetCoreUrls()
    {
        var profile = Profile(
            applicationUrl: "https://localhost:7240;http://localhost:5240",
            environment: new Dictionary<string, string>(StringComparer.Ordinal) { ["ASPNETCORE_ENVIRONMENT"] = "Development" });

        var plan = DotNetLaunchPlanner.Create(DllTarget, profile, "dotnet");

        Assert.Multiple(() =>
        {
            Assert.That(plan.EnvironmentVariables["ASPNETCORE_ENVIRONMENT"], Is.EqualTo("Development"));
            Assert.That(plan.EnvironmentVariables["ASPNETCORE_URLS"], Is.EqualTo("https://localhost:7240;http://localhost:5240"));
        });
    }

    [Test]
    public void ExplicitAspNetCoreUrlsInTheProfileWins()
    {
        var profile = Profile(
            applicationUrl: "http://localhost:5240",
            environment: new Dictionary<string, string>(StringComparer.Ordinal) { ["ASPNETCORE_URLS"] = "http://localhost:9000" });

        var plan = DotNetLaunchPlanner.Create(DllTarget, profile, "dotnet");

        Assert.That(plan.EnvironmentVariables["ASPNETCORE_URLS"], Is.EqualTo("http://localhost:9000"));
    }

    [TestCase("$(ProjectDir)data", "data")]
    [TestCase("data", "data")]
    [TestCase("$(TargetDir)", "bin/Debug/net10.0")]
    public void WorkingDirectoryMacrosAndRelativePathsAreResolved(string configured, string expectedRelativeToProject)
    {
        var plan = DotNetLaunchPlanner.Create(DllTarget, Profile(workingDirectory: configured), "dotnet");

        var expected = Path.GetFullPath(Path.Combine(ProjectDirectory, expectedRelativeToProject));
        Assert.That(Path.TrimEndingDirectorySeparator(plan.WorkingDirectory), Is.EqualTo(expected));
    }

    private static DotNetLaunchProfile Profile(
        string? commandLineArgs = null,
        string? workingDirectory = null,
        string? applicationUrl = null,
        Dictionary<string, string>? environment = null) =>
        new(
            "App",
            LaunchBrowser: false,
            LaunchUrl: null,
            applicationUrl,
            environment ?? new Dictionary<string, string>(StringComparer.Ordinal),
            commandLineArgs,
            workingDirectory);
}
