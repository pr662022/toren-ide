using System.Text.Json;
using Toren.Debugging.Models;

namespace Toren.Debugging.Services;

internal static class DapDebugCapabilitiesParser
{
    /// <summary>
    /// Reads capabilities from an "initialize" response. A missing or malformed body yields
    /// <see cref="DebugCapabilities.None"/>, so an unusual adapter still attaches, just with fewer features.
    /// </summary>
    public static DebugCapabilities ParseInitializeResponse(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        if (!document.RootElement.TryGetProperty("body", out var body)
            || body.ValueKind != JsonValueKind.Object)
        {
            return DebugCapabilities.None;
        }

        return new DebugCapabilities(
            SupportsConditionalBreakpoints: GetFlag(body, "supportsConditionalBreakpoints"),
            SupportsHitConditionalBreakpoints: GetFlag(body, "supportsHitConditionalBreakpoints"),
            SupportsLogPoints: GetFlag(body, "supportsLogPoints"),
            SupportsExceptionInfoRequest: GetFlag(body, "supportsExceptionInfoRequest"),
            SupportsRestartRequest: GetFlag(body, "supportsRestartRequest"),
            SupportsGotoTargetsRequest: GetFlag(body, "supportsGotoTargetsRequest"),
            SupportsTerminateRequest: GetFlag(body, "supportsTerminateRequest"),
            ExceptionFilters: GetExceptionFilters(body));
    }

    private static bool GetFlag(JsonElement body, string propertyName) =>
        body.TryGetProperty(propertyName, out var property)
        && property.ValueKind == JsonValueKind.True;

    private static List<DebugExceptionFilter> GetExceptionFilters(JsonElement body)
    {
        var filters = new List<DebugExceptionFilter>();
        if (!body.TryGetProperty("exceptionBreakpointFilters", out var array)
            || array.ValueKind != JsonValueKind.Array)
        {
            return filters;
        }

        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || !element.TryGetProperty("filter", out var filterProperty)
                || filterProperty.ValueKind != JsonValueKind.String
                || filterProperty.GetString() is not { Length: > 0 } filter)
            {
                continue;
            }

            var label = element.TryGetProperty("label", out var labelProperty)
                && labelProperty.ValueKind == JsonValueKind.String
                && labelProperty.GetString() is { Length: > 0 } text
                    ? text
                    : filter;
            filters.Add(new DebugExceptionFilter(filter, label, GetFlag(element, "default")));
        }

        return filters;
    }
}
