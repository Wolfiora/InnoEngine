namespace Inno.Editor.Interactions;

/// <summary>
/// Provides the shared services and identity of one Scene viewport.
/// </summary>
public sealed class EditorSceneModeContext
{
    internal EditorSceneModeContext(
        string viewportID,
        IEditorInteractionHost host
    ) {
        this.viewportID = viewportID;
        this.selection = host.selection;
        this.edits = new EditorSceneGesture(host);
    }

    /// <summary>
    /// Gets the stable identifier of this viewport instance.
    /// </summary>
    public string viewportID { get; }

    /// <summary>
    /// Gets the shared transient selection.
    /// </summary>
    public EditorSelectionState selection { get; }

    /// <summary>
    /// Gets the action and History endpoint for the current input handler.
    /// </summary>
    public EditorSceneGesture edits { get; }

    /// <summary>
    /// Gets or sets the mode's coordinate converter shared with its active tool.
    /// </summary>
    public IEditorViewportCoordinateConverter? coordinates { get; set; }
}
