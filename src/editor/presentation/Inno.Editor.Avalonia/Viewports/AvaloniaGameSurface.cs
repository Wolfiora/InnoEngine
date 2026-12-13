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
    /// Removes the attachment before closing or moving its containing window.
    /// </summary>
    public abstract void Detach();

    /// <summary>
    /// Releases the presentation endpoint after its final detach.
    /// </summary>
    public abstract void Dispose();
}
