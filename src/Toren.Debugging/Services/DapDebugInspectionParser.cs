using System.Text.Json;
using Toren.Core.Results;
using Toren.Debugging.Models;

namespace Toren.Debugging.Services;

internal static class DapDebugInspectionParser
{
    private const string InvalidStackTraceErrorCode = "debug.session.invalid-stack-trace";
    private const string InvalidScopesErrorCode = "debug.session.invalid-scopes";
    private const string InvalidVariablesErrorCode = "debug.session.invalid-variables";
    private const string InvalidEvaluationErrorCode = "debug.session.invalid-evaluation";
    private const string InvalidGotoTargetsErrorCode = "debug.session.invalid-goto-targets";
    private const string InvalidThreadsErrorCode = "debug.session.invalid-threads";
    private const string InvalidExceptionInfoErrorCode = "debug.session.invalid-exception-info";

    public static Result<DebugExceptionInfo> ParseExceptionInfo(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        if (!document.RootElement.TryGetProperty("body", out var body)
            || body.ValueKind != JsonValueKind.Object
            || !TryGetRequiredString(body, "exceptionId", out var exceptionId))
        {
            return Failure<DebugExceptionInfo>(
                InvalidExceptionInfoErrorCode,
                "The debug adapter returned an invalid exceptionInfo response.");
        }

        string? typeName = null;
        string? message = null;
        string? stackTrace = null;
        if (body.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object)
        {
            typeName = GetOptionalString(details, "fullTypeName") ?? GetOptionalString(details, "typeName");
            message = GetOptionalString(details, "message");
            stackTrace = GetOptionalString(details, "stackTrace");
        }

        return Result.Success(new DebugExceptionInfo(
            exceptionId!,
            GetOptionalString(body, "description"),
            GetOptionalString(body, "breakMode"),
            typeName,
            message,
            stackTrace));
    }

