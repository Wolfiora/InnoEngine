using System;

namespace Inno.Adapter.Presentation;

/// <summary>
/// Serializes publication of a single native viewport on its presentation thread.
/// </summary>
/// <remarks>
/// Each slot belongs to one Play session. The caller supplies acknowledged frames only.
/// The platform must install a replacement before retiring its previous attachment.
/// </remarks>
public sealed class PresentationViewportSlot
{
    private readonly Guid m_sessionID;
    private long m_frame = -1;

    /// <summary>
    /// Opens an empty slot for a session.
    /// </summary>
    /// <param name="sessionID">
    /// The nonempty identity assigned by the execution owner.
    /// </param>
    public PresentationViewportSlot(Guid sessionID)
    {
        if (sessionID == Guid.Empty)
        {
            throw new ArgumentException("An active session is required.", nameof(sessionID));
        }
        m_sessionID = sessionID;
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
    /// Synchronously commits the native attachment or throws before replacing the old one.
    /// </param>
    /// <returns>
    /// Whether this layout is current after the call.
    /// </returns>
    public bool Present(
        PresentationViewportAttachment candidate,
        long frame,
        Action<PresentationViewportAttachment> install
    ) {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(install);
        if (candidate.sessionID != m_sessionID || candidate.generation <= 0 || frame < 0)
        {
            return false;
        }
        if (current is not null && candidate.generation < current.generation
            || candidate.generation == current?.generation && frame < m_frame
        ) {
            return false;
        }
        if (candidate != current)
        {
            install(candidate);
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
