using NUnit.Framework;
using Toren.DotNet.Execution.Services;
using Toren.UnitTests.TestDoubles;

namespace Toren.UnitTests.DotNet;

[TestFixture]
public sealed class MsBuildDotNetLaunchTargetResolverTests
{
    private static readonly string ProjectPath = Path.GetFullPath(Path.Combine("work", "App", "App.csproj"));
    private static readonly string AssemblyPath = Path.GetFullPath(Path.Combine("work", "App", "bin", "Debug", "net10.0", "App.dll"));

    [Test]
    public async Task AsksMsBuildForTheTargetPathOfTheChosenConfigurationAndFramework()
    {
        var runner = new FakeProcessRunner(AssemblyPath + Environment.NewLine);
        var resolver = new MsBuildDotNetLaunchTargetResolver(runner);

        var target = await resolver.ResolveAsync(ProjectPath, "Debug", "net10.0");

        Assert.That(target.IsSuccess, Is.True, () => target.Error.Message);
        var request = runner.LastRequest!;
        Assert.Multiple(() =>
        {
            Assert.That(target.Value!.AssemblyPath, Is.EqualTo(AssemblyPath));
            Assert.That(target.Value.ProjectPath, Is.EqualTo(ProjectPath));
            Assert.That(request.FileName, Is.EqualTo("dotnet"));
            Assert.That(request.Arguments, Does.Contain("-getProperty:TargetPath"));
            Assert.That(request.Arguments, Does.Contain("-property:Configuration=Debug"));
            Assert.That(request.Arguments, Does.Contain("-property:TargetFramework=net10.0"));
            Assert.That(request.WorkingDirectory, Is.EqualTo(Path.GetDirectoryName(ProjectPath)));
        });
    }

    [Test]
    public async Task MultiTargetingProjectWithoutAFrameworkAsksTheUserToChooseOne()
    {
        var resolver = new MsBuildDotNetLaunchTargetResolver(new FakeProcessRunner(Environment.NewLine));

        var target = await resolver.ResolveAsync(ProjectPath, "Debug", targetFramework: null);

        Assert.Multiple(() =>
        {
            Assert.That(target.IsFailure, Is.True);
            Assert.That(target.Error.Code, Is.EqualTo("dotnet.launch-target.no-target-path"));
            Assert.That(target.Error.Message, Does.Contain("Choose a target framework"));
        });
    }

    [Test]
    public async Task MsBuildFailureIsReportedWithItsOutput()
    {
        var resolver = new MsBuildDotNetLaunchTargetResolver(
            new FakeProcessRunner(string.Empty, exitCode: 1, standardError: "MSB1009: Project file does not exist."));

        var target = await resolver.ResolveAsync(ProjectPath, "Debug", "net10.0");

        Assert.Multiple(() =>
        {
            Assert.That(target.Error.Code, Is.EqualTo("dotnet.launch-target.query.failed"));
            Assert.That(target.Error.Message, Does.Contain("MSB1009"));
        });
    }
}
