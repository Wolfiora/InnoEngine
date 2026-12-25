using System;
using System.Collections.Generic;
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
    AuthoringEdit[]? edits = null,
    AuthoringText? text = null,
    AuthoringTransition? transition = null,
    AuthoringActionInput? action = null,
    bool captureText = false,
    bool contribute = false,
    Guid createData = default,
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
    string? error
);

internal sealed record AuthoringDeployment(
    string directory,
    IReadOnlyDictionary<string, string> artifacts,
    ScriptExecutionModule[] modules
);

internal sealed record AuthoringActivation(
    byte[]? manifest,
    AuthoringFailure? failure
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
