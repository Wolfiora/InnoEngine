using System;

namespace Inno.Editor.Inspection;

/// <summary>
/// Prepares detached property values and submits proposals to the owning authoring feature.
/// </summary>
public interface IInspectionPropertyEditService
{
    /// <summary>
    /// Copies a borrowed root property into an invocation-local editable candidate.
    /// </summary>
    /// <param name="owner">
    /// The current owner that supplies the reference and serialization scope.
    /// </param>
    /// <param name="propertyName">
    /// Exact declared root property name.
    /// </param>
    /// <param name="value">
    /// Borrowed current value, which must not be mutated by presentation.
    /// </param>
    /// <returns>
    /// An editable value copy. Canonical scene and asset references remain borrowed read-only references.
    /// Callers must not retain the candidate beyond the current owner generation.
    /// </returns>
    object? CreateDraft(
        object owner,
        string propertyName,
        object? value
    );

    /// <summary>
    /// Submits a complete candidate value without accepting a callback that could mutate a live owner.
    /// </summary>
    /// <param name="owner">
    /// The domain object that owns the root serialized property.
    /// </param>
    /// <param name="propertyName">
    /// The exact root serialized member name.
    /// </param>
    /// <param name="value">
    /// Proposed root value; the owner validates and copies it before publication.
    /// </param>
    /// <param name="historyName">
    /// The user-facing name for the resulting history entry.
    /// </param>
    /// <param name="mergeKey">
    /// The current shared gesture key, or null for a discrete edit.
    /// </param>
    /// <param name="componentName">
    /// An optional public value component; null replaces the complete root value.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the value changed and the owning feature recorded the edit;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="owner"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name = "propertyName"/> or <paramref name="historyName"/> is empty.
    /// </exception>
    bool ChangeProperty(
        object owner,
        string propertyName,
        object? value,
        string historyName,
        string? mergeKey,
        string? componentName
    );
}