    private static string? GetOptionalString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property)
        && property.ValueKind == JsonValueKind.String
        && property.GetString() is { Length: > 0 } value
            ? value
            : null;

    public static Result<IReadOnlyList<DebugThread>> ParseThreads(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        if (!TryGetBodyArray(document.RootElement, "threads", out var threadsElement))
        {
            return Failure<IReadOnlyList<DebugThread>>(
                InvalidThreadsErrorCode,
                "The debug adapter returned an invalid threads response.");
        }

        var threads = new List<DebugThread>();
        foreach (var element in threadsElement.EnumerateArray())
        {
            // Skip malformed entries instead of failing the whole list: one odd thread
            // should not hide all the others.
            if (element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty("id", out var idProperty)
                && idProperty.TryGetInt32(out var id)
                && id > 0)
            {
                var name = TryGetRequiredString(element, "name", out var reported) && reported!.Length > 0
                    ? reported!
                    : $"Thread {id}";
                threads.Add(new DebugThread(id, name));
            }
        }

        return Result.Success<IReadOnlyList<DebugThread>>(threads);
    }

    public static Result<IReadOnlyList<DebugStackFrame>> ParseStackTrace(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        if (!TryGetBodyArray(document.RootElement, "stackFrames", out var framesElement))
        {
            return Failure<IReadOnlyList<DebugStackFrame>>(
                InvalidStackTraceErrorCode,
                "The debug adapter returned an invalid stackTrace response.");
        }

        var frames = new List<DebugStackFrame>();
        foreach (var element in framesElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || !TryGetNonNegativeInt32(element, "id", out var id)
                || !TryGetRequiredString(element, "name", out var name))
            {
                return Failure<IReadOnlyList<DebugStackFrame>>(
                    InvalidStackTraceErrorCode,
                    "The debug adapter returned an invalid stack frame.");
            }

            string? sourcePath = null;
            if (element.TryGetProperty("source", out var source)
                && source.ValueKind == JsonValueKind.Object
                && source.TryGetProperty("path", out var path)
                && path.ValueKind == JsonValueKind.String)
            {
                sourcePath = path.GetString();
            }

            frames.Add(new DebugStackFrame(
                id,
                name!,
                sourcePath,
                GetOptionalPositiveInt32(element, "line"),
                GetOptionalPositiveInt32(element, "column")));
        }

        return Result.Success<IReadOnlyList<DebugStackFrame>>(frames);
    }

    public static Result<IReadOnlyList<DebugScope>> ParseScopes(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        if (!TryGetBodyArray(document.RootElement, "scopes", out var scopesElement))
        {
            return Failure<IReadOnlyList<DebugScope>>(
                InvalidScopesErrorCode,
                "The debug adapter returned an invalid scopes response.");
        }

        var scopes = new List<DebugScope>();
        foreach (var element in scopesElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || !TryGetRequiredString(element, "name", out var name)
                || !TryGetNonNegativeInt32(element, "variablesReference", out var variablesReference))
            {
                return Failure<IReadOnlyList<DebugScope>>(
                    InvalidScopesErrorCode,
                    "The debug adapter returned an invalid scope.");
            }

            var isExpensive = element.TryGetProperty("expensive", out var expensive)
                && expensive.ValueKind is JsonValueKind.True or JsonValueKind.False
                && expensive.GetBoolean();
            scopes.Add(new DebugScope(name!, variablesReference, isExpensive));
        }

        return Result.Success<IReadOnlyList<DebugScope>>(scopes);
    }

    public static Result<IReadOnlyList<DebugVariable>> ParseVariables(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        if (!TryGetBodyArray(document.RootElement, "variables", out var variablesElement))
        {
            return Failure<IReadOnlyList<DebugVariable>>(
                InvalidVariablesErrorCode,
                "The debug adapter returned an invalid variables response.");
        }

        var variables = new List<DebugVariable>();
        foreach (var element in variablesElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || !TryGetRequiredString(element, "name", out var name)
                || !TryGetRequiredString(element, "value", out var value))
            {
                return Failure<IReadOnlyList<DebugVariable>>(
                    InvalidVariablesErrorCode,
                    "The debug adapter returned an invalid variable.");
            }

            var type = element.TryGetProperty("type", out var typeProperty)
                && typeProperty.ValueKind == JsonValueKind.String
                    ? typeProperty.GetString()
                    : null;
            var variablesReference = element.TryGetProperty("variablesReference", out var referenceProperty)
                && referenceProperty.TryGetInt32(out var parsedReference)
                && parsedReference >= 0
                    ? parsedReference
                    : 0;
            variables.Add(new DebugVariable(
                name!,
                value!,
                type,
                variablesReference,
                GetOptionalNonNegativeInt32(element, "indexedVariables"),
                GetOptionalNonNegativeInt32(element, "namedVariables")));
        }

        return Result.Success<IReadOnlyList<DebugVariable>>(variables);
    }

    public static Result<DebugEvaluationResult> ParseEvaluation(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (!root.TryGetProperty("body", out var body)
            || body.ValueKind != JsonValueKind.Object
            || !TryGetRequiredString(body, "result", out var value))
        {
            return Failure<DebugEvaluationResult>(
                InvalidEvaluationErrorCode,
                "The debug adapter returned an invalid evaluate response.");
        }

        var type = body.TryGetProperty("type", out var typeProperty)
            && typeProperty.ValueKind == JsonValueKind.String
                ? typeProperty.GetString()
                : null;
        var variablesReference = body.TryGetProperty("variablesReference", out var referenceProperty)
            && referenceProperty.TryGetInt32(out var parsedReference)
            && parsedReference >= 0
                ? parsedReference
                : 0;
        return Result.Success(new DebugEvaluationResult(
            value!,
            type,
            variablesReference,
            GetOptionalNonNegativeInt32(body, "indexedVariables"),
            GetOptionalNonNegativeInt32(body, "namedVariables")));
    }

    public static Result<int> ParseGotoTargetId(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        if (!TryGetBodyArray(document.RootElement, "targets", out var targetsElement))
        {
            return Failure<int>(
                InvalidGotoTargetsErrorCode,
                "The debug adapter returned an invalid gotoTargets response.");
        }

        foreach (var target in targetsElement.EnumerateArray())
        {
            if (target.ValueKind == JsonValueKind.Object
                && TryGetNonNegativeInt32(target, "id", out var id))
            {
                return Result.Success(id);
            }
        }

        return Failure<int>(
            InvalidGotoTargetsErrorCode,
            "The debug adapter did not return a runnable target for the requested source location.");
    }

    private static bool TryGetBodyArray(
        JsonElement root,
        string propertyName,
        out JsonElement array)
    {
        if (root.TryGetProperty("body", out var body)
            && body.ValueKind == JsonValueKind.Object
            && body.TryGetProperty(propertyName, out array)
            && array.ValueKind == JsonValueKind.Array)
        {
            return true;
        }

        array = default;
        return false;
    }

    private static bool TryGetRequiredString(
        JsonElement element,
        string propertyName,
        out string? value)
    {
        if (element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString();
            return value is not null;
        }

        value = null;
        return false;
    }

    // DAP ids are plain integers; netcoredbg starts frame ids at 0, so 0 must be accepted.
    private static bool TryGetNonNegativeInt32(
        JsonElement element,
        string propertyName,
        out int value)
    {
        value = 0;
        return element.TryGetProperty(propertyName, out var property)
            && property.TryGetInt32(out value)
            && value >= 0;
    }

    private static int? GetOptionalNonNegativeInt32(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property)
        && property.TryGetInt32(out var value)
        && value >= 0
            ? value
            : null;

    private static int? GetOptionalPositiveInt32(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property)
        && property.TryGetInt32(out var value)
        && value > 0
            ? value
            : null;

    private static Result<T> Failure<T>(string code, string message) =>
        Result.Failure<T>(OperationError.Create(code, message));
}
