using System.Runtime.CompilerServices;
using Toren.Debugging.Models;

namespace Toren.Debugging.Contracts;

/// <summary>Empty event stream used by <see cref="IDebugSession"/> implementations without events.</summary>
internal static class NoDebugSessionEvents
{
    public static async IAsyncEnumerable<DebugSessionEvent> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }
}
