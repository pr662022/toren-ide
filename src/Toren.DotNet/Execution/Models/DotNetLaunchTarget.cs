namespace Toren.DotNet.Execution.Models;

/// <summary>A project and the assembly its build produces (MSBuild "TargetPath").</summary>
public sealed record DotNetLaunchTarget(string ProjectPath, string AssemblyPath);
