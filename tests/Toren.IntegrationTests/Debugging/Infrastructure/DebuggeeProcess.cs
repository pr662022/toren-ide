using System.Diagnostics;

namespace Toren.IntegrationTests.Debugging.Infrastructure;

/// <summary>A running debuggee. Disposing it always kills the process.</summary>
internal sealed class DebuggeeProcess : IAsyncDisposable
{
    private readonly Process _process;

    private DebuggeeProcess(Process process)
    {
        _process = process;
    }

    public int ProcessId => _process.Id;

    public static async Task<DebuggeeProcess> StartAsync(
        string assemblyPath,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = DotNetHost.Path,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(assemblyPath);

        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start the debuggee.");
        try
        {
            // The debuggee prints "READY <pid>" once the runtime is up and the loop is about to start.
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    var error = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                    throw new InvalidOperationException($"The debuggee exited before it was ready. {error}");
                }

                if (line.StartsWith("READY ", StringComparison.Ordinal))
                {
                    return new DebuggeeProcess(process);
                }
            }
        }
        catch
        {
            Kill(process);
            process.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Kill(_process);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Best effort: the process did not exit in time.
        }

        _process.Dispose();
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // The process exited between the check and Kill.
        }
    }
}
