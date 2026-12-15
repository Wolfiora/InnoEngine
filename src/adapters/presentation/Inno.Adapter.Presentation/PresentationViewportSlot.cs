using System;

namespace Inno.Adapter.Presentation;

/// <summary>
/// Serializes publication of a single native viewport on its presentation thread.
/// </summary>
/// <remarks>
/// Each slot belongs to one logical output. The caller supplies acknowledged frames only.
/// The platform must install a replacement before retiring its previous attachment.
/// </remarks>
public sealed class PresentationViewportSlot
{
    private readonly PresentationOutputAddress m_output;
    private long m_frame = -1;

    /// <summary>
    /// Opens an empty slot for a logical output.
    /// </summary>
    /// <param name="output">
    /// The execution session and stable viewport identities.
    /// </param>
    public PresentationViewportSlot(PresentationOutputAddress output)
    {
        if (output.sessionID == Guid.Empty || string.IsNullOrWhiteSpace(output.viewportID))
        {
            throw new ArgumentException("An active session and viewport are required.", nameof(output));
        }
        m_output = output;
    }

    /// <summary>
    /// Gets the last successfully installed layout, including hidden layouts.
    /// </summary>
    public PresentationViewportAttachment? current { get; private set; }

    /// <summary>
    /// Applies a ready generation or layout change, coalescing duplicates and rejecting stale frames.
    /// </summary>
    /// <param name="candidate">
    /// The logical viewport for the acknowledged frame.
    /// </param>
    /// <param name="frame">
    /// The nonnegative frame number within that generation.
    /// </param>
    /// <param name="install">
    /// Attempts to install the attachment. Returns false while the replacement is not ready.
    /// </param>
    /// <param name="requireInstall">
    /// Installs again if the presentation host was replaced without changing the logical layout.
    /// </param>
    /// <returns>
    /// Whether this layout is current after the call.
    /// </returns>
    public bool Present(
        PresentationViewportAttachment candidate,
        long frame,
        Func<PresentationViewportAttachment, bool> install,
        bool requireInstall = false
    ) {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(install);
        if (candidate.output != m_output || candidate.workerGeneration <= 0 || frame < 0)
        {
            return false;
        }
        if (current is not null && candidate.workerGeneration < current.workerGeneration
            || candidate.workerGeneration == current?.workerGeneration && frame < m_frame
        ) {
            return false;
        }
        if (candidate != current || requireInstall)
        {
            if (!install(candidate))
            {
                return false;
            }
            current = candidate;
        }
        m_frame = frame;
        return true;
    }

    /// <summary>
    /// Tracks a detached surface without admitting older frames when the viewport reopens.
    /// </summary>
    public void Hide()
    {
        if (current is { visible: true })
        {
            current = current with { visible = false, focused = false };
        }
    }
}
