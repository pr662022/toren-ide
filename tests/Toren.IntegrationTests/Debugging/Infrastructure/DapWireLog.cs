using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Toren.IntegrationTests.Debugging.Infrastructure;

internal enum DapWireDirection
{
    ToAdapter,
    FromAdapter,
}

/// <summary>One DAP message as it crossed the wire between Toren and the adapter.</summary>
internal sealed record DapWireEntry(
    int Order,
    TimeSpan Elapsed,
    DapWireDirection Direction,
    string Type,
    string Name,
    bool? Success,
    string Body)
{
    public override string ToString()
    {
        var arrow = Direction == DapWireDirection.ToAdapter ? "Toren -> adapter" : "adapter -> Toren";
        var outcome = Success switch
        {
            true => " (success)",
            false => " (FAILED)",
            null => string.Empty,
        };
        return string.Create(
            CultureInfo.InvariantCulture,
            $"#{Order,3}  {Elapsed.TotalMilliseconds,8:0.0} ms  {arrow}  {Type,-8} {Name}{outcome}");
    }
}

/// <summary>
/// Records every DAP message in both directions, in the order the bytes were seen.
/// This is what lets a test answer "which message came first?" with the real adapter.
/// </summary>
internal sealed class DapWireLog
{
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<DapWireEntry> _entries = [];
    private readonly DapFrameAccumulator _toAdapter = new();
    private readonly DapFrameAccumulator _fromAdapter = new();

    public void Record(DapWireDirection direction, ReadOnlySpan<byte> bytes)
    {
        lock (_gate)
        {
            var accumulator = direction == DapWireDirection.ToAdapter ? _toAdapter : _fromAdapter;
            foreach (var body in accumulator.Append(bytes))
            {
                _entries.Add(Describe(_entries.Count + 1, _clock.Elapsed, direction, body));
            }
        }
    }

    public IReadOnlyList<DapWireEntry> Snapshot()
    {
        lock (_gate)
        {
            return _entries.ToArray();
        }
    }

    public string Format() => string.Join(Environment.NewLine, Snapshot());

    /// <summary>Raw JSON of the most recent message with this name (for failure messages).</summary>
    public string LastBody(DapWireDirection direction, string name) =>
        Snapshot().LastOrDefault(entry => entry.Direction == direction && entry.Name == name)?.Body
        ?? $"(no '{name}' message recorded)";

    private static DapWireEntry Describe(int order, TimeSpan elapsed, DapWireDirection direction, string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var type = GetString(root, "type") ?? "?";
        var name = type == "event" ? GetString(root, "event") : GetString(root, "command");
        bool? success = root.TryGetProperty("success", out var successProperty)
            && successProperty.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? successProperty.GetBoolean()
                : null;
        return new DapWireEntry(order, elapsed, direction, type, name ?? "?", success, body);
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    /// <summary>Collects raw bytes and cuts them into "Content-Length" framed DAP messages.</summary>
    private sealed class DapFrameAccumulator
    {
        private const string ContentLengthHeader = "Content-Length:";

        private byte[] _buffer = new byte[4096];
        private int _length;

        public List<string> Append(ReadOnlySpan<byte> bytes)
        {
            if (_length + bytes.Length > _buffer.Length)
            {
                Array.Resize(ref _buffer, Math.Max(_length + bytes.Length, _buffer.Length * 2));
            }

            bytes.CopyTo(_buffer.AsSpan(_length));
            _length += bytes.Length;

            var bodies = new List<string>();
            while (TryTakeFrame(out var body))
            {
                bodies.Add(body);
            }

            return bodies;
        }

        private bool TryTakeFrame(out string body)
        {
            body = string.Empty;
            var data = _buffer.AsSpan(0, _length);
            var headerEnd = data.IndexOf("\r\n\r\n"u8);
            if (headerEnd < 0)
            {
                return false;
            }

            var contentLength = ParseContentLength(Encoding.ASCII.GetString(data[..headerEnd]));
            var frameLength = headerEnd + 4 + contentLength;
            if (_length < frameLength)
            {
                return false;
            }

            body = Encoding.UTF8.GetString(data.Slice(headerEnd + 4, contentLength));
            data[frameLength..].CopyTo(_buffer);
            _length -= frameLength;
            return true;
        }

        private static int ParseContentLength(string header)
        {
            foreach (var line in header.Split("\r\n"))
            {
                if (line.StartsWith(ContentLengthHeader, StringComparison.OrdinalIgnoreCase))
                {
                    return int.Parse(line[ContentLengthHeader.Length..].Trim(), CultureInfo.InvariantCulture);
                }
            }

            throw new InvalidDataException($"DAP header without Content-Length: '{header}'.");
        }
    }
}
