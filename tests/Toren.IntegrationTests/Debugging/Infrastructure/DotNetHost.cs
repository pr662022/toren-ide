namespace Toren.IntegrationTests.Debugging.Infrastructure;

internal static class DotNetHost
{
    /// <summary>
    /// The dotnet executable that runs the tests (set by the .NET CLI), or "dotnet" from PATH.
    /// </summary>
    public static string Path =>
        Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath
            ? hostPath
            : "dotnet";
}
