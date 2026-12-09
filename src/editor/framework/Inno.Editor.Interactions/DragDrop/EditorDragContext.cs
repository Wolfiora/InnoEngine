using System;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Provides contextual state while beginning an editor drag.
/// </summary>
public sealed class EditorDragContext
{
    /// <summary>
    /// Creates a managed editor drag request.
    /// </summary>
    /// <param name="editor">
    /// The shared passive editor context.
    /// </param>
    /// <param name="interactions">
    /// The active interaction entry point.
    /// </param>
    /// <param name="area">
    /// The interaction area that produced the source.
    /// </param>
    /// <param name="data">
    /// The transient source identity and preview label.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="editor"/>, <paramref name="interactions"/>, or <paramref name="data"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="area"/> is empty.
    /// </exception>
    internal EditorDragContext(
        EditorContext editor,
        EditorInteractions interactions,
        string area,
        EditorDragData data
    ) {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(data);
        this.editor = editor;
        this.interactions = interactions;
        ArgumentException.ThrowIfNullOrWhiteSpace(area);
        this.area = area;
        this.data = data;
    }

    /// <summary>
    /// Gets the shared passive editor context.
    /// </summary>
    public EditorContext editor { get; }

    /// <summary>
    /// Gets the active interaction entry point.
    /// </summary>
    [ScriptingApiIgnore]
    public IEditorInteractionHost interactions { get; }

    /// <summary>
    /// Gets the source interaction area.
    /// </summary>
    public string area { get; }

    /// <summary>
    /// Gets the managed drag data.
    /// </summary>
    public EditorDragData data { get; }
}
