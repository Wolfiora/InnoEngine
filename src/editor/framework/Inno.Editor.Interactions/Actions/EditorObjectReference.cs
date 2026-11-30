using System;
using Inno.Core.Identity;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes a live editor object without retaining its instance or extension generation.
/// </summary>
/// <remarks>
/// The runtime address is scoped to its owning editor session. The persistent identity supports
/// explicit identity recovery after Undo or reload; it never authorizes automatic name-based rebinding.
/// A transport must validate its session before resolving this value.
/// </remarks>
public readonly record struct EditorObjectReference
{
    /// <summary>
    /// Creates a neutral reference to an object in an existing identity domain.
    /// </summary>
    /// <param name="runtimeIdentity">
    /// The live domain-qualified address.
    /// </param>
    /// <param name="persistentID">
    /// The object's persistent identity within its document or asset owner.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Either identity is invalid.
    /// </exception>
    public EditorObjectReference(
        RuntimeIdentity runtimeIdentity,
        Guid persistentID
    ) {
        if (!runtimeIdentity.domainID.isValid || runtimeIdentity.runtimeID <= 0 || persistentID == Guid.Empty)
        {
            throw new ArgumentException("An editor reference requires both live and persistent identities.");
        }
        this.runtimeIdentity = runtimeIdentity;
        this.persistentID = persistentID;
    }

    /// <summary>
    /// Gets the transient domain-qualified address; it must not be saved as persistent content.
    /// </summary>
    public RuntimeIdentity runtimeIdentity { get; }

    /// <summary>
    /// Gets the persistent identity to compare with the resolved object.
    /// </summary>
    public Guid persistentID { get; }

    /// <summary>
    /// Captures an object's identities on its owner thread without retaining the object.
    /// </summary>
    /// <param name="target">
    /// The borrowed live object.
    /// </param>
    /// <returns>
    /// An immutable reference that remains readable after the object retires.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The target no longer belongs to a live identity domain.
    /// </exception>
    public static EditorObjectReference Capture(IdentityObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        RuntimeIdentity runtime = target.identity.runtimeIdentity
                                  ?? throw new InvalidOperationException("The editor target is no longer live.");
        return new EditorObjectReference(runtime, target.identity.persistentID);
    }
}
