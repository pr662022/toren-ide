using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Toren.App.Telemetry.Contracts;
using Toren.App.Telemetry.Models;

namespace Toren.App.Telemetry.ViewModels;

/// <summary>What the Performance panel shows: recent operation timings and the process's memory.</summary>
public sealed partial class PerformancePanelViewModel(
    IPerformanceTelemetry telemetry,
    Func<MemorySnapshot>? captureMemory = null) : ObservableObject
{
    private readonly IPerformanceTelemetry _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
    private readonly Func<MemorySnapshot> _captureMemory = captureMemory ?? MemorySnapshot.Capture;

    [ObservableProperty]
    private string _workingSet = "–";

    [ObservableProperty]
    private string _managedHeap = "–";

    [ObservableProperty]
    private string _allocated = "–";

    [ObservableProperty]
    private string _collections = "–";

    public ObservableCollection<PerformanceMetricRow> Metrics { get; } = new();

    public bool HasMetrics => Metrics.Count > 0;

    /// <summary>Reads the current timings and memory. Called on the UI thread.</summary>
    public void Refresh()
    {
        var summaries = _telemetry.GetSummaries();
        Metrics.Clear();
        foreach (var summary in summaries)
        {
            Metrics.Add(new PerformanceMetricRow(
                summary.Name,
                summary.Count.ToString(CultureInfo.CurrentCulture),
                FormatDuration(summary.Last),
                FormatDuration(summary.Median),
                FormatDuration(summary.Max)));
        }

        OnPropertyChanged(nameof(HasMetrics));

        var memory = _captureMemory();
        WorkingSet = FormatBytes(memory.WorkingSetBytes);
        ManagedHeap = FormatBytes(memory.ManagedHeapBytes);
        Allocated = FormatBytes(memory.AllocatedBytes);
        Collections = string.Create(
            CultureInfo.CurrentCulture,
            $"{memory.Gen0Collections} / {memory.Gen1Collections} / {memory.Gen2Collections}");
    }

    public void Reset()
    {
        _telemetry.Reset();
        Refresh();
    }

    public static string FormatDuration(TimeSpan duration) =>
        duration.TotalSeconds >= 1
            ? string.Create(CultureInfo.CurrentCulture, $"{duration.TotalSeconds:0.00} s")
            : string.Create(CultureInfo.CurrentCulture, $"{duration.TotalMilliseconds:0} ms");

    public static string FormatBytes(long bytes) =>
        bytes >= 1024L * 1024 * 1024
            ? string.Create(CultureInfo.CurrentCulture, $"{bytes / (1024.0 * 1024 * 1024):0.00} GB")
            : string.Create(CultureInfo.CurrentCulture, $"{bytes / (1024.0 * 1024):0} MB");
}

public sealed record PerformanceMetricRow(string Name, string Count, string Last, string Median, string Max);
