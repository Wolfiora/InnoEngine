namespace Inno.Editor.Scene;

/// <summary>
/// Describes a command at a specific scene and worker revision.
/// </summary>
/// <param name="id">
/// Stable command identifier.
/// </param>
/// <param name="title">
/// Label for the Inspector.
/// </param>
/// <param name="generation">
/// Published authoring generation.
/// </param>
/// <param name="revision">
/// Observed target revision.
/// </param>
public sealed record AuthoringCommandSnapshot(
    string id,
    string title,
    long generation,
    long revision
);
