namespace Toren.App.Telemetry.Models;

/// <param name="WorkingSetBytes">Physical memory used by the Toren process.</param>
/// <param name="ManagedHeapBytes">Size of the .NET heap after the last garbage collection.</param>
/// <param name="AllocatedBytes">Bytes allocated since the process started.</param>
/// <param name="Gen0Collections">Garbage collections of generation 0 so far.</param>
/// <param name="Gen1Collections">Garbage collections of generation 1 so far.</param>
/// <param name="Gen2Collections">Full garbage collections so far.</param>
public sealed record MemorySnapshot(
    long WorkingSetBytes,
    long ManagedHeapBytes,
    long AllocatedBytes,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections)
{
    public static MemorySnapshot Capture()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return new MemorySnapshot(
            process.WorkingSet64,
            GC.GetGCMemoryInfo().HeapSizeBytes,
            GC.GetTotalAllocatedBytes(),
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2));
    }
}
