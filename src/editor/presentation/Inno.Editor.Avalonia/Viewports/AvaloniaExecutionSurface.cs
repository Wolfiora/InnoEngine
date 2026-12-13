using System;
using Inno.Adapter.Platform;
using Inno.Platform;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Provides the worker's primary surface to the platform renderer without creating an input endpoint.
/// </summary>
/// <remarks>
/// The worker owns the native surface until renderer shutdown completes. Input belongs to the
/// containing Avalonia window and arrives through the focused viewport's execution channel.
/// </remarks>
public abstract class AvaloniaExecutionSurface : IPlatformWindow, INativeWindowSurface
{
    /// <inheritdoc/>
    public abstract PlatformNativeHandles nativeHandles { get; }

    /// <inheritdoc/>
    public int width => pixelWidth;

    /// <inheritdoc/>
    public int height => pixelHeight;

    /// <inheritdoc/>
    public int pixelWidth { get; private set; }

    /// <inheritdoc/>
    public int pixelHeight { get; private set; }

    /// <inheritdoc/>
    public bool supportsTextInput => false;

    /// <inheritdoc/>
    public bool isFocused => false;

    /// <inheritdoc/>
    public bool isClosed { get; private set; }

    /// <inheritdoc/>
    public string title => "Game";

    /// <inheritdoc/>
    public uint windowID => 1;

    /// <inheritdoc/>
    public void RequestClose() => isClosed = true;

    /// <inheritdoc/>
    public abstract void Dispose();

    /// <summary>
    /// Commits the latest requested size before starting a device frame.
    /// </summary>
    /// <param name="width">
    /// The positive physical width.
    /// </param>
    /// <param name="height">
    /// The positive physical height.
    /// </param>
    public void Prepare(
        int width,
        int height
    ) {
        ObjectDisposedException.ThrowIf(isClosed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (width == pixelWidth && height == pixelHeight)
        {
            return;
        }
        Resize(width, height);
        pixelWidth = width;
        pixelHeight = height;
    }

    /// <summary>
    /// Updates the live drawable before a renderer reset.
    /// </summary>
    /// <param name="width">
    /// The latest physical width.
    /// </param>
    /// <param name="height">
    /// The latest physical height.
    /// </param>
    protected abstract void Resize(
        int width,
        int height
    );
}
