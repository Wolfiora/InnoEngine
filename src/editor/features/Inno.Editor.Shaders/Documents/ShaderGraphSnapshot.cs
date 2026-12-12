using System;
using Inno.Core.Collections;

namespace Inno.Editor.Shaders;

/// <summary>
/// Captures one Shader graph revision without borrowing its mutable graph owner.
/// </summary>
/// <remarks>
/// The caller owns the detached document and may edit it to prepare an action candidate. Changing this snapshot
/// does not change History or the source. Its token identifies exactly the revision from which it was captured.
/// </remarks>
public sealed class ShaderGraphSnapshot
{
    internal ShaderGraphSnapshot(
        GraphDocument document,
        ulong revision,
        Guid token,
        bool isDirty,
        bool isAvailable
    ) {
        this.document = document;
        this.revision = revision;
        this.token = token;
        this.isDirty = isDirty;
        this.isAvailable = isAvailable;
    }

    /// <summary>
    /// Gets the caller-owned detached graph candidate.
    /// </summary>
    public GraphDocument document { get; }

    /// <summary>
    /// Gets the document's monotonic revision for invalidating presentation caches.
    /// </summary>
    public ulong revision { get; }

    /// <summary>
    /// Gets the opaque expected revision required by a subsequent editing action.
    /// </summary>
    public Guid token { get; }

    /// <summary>
    /// Gets whether the captured graph had unsaved changes.
    /// </summary>
    public bool isDirty { get; }

    /// <summary>
    /// Gets whether the source was available when this snapshot was captured.
    /// </summary>
    public bool isAvailable { get; }
}
