using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Inno.Rendering;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Rendering;

/// <summary>
/// Bridges editor extensions to a host-owned render request sink and opaque texture presenter.
/// </summary>
public interface IEditorRenderingHost
{
    /// <summary>
    /// Gets the active generation's model-independent world-content collector.
    /// </summary>
    IViewContentCollector viewContent { get; }

    /// <summary>
    /// Gets the current output frame index shared by Editor views.
    /// </summary>
    ulong currentFrameIndex { get; }

    /// <summary>
    /// Gets the last published frame statistics, or null when the host has no recorded frame.
    /// </summary>
    RenderFrameStatistics? frameStatistics { get; }

    /// <summary>
    /// Gets the default pipeline type identifier, or null when no pipeline is selected.
    /// </summary>
    string? defaultPipelineTypeID { get; }

    /// <summary>
    /// Gets the dependency outcome of this viewport's most recent recorded frame.
    /// </summary>
    /// <param name="output">
    /// Current output snapshot returned by <see cref="Submit"/>, including a warming viewport.
    /// </param>
    /// <param name="frameIndex">
    /// Receives the recorded frame identity when an outcome is available.
    /// </param>
    /// <returns>
    /// The recorded outcome, or <see langword="null"/> before the first frame or for a stale output.
    /// </returns>
    RenderTargetArtifactStatus? GetCaptureReadiness(
        EditorViewportOutput output,
        out ulong frameIndex
    );

    /// <summary>
    /// Submits or updates one composed offscreen editor viewport.
    /// </summary>
    /// <param name="composition">
    /// Complete ordered model composition for the current frame.
    /// </param>
    /// <returns>
    /// The current presentation output, which can be warming up for one frame.
    /// </returns>
    EditorViewportOutput Submit(EditorViewportComposition composition);

    /// <summary>
    /// Borrows a generation-checked preview handle for an output submitted by this host.
    /// </summary>
    /// <param name="output">
    /// The current output returned by Submit; stale, warming or foreign outputs are rejected.
    /// </param>
    /// <param name="handle">
    /// Handle drawable through IEditorPreviewService until resize, retirement or device replacement.
    /// </param>
    /// <returns>
    /// True when the output still identifies this host's current resident texture.
    /// </returns>
    bool TryGetPreview(
        EditorViewportOutput output,
        out EditorPreviewHandle handle
    );

    /// <summary>
    /// Starts copying a ready viewport output back to the CPU; a later GPU frame completes it.
    /// </summary>
    /// <param name="output">
    /// The current ready output returned by Submit.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation for the caller's wait.
    /// </param>
    /// <returns>
    /// The immutable mip-zero pixels and the identity of the copied render frame.
    /// </returns>
    /// <exception cref="System.InvalidOperationException">
    /// The output is stale, released or has no completed texture.
    /// </exception>
    /// <exception cref="System.NotSupportedException">
    /// The active backend cannot read textures back.
    /// </exception>
    ValueTask<EditorViewportReadback> ReadAsync(
        EditorViewportOutput output,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Draws a ready viewport output inside the current presentation surface.
    /// </summary>
    /// <param name="output">
    /// Output returned by <see cref="Submit"/>.
    /// </param>
    /// <param name="logicalSize">
    /// Destination size in logical UI pixels.
    /// </param>
    void Draw(
        EditorViewportOutput output,
        Vector2 logicalSize
    );

    /// <summary>
    /// Releases one viewport and queues its GPU target for frame-safe destruction.
    /// </summary>
    /// <param name="viewportID">
    /// Stable viewport identity.
    /// </param>
    void Release(string viewportID);

    /// <summary>
    /// Releases every viewport owned by this editor host service.
    /// </summary>
    void ReleaseAll();
}
