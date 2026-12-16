using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Inno.Adapter.Presentation;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Adapts one platform worker output to an Avalonia window on its dispatcher.
/// </summary>
public abstract class AvaloniaWorkerOutput : IDisposable
{
    /// <summary>
    /// Indicates whether this transport draws through the host compositor.
    /// </summary>
    public virtual bool usesComposition => false;

    /// <summary>
    /// Gets the last completed composition transfer, or null before installation or for a native window.
    /// </summary>
    public virtual PresentationFrame? presentedFrame => null;

    /// <summary>
    /// Gets the reason presentation is unavailable, if the transport detected a failure.
    /// </summary>
    public virtual string? unavailableReason => null;

    /// <summary>
    /// Updates the native child or remote layer after the worker has completed its first frame.
    /// </summary>
    /// <param name="window">
    /// The borrowed Avalonia host for this layout.
    /// </param>
    /// <param name="attachment">
    /// The ready worker and its window-relative layout.
    /// </param>
    /// <param name="composition">
    /// The host composition target when the transport draws through the compositor.
    /// </param>
    /// <returns>
    /// Whether the attachment is ready and installed.
    /// </returns>
    public abstract bool TryPresent(
        Window window,
        PresentationViewportAttachment attachment,
        AvaloniaViewportComposition? composition
    );

    /// <summary>
    /// Transfers available frames to an installed host without reinstalling its layout.
    /// </summary>
    /// <returns>
    /// Whether the installed output is still ready to present.
    /// </returns>
    public virtual bool Refresh() => true;

    /// <summary>
    /// Hides a live attachment, preserving paused output for a subsequent move or reveal.
    /// </summary>
    public virtual void Hide() => Detach();

    /// <summary>
    /// Removes the attachment before closing its containing window.
    /// </summary>
    public abstract void Detach();

    /// <summary>
    /// Detaches the viewport and waits for submitted composition transfers to retire.
    /// </summary>
    /// <returns>
    /// A task that completes when the transport no longer uses its composition targets.
    /// </returns>
    public virtual Task RetireAsync()
    {
        Detach();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Releases the presentation endpoint after its final detach.
    /// </summary>
    public abstract void Dispose();
}
