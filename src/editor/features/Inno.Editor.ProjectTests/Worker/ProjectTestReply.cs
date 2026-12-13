using System;

namespace Inno.Editor.ProjectTests;

internal sealed record ProjectTestReply(
    Guid generation,
    string? failure = null,
    ProjectTestAsset? asset = null,
    ProjectTestArtifact? artifact = null,
    byte[]? scene = null,
    ulong outputGeneration = 0,
    string? json = null
);
