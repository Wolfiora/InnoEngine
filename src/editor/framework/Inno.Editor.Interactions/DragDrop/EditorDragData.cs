using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Identity;

namespace Inno.Editor.Interactions;

/// <summary>
/// Contains the transient identity and preview label for one editor drag operation.
/// </summary>
public sealed class EditorDragData
{
    /// <summary>
    /// Creates drag data for a registered identity object.
    /// </summary>
    /// <param name="source">
    /// The registered source object resolved again for each drop query and delivery.
    /// </param>
    /// <param name="label">
    /// The human-readable label used by drag previews.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="source"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <paramref name="source"/> is not registered in a live identity domain.
    /// </exception>
    public EditorDragData(
        IdentityObject source,
        string label
    ) : this(source, label, []) {}

    /// <summary>
    /// Creates drag data with the complete identity selection captured at pointer press.
    /// </summary>
    /// <param name="source">
    /// The primary registered source object.
    /// </param>
    /// <param name="label">
    /// The human-readable drag preview label.
    /// </param>
    /// <param name="targets">
    /// Additional drag context as generation-safe target references.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The source or target collection is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The primary source is not registered.
    /// </exception>
    public EditorDragData(
        IdentityObject source,
        string label,
        IReadOnlyList<EditorObjectReference> targets
    ) {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(targets);
        this.sourceIdentity = source.identity.runtimeIdentity
                              ?? throw new InvalidOperationException(
                                  "An editor drag source must be registered in a live identity domain."
                              );
        this.label = label ?? string.Empty;
        this.targets = Array.AsReadOnly(targets.ToArray());
    }

    /// <summary>
    /// Gets the domain-qualified transient identity written to the native drag protocol.
    /// </summary>
    public RuntimeIdentity sourceIdentity { get; }

    /// <summary>
    /// Gets the drag preview label.
    /// </summary>
    public string label { get; }

    /// <summary>
    /// Gets the captured drag selection, or an empty collection for a source-only drag.
    /// </summary>
    public IReadOnlyList<EditorObjectReference> targets { get; }
}
