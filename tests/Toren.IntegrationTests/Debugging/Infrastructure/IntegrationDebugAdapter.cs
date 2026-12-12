using NUnit.Framework;
using Toren.Debugging.Adapters;
using Toren.Debugging.Services;

namespace Toren.IntegrationTests.Debugging.Infrastructure;

/// <summary>Builds the same session service the app uses, plus wire recording.</summary>
internal static class IntegrationDebugAdapter
{
    /// <summary>When "true", a missing netcoredbg fails the tests instead of skipping them (used by CI).</summary>
    public const string RequireEnvironmentVariable = "TOREN_REQUIRE_NETCOREDBG";

    /// <summary>Skips the fixture when netcoredbg is missing, or fails it when CI requires the debugger.</summary>
    public static void RequireInstalled()
    {
        var located = new NetCoreDbgAdapterLocator().Locate();
        if (located.IsSuccess)
        {
            return;
        }

        var required = string.Equals(
            Environment.GetEnvironmentVariable(RequireEnvironmentVariable),
            "true",
            StringComparison.OrdinalIgnoreCase);
        var message = "netcoredbg was not found. Set TOREN_NETCOREDBG_PATH or add netcoredbg to PATH.";
        if (required)
        {
            Assert.Fail($"{message} {RequireEnvironmentVariable} is set, so the integration tests must run.");
        }

        Assert.Ignore(message);
    }

    public static DapDebugSessionService CreateSessionService(DapWireLog log) =>
        new(
            new NetCoreDbgAdapterLocator(),
            new RecordingTransportFactory(new StdioDebugAdapterTransportFactory(), log),
            new DapDebugAdapterClientFactory());
}
