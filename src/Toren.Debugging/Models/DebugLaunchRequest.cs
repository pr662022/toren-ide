namespace Toren.Debugging.Models;

/// <summary>A program for the debug adapter to start under the debugger.</summary>
/// <param name="Program">Executable to start, for example the dotnet host for a framework-dependent app.</param>
/// <param name="Arguments">Command-line arguments, for example the app's .dll followed by the app's own arguments.</param>
/// <param name="WorkingDirectory">Working directory of the started program; null uses the adapter's default.</param>
/// <param name="EnvironmentVariables">Extra environment variables for the started program.</param>
/// <param name="StopAtEntry">Stop at the program's entry point before any user code runs.</param>
public sealed record DebugLaunchRequest(
    string Program,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    bool StopAtEntry = false);
