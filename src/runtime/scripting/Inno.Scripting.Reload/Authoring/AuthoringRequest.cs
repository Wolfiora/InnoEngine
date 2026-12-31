using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Inno.Assets.Pipeline;
using Inno.Scripting.Api;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

internal sealed record AuthoringRequest(
    AuthoringDeployment? deployment = null,
    string? id = null,
    AuthoringQuery? query = null,
    AuthoringSource? source = null,
    bool retire = false,
    AuthoringElement? element = null,
    AuthoringText? text = null,
    AuthoringTransition? transition = null,
    AuthoringActionInput? action = null,
    bool captureText = false,
    bool contribute = false,
    Guid createData = default,
    string? createTemplate = null,
    AssetEditorRequest? editor = null,
    AuthoringFrame? frame = null
);

internal readonly record struct AuthoringFrame(
    float deltaTime,
    float totalTime,
    bool isFocused,
    byte[]? reply = null
);

internal sealed record AuthoringResponse(
    byte[]? payload,
    string? error,
    AuthoringInput? input = null,
    AuthoringFailure? failure = null
) {
    // Successful operations can return the entire asset. Reserve a non-JSON prefix for raw bytes.
    private const byte SUCCESS = 0;

    internal byte[] Encode()
    {
        if (payload is null) return JsonSerializer.SerializeToUtf8Bytes(this);
        if (payload.Length >= ScriptExecutionChannel.MESSAGE_LIMIT)
        {
            throw new InvalidDataException("The authoring result exceeds the 64 MiB transfer limit.");
        }
        var result = new byte[1 + payload.Length];
        result[0] = SUCCESS;
        payload.CopyTo(result, 1);
        return result;
    }

    internal static AuthoringResponse Decode(byte[] bytes)
        => bytes is [SUCCESS, ..]
           ? new AuthoringResponse(bytes[1..], null)
           : JsonSerializer.Deserialize<AuthoringResponse>(bytes) ?? throw new InvalidDataException("Missing authoring response.");
}

internal sealed record AuthoringInput(
    Guid id,
    string path
);

internal sealed record AuthoringDeployment(
    string directory,
    IReadOnlyDictionary<string, string> artifacts,
    ScriptExecutionModule[] modules
);

internal sealed record AuthoringFailure(
    string? moduleName,
    string assemblyName,
    long catalogVersion,
    int moduleGeneration,
    Guid typeID,
    IReadOnlyList<Guid> affectedTypes,
    string message
);
