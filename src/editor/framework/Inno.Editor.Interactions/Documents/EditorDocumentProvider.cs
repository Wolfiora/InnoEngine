using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Implements one reloadable asset-document kind without owning presentation or source identity.
/// </summary>
public abstract class EditorDocumentProvider
{
    /// <summary>
    /// Gets the globally stable provider identifier.
    /// </summary>
    public abstract string id { get; }

    /// <summary>
    /// Gets whether this provider can restore a document through reversible shared-history changes.
    /// </summary>
    /// <remarks>
    /// A supporting provider records every draft mutation before returning success or failure. Revert must
    /// not write source files or perform effects that cannot be compensated by the workspace history.
    /// </remarks>
    public abstract bool supportsRevert { get; }

    /// <summary>
    /// Returns whether this provider can open the supplied project asset path.
    /// </summary>
    /// <param name="assetPath">
    /// Normalized project asset path.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the path is supported.
    /// </returns>
    public abstract bool CanOpen(string assetPath);

    /// <summary>
    /// Initializes transient provider state for an opened or restored document.
    /// </summary>
    /// <param name="context">
    /// Stable document context owned by the host.
    /// </param>
    public virtual void Open(EditorDocumentContext context) => ArgumentNullException.ThrowIfNull(context);

    /// <summary>
    /// Saves all document changes to its asset source.
    /// </summary>
    /// <param name="context">
    /// Stable document context owned by the host.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the source is saved.
    /// </returns>
    public abstract bool Save(EditorDocumentContext context);

    /// <summary>
    /// Applies staged authoring changes and saves their asset source.
    /// </summary>
    /// <param name="context">
    /// Stable document context owned by the host.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when staged changes are applied.
    /// </returns>
    public virtual bool Apply(EditorDocumentContext context) => Save(context);

    /// <summary>
    /// Restores the latest source as a reversible draft edit; unsupported providers return false.
    /// </summary>
    /// <param name="context">
    /// Stable document context owned by the host.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the source is restored.
    /// </returns>
    public abstract bool Revert(EditorDocumentContext context);

    /// <summary>
    /// Releases transient provider state after a document closes.
    /// </summary>
    /// <param name="context">
    /// Stable document context owned by the host.
    /// </param>
    public virtual void Close(EditorDocumentContext context) => ArgumentNullException.ThrowIfNull(context);
}
