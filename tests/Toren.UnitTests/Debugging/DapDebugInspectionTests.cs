using System.Runtime.CompilerServices;
using System.Text.Json;
using NUnit.Framework;
using Toren.Core.Results;
using Toren.Debugging.Contracts;
using Toren.Debugging.Models;
using Toren.Debugging.Protocol;
using Toren.Debugging.Services;

namespace Toren.UnitTests.Debugging;

[TestFixture]
public sealed class DapDebugInspectionTests
{
    [Test]
    public async Task InspectionRequestsMapAndParseDapResponses()
    {
        var client = new InspectionClient();
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new TransportFactory(),
            new ClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;

        var stack = await session.GetStackTraceAsync(7);
        var scopes = await session.GetScopesAsync(101);
        var variables = await session.GetVariablesAsync(200);
        var evaluation = await session.EvaluateAsync(
            "count + 1",
            101,
            DebugEvaluationContext.Watch);

        Assert.Multiple(() =>
        {
            Assert.That(stack.IsSuccess, Is.True);
            Assert.That(stack.Value, Has.Count.EqualTo(1));
            Assert.That(stack.Value![0], Is.EqualTo(new DebugStackFrame(
                101,
                "Program.Main()",
                "/workspace/Program.cs",
                12,
                9)));
            Assert.That(scopes.IsSuccess, Is.True);
            Assert.That(scopes.Value, Has.Count.EqualTo(1));
            Assert.That(scopes.Value![0], Is.EqualTo(new DebugScope("Locals", 200, false)));
            Assert.That(variables.IsSuccess, Is.True);
            Assert.That(variables.Value, Has.Count.EqualTo(1));
            Assert.That(variables.Value![0], Is.EqualTo(new DebugVariable("count", "5", "int", 0)));
            Assert.That(evaluation.IsSuccess, Is.True);
            Assert.That(evaluation.Value, Is.EqualTo(new DebugEvaluationResult("6", "int", 0)));
            Assert.That(client.Arguments["stackTrace"], Does.Contain("\"threadId\":7"));
            Assert.That(client.Arguments["scopes"], Does.Contain("\"frameId\":101"));
            Assert.That(client.Arguments["variables"], Does.Contain("\"variablesReference\":200"));
            Assert.That(client.Arguments["evaluate"], Does.Contain("\"context\":\"watch\""));
        });
    }

    [Test]
    public async Task FrameIdZeroIsAcceptedAndUsedForScopesAndEvaluation()
    {
        // netcoredbg numbers stack frames from 0; DAP allows any integer id.
        var client = new InspectionClient(frameId: 0);
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new TransportFactory(),
            new ClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;

        var stack = await session.GetStackTraceAsync(7);
        Assert.That(stack.IsSuccess, Is.True, () => stack.Error.Message);
        var frameId = stack.Value![0].Id;
        var scopes = await session.GetScopesAsync(frameId);
        var evaluation = await session.EvaluateAsync("count", frameId);

        Assert.Multiple(() =>
        {
            Assert.That(frameId, Is.Zero);
            Assert.That(scopes.IsSuccess, Is.True);
            Assert.That(evaluation.IsSuccess, Is.True);
            Assert.That(client.Arguments["scopes"], Does.Contain("\"frameId\":0"));
            Assert.That(client.Arguments["evaluate"], Does.Contain("\"frameId\":0"));
        });
    }

