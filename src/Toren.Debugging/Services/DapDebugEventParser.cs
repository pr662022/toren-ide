using System.Text.Json;
using Toren.Debugging.Models;
using Toren.Debugging.Protocol;

namespace Toren.Debugging.Services;

/// <summary>Translates DAP event messages into Toren's <see cref="DebugSessionEvent"/> records.</summary>
internal static class DapDebugEventParser
{
    public static DebugSessionEvent Parse(DapProtocolMessage message)
    {
        var eventName = message.EventName ?? string.Empty;
        using var document = JsonDocument.Parse(message.Payload);
        var body = document.RootElement.TryGetProperty("body", out var bodyProperty)
            && bodyProperty.ValueKind == JsonValueKind.Object
                ? bodyProperty
                : default;

        return eventName switch
        {
            "stopped" => new DebugStoppedEvent(
                GetPositiveInt32(body, "threadId"),
                GetString(body, "reason"),
                GetString(body, "description"),
                GetBoolean(body, "allThreadsStopped"),
                GetInt32Array(body, "hitBreakpointIds")),
            "continued" => new DebugContinuedEvent(
                GetPositiveInt32(body, "threadId"),
                GetBoolean(body, "allThreadsContinued")),
            "thread" when GetPositiveInt32(body, "threadId") is { } threadId => new DebugThreadEvent(
                threadId,
                GetString(body, "reason") ?? string.Empty),
            "output" => new DebugOutputEvent(
                GetString(body, "category") ?? "console",
                GetString(body, "output") ?? string.Empty),
            "breakpoint" when TryGetBreakpoint(body, out var breakpoint) => new DebugBreakpointChangedEvent(
                GetString(body, "reason") ?? string.Empty,
                breakpoint),
            "exited" => new DebugExitedEvent(GetInt32(body, "exitCode")),
            "process" => new DebugProcessEvent(
                GetPositiveInt32(body, "systemProcessId"),
                GetString(body, "name") ?? string.Empty),
            "terminated" => new DebugTerminatedEvent(),
            _ => new DebugOtherEvent(eventName),
        };
    }

    private static bool TryGetBreakpoint(JsonElement body, out DebugBreakpoint breakpoint)
    {
        breakpoint = null!;
        if (body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("breakpoint", out var element)
            || element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        breakpoint = new DebugBreakpoint(
            GetInt32(element, "id"),
            GetBoolean(element, "verified"),
            GetPositiveInt32(element, "line") ?? 0,
            GetString(element, "message"));
        return true;
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var property)
        && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static bool GetBoolean(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var property)
        && property.ValueKind == JsonValueKind.True;

    private static int? GetInt32(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var property)
        && property.ValueKind == JsonValueKind.Number
        && property.TryGetInt32(out var value)
            ? value
            : null;

    private static int? GetPositiveInt32(JsonElement element, string propertyName) =>
        GetInt32(element, propertyName) is > 0 and var value ? value : null;

    private static List<int> GetInt32Array(JsonElement element, string propertyName)
    {
        var values = new List<int>();
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(propertyName, out var array)
            && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var value))
                {
                    values.Add(value);
                }
            }
        }

        return values;
    }
}
