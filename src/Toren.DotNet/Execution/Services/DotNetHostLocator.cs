namespace Toren.DotNet.Execution.Services;

/// <summary>Finds the dotnet host executable that runs framework-dependent apps.</summary>
public static class DotNetHostLocator
{
    public static string Locate() =>
        Locate(
            System.Environment.GetEnvironmentVariable("DOTNET_HOST_PATH"),
            System.Environment.GetEnvironmentVariable("PATH"),
            OperatingSystem.IsWindows());

    /// <summary>The host the .NET CLI reports, else the first dotnet on PATH, else plain "dotnet".</summary>
    public static string Locate(string? dotNetHostPath, string? searchPath, bool isWindows)
    {
        if (!string.IsNullOrWhiteSpace(dotNetHostPath) && File.Exists(dotNetHostPath))
        {
            return dotNetHostPath;
        }

        var executable = isWindows ? "dotnet.exe" : "dotnet";
        foreach (var entry in (searchPath ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = entry.Trim().Trim('"');
            if (directory.Length > 0 && File.Exists(Path.Combine(directory, executable)))
            {
                return Path.GetFullPath(Path.Combine(directory, executable));
            }
        }

        return "dotnet";
    }
}
