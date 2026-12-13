using System;
using Inno.Editor.PlayMode;

namespace Inno.Editor.ProjectTests;

internal sealed record ProjectTestOperation(
    string? assetPath = null,
    Guid? assetID = null,
    string? artifactOutput = null,
    bool includeBytes = false,
    int frames = 0,
    byte[]? setup = null,
    EditorRuntimeInput? input = null,
    EditorTestCommand[]? actions = null,
    EditorTestCommand? query = null
);
