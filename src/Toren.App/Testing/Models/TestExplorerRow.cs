using Toren.DotNet.Testing.Models;

namespace Toren.App.Testing.Models;

/// <summary>
/// One line of the Test Explorer list. Projects and their tests are shown as a single flat list,
/// so the list can create controls only for the lines in view.
/// </summary>
public abstract record TestExplorerRow(WorkspaceTestProjectDiscovery Project);

/// <summary>A project heading, followed by its tests.</summary>
public sealed record TestExplorerProjectRow(WorkspaceTestProjectDiscovery Project) : TestExplorerRow(Project)
{
    public string DisplayName => Project.DisplayName;

    public string ProjectPath => Project.ProjectPath;

    public int TestCount => Project.Tests.Count;

    public string? ErrorMessage => Project.ErrorMessage;

    public bool HasError => !Project.Succeeded;
}

/// <summary>A test of the project above it.</summary>
public sealed record TestExplorerTestRow(WorkspaceTestProjectDiscovery Project, DotNetTestCase Test) : TestExplorerRow(Project);
