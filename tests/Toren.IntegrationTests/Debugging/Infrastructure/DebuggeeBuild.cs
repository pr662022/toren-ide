using System.Diagnostics;
using NUnit.Framework;

namespace Toren.IntegrationTests.Debugging.Infrastructure;

/// <summary>Builds the debuggee once per test run (Debug, unoptimized, with a PDB).</summary>
internal static class DebuggeeBuild
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string? _assemblyPath;

    private static bool _builtInPlace;

    /// <summary>
    /// Builds the debuggee into its normal bin folder, as the app does before debugging a project,
    /// so MSBuild's TargetPath points at an existing assembly.
    /// </summary>
    public static async Task EnsureBuiltInPlaceAsync(CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_builtInPlace)
            {
                return;
            }

            await RunBuildAsync(["build", RepositoryPaths.DebuggeeProject, "--configuration", "Debug",
                "-p:ContinuousIntegrationBuild=false", "-nologo"], cancellationToken).ConfigureAwait(false);
            _builtInPlace = true;
        }
        finally
        {
            Gate.Release();
        }
    }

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
            await RunBuildAsync(["build", RepositoryPaths.DebuggeeProject, "--configuration", "Debug",
                "--output", outputDirectory, "-p:ContinuousIntegrationBuild=false", "-nologo"], cancellationToken)
                .ConfigureAwait(false);

            _assemblyPath = Path.Combine(outputDirectory, "Toren.IntegrationTests.Debuggee.dll");
            return _assemblyPath;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task RunBuildAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = DotNetHost.Path,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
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
    }
}
