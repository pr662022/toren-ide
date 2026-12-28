using Toren.App.Telemetry.Contracts;
using Toren.App.Telemetry.Models;

namespace Toren.App.Telemetry.Services;

/// <summary>
/// Keeps the most recent timings of each operation in memory. Safe to record from any thread;
/// the summaries are what the Performance panel shows.
/// </summary>
public sealed class PerformanceTelemetry : IPerformanceTelemetry
{
    /// <summary>Timings kept per operation for the median and maximum.</summary>
    public const int RetainedSamples = 100;

    private readonly object _gate = new();
    private readonly Dictionary<string, MetricSamples> _metrics = new(StringComparer.Ordinal);

    public event EventHandler? Changed;

    public void Record(string metric, TimeSpan duration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(metric);
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);

        lock (_gate)
        {
            if (!_metrics.TryGetValue(metric, out var samples))
            {
                samples = new MetricSamples();
                _metrics.Add(metric, samples);
            }

            samples.Add(duration);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<PerformanceMetricSummary> GetSummaries()
    {
        lock (_gate)
        {
            // Known operations first, in their display order, then any others by name.
            return _metrics
                .OrderBy(static pair => DisplayIndex(pair.Key))
                .ThenBy(static pair => pair.Key, StringComparer.Ordinal)
                .Select(static pair => pair.Value.Summarize(pair.Key))
                .ToArray();
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _metrics.Clear();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static int DisplayIndex(string metric)
    {
        for (var index = 0; index < PerformanceMetrics.DisplayOrder.Count; index++)
        {
            if (string.Equals(PerformanceMetrics.DisplayOrder[index], metric, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return int.MaxValue;
    }

    private sealed class MetricSamples
    {
        private readonly Queue<TimeSpan> _retained = new();
        private TimeSpan _last;
        private int _count;

        public void Add(TimeSpan duration)
        {
            _count++;
            _last = duration;
            _retained.Enqueue(duration);
            if (_retained.Count > RetainedSamples)
            {
                _retained.Dequeue();
            }
        }

        public PerformanceMetricSummary Summarize(string name)
        {
            var sorted = _retained.Order().ToArray();
            var middle = sorted.Length / 2;
            var median = sorted.Length % 2 == 1
                ? sorted[middle]
                : (sorted[middle - 1] + sorted[middle]) / 2;
            return new PerformanceMetricSummary(name, _count, _last, median, sorted[^1]);
        }
    }
}
