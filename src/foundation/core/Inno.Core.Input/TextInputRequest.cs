using System;
using Inno.Core.Identity;

namespace Inno.Core.Input;

/// <summary>
/// Copies one live text-control identity and its caret across input and platform ownership boundaries.
/// Replacing the owner cancels composition even when the destination window is unchanged.
/// </summary>
public sealed record TextInputRequest
{
    /// <summary>
    /// Creates a request belonging to one live Core identity.
    /// </summary>
    /// <param name="owner">
    /// The transient domain-qualified control identity. It must not be persisted.
    /// </param>
    /// <param name="area">
    /// The control's logical caret rectangle.
    /// </param>
    public TextInputRequest(
        RuntimeIdentity owner,
        TextInputArea area
    ) {
        if (!owner.domainID.isValid || owner.runtimeID <= 0)
        {
            throw new ArgumentException("Text entry requires a live owner identity.", nameof(owner));
        }
        ArgumentNullException.ThrowIfNull(area);
        this.owner = owner;
        this.area = area;
    }

    /// <summary>
    /// Gets the transient control identity, independent of window and caret movement.
    /// </summary>
    public RuntimeIdentity owner { get; }

    /// <summary>
    /// Gets the copied caret rectangle.
    /// </summary>
    public TextInputArea area { get; }
}
