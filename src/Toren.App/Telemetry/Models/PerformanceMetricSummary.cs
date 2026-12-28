namespace Toren.App.Telemetry.Models;

/// <param name="Name">The operation.</param>
/// <param name="Count">How many times it was timed since start-up or the last reset.</param>
/// <param name="Last">The most recent timing.</param>
/// <param name="Median">Median of the retained timings.</param>
/// <param name="Max">Slowest of the retained timings.</param>
public sealed record PerformanceMetricSummary(
    string Name,
    int Count,
    TimeSpan Last,
    TimeSpan Median,
    TimeSpan Max);
