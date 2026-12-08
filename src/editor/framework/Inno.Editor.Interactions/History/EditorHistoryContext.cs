using System;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Provides current-generation editor services to a history change handler.
/// </summary>
public sealed class EditorHistoryContext
{
    internal EditorHistoryContext(
        EditorContext editor,
        EditorInteractions interactions
    ) {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(interactions);
        this.editor = editor;
        this.interactions = interactions;
    }

    /// <summary>
    /// Gets the passive editor context for the active project.
    /// </summary>
    public EditorContext editor { get; }

    /// <summary>
    /// Gets the active interaction entry point used for selection and feature coordination.
    /// </summary>
    [ScriptingApiIgnore]
    public IEditorInteractionHost interactions { get; }
}
