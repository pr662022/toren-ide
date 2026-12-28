using NUnit.Framework;
using Toren.App.Telemetry.Models;
using Toren.App.Telemetry.Services;
using Toren.App.Telemetry.ViewModels;

namespace Toren.UnitTests.Telemetry;

[TestFixture]
public sealed class PerformanceTelemetryTests
{
    private static readonly string[] KnownOrder =
        [PerformanceMetrics.WorkspaceOpen, PerformanceMetrics.Completion, "Custom operation"];

    [Test]
    public void SummaryReportsCountLastMedianAndSlowest()
    {
        var telemetry = new PerformanceTelemetry();
        foreach (var milliseconds in new[] { 30, 10, 20, 40 })
        {
            telemetry.Record(PerformanceMetrics.Completion, TimeSpan.FromMilliseconds(milliseconds));
        }

        var summary = telemetry.GetSummaries().Single();

        Assert.Multiple(() =>
        {
            Assert.That(summary.Name, Is.EqualTo(PerformanceMetrics.Completion));
            Assert.That(summary.Count, Is.EqualTo(4));
            Assert.That(summary.Last, Is.EqualTo(TimeSpan.FromMilliseconds(40)));
            Assert.That(summary.Median, Is.EqualTo(TimeSpan.FromMilliseconds(25)));
            Assert.That(summary.Max, Is.EqualTo(TimeSpan.FromMilliseconds(40)));
        });
    }

    [Test]
    public void OnlyRecentTimingsDecideTheMedianButEveryTimingIsCounted()
    {
        var telemetry = new PerformanceTelemetry();
        telemetry.Record(PerformanceMetrics.Completion, TimeSpan.FromSeconds(10));
        for (var index = 0; index < PerformanceTelemetry.RetainedSamples; index++)
        {
            telemetry.Record(PerformanceMetrics.Completion, TimeSpan.FromMilliseconds(5));
        }

        var summary = telemetry.GetSummaries().Single();

        Assert.Multiple(() =>
        {
            Assert.That(summary.Count, Is.EqualTo(PerformanceTelemetry.RetainedSamples + 1));
            Assert.That(summary.Max, Is.EqualTo(TimeSpan.FromMilliseconds(5)), "the oldest timing was not dropped");
        });
    }

    [Test]
    public void KnownOperationsAreListedInDisplayOrderBeforeOthers()
    {
        var telemetry = new PerformanceTelemetry();
        telemetry.Record("Custom operation", TimeSpan.FromMilliseconds(1));
        telemetry.Record(PerformanceMetrics.Completion, TimeSpan.FromMilliseconds(1));
        telemetry.Record(PerformanceMetrics.WorkspaceOpen, TimeSpan.FromMilliseconds(1));

        Assert.That(telemetry.GetSummaries().Select(static summary => summary.Name), Is.EqualTo(KnownOrder));
    }

    [Test]
    public async Task RecordingFromManyThreadsLosesNothing()
    {
        var telemetry = new PerformanceTelemetry();
        var changes = 0;
        telemetry.Changed += (_, _) => Interlocked.Increment(ref changes);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (var index = 0; index < 250; index++)
            {
                telemetry.Record(PerformanceMetrics.Completion, TimeSpan.FromMilliseconds(index));
            }
        })));

        Assert.Multiple(() =>
        {
            Assert.That(telemetry.GetSummaries().Single().Count, Is.EqualTo(2000));
            Assert.That(changes, Is.EqualTo(2000));
        });
    }

    [Test]
    public void ResetClearsEveryTiming()
    {
        var telemetry = new PerformanceTelemetry();
        telemetry.Record(PerformanceMetrics.Completion, TimeSpan.FromMilliseconds(1));

        telemetry.Reset();

        Assert.That(telemetry.GetSummaries(), Is.Empty);
    }

    [Test]
    public void PanelShowsTimingsAndMemoryInReadableUnits()
    {
        var telemetry = new PerformanceTelemetry();
        telemetry.Record(PerformanceMetrics.ProblemsComplete, TimeSpan.FromMilliseconds(12_300));
        telemetry.Record(PerformanceMetrics.Completion, TimeSpan.FromMilliseconds(62.4));
        var viewModel = new PerformancePanelViewModel(
            telemetry,
            static () => new MemorySnapshot(700L * 1024 * 1024, 150L * 1024 * 1024, 3L * 1024 * 1024 * 1024, 10, 4, 1));

        viewModel.Refresh();

        Assert.Multiple(() =>
        {
            Assert.That(viewModel.HasMetrics, Is.True);
            Assert.That(viewModel.Metrics[0].Name, Is.EqualTo(PerformanceMetrics.ProblemsComplete));
            Assert.That(viewModel.Metrics[0].Last, Is.EqualTo(PerformancePanelViewModel.FormatDuration(TimeSpan.FromSeconds(12.3))));
            Assert.That(viewModel.Metrics[0].Last, Does.EndWith(" s"));
            Assert.That(viewModel.Metrics[1].Last, Does.EndWith(" ms"));
            Assert.That(viewModel.WorkingSet, Does.StartWith("700").And.EndWith(" MB"));
            Assert.That(viewModel.Allocated, Does.EndWith(" GB"));
            Assert.That(viewModel.Collections, Is.EqualTo("10 / 4 / 1"));
        });
    }
}
