using NUnit.Framework;
using Toren.DotNet.Execution.Services;

namespace Toren.UnitTests.DotNet;

[TestFixture]
public sealed class DotNetHostLocatorTests
{
    [Test]
    public void HostReportedByTheCliIsPreferred()
    {
        var directory = CreateDirectoryWithHost(out var host);
        try
        {
            Assert.That(DotNetHostLocator.Locate(host, searchPath: null, isWindows: false), Is.EqualTo(host));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void OtherwiseTheFirstHostOnPathIsUsed()
    {
        var directory = CreateDirectoryWithHost(out var host);
        try
        {
            var searchPath = string.Join(Path.PathSeparator, "/does/not/exist", directory);

            Assert.That(DotNetHostLocator.Locate(null, searchPath, isWindows: false), Is.EqualTo(host));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void WithoutAnyHostPlainDotnetIsReturned()
    {
        Assert.That(DotNetHostLocator.Locate(null, "/does/not/exist", isWindows: false), Is.EqualTo("dotnet"));
    }

    private static string CreateDirectoryWithHost(out string host)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"toren-dotnet-host-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        host = Path.Combine(directory, "dotnet");
        File.WriteAllText(host, string.Empty);
        return directory;
    }
}
