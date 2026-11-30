using System;

namespace Inno.Editor.Rendering;

/// <summary>
/// Identifies a renderer-owned editor viewport image without requiring a presentation surface.
/// </summary>
public readonly record struct EditorViewportOutput
{
    /// <summary>
    /// Creates an editor viewport output snapshot.
    /// </summary>
    /// <param name="viewportID">
    /// Stable viewport identity.
    /// </param>
    /// <param name="generation">
    /// Renderer-owned texture generation, or zero while warming up.
    /// </param>
    /// <param name="pixelWidth">
    /// Current target width.
    /// </param>
    /// <param name="pixelHeight">
    /// Current target height.
    /// </param>
    public EditorViewportOutput(
        string viewportID,
        ulong generation,
        int pixelWidth,
        int pixelHeight
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportID);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelHeight);
        this.viewportID = viewportID;
        this.generation = generation;
        this.pixelWidth = pixelWidth;
        this.pixelHeight = pixelHeight;
    }

    /// <summary>
    /// Gets the stable viewport identity.
    /// </summary>
    public string viewportID { get; }

    /// <summary>
    /// Gets the generation of the resident viewport texture.
    /// </summary>
    public ulong generation { get; }

    /// <summary>
    /// Gets the current target width.
    /// </summary>
    public int pixelWidth { get; }

    /// <summary>
    /// Gets the current target height.
    /// </summary>
    public int pixelHeight { get; }

    /// <summary>
    /// Gets whether a completed target is resident.
    /// </summary>
    public bool isReady => generation != 0;
}