    [Test]
    public async Task ThreadsAreListedWithFallbackNamesAndMalformedEntriesSkipped()
    {
        var client = new InspectionClient();
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new TransportFactory(),
            new ClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;

        var threads = await session.GetThreadsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(threads.IsSuccess, Is.True);
            Assert.That(threads.Value, Is.EqualTo(new[]
            {
                new DebugThread(7, "Main Thread"),
                new DebugThread(9, "Thread 9"),
            }));
        });
    }

    [Test]
    public async Task PagedVariablesRequestOnlyTheRequestedElements()
    {
        var client = new InspectionClient();
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new TransportFactory(),
            new ClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;

        var page = await session.GetVariablesAsync(200, new DebugVariablePage(1, 1));

        using var sent = JsonDocument.Parse(client.Arguments["variables"]);
        Assert.Multiple(() =>
        {
            Assert.That(sent.RootElement.GetProperty("filter").GetString(), Is.EqualTo("indexed"));
            Assert.That(sent.RootElement.GetProperty("start").GetInt32(), Is.EqualTo(1));
            Assert.That(sent.RootElement.GetProperty("count").GetInt32(), Is.EqualTo(1));
            Assert.That(page.IsSuccess, Is.True);
            Assert.That(page.Value, Has.Count.EqualTo(1), "Never more than one page, even if the adapter sends more.");
            Assert.That(page.Value![0].Name, Is.EqualTo("[1]"), "The slice starts at the requested index.");
            Assert.That(page.Value[0].IndexedVariables, Is.EqualTo(5));
            Assert.That(page.Value[0].NamedVariables, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task ExceptionFiltersAreSentAndExceptionDetailsParsed()
    {
        var client = new InspectionClient();
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new TransportFactory(),
            new ClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;

        string[] filters = ["all", "user-unhandled"];
        var set = await session.SetExceptionBreakpointsAsync(filters);
        var info = await session.GetExceptionInfoAsync(7);

        using var sent = JsonDocument.Parse(client.Arguments["setExceptionBreakpoints"]);
        Assert.Multiple(() =>
        {
            Assert.That(set.IsSuccess, Is.True);
            Assert.That(
                sent.RootElement.GetProperty("filters").EnumerateArray().Select(static filter => filter.GetString()),
                Is.EqualTo(filters));
            Assert.That(client.Arguments["exceptionInfo"], Does.Contain("\"threadId\":7"));
            Assert.That(info.IsSuccess, Is.True);
            Assert.That(info.Value!.DisplayType, Is.EqualTo("System.InvalidOperationException"));
            Assert.That(info.Value.DisplayMessage, Is.EqualTo("Boom happened"));
            Assert.That(info.Value.BreakMode, Is.EqualTo("always"));
            Assert.That(info.Value.StackTrace, Does.Contain("Program.Main"));
        });
    }

    [Test]
    public async Task InvalidInspectionPayloadReturnsRecoverableFailure()
    {
        var client = new InspectionClient(invalidVariables: true);
        var service = new DapDebugSessionService(
            new SuccessfulLocator(),
            new TransportFactory(),
            new ClientFactory(client));
        var attached = await service.AttachAsync(42);
        Assert.That(attached.IsSuccess, Is.True);
        await using var session = attached.Value!;

        var variables = await session.GetVariablesAsync(200);

        Assert.Multiple(() =>
        {
            Assert.That(variables.IsFailure, Is.True);
            Assert.That(variables.Error.Code, Is.EqualTo("debug.session.invalid-variables"));
        });
    }

    private sealed class SuccessfulLocator : IDebugAdapterLocator
    {
        public Result<DebugAdapterDescriptor> Locate() =>
            Result.Success(new DebugAdapterDescriptor("netcoredbg", ["--interpreter=vscode"], "netcoredbg"));
    }

    private sealed class TransportFactory : IDebugAdapterTransportFactory
    {
        public Result<IDebugAdapterTransport> Start(
            DebugAdapterDescriptor adapter,
            string? workingDirectory = null) =>
            Result.Success<IDebugAdapterTransport>(new NullTransport());
    }

    private sealed class ClientFactory(InspectionClient client) : IDebugAdapterClientFactory
    {
        public IDebugAdapterClient Create(IDebugAdapterTransport transport) => client;
    }

    private sealed class InspectionClient(bool invalidVariables = false, int frameId = 101) : IDebugAdapterClient
    {
        private int _sequence;

        public Dictionary<string, string> Arguments { get; } = new(StringComparer.Ordinal);

        public Task<Result<DapProtocolMessage>> SendRequestAsync(
            string command,
            object? arguments = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var requestSequence = Interlocked.Increment(ref _sequence);
            Arguments[command] = arguments is null ? string.Empty : JsonSerializer.Serialize(arguments);
            object? body = command switch
            {
                "stackTrace" => new
                {
                    stackFrames = new[]
                    {
                        new
                        {
                            id = frameId,
                            name = "Program.Main()",
                            source = new { path = "/workspace/Program.cs" },
                            line = 12,
                            column = 9,
                        },
                    },
                },
                "exceptionInfo" => new
                {
                    exceptionId = "System.InvalidOperationException",
                    description = "Exception thrown",
                    breakMode = "always",
                    details = new
                    {
                        message = "Boom happened",
                        typeName = "InvalidOperationException",
                        fullTypeName = "System.InvalidOperationException",
                        stackTrace = "   at Program.Main()",
                    },
                },
                "threads" => new
                {
                    threads = new object[]
                    {
                        new { id = 7, name = "Main Thread" },
                        new { id = 9, name = "" },
                        new { name = "entry without id is skipped" },
                    },
                },
                "scopes" => new
                {
                    scopes = new[]
                    {
                        new
                        {
                            name = "Locals",
                            variablesReference = 200,
                            expensive = false,
                        },
                    },
                },
                "variables" when Arguments[command].Contains("\"filter\":\"indexed\"", StringComparison.Ordinal) => new
                {
                    // Everything from the first element, like an adapter that ignores start/count.
                    variables = new object[]
                    {
                        new { name = "[0]", value = "{Item}", type = "Item", variablesReference = 7 },
                        new { name = "[1]", value = "{Item}", type = "Item", variablesReference = 8, indexedVariables = 5, namedVariables = 2 },
                        new { name = "[2]", value = "{Item}", type = "Item", variablesReference = 9 },
                    },
                },
                "variables" when invalidVariables => new
                {
                    variables = new[] { new { name = "count" } },
                },
                "variables" => new
                {
                    variables = new[]
                    {
                        new
                        {
                            name = "count",
                            value = "5",
                            type = "int",
                            variablesReference = 0,
                        },
                    },
                },
                "evaluate" => new
                {
                    result = "6",
                    type = "int",
                    variablesReference = 0,
                },
                _ => null,
            };
            var payload = JsonSerializer.Serialize(new
            {
                seq = requestSequence + 100,
                type = "response",
                request_seq = requestSequence,
                success = true,
                command,
                body,
            });
            return Task.FromResult(Result.Success(new DapProtocolMessage(
                requestSequence + 100,
                DapProtocolMessageKind.Response,
                command,
                EventName: null,
                RequestSequence: requestSequence,
                Success: true,
                Payload: payload)));
        }

        public IAsyncEnumerable<DapProtocolMessage> ReadNotificationsAsync(
            CancellationToken cancellationToken = default) =>
            EmptyNotifications(cancellationToken);

        public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(0);
        }

        public void Terminate()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static async IAsyncEnumerable<DapProtocolMessage> EmptyNotifications(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class NullTransport : IDebugAdapterTransport
    {
        public Stream ReadStream => Stream.Null;

        public Stream WriteStream => Stream.Null;

        public TextReader ErrorReader => TextReader.Null;

        public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(0);
        }

        public void Terminate()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
