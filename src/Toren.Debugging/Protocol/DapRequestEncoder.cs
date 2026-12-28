using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toren.Debugging.Protocol;

public sealed class DapRequestEncoder(DapSequenceGenerator sequenceGenerator)
{
    // DAP optional fields must be omitted, not sent as null: netcoredbg rejects
    // e.g. "condition": null with "type must be string, but is null".
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly DapSequenceGenerator _sequenceGenerator = sequenceGenerator
        ?? throw new ArgumentNullException(nameof(sequenceGenerator));

    public DapOutboundRequest Encode(string command, object? arguments = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        var sequence = _sequenceGenerator.Next();
        var payload = JsonSerializer.Serialize(
            new RequestEnvelope(sequence, "request", command, arguments),
            SerializerOptions);
        return new DapOutboundRequest(sequence, command, DapFrameCodec.Encode(payload));
    }

    private sealed record RequestEnvelope(
        [property: JsonPropertyName("seq")] int Sequence,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("command")] string Command,
        [property: JsonPropertyName("arguments"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Arguments);
}
