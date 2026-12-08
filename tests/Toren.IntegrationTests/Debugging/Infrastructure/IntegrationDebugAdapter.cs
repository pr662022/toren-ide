using Toren.Debugging.Adapters;
using Toren.Debugging.Services;

namespace Toren.IntegrationTests.Debugging.Infrastructure;

/// <summary>Builds the same session service the app uses, plus wire recording.</summary>
internal static class IntegrationDebugAdapter
{
    public static bool IsInstalled => new NetCoreDbgAdapterLocator().Locate().IsSuccess;

    public static DapDebugSessionService CreateSessionService(DapWireLog log) =>
        new(
            new NetCoreDbgAdapterLocator(),
            new RecordingTransportFactory(new StdioDebugAdapterTransportFactory(), log),
            new DapDebugAdapterClientFactory());
}
