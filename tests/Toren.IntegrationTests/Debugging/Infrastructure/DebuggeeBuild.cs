using System.Diagnostics;
using NUnit.Framework;

namespace Toren.IntegrationTests.Debugging.Infrastructure;

/// <summary>Builds the debuggee once per test run (Debug, unoptimized, with a PDB).</summary>
internal static class DebuggeeBuild
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string? _assemblyPath;

    public static async Task<string> EnsureBuiltAsync(CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_assemblyPath is not null)
            {
                return _assemblyPath;
            }

            var outputDirectory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "debuggee");
            var startInfo = new ProcessStartInfo
            {
                FileName = DotNetHost.Path,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var argument in new[]
            {
                "build",
                RepositoryPaths.DebuggeeProject,
                "--configuration", "Debug",
                "--output", outputDirectory,
                "-p:ContinuousIntegrationBuild=false",
                "-nologo",
            })
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Could not start 'dotnet build' for the debuggee.");
            var standardOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var standardError = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Building the debuggee failed with exit code {process.ExitCode}.{Environment.NewLine}"
                    + await standardOutput.ConfigureAwait(false)
                    + await standardError.ConfigureAwait(false));
            }

            _assemblyPath = Path.Combine(outputDirectory, "Toren.IntegrationTests.Debuggee.dll");
            return _assemblyPath;
        }
        finally
        {
            Gate.Release();
        }
    }
}
