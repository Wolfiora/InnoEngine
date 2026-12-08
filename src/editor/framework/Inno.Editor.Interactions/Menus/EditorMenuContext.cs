using System;
using System.Collections.Generic;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Provides contextual state while constructing an editor menu.
/// </summary>
public sealed class EditorMenuContext
{
    private readonly EditorInteractions m_interactions;

    /// <summary>
    /// Creates a contextual menu request.
    /// </summary>
    /// <param name="editor">
    /// The shared passive editor context.
    /// </param>
    /// <param name="interactions">
    /// The active interaction entry point.
    /// </param>
    /// <param name="area">
    /// The exact menu area being requested.
    /// </param>
    /// <param name="target">
    /// The optional object the menu operates on.
    /// </param>
    /// <param name="targets">
    /// Explicit borrowed targets captured by the presenting surface, or null for the primary target alone.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="editor"/> or <paramref name="interactions"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="area"/> is empty.
    /// </exception>
    internal EditorMenuContext(
        EditorContext editor,
        EditorInteractions interactions,
        string area,
        object? target = null,
        IReadOnlyList<object>? targets = null
    ) {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(interactions);
        this.editor = editor;
        m_interactions = interactions;
        ArgumentException.ThrowIfNullOrWhiteSpace(area);
        this.area = area;
        this.target = target;
        this.targets = targets ?? Array.AsReadOnly<object>(target is null ? [] : [target]);
    }

    /// <summary>
    /// Gets the shared passive editor context.
    /// </summary>
    public EditorContext editor { get; }

    /// <summary>
    /// Gets the active interaction entry point.
    /// </summary>
    [ScriptingApiIgnore]
    public IEditorInteractionHost interactions => m_interactions;

    /// <summary>
    /// Gets the requested menu area.
    /// </summary>
    public string area { get; }

    /// <summary>
    /// Gets the contextual menu target.
    /// </summary>
    public object? target { get; }

    /// <summary>
    /// Gets explicit borrowed targets for this synchronous menu query.
    /// </summary>
    public IReadOnlyList<object> targets { get; }

    internal EditorActionContext CreateActionContext(object? argument = null)
        => new(editor, m_interactions, area, target, argument, targets);
}
