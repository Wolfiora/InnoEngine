using System;
using Avalonia.Controls;
using Inno.Adapter.Presentation;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Owns one desktop attachment below the presentation boundary, on the Avalonia dispatcher.
/// </summary>
public abstract class AvaloniaGameSurface : IDisposable
{
    /// <summary>
    /// Updates the native child or remote layer after the worker has completed its first frame.
    /// </summary>
    /// <param name="window">
    /// The borrowed Avalonia host for this layout.
    /// </param>
    /// <param name="attachment">
    /// The ready worker and its window-relative layout.
    /// </param>
    public abstract void Present(
        Window window,
        PresentationViewportAttachment attachment
    );

    /// <summary>
    /// Polls completed shared GPU frames while the logical layout stays fixed.
    /// </summary>
    public virtual void Refresh() {}

    /// <summary>
    /// Hides a live attachment, preserving paused output for a subsequent move or reveal.
    /// </summary>
    public virtual void Hide() => Detach();

    /// <summary>
    /// Removes the attachment before closing its containing window.
    /// </summary>
    public abstract void Detach();

    /// <summary>
    /// Releases the presentation endpoint after its final detach.
    /// </summary>
    public abstract void Dispose();
}
