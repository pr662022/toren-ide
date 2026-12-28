using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NUnit.Framework;
using Toren.App.Testing.Models;
using Toren.App.Testing.ViewModels;
using Toren.App.Views.Testing;
using Toren.Core.Execution.Models;
using Toren.Core.Results;
using Toren.DotNet.Testing.Contracts;
using Toren.DotNet.Testing.Models;

namespace Toren.UnitTests.Ui;

/// <summary>
/// Measures how the Test Explorer panel copes with many discovered tests: the time from
/// replacing the discovered projects until the panel has been laid out, how many controls it
/// created for that, and the managed memory they hold. Runs headless, so rendering itself is not
/// timed.
///
/// Run explicitly, for example:
/// <code>
/// TOREN_PROBE_OUTPUT=/tmp/tests.json \
///   dotnet test tests/Toren.UnitTests -c Release --filter "FullyQualifiedName~TestExplorerScalingProbe"
/// </code>
/// TOREN_PROBE_TESTS sets the test counts (default 500,2000,5000), spread over 20 projects.
/// </summary>
[TestFixture]
[Explicit("A measurement, not a test.")]
[Category("Probe")]
public sealed class TestExplorerScalingProbe
{
    private const int Projects = 20;
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    [AvaloniaTest]
    public async Task MeasureTestExplorerWithManyTests()
    {
        var counts = (Environment.GetEnvironmentVariable("TOREN_PROBE_TESTS") ?? "500,2000,5000")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static value => int.Parse(value, System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
        var results = new List<object>();
        foreach (var count in counts)
        {
            results.Add(Measure(count));
        }

        var json = JsonSerializer.Serialize(new { utc = DateTime.UtcNow, projects = Projects, results }, SerializerOptions);
        TestContext.Progress.WriteLine(json);
        if (Environment.GetEnvironmentVariable("TOREN_PROBE_OUTPUT") is { Length: > 0 } output)
        {
            await File.WriteAllTextAsync(output, json);
        }
    }

    private static object Measure(int testCount)
    {
        using var viewModel = new TestExplorerViewModel(new NoTestRuns());
        var window = new Window
        {
            Width = 420,
            Height = 700,
            Content = new TestExplorerPanel { DataContext = viewModel },
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var memoryBefore = GC.GetTotalMemory(forceFullCollection: true);

        var clock = Stopwatch.StartNew();
        viewModel.Replace(CreateProjects(testCount));
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var displayed = clock.Elapsed;

        var buttons = window.GetVisualDescendants().OfType<Button>().Count();
        var textBlocks = window.GetVisualDescendants().OfType<TextBlock>().Count();
        var memoryAfter = GC.GetTotalMemory(forceFullCollection: true);

        // Scrolling to the end is where an unvirtualized list has already paid, and a virtualized one pays a little.
        var scrollViewer = window.GetVisualDescendants().OfType<ScrollViewer>().First(static viewer => viewer.IsEffectivelyVisible);
        clock.Restart();
        scrollViewer.ScrollToEnd();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var scrolled = clock.Elapsed;

        window.Close();
        return new
        {
            tests = testCount,
            displayMs = displayed.TotalMilliseconds,
            scrollToEndMs = scrolled.TotalMilliseconds,
            buttons,
            textBlocks,
            retainedManagedMb = (memoryAfter - memoryBefore) / 1048576.0,
        };
    }

    private static WorkspaceTestProjectDiscovery[] CreateProjects(int testCount) =>
        Enumerable.Range(0, Projects)
            .Select(project => new WorkspaceTestProjectDiscovery(
                Path.GetFullPath(Path.Combine("probe", $"Project{project}.Tests.csproj")),
                $"Project{project}.Tests",
                Enumerable.Range(0, testCount / Projects)
                    .Select(test => new DotNetTestCase(
                        $"Project{project}.Tests.Feature{test / 10}.Scenario{test}",
                        $"Scenario{test}"))
                    .ToArray()))
            .ToArray();

    private sealed class NoTestRuns : IDotNetTestRunService
    {
        public Task<Result<ProcessResult>> RunAsync(
            DotNetTestRunRequest request,
            Action<ProcessOutputLine> onOutput,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The probe does not run tests.");
    }
}
