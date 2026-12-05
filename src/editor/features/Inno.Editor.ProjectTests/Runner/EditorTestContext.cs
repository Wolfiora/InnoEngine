using System.Collections.Generic;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.ProjectTests;

/// <summary>
/// Gives an Editor test access to the shared action and query catalog and the open Edit scenes.
/// </summary>
public sealed class EditorTestContext
{
    internal EditorTestContext(
        IEditorActions actions,
        IEditorQueries queries,
        IReadOnlyList<GameScene> scenes
    ) {
        this.actions = actions;
        this.queries = queries;
        this.scenes = scenes;
    }

    /// <summary>
    /// Gets the shared Editor action catalog.
    /// </summary>
    public IEditorActions actions { get; }

    /// <summary>
    /// Gets the shared Editor query catalog.
    /// </summary>
    public IEditorQueries queries { get; }

    /// <summary>
    /// Gets the open Edit scenes.
    /// </summary>
    public IReadOnlyList<GameScene> scenes { get; }
}
