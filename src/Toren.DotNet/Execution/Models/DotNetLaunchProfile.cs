namespace Toren.DotNet.Execution.Models;

/// <summary>A "Project" profile from the project's Properties/launchSettings.json.</summary>
/// <param name="CommandLineArgs">The profile's "commandLineArgs", as one command-line string.</param>
/// <param name="WorkingDirectory">The profile's "workingDirectory"; may contain $(ProjectDir) or be relative.</param>
public sealed record DotNetLaunchProfile(
    string Name,
    bool LaunchBrowser,
    string? LaunchUrl,
    string? ApplicationUrl,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    string? CommandLineArgs = null,
    string? WorkingDirectory = null);
