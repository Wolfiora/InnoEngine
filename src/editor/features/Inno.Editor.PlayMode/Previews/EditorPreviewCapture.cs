using Inno.Core.Serialization;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Requests a PNG copy of an owned preview's rendered output.
/// </summary>
/// <remarks>
/// The capture finishes on a later Editor frame: it renders an unrendered preview at the project's Game presentation
/// size, waits until no shader or texture the output depends on is still compiling, and completes with the written
/// file's <c>path</c>, <c>mimeType</c>, <c>width</c> and <c>height</c>. It fails with the awaited step after
/// sixty seconds and is canceled when the preview retires.
/// </remarks>
public sealed class EditorPreviewCapture : ISerializable
{
    /// <summary>
    /// Gets or sets the absolute destination path, which must end in <c>.png</c>; an existing file is replaced.
    /// </summary>
    [SerializableProperty]
    public string path { get; set; } = string.Empty;
}
