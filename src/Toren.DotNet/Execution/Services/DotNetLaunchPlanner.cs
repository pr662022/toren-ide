using Toren.DotNet.Execution.Models;

namespace Toren.DotNet.Execution.Services;

/// <summary>
/// Turns a built project and its launch profile into what to start, following what "dotnet run" does:
/// framework-dependent assemblies run through the dotnet host, profile arguments follow the assembly,
/// the profile's environment variables are set and its applicationUrl becomes ASPNETCORE_URLS.
/// </summary>
public static class DotNetLaunchPlanner
{
    private const string ProjectDirMacro = "$(ProjectDir)";
    private const string TargetDirMacro = "$(TargetDir)";

    public static DotNetLaunchPlan Create(DotNetLaunchTarget target, DotNetLaunchProfile? profile, string dotNetHostPath)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(dotNetHostPath);

        var projectDirectory = Path.GetDirectoryName(target.ProjectPath)
            ?? throw new ArgumentException("The project path has no directory.", nameof(target));
        var targetDirectory = Path.GetDirectoryName(target.AssemblyPath) ?? projectDirectory;
        var profileArguments = CommandLineArguments.Split(profile?.CommandLineArgs);

        // A .dll is framework-dependent and needs the dotnet host; anything else (an apphost) runs directly.
        var runsThroughHost = target.AssemblyPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var program = runsThroughHost ? dotNetHostPath : target.AssemblyPath;
        IReadOnlyList<string> arguments = runsThroughHost
            ? [target.AssemblyPath, .. profileArguments]
            : profileArguments;

        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        if (profile is not null)
        {
            foreach (var (name, value) in profile.EnvironmentVariables)
            {
                environment[name] = value;
            }

            if (!string.IsNullOrWhiteSpace(profile.ApplicationUrl) && !environment.ContainsKey("ASPNETCORE_URLS"))
            {
                environment["ASPNETCORE_URLS"] = profile.ApplicationUrl;
            }
        }

        return new DotNetLaunchPlan(
            program,
            arguments,
            ResolveWorkingDirectory(profile?.WorkingDirectory, projectDirectory, targetDirectory),
            environment);
    }

    private static string ResolveWorkingDirectory(string? configured, string projectDirectory, string targetDirectory)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return projectDirectory;
        }

        var expanded = System.Environment.ExpandEnvironmentVariables(configured
            .Replace(ProjectDirMacro, EnsureTrailingSeparator(projectDirectory), StringComparison.OrdinalIgnoreCase)
            .Replace(TargetDirMacro, EnsureTrailingSeparator(targetDirectory), StringComparison.OrdinalIgnoreCase));
        return Path.GetFullPath(Path.IsPathRooted(expanded) ? expanded : Path.Combine(projectDirectory, expanded));
    }

    private static string EnsureTrailingSeparator(string directory) =>
        Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
}
