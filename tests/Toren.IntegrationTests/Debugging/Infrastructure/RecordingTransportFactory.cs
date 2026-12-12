using Toren.Core.Results;
using Toren.Debugging.Contracts;
using Toren.Debugging.Models;

namespace Toren.IntegrationTests.Debugging.Infrastructure;

/// <summary>
/// Wraps the real stdio transport so every DAP byte also goes to a <see cref="DapWireLog"/>.
/// Toren's own code is unchanged: it still talks to netcoredbg through its normal contracts.
/// </summary>
internal sealed class RecordingTransportFactory(IDebugAdapterTransportFactory inner, DapWireLog log)
    : IDebugAdapterTransportFactory
{
    private readonly IDebugAdapterTransportFactory _inner = inner;
    private readonly DapWireLog _log = log;

    public Result<IDebugAdapterTransport> Start(DebugAdapterDescriptor adapter, string? workingDirectory = null)
    {
        var started = _inner.Start(adapter, workingDirectory);
        return started.IsFailure
            ? started
            : Result.Success<IDebugAdapterTransport>(new RecordingTransport(started.Value!, _log));
    }

    private sealed class RecordingTransport(IDebugAdapterTransport inner, DapWireLog log) : IDebugAdapterTransport
    {
        private readonly IDebugAdapterTransport _inner = inner;

        public Stream ReadStream { get; } = new RecordingStream(inner.ReadStream, log, DapWireDirection.FromAdapter);

        public Stream WriteStream { get; } = new RecordingStream(inner.WriteStream, log, DapWireDirection.ToAdapter);

        public TextReader ErrorReader => _inner.ErrorReader;

        public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default) =>
            _inner.WaitForExitAsync(cancellationToken);

        public void Terminate() => _inner.Terminate();

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
