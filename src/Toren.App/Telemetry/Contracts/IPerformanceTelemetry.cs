using Toren.App.Telemetry.Models;

namespace Toren.App.Telemetry.Contracts;

/// <summary>
/// Collects timings of user-visible operations in this process, for the Performance panel.
/// Nothing is persisted or sent anywhere.
/// </summary>
public interface IPerformanceTelemetry
{
    /// <summary>Raised after a timing is recorded, on the recording thread.</summary>
    event EventHandler? Changed;

    void Record(string metric, TimeSpan duration);

    IReadOnlyList<PerformanceMetricSummary> GetSummaries();

    void Reset();
}
