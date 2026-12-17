using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Mathematics;

namespace Inno.UI.Runtime;

/// <summary>
/// Adapts one <see cref="UIRenderSurface"/> frame stream into versioned submissions for an <see cref="IUICompositionAdmission"/>.
/// </summary>
/// <remarks>
/// Each adapter instance owns one stable view binding and monotonic version counter. On disposal it
/// closes its surface (when owned) and emits a single terminal <see cref="UICompositionRetirement"/>
/// releasing all remaining meshes and textures. Failed submissions do not advance the published version.
/// </remarks>
public sealed class UICompositionAdapter : IDisposable
{
    private readonly UIRenderSurface m_surface;
    private readonly IUICompositionAdmission m_admission;
    private readonly bool m_ownsSurface;
    private readonly HashSet<UIMeshHandle> m_ownedMeshes = [];
    private readonly HashSet<UITextureHandle> m_ownedTextures = [];

    private ulong m_version;
    private bool m_disposed;

    /// <summary>
    /// Creates one composition adapter binding a UI render surface to a render-graph composition admission.
    /// </summary>
    /// <param name="viewID">
    /// The stable view or output identifier targeted by this adapter.
    /// </param>
    /// <param name="surface">
    /// The UI render surface producing neutral frames.
    /// </param>
    /// <param name="admission">
    /// The render-side composition admission consumer.
    /// </param>
    /// <param name="ownsSurface">
    /// <see langword="true"/> to close <paramref name="surface"/> during <see cref="Dispose"/>; otherwise, <see langword="false"/>.
    /// </param>
    public UICompositionAdapter(
        string viewID,
        UIRenderSurface surface,
        IUICompositionAdmission admission,
        bool ownsSurface = true
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewID);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(admission);

        this.viewID = viewID.Trim();
        m_surface = surface;
        m_admission = admission;
        m_ownsSurface = ownsSurface;
    }

    /// <summary>
    /// Gets the stable view or output identifier bound to this adapter.
    /// </summary>
    public string viewID { get; }

    /// <summary>
    /// Gets the last successfully published per-view version, or zero before the first submission.
    /// </summary>
    public ulong version => m_version;

    /// <summary>
    /// Captures the next frame from the bound surface and submits it to the composition admission.
    /// </summary>
    /// <param name="input">
    /// The routed viewport-local input snapshot for this frame.
    /// </param>
    /// <param name="viewport">
    /// Optional explicit destination viewport rectangle (for example, a letterboxed or multi-view region).
    /// When <see langword="null"/>, defaults to <c>(0, 0, surface.width, surface.height)</c>.
    /// </param>
    /// <param name="color">
    /// Optional RGBA color and alpha multiplier. When <see langword="null"/>, defaults to <see cref="Color.WHITE"/>.
    /// </param>
    /// <returns>
    /// The published submission admitted by the consumer.
    /// </returns>
    public UICompositionSubmission CaptureAndSubmit(
        UIInputSnapshot input,
        Rect? viewport = null,
        Color? color = null
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        UIRenderFrame frame = m_surface.Capture(input);
        return SubmitFrame(frame, viewport, color);
    }

    /// <summary>
    /// Submits one already captured <see cref="UIRenderFrame"/> to the composition admission.
    /// </summary>
    /// <param name="frame">
    /// The backend-neutral UI frame delta.
    /// </param>
    /// <param name="viewport">
    /// Optional explicit destination viewport rectangle. Defaults to <c>(0, 0, surface.width, surface.height)</c>.
    /// </param>
    /// <param name="color">
    /// Optional RGBA color and alpha multiplier. Defaults to <see cref="Color.WHITE"/>.
    /// </param>
    /// <returns>
    /// The published submission admitted by the consumer.
    /// </returns>
    public UICompositionSubmission SubmitFrame(
        UIRenderFrame frame,
        Rect? viewport = null,
        Color? color = null
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(frame);

        Rect resolvedViewport = viewport ?? new Rect(0f, 0f, m_surface.width, m_surface.height);
        Color resolvedColor = color ?? Color.WHITE;
        ulong nextVersion = checked(m_version + 1UL);
        var submission = new UICompositionSubmission(
            viewID,
            nextVersion,
            resolvedViewport,
            m_surface.density,
            resolvedColor,
            frame
        );

        m_admission.Submit(submission);

        m_version = nextVersion;
        foreach (UIMeshUpdate mesh in frame.meshUpdates)
        {
            m_ownedMeshes.Add(mesh.mesh);
        }
        foreach (UITextureUpdate texture in frame.textureUpdates)
        {
            m_ownedTextures.Add(texture.texture);
        }
        m_ownedMeshes.ExceptWith(frame.releasedMeshes);
        m_ownedTextures.ExceptWith(frame.releasedTextures);
        return submission;
    }

    /// <summary>
    /// Retires this view binding and releases all remaining owned UI meshes and textures.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }

        m_disposed = true;
        UIRenderFrame surfaceRetirement = m_ownsSurface ? m_surface.Close() : UIRenderFrame.empty;
        HashSet<UIMeshHandle> meshesToRetire = [.. m_ownedMeshes, .. surfaceRetirement.releasedMeshes];
        HashSet<UITextureHandle> texturesToRetire = [.. m_ownedTextures, .. surfaceRetirement.releasedTextures];
        m_ownedMeshes.Clear();
        m_ownedTextures.Clear();

        ulong terminalVersion = checked(m_version + 1UL);
        UIRenderFrame retirementFrame = UIRenderFrame.CreateRetirement(
            meshesToRetire.ToArray(),
            texturesToRetire.ToArray()
        );
        m_version = terminalVersion;
        m_admission.Retire(new UICompositionRetirement(viewID, terminalVersion, retirementFrame));
    }
}
