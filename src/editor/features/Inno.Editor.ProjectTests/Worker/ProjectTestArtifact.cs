namespace Inno.Editor.ProjectTests;

internal sealed record ProjectTestArtifact(
    string key,
    string outputName,
    string contentHash,
    long length,
    byte[]? bytes
);
