using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Identity;

namespace Inno.Editor.Interactions;

/// <summary>
/// Captures ordered selection identities without retaining any domain object or extension instance.
/// </summary>
public sealed class EditorSelectionSnapshot
{
    private readonly EditorTargetReference[] m_targets;

    internal EditorSelectionSnapshot(
        IEnumerable<EditorTargetReference> targets,
        RuntimeIdentity? anchor,
        ulong version
    ) {
        m_targets = targets.ToArray();
        this.identities = Array.AsReadOnly(
            m_targets.Where(value => value.runtimeIdentity is not null).Select(value => value.runtimeIdentity!.Value).ToArray()
        );
        this.anchor = anchor;
        this.version = version;
        this.references = Array.AsReadOnly(
            m_targets
                .Where(static target => target.runtimeIdentity is not null)
                .Select(static target => new EditorObjectReference(target.runtimeIdentity!.Value, target.persistentID))
                .ToArray()
        );
        this.primaryReference = m_targets.LastOrDefault() is { runtimeIdentity: RuntimeIdentity runtime } primary
                                ? new EditorObjectReference(runtime, primary.persistentID)
                                : null;
    }

    /// <summary>
    /// Gets registered selection identities in order, excluding targets without an object identity.
    /// </summary>
    public IReadOnlyList<RuntimeIdentity> identities { get; }

    /// <summary>
    /// Gets neutral references suitable for explicit action requests, in captured selection order.
    /// </summary>
    public IReadOnlyList<EditorObjectReference> references { get; }

    /// <summary>
    /// Gets the selection revision captured with these identities.
    /// </summary>
    public ulong version { get; }

    /// <summary>
    /// Gets the actual primary reference, or null when the primary selection has no object identity.
    /// </summary>
    public EditorObjectReference? primaryReference { get; }

    /// <summary>
    /// Gets the range anchor identity, or null when there is no registered anchor.
    /// </summary>
    public RuntimeIdentity? anchor { get; }

    /// <summary>
    /// Gets the primary identity, or null when the primary selection has no object identity.
    /// </summary>
    public RuntimeIdentity? primary => primaryReference?.runtimeIdentity;

    /// <summary>
    /// Resolves this immutable selection in its original domains, including same-identity recovery after a generation change.
    /// </summary>
    /// <typeparam name="TTarget">
    /// The target type accepted by the current presenter.
    /// </typeparam>
    /// <param name="context">
    /// The active workspace supplying the original identity domains.
    /// </param>
    /// <param name="destination">
    /// A temporary caller-owned collection to clear and fill.
    /// </param>
    /// <returns>
    /// The number of currently available compatible targets; missing members remain represented by this snapshot.
    /// </returns>
    public int CopyTargets<TTarget>(
        EditorContext context,
        ICollection<TTarget> destination
    ) where TTarget : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(destination);
        EditorInteractions interactions = context.RequireInteractions();
        destination.Clear();
        foreach (EditorTargetReference reference in m_targets)
        {
            if (reference.Rebind(interactions).Resolve(interactions) is TTarget target)
            {
                destination.Add(target);
            }
        }
        return destination.Count;
    }
}
