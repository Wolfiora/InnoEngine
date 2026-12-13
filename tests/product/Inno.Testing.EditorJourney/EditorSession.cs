using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Testing.EditorJourney;

/// <summary>
/// Exchanges one request per receipt. The transport copies only public values and session-bound addresses.
/// </summary>
internal sealed class EditorSession(
    Guid sessionID,
    StreamWriter input,
    StreamReader output,
    CancellationToken cancellationToken
) {
    internal const int PROTOCOL_VERSION = 3;

    internal int expectedExitCode { get; private set; }

    internal async Task<T> QueryAsync<T>(
        string query,
        Target? target = null,
        object? arguments = null
    ) {
        Descriptor descriptor = await DescribeAsync(new Request("queries") { query = query }, arguments);
        JsonElement data = await SendAsync(new Request("query")
        {
            query = query,
            expectedGeneration = descriptor.generation,
            targets = target is null ? [] : [target],
            arguments = arguments
        });
        return data.Deserialize<T>() ?? throw new InvalidDataException($"Empty response from {query}.");
    }

    internal async Task<JsonElement> ExecuteAsync(
        string action,
        object? arguments = null,
        params Target[] targets
    ) => await SendAsync(await PrepareAsync(new Command(action, arguments, targets)));

    internal async Task RejectAsync(
        Command command,
        string expected
    ) => await SendAsync(await PrepareAsync(command), expected);

    internal async Task BatchAsync(
        string name,
        Command[] commands,
        string expected = "Succeeded"
    ) {
        var steps = new Request[commands.Length];
        for (int index = 0; index < commands.Length; index++)
        {
            Request step = await PrepareAsync(commands[index]);
            steps[index] = step with { name = $"step-{index}" };
        }
        await SendAsync(new Request("batch") { name = name, steps = steps }, expected);
    }

    internal async Task GestureAsync(
        string name,
        Command[] samples,
        bool cancel = false
    ) {
        JsonElement receipt = await SendAsync(new Request("begin") { name = name });
        Guid operationID = receipt.GetProperty("operationID").GetGuid();
        if (operationID == Guid.Empty)
        {
            throw new InvalidDataException($"Missing operation identity for {name}.");
        }
        foreach (Command sample in samples)
        {
            Request step = await PrepareAsync(sample);
            await SendAsync(step with { operationID = operationID });
        }
        await SendAsync(new Request(cancel ? "cancel" : "commit") { operationID = operationID });
    }

    internal async Task<Target> CreateAsync(
        string action,
        object? arguments = null,
        params Target[] targets
    ) {
        JsonElement result = await ExecuteAsync(action, arguments, targets);
        return result.GetProperty("objects").Deserialize<Target[]>()!.Single();
    }

    private async Task<Descriptor> DescribeAsync(
        Request request,
        object? arguments
    ) {
        JsonElement declarations = await SendAsync(request);
        Descriptor descriptor = declarations.Deserialize<Descriptor[]>()!
            .Where(candidate => (candidate.argumentContract.Length != 0) == (arguments is not null))
            .Distinct()
            .Single();
        if (descriptor.generation == Guid.Empty)
        {
            throw new InvalidDataException($"Missing generation for {request.action}{request.query}.");
        }
        return descriptor;
    }

    private async Task<Request> PrepareAsync(Command command)
    {
        Descriptor descriptor = await DescribeAsync(new Request("describe") { action = command.action }, command.arguments);
        return new Request("execute")
        {
            action = command.action,
            arguments = command.arguments,
            argumentContract = descriptor.argumentContract,
            expectedGeneration = descriptor.generation,
            targets = command.targets
        };
    }

    private async Task<JsonElement> SendAsync(
        Request request,
        string expected = "Succeeded"
    ) {
        CliResponse response = await ExchangeAsync(request);
        // Initial script publication can replace the catalog between description and dispatch.
        // Only reissue reads and idempotent panel commands after confirming a new generation.
        if (response.status == "Conflict" && expected == "Succeeded"
            && (request.operation == "query"
                || request is { operation: "execute", action: "editor/open-panel" or "editor/close-panel" })
        ) {
            Request describe = request.operation == "query"
                               ? new Request("queries") { query = request.query }
                               : new Request("describe") { action = request.action };
            Descriptor current = await DescribeAsync(describe, request.arguments);
            if (current.generation != request.expectedGeneration
                && (request.argumentContract is null || request.argumentContract == current.argumentContract)
            ) {
                response = await ExchangeAsync(request with { requestID = Guid.NewGuid(), expectedGeneration = current.generation });
            }
        }
        if (response.status != expected)
        {
            throw new InvalidDataException(
                $"{request.operation} {request.action}{request.query}{request.name} expected {expected}, got {response.status}: {response.message}"
            );
        }
        return response.data;
    }

    private async Task<CliResponse> ExchangeAsync(Request request)
    {
        string line = JsonSerializer.Serialize(request with { sessionID = sessionID });
        await input.WriteLineAsync(line.AsMemory(), cancellationToken);
        await input.FlushAsync(cancellationToken);
        string reply = await output.ReadLineAsync(cancellationToken)
                       ?? throw new EndOfStreamException($"Editor CLI ended during {request.operation} {request.action}{request.query}.");
        CliResponse response = JsonSerializer.Deserialize<CliResponse>(reply)!;
        if (response.protocolVersion != PROTOCOL_VERSION || response.sessionID != sessionID || response.requestID != request.requestID)
        {
            throw new InvalidDataException("CLI receipt belongs to a different session, request or protocol.");
        }
        if (response.status != "Succeeded")
        {
            expectedExitCode = 1;
        }
        return response;
    }

    private sealed record Descriptor(
        Guid generation,
        string argumentContract
    );

    private sealed record Request(string operation)
    {
        public int protocolVersion => PROTOCOL_VERSION;
        public Guid sessionID { get; init; }
        public Guid requestID { get; init; } = Guid.NewGuid();
        public string action { get; init; } = string.Empty;
        public string query { get; init; } = string.Empty;
        public string name { get; init; } = string.Empty;
        public Guid operationID { get; init; }
        public Guid expectedGeneration { get; init; }
        public object? arguments { get; init; }
        public Target[] targets { get; init; } = [];

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? argumentContract { get; init; }

        public Request[] steps { get; init; } = [];
        public int count => 1000;
    }
}

internal sealed record CliResponse(
    int protocolVersion,
    Guid sessionID,
    Guid requestID,
    string status,
    string message,
    JsonElement data
);

internal sealed record Target(
    Guid sessionID,
    int domain,
    int runtimeID,
    Guid persistentID
);

internal sealed record Command(
    string action,
    object? arguments = null,
    params Target[] targets
);
