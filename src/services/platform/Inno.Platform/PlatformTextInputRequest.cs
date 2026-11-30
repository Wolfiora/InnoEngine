using System;
using Inno.Core.Identity;
using Inno.Core.Input;

namespace Inno.Platform;

/// <summary>
/// Identifies the single text-entry target selected by a product host after focus arbitration.
/// </summary>
public sealed record PlatformTextInputRequest
{
    /// <summary>
    /// Creates a request for a live platform window and a window-local logical caret rectangle.
    /// </summary>
    /// <param name="windowID">
    /// The application-owned window identity; zero is invalid.
    /// </param>
    /// <param name="owner">
    /// The live Core identity of the text control, independent of its window.
    /// </param>
    /// <param name="area">
    /// The caret rectangle already mapped into that window's logical coordinates.
    /// </param>
    public PlatformTextInputRequest(
        uint windowID,
        RuntimeIdentity owner,
        TextInputArea area
    ) {
        ArgumentOutOfRangeException.ThrowIfZero(windowID);
        ArgumentNullException.ThrowIfNull(area);
        if (!owner.domainID.isValid || owner.runtimeID <= 0)
        {
            throw new ArgumentException("Text entry requires a live owner identity.", nameof(owner));
        }
        this.owner = owner;
        this.windowID = windowID;
        this.area = area;
    }

    /// <summary>
    /// Gets the selected platform window identity.
    /// </summary>
    public uint windowID { get; }

    /// <summary>
    /// Gets the transient identity of the focused text control.
    /// </summary>
    public RuntimeIdentity owner { get; }

    /// <summary>
    /// Gets the window-local caret rectangle.
    /// </summary>
    public TextInputArea area { get; }
}
